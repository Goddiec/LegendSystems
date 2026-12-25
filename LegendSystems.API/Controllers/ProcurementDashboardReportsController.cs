using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;
using LegendSystems.API.Authentication;

namespace LegendSystems.API.Controllers
{
    [ApiController]
    [Route("api/procurement")]
    [Authorize]
    public class ProcurementDashboardReportsController : ControllerBase
    {
        private readonly ILogger<ProcurementDashboardReportsController> _logger;

        public ProcurementDashboardReportsController(
            ILogger<ProcurementDashboardReportsController> logger)
        {
            _logger = logger;
        }

        private CompanyScope? Scope => CompanyAssignedStores.Resolve(HttpContext);

        private Task<MySqlConnection> OpenConnectionAsync(CancellationToken cancellationToken)
            => CompanyOperationalConnection.OpenAsync(HttpContext,
                () => throw new InvalidOperationException("A central company session is required."),
                cancellationToken);

        // POST: api/procurement/stock-age-summary
        // Empty StoreCode or ALL means consolidate assigned stores only.
        [HttpPost("stock-age-summary")]
        [CompanyOperation("POST", "ERPProcurementManagement", MaxBodyBytes = 65536)]
        public async Task<IActionResult> GetStockAgeSummary(
            [FromBody] ProcurementStoreRequestDto? request,
            CancellationToken cancellationToken)
        {
            var scope = Scope;
            if (scope == null || !scope.Permissions.TryGetValue("ERPProcurementManagement", out var permission) || permission != 1)
                return StatusCode(403);

            string? selectedStore = string.IsNullOrWhiteSpace(request?.StoreCode) ||
                string.Equals(request.StoreCode.Trim(), "ALL", StringComparison.OrdinalIgnoreCase)
                ? null
                : request.StoreCode.Trim();

            if (selectedStore != null && !CompanyAssignedStores.Allows(scope, selectedStore))
                return StatusCode(403);

            const string reportCurrency = "ZAR";

            try
            {
                await using var companyConnection = await OpenConnectionAsync(cancellationToken);

                // Aggregate per store first. Each store may have a different base currency,
                // so conversion must happen per store before the consolidated totals are added.
                string summarySql = $@"
                    SELECT
                        v.StoreCode,
                        COALESCE(NULLIF(UPPER(TRIM(s.BaseCurrency)), ''), 'ZAR') AS Currency,
                        COALESCE(ROUND(SUM(v.InventoryValue), 2), 0.00) AS TotalInventoryValue,
                        COALESCE(ROUND(SUM(CASE WHEN v.AgeBucket = '0-30' THEN v.InventoryValue ELSE 0 END), 2), 0.00) AS Value0To30,
                        COALESCE(ROUND(SUM(CASE WHEN v.AgeBucket = '31-60' THEN v.InventoryValue ELSE 0 END), 2), 0.00) AS Value31To60,
                        COALESCE(ROUND(SUM(CASE WHEN v.AgeBucket = '61-90' THEN v.InventoryValue ELSE 0 END), 2), 0.00) AS Value61To90,
                        COALESCE(ROUND(SUM(CASE WHEN v.AgeBucket = '91-180' THEN v.InventoryValue ELSE 0 END), 2), 0.00) AS Value91To180,
                        COALESCE(ROUND(SUM(CASE WHEN v.AgeBucket = '180+' THEN v.InventoryValue ELSE 0 END), 2), 0.00) AS ValueOver180
                    FROM vw_stock_aging v
                    LEFT JOIN tblmultistore s ON s.code = v.StoreCode
                    WHERE (@StoreCode IS NULL OR v.StoreCode = @StoreCode)
                       {CompanyAssignedStores.Filter(scope, "v.StoreCode")}
                    GROUP BY v.StoreCode, s.BaseCurrency
                    ORDER BY v.StoreCode;";

                var storeRows = new List<StoreStockAgeTotals>();
                await using (var command = new MySqlCommand(summarySql, companyConnection))
                {
                    command.Parameters.AddWithValue("@StoreCode", (object?)selectedStore ?? DBNull.Value);
                    CompanyAssignedStores.Bind(command, scope);
                    await using var reader = await command.ExecuteReaderAsync(cancellationToken);

                    while (await reader.ReadAsync(cancellationToken))
                    {
                        storeRows.Add(new StoreStockAgeTotals
                        {
                            StoreCode = Convert.ToString(reader["StoreCode"]) ?? string.Empty,
                            Currency = Convert.ToString(reader["Currency"])?.Trim().ToUpperInvariant() ?? reportCurrency,
                            TotalInventoryValue = Convert.ToDecimal(reader["TotalInventoryValue"]),
                            Value0To30 = Convert.ToDecimal(reader["Value0To30"]),
                            Value31To60 = Convert.ToDecimal(reader["Value31To60"]),
                            Value61To90 = Convert.ToDecimal(reader["Value61To90"]),
                            Value91To180 = Convert.ToDecimal(reader["Value91To180"]),
                            ValueOver180 = Convert.ToDecimal(reader["ValueOver180"])
                        });
                    }
                }

                // Only look up the consolidation database if at least one store needs FX conversion.
                bool needsForex = storeRows.Any(x =>
                    !string.Equals(x.Currency, reportCurrency, StringComparison.OrdinalIgnoreCase));

                var forexRates = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);

                if (needsForex)
                {
                    string? consolidationDatabase;
                    const string consolidationSql = @"
                        SELECT consolidation_db
                        FROM tblparameters2
                        LIMIT 1;";

                    await using (var command = new MySqlCommand(consolidationSql, companyConnection))
                    {
                        object? value = await command.ExecuteScalarAsync(cancellationToken);
                        consolidationDatabase = value == null || value == DBNull.Value
                            ? null
                            : Convert.ToString(value)?.Trim();
                    }

                    if (string.IsNullOrWhiteSpace(consolidationDatabase))
                    {
                        return StatusCode(500, new
                        {
                            success = false,
                            message = "The consolidation_db setting is missing or empty in tblparameters2."
                        });
                    }

                    if (!string.Equals(consolidationDatabase, companyConnection.Database, StringComparison.Ordinal))
                        return StatusCode(503, new { success = false, message = "Cross-database exchange rates require an authorized consolidation connection." });

                    // Reuse the validated company connection only.
                    var forexConnection = companyConnection;

                    DateTime today = DateTime.Today;
                    const string forexSql = @"
                        SELECT rate
                        FROM tblforex_history
                        WHERE forex_code = @Currency
                          AND forex_date = @ForexDate
                        ORDER BY id DESC
                        LIMIT 1;";

                    foreach (string currency in storeRows
                        .Select(x => x.Currency)
                        .Where(x => !string.IsNullOrWhiteSpace(x) &&
                                    !string.Equals(x, reportCurrency, StringComparison.OrdinalIgnoreCase))
                        .Distinct(StringComparer.OrdinalIgnoreCase))
                    {
                        await using var command = new MySqlCommand(forexSql, forexConnection);
                        command.Parameters.AddWithValue("@Currency", currency);
                        command.Parameters.AddWithValue("@ForexDate", today);

                        object? value = await command.ExecuteScalarAsync(cancellationToken);
                        if (value == null || value == DBNull.Value ||
                            !decimal.TryParse(Convert.ToString(value), out decimal rate) || rate <= 0m)
                        {
                            _logger.LogError(
                                "No valid exchange rate found for {Currency} on {Date}.",
                                currency, today);

                            return StatusCode(500, new
                            {
                                success = false,
                                message = $"No exchange rate found for {currency} on {today:yyyy-MM-dd}."
                            });
                        }

                        forexRates[currency] = rate;
                    }
                }

                var result = new StockAgeSummaryDto { Currency = reportCurrency };

                foreach (var store in storeRows)
                {
                    decimal divisor = 1m;

                    if (!string.Equals(store.Currency, reportCurrency, StringComparison.OrdinalIgnoreCase))
                    {
                        if (!forexRates.TryGetValue(store.Currency, out divisor) || divisor <= 0m)
                        {
                            return StatusCode(500, new
                            {
                                success = false,
                                message = $"A valid exchange rate for {store.Currency} is unavailable."
                            });
                        }
                    }

                    // Preserve the conversion direction used by the existing report:
                    // source amount divided by the configured forex rate.
                    result.TotalInventoryValue += store.TotalInventoryValue / divisor;
                    result.Value0To30 += store.Value0To30 / divisor;
                    result.Value31To60 += store.Value31To60 / divisor;
                    result.Value61To90 += store.Value61To90 / divisor;
                    result.Value91To180 += store.Value91To180 / divisor;
                    result.ValueOver180 += store.ValueOver180 / divisor;
                }

                result.TotalInventoryValue = Math.Round(result.TotalInventoryValue, 2);
                result.Value0To30 = Math.Round(result.Value0To30, 2);
                result.Value31To60 = Math.Round(result.Value31To60, 2);
                result.Value61To90 = Math.Round(result.Value61To90, 2);
                result.Value91To180 = Math.Round(result.Value91To180, 2);
                result.ValueOver180 = Math.Round(result.ValueOver180, 2);
                result.TotalValue = result.TotalInventoryValue;

                // Percentages are calculated from the consolidated ZAR totals.
                if (result.TotalInventoryValue > 0m)
                {
                    result.Percent0To30 = Math.Round(result.Value0To30 / result.TotalInventoryValue * 100m, 2);
                    result.Percent31To60 = Math.Round(result.Value31To60 / result.TotalInventoryValue * 100m, 2);
                    result.Percent61To90 = Math.Round(result.Value61To90 / result.TotalInventoryValue * 100m, 2);
                    result.Percent91To180 = Math.Round(result.Value91To180 / result.TotalInventoryValue * 100m, 2);
                    result.PercentOver180 = Math.Round(result.ValueOver180 / result.TotalInventoryValue * 100m, 2);
                }

                _logger.LogInformation(
                    "Stock Age Summary completed. Scope: {Scope}; Stores included: {StoreCount}; Total ZAR Value: {Value}",
                    selectedStore ?? "ASSIGNED STORES",
                    storeRows.Count,
                    result.TotalInventoryValue);

                return Ok(result);
            }
            catch (OperationCanceledException)
            {
                return StatusCode(499, new
                {
                    success = false,
                    message = "The stock age summary request was cancelled."
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Failed to calculate stock age summary for store scope {Store} in company database {Database}.",
                    selectedStore ?? "ASSIGNED STORES",
                    scope.Company);

                return StatusCode(500, new
                {
                    success = false,
                    message = "Failed to calculate stock age summary."
                });
            }
        }
        // POST: api/procurement/stock-age-details
        // Returns item-level stock aging rows. Empty StoreCode or ALL means assigned stores only.
        [HttpPost("stock-age-details")]
        [CompanyOperation("POST", "ERPProcurementManagement", MaxBodyBytes = 65536)]
        public async Task<IActionResult> GetStockAgeDetails(
            [FromBody] StockAgeDetailsRequestDto? request,
            CancellationToken cancellationToken)
        {
            var scope = Scope;
            if (scope == null || !scope.Permissions.TryGetValue("ERPProcurementManagement", out var permission) || permission != 1)
                return StatusCode(403);

            string bucket = (request?.Bucket ?? string.Empty).Trim();
            string[] validBuckets = { "0-30", "31-60", "61-90", "91-180", "180+" };
            if (!validBuckets.Contains(bucket, StringComparer.Ordinal))
                return BadRequest(new { success = false, message = "A valid stock age bucket is required." });

            string? selectedStore = string.IsNullOrWhiteSpace(request?.StoreCode) ||
                                    string.Equals(request.StoreCode.Trim(), "ALL", StringComparison.OrdinalIgnoreCase)
                ? null : request!.StoreCode.Trim();
            if (selectedStore != null && !CompanyAssignedStores.Allows(scope, selectedStore))
                return StatusCode(403);

            int page = Math.Max(1, request?.Page ?? 1);
            const int pageSize = 30;
            string search = (request?.Search ?? string.Empty).Trim();

            try
            {
                var rows = new List<StockAgeDetailDto>();
                await using var companyConnection = await OpenConnectionAsync(cancellationToken);

                string sql = $@"
                    SELECT
                        v.ItemCode,
                        COALESCE(i.description_1, '') AS Description,
                        v.StoreCode,
                        COALESCE(NULLIF(TRIM(s.alias), ''), s.description, '') AS StoreDescription,
                        COALESCE(v.QtyOnHand, 0) AS QtyOnHand,
                        COALESCE(v.InventoryValue, 0) AS InventoryValue,
                        COALESCE(v.DaysSinceLastPurch, 9999) AS AgeDays,
                        v.LastPurchDate,
                        COALESCE(NULLIF(UPPER(TRIM(s.BaseCurrency)), ''), 'ZAR') AS Currency
                    FROM vw_stock_aging v
                    LEFT JOIN tblinventory i ON i.item_code = v.ItemCode
                    LEFT JOIN tblmultistore s ON s.code = v.StoreCode
                    WHERE v.AgeBucket = @Bucket
                      AND (@StoreCode IS NULL OR v.StoreCode = @StoreCode)
                       {CompanyAssignedStores.Filter(scope, "v.StoreCode")}
                      AND (@Search = '' OR v.ItemCode LIKE CONCAT('%', @Search, '%')
                           OR i.description_1 LIKE CONCAT('%', @Search, '%')
                           OR v.StoreCode LIKE CONCAT('%', @Search, '%')
                           OR s.description LIKE CONCAT('%', @Search, '%')
                           OR s.alias LIKE CONCAT('%', @Search, '%'))
                    ORDER BY v.InventoryValue DESC, v.ItemCode, v.StoreCode;";

                await using (var command = new MySqlCommand(sql, companyConnection))
                {
                    command.Parameters.AddWithValue("@Bucket", bucket);
                    command.Parameters.AddWithValue("@StoreCode", (object?)selectedStore ?? DBNull.Value);
                    CompanyAssignedStores.Bind(command, scope);
                    command.Parameters.AddWithValue("@Search", search);
                    await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                    while (await reader.ReadAsync(cancellationToken))
                    {
                        rows.Add(new StockAgeDetailDto
                        {
                            ItemCode = Convert.ToString(reader["ItemCode"]) ?? string.Empty,
                            Description = Convert.ToString(reader["Description"]) ?? string.Empty,
                            StoreCode = Convert.ToString(reader["StoreCode"]) ?? string.Empty,
                            StoreDescription = Convert.ToString(reader["StoreDescription"]) ?? string.Empty,
                            QtyOnHand = Convert.ToDecimal(reader["QtyOnHand"]),
                            StockValue = Convert.ToDecimal(reader["InventoryValue"]),
                            AgeDays = Convert.ToInt32(reader["AgeDays"]),
                            LastPurchDate = reader["LastPurchDate"] == DBNull.Value ? null : Convert.ToDateTime(reader["LastPurchDate"]),
                            Currency = Convert.ToString(reader["Currency"])?.Trim().ToUpperInvariant() ?? "ZAR"
                        });
                    }
                }

                var foreignCurrencies = rows.Select(x => x.Currency)
                    .Where(x => !string.Equals(x, "ZAR", StringComparison.OrdinalIgnoreCase))
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var rates = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);

                if (foreignCurrencies.Count > 0)
                {
                    const string consolidationSql = "SELECT consolidation_db FROM tblparameters2 LIMIT 1;";
                    string? consolidationDatabase;
                    await using (var command = new MySqlCommand(consolidationSql, companyConnection))
                    {
                        object? value = await command.ExecuteScalarAsync(cancellationToken);
                        consolidationDatabase = value == null || value == DBNull.Value ? null : Convert.ToString(value)?.Trim();
                    }
                    if (string.IsNullOrWhiteSpace(consolidationDatabase))
                        return StatusCode(500, new { success = false, message = "The consolidation_db setting is missing or empty in tblparameters2." });
                    if (!string.Equals(consolidationDatabase, companyConnection.Database, StringComparison.Ordinal))
                        return StatusCode(503, new { success = false, message = "Cross-database exchange rates require an authorized consolidation connection." });

                    // Reuse the validated company connection only.
                    var forexConnection = companyConnection;
                    const string forexSql = @"
                        SELECT rate FROM tblforex_history
                        WHERE forex_code = @Currency AND forex_date = @ForexDate
                        ORDER BY id DESC LIMIT 1;";
                    foreach (string currency in foreignCurrencies)
                    {
                        await using var command = new MySqlCommand(forexSql, forexConnection);
                        command.Parameters.AddWithValue("@Currency", currency);
                        command.Parameters.AddWithValue("@ForexDate", DateTime.Today);
                        object? value = await command.ExecuteScalarAsync(cancellationToken);
                        if (value == null || value == DBNull.Value ||
                            !decimal.TryParse(Convert.ToString(value), out decimal rate) || rate <= 0m)
                            return StatusCode(500, new { success = false, message = $"No valid exchange rate found for {currency} on {DateTime.Today:yyyy-MM-dd}." });
                        rates[currency] = rate;
                    }
                }

                foreach (var row in rows)
                {
                    if (!string.Equals(row.Currency, "ZAR", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!rates.TryGetValue(row.Currency, out decimal rate) || rate <= 0m)
                            return StatusCode(500, new { success = false, message = $"A valid exchange rate for {row.Currency} is unavailable." });
                        row.StockValue = Math.Round(row.StockValue / rate, 2);
                    }
                    else
                    {
                        row.StockValue = Math.Round(row.StockValue, 2);
                    }
                    row.Currency = "ZAR";
                }

                int totalRows = rows.Count;
                decimal totalQty = rows.Sum(x => x.QtyOnHand);
                decimal totalStockValue = Math.Round(rows.Sum(x => x.StockValue), 2);
                int totalPages = Math.Max(1, (int)Math.Ceiling(totalRows / (double)pageSize));
                if (page > totalPages) page = totalPages;
                var pageRows = rows.Skip((page - 1) * pageSize).Take(pageSize).ToList();

                return Ok(new
                {
                    success = true,
                    bucket,
                    storeCode = selectedStore,
                    currency = "ZAR",
                    page,
                    pageSize,
                    totalRows,
                    totalPages,
                    totalQty,
                    totalStockValue,
                    rows = pageRows
                });
            }
            catch (OperationCanceledException)
            {
                return StatusCode(499, new { success = false, message = "The stock age details request was cancelled." });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load stock age details for bucket {Bucket} and store {Store} in database {Database}.", bucket, selectedStore ?? "ASSIGNED STORES", scope.Company);
                return StatusCode(500, new { success = false, message = "Failed to load stock age details." });
            }
        }

