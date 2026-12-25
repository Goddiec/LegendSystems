using LegendSystems.API.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;
using System.Globalization;

namespace LegendSystems.API.Controllers
{
    [ApiController]
    [Route("api/dashboard")]
    [Authorize]
    public sealed class DashboardController : ControllerBase
    {
        private readonly ILogger<DashboardController> _logger;

        public DashboardController(
            ILogger<DashboardController> logger)
        {
            _logger = logger;
        }

        // GET: api/dashboard/periods
        // Uses the same configured financial-year dates as the PeriodController.
        [HttpGet("periods")]
        [CompanyOperation("GET", "ERPFinancialDash")]
        public async Task<IActionResult> GetPeriods(CancellationToken cancellationToken)
        {
            if (!HasDashboardAccess()) return Forbid();
            try
            {

                var columns = new List<string> { "`StartYear`" };
                for (var i = 1; i <= 13; i++)
                {
                    var number = i.ToString("00", CultureInfo.InvariantCulture);
                    columns.Add($"`PeriodStart{number}This`");
                    columns.Add($"`PeriodEnd{number}This`");
                    columns.Add($"`PeriodDesc{number}This`");
                }

                var sql = $@"
SELECT {string.Join(", ", columns)}
FROM `tblledgerparameters`
ORDER BY `ID`
LIMIT 1;";

                await using var connection = await CompanyOperationalConnection.OpenAsync(
                    HttpContext, () => throw new InvalidOperationException("A validated company session is required."), cancellationToken);

                await using var command = new MySqlCommand(sql, connection);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);

                if (!await reader.ReadAsync(cancellationToken))
                {
                    return NotFound(new
                    {
                        success = false,
                        message = "Ledger parameters have not been configured."
                    });
                }

                var financialYear = reader["StartYear"] == DBNull.Value
                    ? DateTime.Today.Year
                    : Convert.ToInt32(reader["StartYear"], CultureInfo.InvariantCulture);

                var today = DateTime.Today;
                var periods = new List<DashboardPeriodDto>();

                for (var i = 1; i <= 13; i++)
                {
                    var number = i.ToString("00", CultureInfo.InvariantCulture);
                    var startColumn = $"PeriodStart{number}This";
                    var endColumn = $"PeriodEnd{number}This";
                    var descriptionColumn = $"PeriodDesc{number}This";

                    var startOrdinal = reader.GetOrdinal(startColumn);
                    var endOrdinal = reader.GetOrdinal(endColumn);
                    var descriptionOrdinal = reader.GetOrdinal(descriptionColumn);

                    if (reader.IsDBNull(startOrdinal) || reader.IsDBNull(endOrdinal))
                        continue;

                    var startDate = reader.GetDateTime(startOrdinal).Date;
                    var endDate = reader.GetDateTime(endOrdinal).Date;
                    if (endDate < startDate)
                        continue;

                    var description = reader.IsDBNull(descriptionOrdinal)
                        ? startDate.ToString("MMMM", CultureInfo.InvariantCulture)
                        : reader.GetString(descriptionOrdinal).Trim();

                    periods.Add(new DashboardPeriodDto
                    {
                        Period = i,
                        Description = description,
                        StartDate = startDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        EndDate = endDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        FinancialYear = financialYear,
                        IsCurrent = today >= startDate && today <= endDate
                    });
                }

                if (periods.Count == 0)
                {
                    return NotFound(new
                    {
                        success = false,
                        message = "No valid financial periods are configured for the current financial year."
                    });
                }

                var currentPeriod = periods.FirstOrDefault(p => p.IsCurrent)?.Period
                    ?? periods[^1].Period;

                return Ok(new
                {
                    success = true,
                    financialYear,
                    currentPeriod,
                    data = periods
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return StatusCode(499);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load dashboard financial periods.");
                return StatusCode(StatusCodes.Status500InternalServerError, new
                {
                    success = false,
                    message = "Unable to load dashboard financial periods. Check the API log for details."
                });
            }
        }

        // GET: api/dashboard/sales-performance?fromDate=2026-01-01&toDate=2026-11-30&store=001
        // Sales are reported exclusive of tax and include document types 1 and 2 only.
        [HttpGet("sales-performance")]
        [CompanyOperation("GET", "ERPFinancialDash", "fromDate", "toDate", "store", StoreQuery = "store", AllowOmittedStore = true)]
        public async Task<IActionResult> GetSalesPerformance(
            [FromQuery] DateTime fromDate,
            [FromQuery] DateTime toDate,
            [FromQuery] string? store = null,
            CancellationToken cancellationToken = default)
        {
            if (!HasDashboardAccess()) return Forbid();
            if (!string.IsNullOrWhiteSpace(store) && !CompanyAssignedStores.Resolve(HttpContext)!.Stores.Contains(store.Trim(), StringComparer.Ordinal))
                return Forbid();
            if (fromDate == default || toDate == default || fromDate.Date > toDate.Date)
            {
                return BadRequest(new
                {
                    success = false,
                    message = "Please provide a valid fromDate and toDate."
                });
            }

            store = store?.Trim() ?? string.Empty;

            var sql = $@"
SELECT
    TRIM(COALESCE(h.store, '')) AS Store,
    COALESCE(
        NULLIF(TRIM(MAX(s.alias)), ''),
        NULLIF(TRIM(MAX(s.description)), ''),
        MIN(TRIM(COALESCE(h.store, '')))
    ) AS StoreName,
    DATE_FORMAT(MIN(h.sale_date), '%Y-%m') AS MonthKey,
    DATE_FORMAT(MIN(h.sale_date), '%M %Y') AS MonthLabel,
    SUM(COALESCE(h.total_incl, 0) - COALESCE(h.total_tax, 0)) AS Sales,
    SUM((COALESCE(h.total_incl, 0) - COALESCE(h.total_tax, 0)) - COALESCE(h.total_cost, 0)) AS GrossProfit
FROM tblsalesheader AS h
LEFT JOIN tblmultistore AS s
    ON TRIM(s.code) = TRIM(h.store)
WHERE
    h.sale_date >= @FromDate
    AND h.sale_date < DATE_ADD(@ToDate, INTERVAL 1 DAY)
    AND h.doc_type IN (1, 2)
    AND (@Store = '' OR TRIM(h.store) = @Store)
    {CompanyAssignedStores.Filter(CompanyAssignedStores.Resolve(HttpContext), "TRIM(h.store)")}
GROUP BY
    TRIM(COALESCE(h.store, '')),
    YEAR(h.sale_date),
    MONTH(h.sale_date)
ORDER BY
    YEAR(h.sale_date),
    MONTH(h.sale_date),
    TRIM(COALESCE(h.store, ''));";

            try
            {

                var rows = new List<DashboardSalesPerformanceDto>();

                await using var connection = await CompanyOperationalConnection.OpenAsync(
                    HttpContext, () => throw new InvalidOperationException("A validated company session is required."), cancellationToken);

                await using var command = new MySqlCommand(sql, connection);
                command.Parameters.AddWithValue("@FromDate", fromDate.Date);
                command.Parameters.AddWithValue("@ToDate", toDate.Date);
                command.Parameters.AddWithValue("@Store", store);
                CompanyAssignedStores.Bind(command, CompanyAssignedStores.Resolve(HttpContext));

                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                var storeOrdinal = reader.GetOrdinal("Store");
                var storeNameOrdinal = reader.GetOrdinal("StoreName");
                var monthKeyOrdinal = reader.GetOrdinal("MonthKey");
                var monthLabelOrdinal = reader.GetOrdinal("MonthLabel");
                var salesOrdinal = reader.GetOrdinal("Sales");
                var grossProfitOrdinal = reader.GetOrdinal("GrossProfit");

                while (await reader.ReadAsync(cancellationToken))
                {
                    rows.Add(new DashboardSalesPerformanceDto
                    {
                        Store = reader.IsDBNull(storeOrdinal) ? string.Empty : reader.GetString(storeOrdinal),
                        StoreName = reader.IsDBNull(storeNameOrdinal) ? string.Empty : reader.GetString(storeNameOrdinal),
                        MonthKey = reader.IsDBNull(monthKeyOrdinal) ? string.Empty : reader.GetString(monthKeyOrdinal),
                        MonthLabel = reader.IsDBNull(monthLabelOrdinal) ? string.Empty : reader.GetString(monthLabelOrdinal),
                        Sales = reader.IsDBNull(salesOrdinal) ? 0m : reader.GetDecimal(salesOrdinal),
                        GrossProfit = reader.IsDBNull(grossProfitOrdinal) ? 0m : reader.GetDecimal(grossProfitOrdinal)
                    });
                }

                return Ok(new
                {
                    success = true,
                    message = "Sales performance loaded successfully.",
                    fromDate = fromDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    toDate = toDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    store,
                    data = rows,
                    count = rows.Count
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return StatusCode(499);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "Failed to load dashboard sales performance. From={FromDate}, To={ToDate}, Store={Store}",
                    fromDate.Date, toDate.Date, store);

                return StatusCode(StatusCodes.Status500InternalServerError, new
                {
                    success = false,
                    message = "Unable to load sales performance. Check the API log for details."
                });
            }
        }


        // GET: api/dashboard/kpis?fromDate=...&toDate=...&fromPeriod=1&toPeriod=11&store=
        // Target values are read from period_01..period_13. Credit notes are already negative.
        [HttpGet("kpis")]
        [CompanyOperation("GET", "ERPFinancialDash", "fromDate", "toDate", "fromPeriod", "toPeriod", "store", StoreQuery = "store", AllowOmittedStore = true)]
        public async Task<IActionResult> GetKpis(
            [FromQuery] DateTime fromDate,
            [FromQuery] DateTime toDate,
            [FromQuery] int fromPeriod,
            [FromQuery] int toPeriod,
            [FromQuery] string? store = null,
            CancellationToken cancellationToken = default)
        {
            if (!HasDashboardAccess()) return Forbid();
            if (!string.IsNullOrWhiteSpace(store) && !CompanyAssignedStores.Resolve(HttpContext)!.Stores.Contains(store.Trim(), StringComparer.Ordinal))
                return Forbid();
            if (fromDate == default || toDate == default || fromDate.Date > toDate.Date ||
                fromPeriod < 1 || fromPeriod > 13 || toPeriod < fromPeriod || toPeriod > 13)
            {
                return BadRequest(new { success = false, message = "Please provide a valid date and financial period range." });
            }

            store = store?.Trim() ?? string.Empty;
            var targetColumns = string.Join(" + ", Enumerable.Range(fromPeriod, toPeriod - fromPeriod + 1)
                .Select(i => $"COALESCE(t.`period_{i:00}`, 0)"));

            var previousDays = (toDate.Date - fromDate.Date).Days + 1;
            var previousFrom = fromDate.Date.AddDays(-previousDays);
            var previousTo = fromDate.Date.AddDays(-1);

            var sql = $@"
SELECT
    ms.code AS Store,
    COALESCE(SUMS.Sales, 0) AS Sales,
    COALESCE(GP.GrossProfit, 0) AS GrossProfit,
    COALESCE(PREV.PreviousSales, 0) AS PreviousSales,
    COALESCE(TARGETS.TargetAmount, 0) AS TargetAmount
FROM tblmultistore ms
LEFT JOIN (
    SELECT h.store,
           SUM(COALESCE(h.total_incl, 0) - COALESCE(h.total_tax, 0)) AS Sales
    FROM tblsalesheader h
    WHERE h.sale_date >= @FromDate
      AND h.sale_date < DATE_ADD(@ToDate, INTERVAL 1 DAY)
      AND h.doc_type IN (1, 2)
    GROUP BY h.store
) SUMS ON TRIM(SUMS.store) = TRIM(ms.code)
LEFT JOIN (
    SELECT sl.store,
           SUM((COALESCE(sl.incl_line_total, 0) - COALESCE(sl.tax, 0))
               - (COALESCE(sl.cost_price, 0) * COALESCE(sl.quantity, 0))) AS GrossProfit
    FROM tblsaleslines sl
    WHERE sl.sale_date >= @FromDate
      AND sl.sale_date < DATE_ADD(@ToDate, INTERVAL 1 DAY)
      AND CAST(sl.doc_type AS UNSIGNED) IN (1, 2)
      AND sl.type = 'I'
    GROUP BY sl.store
) GP ON TRIM(GP.store) = TRIM(ms.code)
LEFT JOIN (
    SELECT h.store,
           SUM(COALESCE(h.total_incl, 0) - COALESCE(h.total_tax, 0)) AS PreviousSales
    FROM tblsalesheader h
    WHERE h.sale_date >= @PreviousFrom
      AND h.sale_date < DATE_ADD(@PreviousTo, INTERVAL 1 DAY)
      AND h.doc_type IN (1, 2)
    GROUP BY h.store
) PREV ON TRIM(PREV.store) = TRIM(ms.code)
LEFT JOIN (
    SELECT t.code, ({targetColumns}) AS TargetAmount
    FROM tblstorerevenuetargets t
) TARGETS ON TRIM(TARGETS.code) = TRIM(ms.code)
WHERE COALESCE(ms.disabled, 0) = 0
  AND (@Store = '' OR TRIM(ms.code) = @Store)
    {CompanyAssignedStores.Filter(CompanyAssignedStores.Resolve(HttpContext), "TRIM(ms.code)")}
ORDER BY ms.code;";

            try
            {

                await using var connection = await CompanyOperationalConnection.OpenAsync(
                    HttpContext, () => throw new InvalidOperationException("A validated company session is required."), cancellationToken);
                await using var command = new MySqlCommand(sql, connection);
                command.Parameters.AddWithValue("@FromDate", fromDate.Date);
                command.Parameters.AddWithValue("@ToDate", toDate.Date);
                command.Parameters.AddWithValue("@PreviousFrom", previousFrom);
                command.Parameters.AddWithValue("@PreviousTo", previousTo);
                command.Parameters.AddWithValue("@Store", store);
                CompanyAssignedStores.Bind(command, CompanyAssignedStores.Resolve(HttpContext));

                var totalStores = 0;
                var storeCountWithSales = 0;
                var storesMeetingTarget = 0;
                var storesWithinTenPercent = 0;
                var storesBelowTarget = 0;
                var storesWithConfiguredTarget = 0;
                var storesInDecline = 0;
                decimal totalSales = 0m;
                decimal grossProfit = 0m;

                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    totalStores++;
                    var sales = reader.IsDBNull(reader.GetOrdinal("Sales")) ? 0m : reader.GetDecimal("Sales");
                    var gp = reader.IsDBNull(reader.GetOrdinal("GrossProfit")) ? 0m : reader.GetDecimal("GrossProfit");
                    var previousSales = reader.IsDBNull(reader.GetOrdinal("PreviousSales")) ? 0m : reader.GetDecimal("PreviousSales");
                    var target = reader.IsDBNull(reader.GetOrdinal("TargetAmount")) ? 0m : reader.GetDecimal("TargetAmount");

                    totalSales += sales;
                    grossProfit += gp;
                    if (sales != 0m) storeCountWithSales++;
                    if (target > 0m)
                    {
                        storesWithConfiguredTarget++;

                        if (sales >= target)
                            storesMeetingTarget++;
                        else if (sales >= target * 0.90m)
                            storesWithinTenPercent++;
                        else
                            storesBelowTarget++;
                    }

                    if (previousSales > 0m && sales < previousSales * 0.90m)
                        storesInDecline++;
                }

                var averageSales = totalStores > 0 ? totalSales / totalStores : 0m;
                var grossMargin = totalSales != 0m ? grossProfit / totalSales * 100m : 0m;

                return Ok(new
                {
                    success = true,
                    data = new
                    {
                        totalStores,
                        totalSales,
                        grossProfit,
                        grossMarginPercent = grossMargin,
                        storesMeetingTarget,
                        storesWithinTenPercent,
                        storesBelowTarget,
                        storesWithConfiguredTarget,
                        storesInDecline,
                        averageSalesPerStore = averageSales,
                        storeCountWithSales
                    }
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return StatusCode(499);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load dashboard KPIs.");
                return StatusCode(500, new { success = false, message = "Unable to load dashboard KPIs. Check the API log for details." });
            }
        }


        // GET: api/dashboard/top-performing-stores?fromDate=2026-01-01&toDate=2026-11-30&fromPeriod=1&toPeriod=11&store=
        [HttpGet("top-performing-stores")]
        [CompanyOperation("GET", "ERPFinancialDash", "fromDate", "toDate", "fromPeriod", "toPeriod", "store", "limit", StoreQuery = "store", AllowOmittedStore = true)]
        public async Task<IActionResult> GetTopPerformingStores(
            [FromQuery] DateTime fromDate,
            [FromQuery] DateTime toDate,
            [FromQuery] int fromPeriod,
            [FromQuery] int toPeriod,
            [FromQuery] string? store = null,
            [FromQuery] int limit = 100,
            CancellationToken cancellationToken = default)
        {
            if (!HasDashboardAccess()) return Forbid();
            if (!string.IsNullOrWhiteSpace(store) && !CompanyAssignedStores.Resolve(HttpContext)!.Stores.Contains(store.Trim(), StringComparer.Ordinal))
                return Forbid();
            if (fromDate == default || toDate == default || fromDate.Date > toDate.Date ||
                fromPeriod < 1 || fromPeriod > 13 || toPeriod < fromPeriod || toPeriod > 13)
                return BadRequest(new { success = false, message = "Please provide a valid reporting period range." });

            store = store?.Trim() ?? string.Empty;
            limit = Math.Clamp(limit, 1, 500);

            var targetColumns = string.Join(" + ", Enumerable.Range(fromPeriod, toPeriod - fromPeriod + 1)
                .Select(i => $"COALESCE(t.`period_{i:00}`, 0)"));

            var days = (toDate.Date - fromDate.Date).Days + 1;
            var previousFrom = fromDate.Date.AddDays(-days);
            var previousTo = fromDate.Date.AddDays(-1);

            var sql = $@"
SELECT
    TRIM(ms.code) AS StoreCode,
    COALESCE(NULLIF(TRIM(ms.alias), ''), NULLIF(TRIM(ms.description), ''), TRIM(ms.code)) AS StoreName,
    COALESCE(SALES.Sales, 0) AS Sales,
    COALESCE(PREV.PreviousSales, 0) AS PreviousSales,
    COALESCE(GP.GrossProfit, 0) AS GrossProfit,
    COALESCE(TARGETS.TargetAmount, 0) AS TargetAmount
FROM tblmultistore ms
LEFT JOIN (
    SELECT h.store,
           SUM(COALESCE(h.total_incl, 0) - COALESCE(h.total_tax, 0)) AS Sales
    FROM tblsalesheader h
    WHERE h.sale_date >= @FromDate
      AND h.sale_date < DATE_ADD(@ToDate, INTERVAL 1 DAY)
      AND h.doc_type IN (1, 2)
    GROUP BY h.store
) SALES ON TRIM(SALES.store) = TRIM(ms.code)
LEFT JOIN (
    SELECT h.store,
           SUM(COALESCE(h.total_incl, 0) - COALESCE(h.total_tax, 0)) AS PreviousSales
    FROM tblsalesheader h
    WHERE h.sale_date >= @PreviousFrom
      AND h.sale_date < DATE_ADD(@PreviousTo, INTERVAL 1 DAY)
      AND h.doc_type IN (1, 2)
    GROUP BY h.store
) PREV ON TRIM(PREV.store) = TRIM(ms.code)
LEFT JOIN (
    SELECT sl.store,
           SUM((COALESCE(sl.incl_line_total, 0) - COALESCE(sl.tax, 0))
               - (COALESCE(sl.cost_price, 0) * COALESCE(sl.quantity, 0))) AS GrossProfit
    FROM tblsaleslines sl
    WHERE sl.sale_date >= @FromDate
      AND sl.sale_date < DATE_ADD(@ToDate, INTERVAL 1 DAY)
      AND CAST(sl.doc_type AS UNSIGNED) IN (1, 2)
      AND sl.type = 'I'
    GROUP BY sl.store
) GP ON TRIM(GP.store) = TRIM(ms.code)
LEFT JOIN (
    SELECT t.code, ({targetColumns}) AS TargetAmount
    FROM tblstorerevenuetargets t
) TARGETS ON TRIM(TARGETS.code) = TRIM(ms.code)
WHERE COALESCE(ms.disabled, 0) = 0
  AND (@Store = '' OR TRIM(ms.code) = @Store)
    {CompanyAssignedStores.Filter(CompanyAssignedStores.Resolve(HttpContext), "TRIM(ms.code)")}
ORDER BY Sales DESC, StoreName
LIMIT @Limit;";

            try
            {

                var rows = new List<object>();
                await using var connection = await CompanyOperationalConnection.OpenAsync(
                    HttpContext, () => throw new InvalidOperationException("A validated company session is required."), cancellationToken);
                await using var command = new MySqlCommand(sql, connection);
                command.Parameters.AddWithValue("@FromDate", fromDate.Date);
                command.Parameters.AddWithValue("@ToDate", toDate.Date);
                command.Parameters.AddWithValue("@PreviousFrom", previousFrom);
                command.Parameters.AddWithValue("@PreviousTo", previousTo);
                command.Parameters.AddWithValue("@Store", store);
                CompanyAssignedStores.Bind(command, CompanyAssignedStores.Resolve(HttpContext));
                command.Parameters.AddWithValue("@Limit", limit);

                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    var sales = reader.IsDBNull(reader.GetOrdinal("Sales")) ? 0m : reader.GetDecimal("Sales");
                    var previousSales = reader.IsDBNull(reader.GetOrdinal("PreviousSales")) ? 0m : reader.GetDecimal("PreviousSales");
                    var grossProfit = reader.IsDBNull(reader.GetOrdinal("GrossProfit")) ? 0m : reader.GetDecimal("GrossProfit");
                    var target = reader.IsDBNull(reader.GetOrdinal("TargetAmount")) ? 0m : reader.GetDecimal("TargetAmount");
                    var targetPercent = target > 0m ? sales / target * 100m : 0m;
                    var growth = previousSales != 0m ? (sales - previousSales) / Math.Abs(previousSales) * 100m : 0m;

                    rows.Add(new
                    {
                        storeCode = reader.IsDBNull(reader.GetOrdinal("StoreCode")) ? "" : reader.GetString(reader.GetOrdinal("StoreCode")),
                        storeName = reader.IsDBNull(reader.GetOrdinal("StoreName")) ? "" : reader.GetString(reader.GetOrdinal("StoreName")),
                        sales,
                        previousSales,
                        salesGrowthPercent = growth,
                        grossProfit,
                        grossMarginPercent = sales != 0m ? grossProfit / sales * 100m : 0m,
                        targetAmount = target,
                        targetPercent,
                        targetStatus = target <= 0m ? "No target" :
                            targetPercent >= 100m ? "Excellent" :
                            targetPercent >= 90m ? "On track" : "Below target"
                    });
                }

                return Ok(new { success = true, data = rows, count = rows.Count, fromDate, toDate, store });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return StatusCode(499);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load top performing stores.");
                return StatusCode(500, new { success = false, message = "Unable to load top performing stores. Check the API log for details." });
            }
        }


        // GET: api/dashboard/regional-performance?fromDate=2026-01-01&toDate=2026-11-30&store=001
        // Region is sourced from tblmultistore.storeRegion. Credit notes are already negative.
        [HttpGet("regional-performance")]
        [CompanyOperation("GET", "ERPFinancialDash", "fromDate", "toDate", "store", StoreQuery = "store", AllowOmittedStore = true)]
        public async Task<IActionResult> GetRegionalPerformance(
            [FromQuery] DateTime fromDate,
            [FromQuery] DateTime toDate,
            [FromQuery] string? store = null,
            CancellationToken cancellationToken = default)
        {
            if (!HasDashboardAccess()) return Forbid();
            if (!string.IsNullOrWhiteSpace(store) && !CompanyAssignedStores.Resolve(HttpContext)!.Stores.Contains(store.Trim(), StringComparer.Ordinal))
                return Forbid();
            if (fromDate == default || toDate == default || fromDate.Date > toDate.Date)
                return BadRequest(new { success = false, message = "Please provide a valid fromDate and toDate." });

            store = store?.Trim() ?? string.Empty;

            var sql = $@"
SELECT
    COALESCE(NULLIF(TRIM(ms.storeRegion), ''), 'Unassigned') AS Region,
    SUM(COALESCE(h.total_incl, 0) - COALESCE(h.total_tax, 0)) AS Sales,
    COUNT(DISTINCT TRIM(ms.code)) AS StoreCount
FROM tblsalesheader h
INNER JOIN tblmultistore ms
    ON TRIM(ms.code) = TRIM(h.store)
WHERE h.sale_date >= @FromDate
  AND h.sale_date < DATE_ADD(@ToDate, INTERVAL 1 DAY)
  AND h.doc_type IN (1, 2)
  AND COALESCE(ms.disabled, 0) = 0
  AND (@Store = '' OR TRIM(h.store) = @Store)
    {CompanyAssignedStores.Filter(CompanyAssignedStores.Resolve(HttpContext), "TRIM(h.store)")}
GROUP BY COALESCE(NULLIF(TRIM(ms.storeRegion), ''), 'Unassigned')
ORDER BY Sales DESC, Region;";

            try
            {

                var rows = new List<object>();
                await using var connection = await CompanyOperationalConnection.OpenAsync(
                    HttpContext, () => throw new InvalidOperationException("A validated company session is required."), cancellationToken);
                await using var command = new MySqlCommand(sql, connection);
                command.Parameters.AddWithValue("@FromDate", fromDate.Date);
                command.Parameters.AddWithValue("@ToDate", toDate.Date);
                command.Parameters.AddWithValue("@Store", store);
                CompanyAssignedStores.Bind(command, CompanyAssignedStores.Resolve(HttpContext));

                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    rows.Add(new
                    {
                        region = reader.IsDBNull(reader.GetOrdinal("Region")) ? "Unassigned" : reader.GetString(reader.GetOrdinal("Region")),
                        sales = reader.IsDBNull(reader.GetOrdinal("Sales")) ? 0m : reader.GetDecimal(reader.GetOrdinal("Sales")),
                        storeCount = reader.IsDBNull(reader.GetOrdinal("StoreCount")) ? 0 : reader.GetInt32(reader.GetOrdinal("StoreCount"))
                    });
                }

                return Ok(new { success = true, data = rows, count = rows.Count, fromDate, toDate, store });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return StatusCode(499);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load dashboard regional performance. From={FromDate}, To={ToDate}, Store={Store}",
                    fromDate.Date, toDate.Date, store);
                return StatusCode(500, new { success = false, message = "Unable to load regional performance. Check the API log for details." });
            }
        }


        private bool HasDashboardAccess()
        {
            var scope = CompanyAssignedStores.Resolve(HttpContext);
            return scope is not null &&
                scope.Permissions.TryGetValue("ERPFinancialDash", out var permission) && permission == 1;
        }

    }

    public sealed class DashboardPeriodDto
    {
        public int Period { get; set; }
        public string Description { get; set; } = string.Empty;
        public string StartDate { get; set; } = string.Empty;
        public string EndDate { get; set; } = string.Empty;
        public int FinancialYear { get; set; }
        public bool IsCurrent { get; set; }
    }

    public sealed class DashboardSalesPerformanceDto
    {
        public string Store { get; set; } = string.Empty;
        public string StoreName { get; set; } = string.Empty;
        public string MonthKey { get; set; } = string.Empty;
        public string MonthLabel { get; set; } = string.Empty;
        public decimal Sales { get; set; }
        public decimal GrossProfit { get; set; }
    }
}
