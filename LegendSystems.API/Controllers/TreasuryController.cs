using System.Text.RegularExpressions;
using LegendSystems.API.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;

namespace LegendSystems.API.Controllers;

/// <summary>
/// A read-only Treasury dashboard endpoint for Legend Systems ERP.
/// This is a deliberately limited migration: it does not manufacture figures
/// for legacy Treasury service results that have not yet been ported.
/// </summary>
[ApiController]
[Route("api/treasury")]
[Authorize]
public sealed class TreasuryController : ControllerBase
{
    private readonly IConfiguration _config;
    private readonly ILogger<TreasuryController> _logger;

    public TreasuryController(IConfiguration config, ILogger<TreasuryController> logger)
    {
        _config = config;
        _logger = logger;
    }

    [HttpGet("dashboard")]
    [CompanyOperation("GET", "ERPFinancialDash")]
    public async Task<IActionResult> GetDashboard(CancellationToken ct)
    {
        var scope = HttpContext.Items[OperationalCompanySessions.ScopeItem] as CompanyScope;
        if (scope is null || !scope.Permissions.TryGetValue("ERPFinancialDash", out var allowed) || allowed != 1)
            return StatusCode(403, new { success = false, message = "Treasury dashboard permission required." });

        // Treasury consolidates multiple branches; ordinary company access alone must NOT grant cross-company reads.
        var permittedCompany = _config["Treasury:AuthorizedCompanyDatabase"]?.Trim();
        if (string.IsNullOrWhiteSpace(permittedCompany) ||
            !string.Equals(scope.Company.Database, permittedCompany, StringComparison.OrdinalIgnoreCase))
            return StatusCode(403, new { success = false, message = "This company is not authorized for consolidated Treasury reporting." });

        var source = _config["Treasury:ConsolidatedDatabase"]?.Trim();
        var connectionString = _config["Treasury:ConnectionString"];
        if (string.IsNullOrWhiteSpace(source) || !Regex.IsMatch(source, "^[A-Za-z0-9_]{1,64}$") ||
            string.IsNullOrWhiteSpace(connectionString))
            return StatusCode(503, new { success = false, message = "Treasury database connection is not configured." });

        try
        {
            // This credential must be provisioned server-side. Never accept a database name or credentials from the browser.
            var options = new MySqlConnectionStringBuilder(connectionString)
            {
                Database = source,
                AllowLoadLocalInfile = false,
                DefaultCommandTimeout = 45
            };
            await using var db = new MySqlConnection(options.ConnectionString);
            await db.OpenAsync(ct);

            // Same store and account categories as the supplied legacy Treasury controller.
            // Stock valuation is an estimate: current on-hand quantity * latest configured cost.
            var amountColumns = new List<string> { "COALESCE(l.Balance,0)" };
            for (int p = 1; p <= 13; p++)
            {
                amountColumns.Add($"COALESCE(l.BalanceThis{p:00},0)");
                amountColumns.Add($"COALESCE(l.BalanceLast{p:00},0)");
            }
            var ledgerBalance = string.Join(" + ", amountColumns);
            var stockTerms = new List<string> { "COALESCE(m.opening_qty,0)", "COALESCE(m.qty_buy_last,0)", "COALESCE(m.qty_adjust_last,0)", "-COALESCE(m.qty_sell_last,0)" };
            for (int p = 1; p <= 13; p++)
            {
                stockTerms.Add($"COALESCE(m.qty_buy_this_{p:00},0)");
                stockTerms.Add($"COALESCE(m.qty_adjust_this_{p:00},0)");
                stockTerms.Add($"-COALESCE(m.qty_sell_this_{p:00},0)");
            }
            var onHand = string.Join(" + ", stockTerms);

            // Constructed expressions contain only fixed, source-controlled column names, never user input.
            var sql = $@"
                SELECT s.code AS storeCode,
                       COALESCE(NULLIF(TRIM(s.alias),''),NULLIF(TRIM(s.description),''),s.code) AS storeName,
                       COALESCE(NULLIF(TRIM(s.country),''),'Unknown') AS country,
                       COALESCE(a.receivable,0) AS receivableZar,
                       COALESCE(a.bank,0) AS bankZar,
                       COALESCE(a.fixedCost,0) AS fixedCostZar,
                       COALESCE(st.stockValue,0) AS estimatedStockZar
                FROM tblmultistore s
                LEFT JOIN (
                    SELECT l.Store,
                           SUM(CASE WHEN l.Category='B55' THEN ({ledgerBalance}) ELSE 0 END) AS receivable,
                           SUM(CASE WHEN l.Category='B60' THEN ({ledgerBalance}) ELSE 0 END) AS bank,
                           SUM(CASE WHEN l.Category='I25' THEN ({ledgerBalance}) ELSE 0 END) AS fixedCost
                    FROM tblledger l
                    WHERE l.Category IN ('B55','B60','I25')
                    GROUP BY l.Store
                ) a ON a.Store=s.code
                LEFT JOIN (
                    SELECT m.store_code,
                           SUM(CASE WHEN COALESCE(i.physical_item,0)=0 THEN 0
                               ELSE ({onHand}) * COALESCE(m.cost_this_13,0) END) AS stockValue
                    FROM tblmultistoretrn m
                    INNER JOIN tblinventory i ON i.item_code=m.item_code
                    GROUP BY m.store_code
                ) st ON st.store_code=s.code
                WHERE s.code IS NOT NULL AND TRIM(s.code)<>''
                ORDER BY country,storeName,storeCode;";

            var branches = new List<TreasuryBranch>();
            await using (var cmd = new MySqlCommand(sql, db))
            await using (var reader = await cmd.ExecuteReaderAsync(ct))
            {
                while (await reader.ReadAsync(ct))
                    branches.Add(new TreasuryBranch(
                        Convert.ToString(reader["storeCode"]) ?? "",
                        Convert.ToString(reader["storeName"]) ?? "",
                        Convert.ToString(reader["country"]) ?? "Unknown",
                        Convert.ToDecimal(reader["receivableZar"]),
                        Convert.ToDecimal(reader["bankZar"]),
                        Convert.ToDecimal(reader["fixedCostZar"]),
                        Convert.ToDecimal(reader["estimatedStockZar"])));
            }

            // No arbitrary FX conversion: legacy USD-per-ZAR rates and repatriation costs
            // need independent verification before they can be reported as current figures.
            var countries = branches.GroupBy(b => b.Country, StringComparer.OrdinalIgnoreCase)
                .Select(g => new
                {
                    country = g.Key,
                    storeCount = g.Count(),
                    accountsReceivableZar = g.Sum(x => x.AccountsReceivableZar),
                    cashInBankZar = g.Sum(x => x.CashInBankZar),
                    fixedCostZar = g.Sum(x => x.FixedCostZar),
                    estimatedStockZar = g.Sum(x => x.EstimatedStockZar),
                    // Status is intentionally not inferred from bank balance alone.
                    status = "Not assessed"
                }).OrderBy(x => x.country).ToList();
            var response = new
            {
                currency = "ZAR",
                asOfUtc = DateTime.UtcNow,
                sourceDatabase = source,
                countries,
                branches,
                totals = new
                {
                    estimatedStockZar = branches.Sum(x => x.EstimatedStockZar),
                    accountsReceivableZar = branches.Sum(x => x.AccountsReceivableZar),
                    cashInBankZar = branches.Sum(x => x.CashInBankZar),
                    fixedCostZar = branches.Sum(x => x.FixedCostZar)
                },
                unavailable = new[]
                {
                    "Stock sent this month", "Intercompany invoice aging", "Supplier invoices due",
                    "13-week cash forecast", "USD available", "Cash conversion cycle",
                    "Sales growth", "Projected funding gap", "Repatriation fees"
                },
                notes = new[]
                {
                    "Estimated stock is current quantity multiplied by cost_this_13. Verify this valuation against your inventory cost policy.",
                    "Bank and receivable balances follow the legacy B60/B55 ledger category convention; validate account signs and period totals.",
                    "Amounts are shown in ZAR without implied exchange-rate conversion."
                }
            };
            return Ok(new { success = true, data = response });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return StatusCode(499, new { success = false, message = "Treasury request cancelled." });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Treasury dashboard query failed for configured consolidated database.");
            return StatusCode(503, new { success = false, message = "Treasury data unavailable. Check server logs and database schema." });
        }
    }

    private sealed record TreasuryBranch(string StoreCode, string StoreName, string Country,
        decimal AccountsReceivableZar, decimal CashInBankZar, decimal FixedCostZar, decimal EstimatedStockZar);
}