        public sealed class StockAgeDetailsRequestDto
        {
            public string Bucket { get; set; } = string.Empty;
            public string? StoreCode { get; set; }
            public int Page { get; set; } = 1;
            public string? Search { get; set; }
        }

        public sealed class StockAgeDetailDto
        {
            public string ItemCode { get; set; } = string.Empty;
            public string Description { get; set; } = string.Empty;
            public string StoreCode { get; set; } = string.Empty;
            public string StoreDescription { get; set; } = string.Empty;
            public decimal QtyOnHand { get; set; }
            public decimal StockValue { get; set; }
            public int AgeDays { get; set; }
            public DateTime? LastPurchDate { get; set; }
            public string Currency { get; set; } = "ZAR";
        }

        private sealed class StoreStockAgeTotals
        {
            public string StoreCode { get; set; } = string.Empty;
            public string Currency { get; set; } = "ZAR";
            public decimal TotalInventoryValue { get; set; }
            public decimal Value0To30 { get; set; }
            public decimal Value31To60 { get; set; }
            public decimal Value61To90 { get; set; }
            public decimal Value91To180 { get; set; }
            public decimal ValueOver180 { get; set; }
        }
    }

    public class ProcurementStoreRequestDto
    {
        public string StoreCode { get; set; } = string.Empty;
    }

    public class StockAgeSummaryDto
    {
        public decimal TotalInventoryValue { get; set; }
        public decimal Value0To30 { get; set; }
        public decimal Value31To60 { get; set; }
        public decimal Value61To90 { get; set; }
        public decimal Value91To180 { get; set; }
        public decimal ValueOver180 { get; set; }
        public decimal Percent0To30 { get; set; }
        public decimal Percent31To60 { get; set; }
        public decimal Percent61To90 { get; set; }
        public decimal Percent91To180 { get; set; }
        public decimal PercentOver180 { get; set; }
        public decimal TotalValue { get; set; }
        public string Currency { get; set; } = "ZAR";
    }
}
