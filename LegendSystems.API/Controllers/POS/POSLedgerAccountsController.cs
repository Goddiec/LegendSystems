using System;
using System.Threading.Tasks;
using System.Threading;
using System.Linq;
using LegendSystems.API.Authentication;
using LegendSystems.API.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;

namespace LegendSystems.API.Controllers.POS
{
    [ApiController]
    [Route("api/pos/ledger-accounts")]
    [Authorize]
    public class POSLedgerAccountsController : ControllerBase
    {
        private CompanyScope? Scope =>
            HttpContext.Items[OperationalCompanySessions.ScopeItem] as CompanyScope;

        [HttpGet("lookup")]
        [CompanyOperation("GET", "ledger-account-lookup", "storeCode", "search", "categoryCode", StoreQuery = "storeCode")]
        public async Task<IActionResult> Lookup(
            [FromQuery] string storeCode,
            [FromQuery] string search = "",
            [FromQuery] string categoryCode = "",
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(storeCode))
            {
                return BadRequest(new { success = false, message = "Store code is required.", data = Array.Empty<object>() });
            }

            var scope = Scope;
            if (scope == null || !scope.Stores.Contains(storeCode.Trim(), StringComparer.Ordinal) ||
                (!(scope.Permissions.TryGetValue("ERPEditGL", out var permission) && permission == 1) &&
                 !LegendSystems.API.Reports.BackOfficeReportProvider.CanOpenCompanyFinancialReports(scope)))
                return Forbid();

            const string sql = @"
                SELECT
                    l.Number AS Number,
                    l.Description AS Description,
                    l.Category AS CategoryCode,
                    e.Description AS Category,
                    l.Store AS Store,
                    " + LedgerAccountBalances.Current + @" AS Balance
                FROM tblledger l
                INNER JOIN tblentrytype e ON l.Category = e.Code
                WHERE l.Store = @storeCode
                  AND COALESCE(l.Blocked,0)=0
                  AND (@categoryCode = '' OR l.Category = @categoryCode)
                  AND (
                        @search = ''
                        OR l.Number LIKE CONCAT('%', @search, '%')
                        OR l.Description LIKE CONCAT('%', @search, '%')
                        OR e.Description LIKE CONCAT('%', @search, '%')
                  )
                ORDER BY l.Number
                LIMIT 250;";

            try
            {
                await using var connection = await CompanyOperationalConnection.OpenAsync(
                    HttpContext, () => throw new InvalidOperationException("A central company session is required."),
                    cancellationToken);
                await using var command = new MySqlCommand(sql, connection);
                command.Parameters.AddWithValue("@storeCode", storeCode.Trim());
                command.Parameters.AddWithValue("@search", (search ?? string.Empty).Trim());
                command.Parameters.AddWithValue("@categoryCode", (categoryCode ?? string.Empty).Trim());

                var accounts = new System.Collections.Generic.List<object>();
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    accounts.Add(new
                    {
                        number = reader["Number"] == DBNull.Value ? string.Empty : Convert.ToString(reader["Number"]),
                        description = reader["Description"] == DBNull.Value ? string.Empty : Convert.ToString(reader["Description"]),
                        category = reader["Category"] == DBNull.Value ? string.Empty : Convert.ToString(reader["Category"]),
                        categoryCode = reader["CategoryCode"] == DBNull.Value ? string.Empty : Convert.ToString(reader["CategoryCode"]),
                        balance = Convert.ToDecimal(reader["Balance"]),
                        store = reader["Store"] == DBNull.Value ? string.Empty : Convert.ToString(reader["Store"])
                    });
                }

                return Ok(new { success = true, message = "Ledger accounts loaded successfully.", data = accounts });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return StatusCode(499);
            }
            catch (Exception)
            {
                return StatusCode(500, new { success = false, message = "Unable to load ledger accounts.", data = Array.Empty<object>() });
            }
        }
    }
}
