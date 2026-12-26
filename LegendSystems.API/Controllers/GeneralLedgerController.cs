using LegendSystems.API.Authentication;
using LegendSystems.API.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;
using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace LegendSystems.API.Controllers
{
    [ApiController]
    [Route("api/generalledger")]
    [Authorize]
    public sealed class GeneralLedgerController : ControllerBase
    {
        private readonly ILogger<GeneralLedgerController> _logger;

        public GeneralLedgerController(
            ILogger<GeneralLedgerController> logger)
        {
            _logger = logger;
        }

        private const string LedgerPermission = "ERPEditGL";

        private bool CanAccess(string? store) =>
            ValidatedCompany is { } scope &&
            scope.Permissions.TryGetValue(LedgerPermission, out var permission) && permission == 1 &&
            (string.IsNullOrWhiteSpace(store) || CompanyAssignedStores.Allows(scope, store.Trim()));

        private Task<MySqlConnection> OpenConnectionAsync(CancellationToken cancellationToken) =>
            CompanyOperationalConnection.OpenAsync(HttpContext,
                () => throw new InvalidOperationException("A validated company scope is required."), cancellationToken);

        // GET: api/generalledger/activity?period=11&store=001&account=1000013&search=sale&page=1&pageSize=50
        // Returns one page of rows, while totals and count apply to the complete filtered result.
        [HttpGet("activity")]
        [CompanyOperation("GET", LedgerPermission, "period", "store", "account", "search", "page", "pageSize", StoreQuery = "store", AllowOmittedStore = true)]
        public async Task<IActionResult> GetActivity(
            [FromQuery] string? period = null,
            [FromQuery] string? store = null,
            [FromQuery] string? account = null,
            [FromQuery] string? search = null,
            [FromQuery] int page = 1,
            [FromQuery] int pageSize = 50,
            CancellationToken cancellationToken = default)
        {
            if (!CanAccess(store))
                return Forbid();

            if (!string.IsNullOrWhiteSpace(period))
            {
                if (!int.TryParse(period.Trim(), out var periodNumber) ||
                    periodNumber < 1 || periodNumber > 12)
                {
                    return BadRequest(new
                    {
                        success = false,
                        message = "Period must be a month from 01 to 12."
                    });
                }

                period = periodNumber.ToString("00");
            }

            period = period?.Trim() ?? "";
            store = store?.Trim() ?? "";
            account = account?.Trim() ?? "";
            search = search?.Trim() ?? "";

            page = Math.Max(1, page);
            pageSize = Math.Clamp(pageSize, 10, 200);
            var offset = (long)(page - 1) * pageSize;

            var where = new StringBuilder(" WHERE 1 = 1 ");
            if (period.Length > 0) where.Append(" AND t.Per = @Period ");
            if (store.Length > 0) where.Append(" AND t.Store = @Store ");
            where.Append(AssignedStoreFilter("t.Store"));
            if (account.Length > 0) where.Append(" AND t.Acc = @Account ");
            if (search.Length > 0)
            {
                where.Append(@" AND (
                    t.Acc LIKE @Like
                    OR COALESCE(l.Description, '') LIKE @Like
                    OR COALESCE(t.Description, '') LIKE @Like
                    OR COALESCE(t.Reference, '') LIKE @Like
                ) ");
            }

            const string ledgerJoin = @"
LEFT JOIN
(
    SELECT Number, Store, MAX(Description) AS Description
    FROM tblledger
    GROUP BY Number, Store
) AS l
    ON l.Number = t.Acc
   AND l.Store = t.Store
";

            var totalsSql = @"
SELECT
    COUNT(*) AS TotalCount,
    COALESCE(SUM(CASE WHEN t.Amount > 0 THEN t.Amount ELSE 0 END), 0) AS TotalDebit,
    COALESCE(SUM(CASE WHEN t.Amount < 0 THEN ABS(t.Amount) ELSE 0 END), 0) AS TotalCredit
FROM tblledgertrn AS t
" + ledgerJoin + where;

            var rowsSql = @"
SELECT
    t.ID,
    DATE_FORMAT(t.`Date`, '%Y-%m-%d') AS `Date`,
    t.Acc AS Account,
    COALESCE(l.Description, '') AS AccountName,
    COALESCE(t.Description, '') AS Description,
    COALESCE(t.Reference, '') AS Reference,
    COALESCE(t.Store, '') AS Store,
    COALESCE(NULLIF(TRIM(ms.alias), ''), ms.description, '') AS StoreName,
    COALESCE(t.Per, '') AS Period,
    COALESCE(t.Amount, 0) AS Amount
FROM tblledgertrn AS t
" + ledgerJoin + @"
LEFT JOIN tblmultistore AS ms
    ON ms.code = t.Store
" + where + @"
ORDER BY t.`Date` DESC, t.ID DESC
LIMIT @PageSize OFFSET @Offset;";

            try
            {
                await using var connection = await OpenConnectionAsync(cancellationToken);

                long totalCount;
                decimal totalDebit;
                decimal totalCredit;

                await using (var totalsCommand = new MySqlCommand(totalsSql, connection))
                {
                    AddFilterParameters(totalsCommand, period, store, account, search);
                    AddAssignedStores(totalsCommand);

                    await using var totalsReader = await totalsCommand.ExecuteReaderAsync(cancellationToken);
                    await totalsReader.ReadAsync(cancellationToken);

                    totalCount = totalsReader.GetInt64(totalsReader.GetOrdinal("TotalCount"));
                    totalDebit = totalsReader.GetDecimal(totalsReader.GetOrdinal("TotalDebit"));
                    totalCredit = totalsReader.GetDecimal(totalsReader.GetOrdinal("TotalCredit"));
                }

                var rows = new List<Dictionary<string, object?>>();

                await using (var rowsCommand = new MySqlCommand(rowsSql, connection))
                {
                    AddFilterParameters(rowsCommand, period, store, account, search);
                    AddAssignedStores(rowsCommand);
                    rowsCommand.Parameters.AddWithValue("@PageSize", pageSize);
                    rowsCommand.Parameters.AddWithValue("@Offset", offset);

                    await using var reader = await rowsCommand.ExecuteReaderAsync(cancellationToken);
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
                }

                var totalPages = (int)Math.Ceiling(totalCount / (double)pageSize);

                _logger.LogInformation(
                    "[GENERAL LEDGER] Loaded page {Page}/{TotalPages} ({Count} rows of {TotalCount}). Period={Period}, Store={Store}, Account={Account}",
                    page, totalPages, rows.Count, totalCount, period, store, account);

                return Ok(new
                {
                    success = true,
                    message = "General ledger activity loaded successfully.",
                    data = rows,
                    count = rows.Count,
                    totalCount,
                    totalPages,
                    page,
                    pageSize,
                    totalDebit,
                    totalCredit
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
                    "[GENERAL LEDGER] Error loading activity. Period={Period}, Store={Store}, Account={Account}, Page={Page}",
                    period, store, account, page);

                return StatusCode(500, new
                {
                    success = false,
                    message = "Unable to load general ledger activity."
                });
            }
        }

        // GET: api/generalledger/accounts?page=1&pageSize=50&store=001&search=sales
        // Returns Chart of Accounts with accumulated current-year and previous-year balances.
        [HttpGet("accounts")]
        [CompanyOperation("GET", LedgerPermission, "page", "pageSize", "store", "search", StoreQuery = "store", AllowOmittedStore = true)]
        public async Task<IActionResult> GetAccounts(
            [FromQuery] int page = 1,
            [FromQuery] int pageSize = 50,
            [FromQuery] string? store = null,
            [FromQuery] string? search = null,
            CancellationToken cancellationToken = default)
        {
            if (!CanAccess(store))
                return Forbid();

            page = Math.Max(1, page);
            pageSize = Math.Clamp(pageSize, 1, 200);
            store = store?.Trim() ?? "";
            search = search?.Trim() ?? "";

            var whereSql = @"
WHERE
    (@Store = '' OR l.Store = @Store)
    AND
    (
        @Search = ''
        OR l.Number LIKE @Like
        OR l.Description LIKE @Like
        OR l.Category LIKE @Like
        OR et.Description LIKE @Like
    )" + AssignedStoreFilter("l.Store");

            const string balanceExpressions = LedgerAccountBalances.Current;
            const string lastBalanceExpressions = LedgerAccountBalances.Previous;

            try
            {
                await using var connection = await OpenConnectionAsync(cancellationToken);

                // Count matching chart-of-account rows.
                var countSql = @"SELECT COUNT(*) FROM tblledger l
LEFT JOIN
(
    SELECT TRIM(Code) AS Code, MAX(Description) AS Description
    FROM tblentrytype
    GROUP BY TRIM(Code)
) AS et ON et.Code = TRIM(l.Category) " + whereSql;
                await using var countCommand = new MySqlCommand(countSql, connection);
                countCommand.Parameters.AddWithValue("@Store", store);
                AddAssignedStores(countCommand);
                countCommand.Parameters.AddWithValue("@Search", search);
                countCommand.Parameters.AddWithValue("@Like", "%" + search + "%");
                var totalCount = Convert.ToInt32(
                    await countCommand.ExecuteScalarAsync(cancellationToken));

                // Totals are calculated across all matching accounts, not just this page.
                var totalsSql = $@"
SELECT
    COALESCE(SUM({balanceExpressions}), 0) AS TotalThisYearBalance,
    COALESCE(SUM({lastBalanceExpressions}), 0) AS TotalLastYearBalance
FROM tblledger l
LEFT JOIN
(
    SELECT TRIM(Code) AS Code, MAX(Description) AS Description
    FROM tblentrytype
    GROUP BY TRIM(Code)
) AS et ON et.Code = TRIM(l.Category)
{whereSql};";

                await using var totalsCommand = new MySqlCommand(totalsSql, connection);
                totalsCommand.Parameters.AddWithValue("@Store", store);
                AddAssignedStores(totalsCommand);
                totalsCommand.Parameters.AddWithValue("@Search", search);

                totalsCommand.Parameters.AddWithValue("@Like", "%" + search + "%");

                decimal totalThisYearBalance = 0m;
                decimal totalLastYearBalance = 0m;
                await using (var totalsReader = await totalsCommand.ExecuteReaderAsync(cancellationToken))
                {
                    if (await totalsReader.ReadAsync(cancellationToken))
                    {
                        totalThisYearBalance = totalsReader.IsDBNull(0) ? 0m : totalsReader.GetDecimal(0);
                        totalLastYearBalance = totalsReader.IsDBNull(1) ? 0m : totalsReader.GetDecimal(1);
                    }
                }

                var offset = (long)(page - 1) * pageSize;
                var dataSql = $@"
SELECT
    l.Number,
    COALESCE(l.Description, '') AS Description,
    COALESCE(l.Category, '') AS Category,
    CASE
        WHEN NULLIF(TRIM(et.Description), '') IS NOT NULL
            THEN CONCAT(TRIM(l.Category), ' - ', TRIM(et.Description))
        ELSE COALESCE(l.Category, '')
    END AS CategoryDisplay,
    COALESCE(l.Store, '') AS Store,
    COALESCE(NULLIF(TRIM(ms.alias), ''), ms.description, '') AS StoreName,
    {balanceExpressions} AS ThisYearBalance,
    {lastBalanceExpressions} AS LastYearBalance,
    COALESCE(l.Blocked, 0) AS Blocked
FROM tblledger l
LEFT JOIN
(
    SELECT TRIM(Code) AS Code, MAX(Description) AS Description
    FROM tblentrytype
    GROUP BY TRIM(Code)
) AS et
    ON et.Code = TRIM(l.Category)
LEFT JOIN tblmultistore ms ON ms.code = l.Store
{whereSql}
ORDER BY l.Number, l.Store, l.ID
LIMIT @PageSize OFFSET @Offset;";

                await using var dataCommand = new MySqlCommand(dataSql, connection);
                dataCommand.Parameters.AddWithValue("@Store", store);
                AddAssignedStores(dataCommand);
                dataCommand.Parameters.AddWithValue("@Search", search);
                dataCommand.Parameters.AddWithValue("@Like", "%" + search + "%");
                dataCommand.Parameters.AddWithValue("@PageSize", pageSize);
                dataCommand.Parameters.AddWithValue("@Offset", offset);

                var rows = new List<Dictionary<string, object?>>();
                await using (var reader = await dataCommand.ExecuteReaderAsync(cancellationToken))
                {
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
                }

                var totalPages = Math.Max(1, (int)Math.Ceiling(totalCount / (double)pageSize));

                return Ok(new
                {
                    success = true,
                    data = rows,
                    count = totalCount,
                    totalCount,
                    page,
                    pageSize,
                    totalPages,
                    totalThisYearBalance,
                    totalLastYearBalance
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[GENERAL LEDGER] Error loading chart of accounts.");
                return StatusCode(500, new
                {
                    success = false,
                    message = "Unable to load the chart of accounts."
                });
            }
        }



        // GET: api/generalledger/trial-balance?period=11&store=001&page=1&pageSize=50&search=sales
        // Year-to-date Trial Balance: sums BalanceThis01 through the selected financial period.
        // Only main accounts (account number ending in 000) with a non-zero YTD balance are returned.
        [HttpGet("trial-balance")]
        [CompanyOperation("GET", LedgerPermission, "period", "store", "search", "page", "pageSize", StoreQuery = "store", AllowOmittedStore = true)]
        public async Task<IActionResult> GetTrialBalance(
            [FromQuery] string? period = null,
            [FromQuery] string? store = null,
            [FromQuery] string? search = null,
            [FromQuery] int page = 1,
            [FromQuery] int pageSize = 50,
            CancellationToken cancellationToken = default)
        {
            if (!CanAccess(store))
                return Forbid();

            if (!int.TryParse(period, out var periodNumber) ||
                periodNumber < 1 || periodNumber > 12)
            {
                return BadRequest(new
                {
                    success = false,
                    message = "Period must be a month from 01 to 12."
                });
            }

            page = Math.Max(1, page);
            pageSize = Math.Clamp(pageSize, 1, 200);
            period = periodNumber.ToString("00");
            store = store?.Trim() ?? "";
            search = search?.Trim() ?? "";

            // The month number has been validated, so this generated column list is safe.
            var ytdColumns = new List<string>();
            for (var month = 1; month <= periodNumber; month++)
                ytdColumns.Add($"COALESCE(l.`BalanceThis{month:00}`, 0)");
            var ytdBalance = "(" + string.Join(" + ", ytdColumns) + ")";

            const string fromSql = @"
FROM tblledger AS l
LEFT JOIN
(
    SELECT TRIM(Code) AS Code, MAX(Description) AS Description
    FROM tblentrytype
    GROUP BY TRIM(Code)
) AS et ON et.Code = TRIM(l.Category)
LEFT JOIN tblmultistore AS ms
    ON ms.code = l.Store";

            var whereSql = @"
WHERE RIGHT(TRIM(COALESCE(l.Number, '')), 3) = '000'
  AND (@Store = '' OR l.Store = @Store)
  AND (@Search = ''
       OR l.Number LIKE @Like
       OR l.Description LIKE @Like
       OR l.Category LIKE @Like
       OR et.Description LIKE @Like)" + AssignedStoreFilter("l.Store");

            try
            {
                await using var connection = await OpenConnectionAsync(cancellationToken);

                var countSql = "SELECT COUNT(*) " + fromSql + whereSql +
                               " AND " + ytdBalance + " <> 0";
                await using var countCommand = new MySqlCommand(countSql, connection);
                countCommand.Parameters.AddWithValue("@Store", store);
                AddAssignedStores(countCommand);
                countCommand.Parameters.AddWithValue("@Search", search);
                countCommand.Parameters.AddWithValue("@Like", "%" + search + "%");
                var totalCount = Convert.ToInt32(
                    await countCommand.ExecuteScalarAsync(cancellationToken));

                var totalsSql = $@"
SELECT
    COALESCE(SUM(CASE WHEN ytd_balance > 0 THEN ytd_balance ELSE 0 END), 0) AS TotalDebit,
    COALESCE(SUM(CASE WHEN ytd_balance < 0 THEN ABS(ytd_balance) ELSE 0 END), 0) AS TotalCredit
FROM
(
    SELECT {ytdBalance} AS ytd_balance
    {fromSql}
    {whereSql}
) AS trial";
                await using var totalsCommand = new MySqlCommand(totalsSql, connection);
                totalsCommand.Parameters.AddWithValue("@Store", store);
                AddAssignedStores(totalsCommand);
                totalsCommand.Parameters.AddWithValue("@Search", search);
                totalsCommand.Parameters.AddWithValue("@Like", "%" + search + "%");

                decimal totalDebit = 0m;
                decimal totalCredit = 0m;
                await using (var totalsReader = await totalsCommand.ExecuteReaderAsync(cancellationToken))
                {
                    if (await totalsReader.ReadAsync(cancellationToken))
                    {
                        totalDebit = totalsReader.IsDBNull(0) ? 0m : totalsReader.GetDecimal(0);
                        totalCredit = totalsReader.IsDBNull(1) ? 0m : totalsReader.GetDecimal(1);
                    }
                }

                var offset = (long)(page - 1) * pageSize;
                var dataSql = $@"
SELECT
    l.Number AS Number,
    COALESCE(l.Description, '') AS Description,
    COALESCE(l.Category, '') AS Category,
    COALESCE(et.Description, '') AS CategoryDescription,
    CASE
        WHEN COALESCE(TRIM(ms.alias), '') <> '' THEN TRIM(ms.alias)
        ELSE COALESCE(ms.description, '')
    END AS StoreName,
    COALESCE(l.Store, '') AS Store,
    {ytdBalance} AS YtdBalance,
    CASE WHEN {ytdBalance} > 0 THEN {ytdBalance} ELSE 0 END AS Debit,
    CASE WHEN {ytdBalance} < 0 THEN ABS({ytdBalance}) ELSE 0 END AS Credit
{fromSql}
{whereSql}
  AND {ytdBalance} <> 0
ORDER BY l.Number, l.Store
LIMIT @PageSize OFFSET @Offset";

                await using var dataCommand = new MySqlCommand(dataSql, connection);
                dataCommand.Parameters.AddWithValue("@Store", store);
                AddAssignedStores(dataCommand);
                dataCommand.Parameters.AddWithValue("@Search", search);
                dataCommand.Parameters.AddWithValue("@Like", "%" + search + "%");
                dataCommand.Parameters.AddWithValue("@PageSize", pageSize);
                dataCommand.Parameters.AddWithValue("@Offset", offset);

                var rows = new List<Dictionary<string, object?>>();
                await using (var reader = await dataCommand.ExecuteReaderAsync(cancellationToken))
                {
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
                }

                var totalPages = (int)Math.Ceiling(totalCount / (double)pageSize);

                _logger.LogInformation(
                    "[GENERAL LEDGER] Trial balance loaded. Period={Period}, Store={Store}, Count={Count}, Page={Page}",
                    period, store, totalCount, page);

                return Ok(new
                {
                    success = true,
                    message = "Year-to-date trial balance loaded successfully.",
                    data = rows,
                    count = rows.Count,
                    totalCount,
                    totalPages = Math.Max(1, totalPages),
                    page,
                    pageSize,
                    totalDebit,
                    totalCredit
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "[GENERAL LEDGER] Error loading trial balance. Period={Period}, Store={Store}",
                    period, store);

                return StatusCode(500, new
                {
                    success = false,
                    message = "Unable to load the trial balance."
                });
            }
        }

        private CompanyScope? ValidatedCompany => HttpContext.Items[OperationalCompanySessions.ScopeItem] as CompanyScope;

        private string AssignedStoreFilter(string column) => CompanyAssignedStores.Filter(ValidatedCompany, column);

        private void AddAssignedStores(MySqlCommand command) => CompanyAssignedStores.Bind(command, ValidatedCompany);

        private static void AddFilterParameters(
            MySqlCommand command,
            string period,
            string store,
            string account,
            string search)
        {
            if (period.Length > 0)
                command.Parameters.AddWithValue("@Period", period);

            if (store.Length > 0)
                command.Parameters.AddWithValue("@Store", store);

            if (account.Length > 0)
                command.Parameters.AddWithValue("@Account", account);

            if (search.Length > 0)
                command.Parameters.AddWithValue("@Like", "%" + search + "%");
        }
    }
}
