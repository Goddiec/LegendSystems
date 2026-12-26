using LegendSystems.API.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;

namespace LegendSystems.API.Controllers
{
    [ApiController]
    [Route("api/financialstatements")]
    [Authorize]
    public sealed class FinancialStatementsController : ControllerBase
    {
        private readonly ILogger<FinancialStatementsController> _logger;

        public FinancialStatementsController(
            ILogger<FinancialStatementsController> logger)
        {
            _logger = logger;
        }

        private CompanyScope? Scope => HttpContext.Items[OperationalCompanySessions.ScopeItem] as CompanyScope;

        private bool HasAccess => Scope is { } scope &&
            scope.Permissions.TryGetValue("ERPReportsGeneralLedger", out var permission) && permission == 1;

        private Task<MySqlConnection> OpenConnectionAsync(CancellationToken cancellationToken) =>
            CompanyOperationalConnection.OpenAsync(HttpContext,
                () => throw new InvalidOperationException("A validated company scope is required."), cancellationToken);

        // GET: api/financialstatements/periods
        // Returns configured current-year periods from tblledgerparameters.
        [HttpGet("periods")]
        [CompanyOperation("GET", "ERPReportsGeneralLedger")]
        public async Task<IActionResult> GetPeriods(CancellationToken cancellationToken = default)
        {
            if (!HasAccess) return Forbid();
            try
            {
                await using var connection = await OpenConnectionAsync(cancellationToken);
                const string sql = @"
SELECT
    CurrentPeriod,
    PeriodStart01This, PeriodStart02This, PeriodStart03This, PeriodStart04This,
    PeriodStart05This, PeriodStart06This, PeriodStart07This, PeriodStart08This,
    PeriodStart09This, PeriodStart10This, PeriodStart11This, PeriodStart12This,
    PeriodStart13This,
    PeriodEnd01This, PeriodEnd02This, PeriodEnd03This, PeriodEnd04This,
    PeriodEnd05This, PeriodEnd06This, PeriodEnd07This, PeriodEnd08This,
    PeriodEnd09This, PeriodEnd10This, PeriodEnd11This, PeriodEnd12This,
    PeriodEnd13This,
    PeriodDesc01This, PeriodDesc02This, PeriodDesc03This, PeriodDesc04This,
    PeriodDesc05This, PeriodDesc06This, PeriodDesc07This, PeriodDesc08This,
    PeriodDesc09This, PeriodDesc10This, PeriodDesc11This, PeriodDesc12This,
    PeriodDesc13This
FROM tblledgerparameters
ORDER BY ID
LIMIT 1;";
                await using var command = new MySqlCommand(sql, connection);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                if (!await reader.ReadAsync(cancellationToken))
                    return NotFound(new { success = false, message = "Ledger parameters are not configured." });

                var periods = new List<object>();
                var availablePeriodNumbers = new List<int>();
                var current = reader.IsDBNull(reader.GetOrdinal("CurrentPeriod"))
                    ? 1 : Convert.ToInt32(reader["CurrentPeriod"], CultureInfo.InvariantCulture);
                for (var i = 1; i <= 13; i++)
                {
                    var suffix = i.ToString("00", CultureInfo.InvariantCulture);
                    var startName = "PeriodStart" + suffix + "This";
                    var endName = "PeriodEnd" + suffix + "This";
                    var descName = "PeriodDesc" + suffix + "This";
                    var startOrdinal = reader.GetOrdinal(startName);
                    var endOrdinal = reader.GetOrdinal(endName);
                    if (reader.IsDBNull(startOrdinal) || reader.IsDBNull(endOrdinal)) continue;

                    var start = Convert.ToDateTime(reader.GetValue(startOrdinal), CultureInfo.InvariantCulture).Date;
                    var end = Convert.ToDateTime(reader.GetValue(endOrdinal), CultureInfo.InvariantCulture).Date;
                    if (end < start) continue;
                    var description = reader.IsDBNull(reader.GetOrdinal(descName))
                        ? string.Empty : Convert.ToString(reader.GetValue(reader.GetOrdinal(descName)), CultureInfo.InvariantCulture) ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(description))
                        description = start.ToString("MMMM yyyy", CultureInfo.InvariantCulture);

                    availablePeriodNumbers.Add(i);
                    periods.Add(new
                    {
                        period = i,
                        description,
                        startDate = start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        endDate = end.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                    });
                }

                if (periods.Count == 0)
                    return BadRequest(new { success = false, message = "No valid current-year financial periods are configured." });
                if (!availablePeriodNumbers.Contains(current))
                    current = availablePeriodNumbers[availablePeriodNumbers.Count - 1];

                return Ok(new { success = true, currentPeriod = current, data = periods });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[FINANCIAL STATEMENTS] Failed to load ledger periods.");
                return StatusCode(500, new { success = false, message = "Unable to load financial periods from tblledgerparameters." });
            }
        }

        // GET: api/financialstatements/report?fromDate=2026-11-01&toDate=2026-11-30&store=001
        // tblledger stores monthly balances in BalanceThis01..12 and BalanceLast01..12.
        // Only main accounts are returned (the final three account-number characters are 000).
        [HttpGet("report")]
        [CompanyOperation("GET", "ERPReportsGeneralLedger", "fromDate", "toDate", "fromPeriod", "toPeriod", "store", StoreQuery = "store", AllowOmittedStore = true)]
        public async Task<IActionResult> GetReport(
            [FromQuery] DateTime fromDate,
            [FromQuery] DateTime toDate,
            [FromQuery] string? store = null,
            CancellationToken cancellationToken = default)
        {
            if (!HasAccess) return Forbid();
            if (fromDate == default || toDate == default || fromDate.Date > toDate.Date)
            {
                return BadRequest(new
                {
                    success = false,
                    message = "Please provide a valid fromDate and toDate."
                });
            }

            if (fromDate.Year != toDate.Year)
            {
                return BadRequest(new
                {
                    success = false,
                    message = "The reporting date range must be within one financial year."
                });
            }

            var currentYear = DateTime.Today.Year;
            var yearSet = fromDate.Year == currentYear
                ? "This"
                : fromDate.Year == currentYear - 1
                    ? "Last"
                    : null;

            if (yearSet == null)
            {
                return BadRequest(new
                {
                    success = false,
                    message = $"tblledger contains current-year and previous-year balances only. Supported years are {currentYear} and {currentYear - 1}."
                });
            }

            store = store?.Trim() ?? string.Empty;

            // Column names are selected from a fixed allow-list; no user input is used as an identifier.
            var balanceColumns = new List<string>();
            for (var month = 1; month <= 13; month++)
            {
                var suffix = month.ToString("00", CultureInfo.InvariantCulture);
                balanceColumns.Add(
                    $"SUM(COALESCE(l.`Balance{yearSet}{suffix}`, 0)) AS `Balance{yearSet}{suffix}`");
            }

            var scope = Scope!;
            if (store.Length > 0 && !CompanyAssignedStores.Allows(scope, store)) return Forbid();
            var assignedStoreFilter = CompanyAssignedStores.Filter(scope, "TRIM(l.Store)");
            var sql = $@"
SELECT
    TRIM(l.`Number`) AS AccountNumber,
    COALESCE(MAX(l.`Description`), '') AS AccountDescription,
    COALESCE(MAX(TRIM(l.`Category`)), '') AS CategoryCode,
    COALESCE(MAX(et.`Description`), '') AS CategoryDescription,
    {string.Join("," + Environment.NewLine + "    ", balanceColumns)}
FROM tblledger AS l
LEFT JOIN tblentrytype AS et
    ON TRIM(et.`Code`) = TRIM(l.`Category`)
WHERE
    RIGHT(TRIM(COALESCE(l.`Number`, '')), 3) = '000'
    AND (@Store = '' OR TRIM(l.`Store`) = @Store)
    {assignedStoreFilter}
GROUP BY
    TRIM(l.`Number`),
    TRIM(l.`Category`)
ORDER BY
    TRIM(l.`Number`);";

            try
            {
                await using var connection = await OpenConnectionAsync(cancellationToken);
                await using var command = new MySqlCommand(sql, connection);
                command.Parameters.AddWithValue("@Store", store);
                CompanyAssignedStores.Bind(command, scope);

                var rows = new List<Dictionary<string, object?>>();

                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);

                    for (var i = 0; i < reader.FieldCount; i++)
                    {
                        row[reader.GetName(i)] = await reader.IsDBNullAsync(i, cancellationToken)
                            ? null
                            : reader.GetValue(i);
                    }

                    rows.Add(row);
                }

                _logger.LogInformation(
                    "[FINANCIAL STATEMENTS] Loaded {Count} main accounts. From={FromDate}, To={ToDate}, Store={Store}, YearSet={YearSet}",
                    rows.Count, fromDate.Date, toDate.Date, store, yearSet);

                return Ok(new
                {
                    success = true,
                    message = "Financial statements loaded successfully.",
                    data = rows,
                    count = rows.Count,
                    year = fromDate.Year,
                    yearSet,
                    fromDate = fromDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    toDate = toDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    store
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "[FINANCIAL STATEMENTS] Failed to load report. From={FromDate}, To={ToDate}, Store={Store}",
                    fromDate, toDate, store);

                return StatusCode(500, new
                {
                    success = false,
                    message = "Unable to load financial statements. Check the API log for the database error."
                });
            }
        }
    }
}
