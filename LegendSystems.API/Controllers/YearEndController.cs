using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;
using System.Data;
using LegendSystems.API.Authentication;

namespace LegendSystems.API.Controllers
{
    [ApiController]
    [Route("api/year-end")]
    [Authorize]
    public class YearEndController : ControllerBase
    {
        private readonly ILogger<YearEndController> _logger;

        public YearEndController(ILogger<YearEndController> logger)
        {
            _logger = logger;
        }

        private IActionResult? ValidateAccess()
        {
            var scope = CompanyAssignedStores.Resolve(HttpContext);
            if (scope == null || !scope.ErpAdministrator ||
                !scope.Permissions.TryGetValue("ERPRunYearEnd", out var permission) ||
                permission != 1)
                return StatusCode(403, new { success = false, message = "Year-end administrator access is required." });
            return null;
        }

        private Task<MySqlConnection> OpenCompanyAsync(CancellationToken cancellationToken) =>
            CompanyOperationalConnection.OpenAsync(HttpContext,
                () => throw new InvalidOperationException("A central company session is required."),
                cancellationToken);

        [HttpGet("year-period")]
        [CompanyOperation("GET", "ERPRunYearEnd")]
        public async Task<IActionResult> GetYearPeriod(CancellationToken cancellationToken)
        {
            var accessError = ValidateAccess();
            if (accessError != null)
                return accessError;


            try
            {
                await using var connection = await OpenCompanyAsync(cancellationToken);

                const string sql = @"
                    SELECT PeriodStart01This AS YearStartDate, PeriodEnd13This AS YearEndDate
                    FROM tblledgerparameters LIMIT 1;";
                await using var command = new MySqlCommand(sql, connection);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                if (!await reader.ReadAsync(cancellationToken))
                    return NotFound(new { success = false, message = "Ledger financial-year parameters were not found." });

                var yearStart = reader.GetDateTime("YearStartDate");
                var yearEnd = reader.GetDateTime("YearEndDate");
                await reader.CloseAsync();

                var periods = await LoadPeriodsAsync(connection, cancellationToken);
                return Ok(new
                {
                    success = true,
                    data = new
                    {
                        financialYear = $"{yearStart:yyyy}/{yearEnd:yyyy}",
                        yearStartDate = yearStart,
                        yearEndDate = yearEnd,
                        periods
                    }
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unable to load year-end periods.");
                return StatusCode(500, new { success = false, message = "Unable to load financial periods." });
            }
        }

        [HttpGet("preview")]
        [CompanyOperation("GET", "ERPRunYearEnd")]
        public async Task<IActionResult> Preview(CancellationToken cancellationToken)
        {
            var accessError = ValidateAccess();
            if (accessError != null)
                return accessError;


            try
            {
                await using var connection = await OpenCompanyAsync(cancellationToken);

                var scope = CompanyAssignedStores.Resolve(HttpContext)!;
                await using (var storeCommand = new MySqlCommand(
                    "SELECT DISTINCT Store FROM tblledger WHERE Store IS NOT NULL AND Store <> '000';", connection))
                await using (var storeReader = await storeCommand.ExecuteReaderAsync(cancellationToken))
                {
                    while (await storeReader.ReadAsync(cancellationToken))
                    {
                        if (!CompanyAssignedStores.Allows(scope, storeReader.GetString(0)))
                            return StatusCode(403, new { success = false, message = "Year-end preview requires access to all ledger stores." });
                    }
                }

                var year = await GetConfiguredYearAsync(connection, null, cancellationToken);
                if (year == null)
                    return NotFound(new { success = false, message = "Ledger financial-year parameters were not found." });

                var unbalanced = await GetUnbalancedStoresAsync(connection, null, cancellationToken);
                var retained = await GetRetainedIncomeAsync(connection, null, cancellationToken);

                return Ok(new
                {
                    success = true,
                    data = new
                    {
                        yearStartDate = year.Value.Start,
                        yearEndDate = year.Value.End,
                        isTrialBalanceBalanced = unbalanced.Count == 0,
                        canRun = false,
                        unbalancedStores = unbalanced,
                        retainedIncome = retained,
                        warnings = new[]
                        {
                            "The process rolls customer, supplier, inventory, ledger and salesman balances.",
                            "The process advances the configured financial periods by one year.",
                            "Take a verified database backup before running year end.",
                            "Year-end execution is temporarily restricted pending financial validation."
                        }
                    }
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Year-end preview failed.");
                return StatusCode(500, new { success = false, message = "Unable to prepare year-end preview." });
            }
        }

        [HttpPost("run")]
        [CompanyOperation("POST", "ERPRunYearEnd", MaxBodyBytes = 65536)]
        public IActionResult RunYearEnd([FromBody] RunYearEndRequest request, CancellationToken cancellationToken)
        {
            var accessError = ValidateAccess();
            if (accessError != null) return accessError;
            return StatusCode(403, new { success = false, message = "Year-end execution is temporarily restricted pending financial validation." });
        }

        // Retained for review only. No HTTP route invokes this implementation.
        private async Task<IActionResult> RunYearEndCoreAsync([FromBody] RunYearEndRequest request, CancellationToken cancellationToken)
        {
            var accessError = ValidateAccess();
            if (accessError != null)
                return accessError;


            if (request == null || request.YearStartDate == default)
                return BadRequest(new { success = false, message = "A valid YearStartDate is required." });

            var requiredChecks = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "reconcile", "debtors", "creditors", "stock", "ledger", "reports"
            };
            var completedChecks = request.CompletedChecks ?? new List<string>();
            var missingChecks = requiredChecks.Except(completedChecks, StringComparer.OrdinalIgnoreCase).ToList();
            if (missingChecks.Count > 0)
                return BadRequest(new
                {
                    success = false,
                    message = "Year end cannot run until all six year-end review checks are completed.",
                    missingChecks
                });

            await using var connection = await OpenCompanyAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);

            try
            {
                var configuredYear = await GetConfiguredYearAsync(connection, transaction, cancellationToken);
                if (configuredYear == null || configuredYear.Value.Start.Date != request.YearStartDate.Date)
                {
                    await transaction.RollbackAsync(cancellationToken);
                    return Conflict(new { success = false, message = "The selected financial year no longer matches the configured current financial year. Reload the page." });
                }

                var unbalanced = await GetUnbalancedStoresAsync(connection, transaction, cancellationToken);
                if (unbalanced.Count > 0)
                {
                    await transaction.RollbackAsync(cancellationToken);
                    return Conflict(new
                    {
                        success = false,
                        message = "Year end aborted because one or more stores have an unbalanced trial balance.",
                        unbalancedStores = unbalanced
                    });
                }

                var yearEndDate = request.YearStartDate.Date.AddDays(-1);
                var retained = await GetRetainedIncomeAsync(connection, transaction, cancellationToken);
                foreach (var item in retained)
                {
                    if (item.NetResult == 0) continue;
                    if (string.IsNullOrWhiteSpace(item.RetainedAcc))
                        throw new InvalidOperationException($"Retained income account is not configured for store {item.Store}.");

                    // Profit: credit retained income (negative). Loss: debit retained income (positive).
                    var postingAmount = item.NetResult > 0 ? -item.NetResult : Math.Abs(item.NetResult);

                    await ExecuteAsync(connection, transaction, @"
                        INSERT INTO tblledgertrn
                            (GDC, Acc, Per, Date, Type, Reference, Amount, Description, Store)
                        VALUES
                            ('G', @account, '13', @postingDate, 'J', 'YEAR END', @amount, 'Retained Income Year End', @store);",
                        cancellationToken,
                        ("@account", item.RetainedAcc), ("@postingDate", yearEndDate),
                        ("@amount", postingAmount), ("@store", item.Store));

                    await ExecuteAsync(connection, transaction, @"
                        UPDATE tblledger
                        SET BalanceThis13 = BalanceThis13 + @amount
                        WHERE Number = @account AND Store = @store;",
                        cancellationToken,
                        ("@amount", postingAmount), ("@account", item.RetainedAcc), ("@store", item.Store));
                }

                // CUSTOMER BALANCES
                await ExecuteAsync(connection, transaction, @"UPDATE tblcustomers SET balance=balance+(LastBal01+LastBal02+LastBal03+LastBal04+LastBal05+LastBal06+LastBal07+LastBal08+LastBal09+LastBal10+LastBal11+LastBal12);", cancellationToken);
                await ExecuteAsync(connection, transaction, @"UPDATE tblcustomers SET LastBal01=Balance01, LastBal02=Balance02, LastBal03=Balance03, LastBal04=Balance04, LastBal05=Balance05, LastBal06=Balance06, LastBal07=Balance07, LastBal08=Balance08, LastBal09=Balance09, LastBal10=Balance10, LastBal11=Balance11, LastBal12=Balance12, LastBal13=0, LastSalesBal01=SalesBal01, LastSalesBal02=SalesBal02, LastSalesBal03=SalesBal03, LastSalesBal04=SalesBal04, LastSalesBal05=SalesBal05, LastSalesBal06=SalesBal06, LastSalesBal07=SalesBal07, LastSalesBal08=SalesBal08, LastSalesBal09=SalesBal09, LastSalesBal10=SalesBal10, LastSalesBal11=SalesBal11, LastSalesBal12=SalesBal12, LastSalesBal13=0;", cancellationToken);
                await ExecuteAsync(connection, transaction, @"UPDATE tblcustomers SET Balance01=Balance13, Balance02=0, Balance03=0, Balance04=0, Balance05=0, Balance06=0, Balance07=0, Balance08=0, Balance09=0, Balance10=0, Balance11=0, Balance12=0, Balance13=0, SalesBal01=SalesBal13, SalesBal02=0, SalesBal03=0, SalesBal04=0, SalesBal05=0, SalesBal06=0, SalesBal07=0, SalesBal08=0, SalesBal09=0, SalesBal10=0, SalesBal11=0, SalesBal12=0, SalesBal13=0;", cancellationToken);

                // SUPPLIER BALANCES
                await ExecuteAsync(connection, transaction, @"UPDATE tblsuppliers SET Balance=Balance+(LastBalance01+LastBalance02+LastBalance03+LastBalance04+LastBalance05+LastBalance06+LastBalance07+LastBalance08+LastBalance09+LastBalance10+LastBalance11+LastBalance12);", cancellationToken);
                await ExecuteAsync(connection, transaction, @"UPDATE tblsuppliers SET LastBalance01=Balance01, LastBalance02=Balance02, LastBalance03=Balance03, LastBalance04=Balance04, LastBalance05=Balance05, LastBalance06=Balance06, LastBalance07=Balance07, LastBalance08=Balance08, LastBalance09=Balance09, LastBalance10=Balance10, LastBalance11=Balance11, LastBalance12=Balance12, LastBalance13=0, LastPurchBal01=PurchBal01, LastPurchBal02=PurchBal02, LastPurchBal03=PurchBal03, LastPurchBal04=PurchBal04, LastPurchBal05=PurchBal05, LastPurchBal06=PurchBal06, LastPurchBal07=PurchBal07, LastPurchBal08=PurchBal08, LastPurchBal09=PurchBal09, LastPurchBal10=PurchBal10, LastPurchBal11=PurchBal11, LastPurchBal12=PurchBal12, LastPurchBal13=PurchBal13;", cancellationToken);
                await ExecuteAsync(connection, transaction, @"UPDATE tblsuppliers SET Balance01=Balance13, Balance02=0, Balance03=0, Balance04=0, Balance05=0, Balance06=0, Balance07=0, Balance08=0, Balance09=0, Balance10=0, Balance11=0, Balance12=0, Balance13=0, PurchBal01=0, PurchBal02=0, PurchBal03=0, PurchBal04=0, PurchBal05=0, PurchBal06=0, PurchBal07=0, PurchBal08=0, PurchBal09=0, PurchBal10=0, PurchBal11=0, PurchBal12=0, PurchBal13=LastPurchBal13;", cancellationToken);

                // INVENTORY MOVEMENT TOTALS
                await ExecuteAsync(connection, transaction, @"UPDATE tblmultistoretrn SET qty_buy_last=(qty_buy_this_01+qty_buy_this_02+qty_buy_this_03+qty_buy_this_04+qty_buy_this_05+qty_buy_this_06+qty_buy_this_07+qty_buy_this_08+qty_buy_this_09+qty_buy_this_10+qty_buy_this_11+qty_buy_this_12+qty_buy_last), qty_adjust_last=(qty_adjust_this_01+qty_adjust_this_02+qty_adjust_this_03+qty_adjust_this_04+qty_adjust_this_05+qty_adjust_this_06+qty_adjust_this_07+qty_adjust_this_08+qty_adjust_this_09+qty_adjust_this_10+qty_adjust_this_11+qty_adjust_this_12+qty_adjust_last), qty_sell_last=(qty_sell_this_01+qty_sell_this_02+qty_sell_this_03+qty_sell_this_04+qty_sell_this_05+qty_sell_this_06+qty_sell_this_07+qty_sell_this_08+qty_sell_this_09+qty_sell_this_10+qty_sell_this_11+qty_sell_this_12+qty_sell_last), amt_sell_last=(amnt_sell_this_01+amnt_sell_this_02+amnt_sell_this_03+amnt_sell_this_04+amnt_sell_this_05+amnt_sell_this_06+amnt_sell_this_07+amnt_sell_this_08+amnt_sell_this_09+amnt_sell_this_10+amnt_sell_this_11+amnt_sell_this_12+amt_sell_last);", cancellationToken);
                await ExecuteAsync(connection, transaction, @"UPDATE tblmultistoretrn SET cost_last=cost_this_13, qty_buy_this_01=qty_buy_this_13, qty_buy_this_02=0, qty_buy_this_03=0, qty_buy_this_04=0, qty_buy_this_05=0, qty_buy_this_06=0, qty_buy_this_07=0, qty_buy_this_08=0, qty_buy_this_09=0, qty_buy_this_10=0, qty_buy_this_11=0, qty_buy_this_12=0, qty_buy_this_13=0, qty_adjust_this_01=qty_adjust_this_13, qty_adjust_this_02=0, qty_adjust_this_03=0, qty_adjust_this_04=0, qty_adjust_this_05=0, qty_adjust_this_06=0, qty_adjust_this_07=0, qty_adjust_this_08=0, qty_adjust_this_09=0, qty_adjust_this_10=0, qty_adjust_this_11=0, qty_adjust_this_12=0, qty_adjust_this_13=0, qty_sell_this_01=qty_sell_this_13, qty_sell_this_02=0, qty_sell_this_03=0, qty_sell_this_04=0, qty_sell_this_05=0, qty_sell_this_06=0, qty_sell_this_07=0, qty_sell_this_08=0, qty_sell_this_09=0, qty_sell_this_10=0, qty_sell_this_11=0, qty_sell_this_12=0, qty_sell_this_13=0, amnt_sell_this_01=amnt_sell_this_13, amnt_sell_this_02=0, amnt_sell_this_03=0, amnt_sell_this_04=0, amnt_sell_this_05=0, amnt_sell_this_06=0, amnt_sell_this_07=0, amnt_sell_this_08=0, amnt_sell_this_09=0, amnt_sell_this_10=0, amnt_sell_this_11=0, amnt_sell_this_12=0, amnt_sell_this_13=0;", cancellationToken);

                // GENERAL LEDGER BALANCES AND BUDGETS
                await ExecuteAsync(connection, transaction, @"UPDATE tblledger SET Balance=Balance+(BalanceLast01+BalanceLast02+BalanceLast03+BalanceLast04+BalanceLast05+BalanceLast06+BalanceLast07+BalanceLast08+BalanceLast09+BalanceLast10+BalanceLast11+BalanceLast12);", cancellationToken);
                await ExecuteAsync(connection, transaction, @"UPDATE tblledger SET BalanceLast01=BalanceThis01, BalanceLast02=BalanceThis02, BalanceLast03=BalanceThis03, BalanceLast04=BalanceThis04, BalanceLast05=BalanceThis05, BalanceLast06=BalanceThis06, BalanceLast07=BalanceThis07, BalanceLast08=BalanceThis08, BalanceLast09=BalanceThis09, BalanceLast10=BalanceThis10, BalanceLast11=BalanceThis11, BalanceLast12=BalanceThis12, BudgetLast01=BudgetThis01, BudgetLast02=BudgetThis02, BudgetLast03=BudgetThis03, BudgetLast04=BudgetThis04, BudgetLast05=BudgetThis05, BudgetLast06=BudgetThis06, BudgetLast07=BudgetThis07, BudgetLast08=BudgetThis08, BudgetLast09=BudgetThis09, BudgetLast10=BudgetThis10, BudgetLast11=BudgetThis11, BudgetLast12=BudgetThis12, BudgetLast13=BudgetThis13, BudgetThis01=BudgetNext01, BudgetThis02=BudgetNext02, BudgetThis03=BudgetNext03, BudgetThis04=BudgetNext04, BudgetThis05=BudgetNext05, BudgetThis06=BudgetNext06, BudgetThis07=BudgetNext07, BudgetThis08=BudgetNext08, BudgetThis09=BudgetNext09, BudgetThis10=BudgetNext10, BudgetThis11=BudgetNext11, BudgetThis12=BudgetNext12, BudgetThis13=BudgetNext13;", cancellationToken);
                await ExecuteAsync(connection, transaction, @"UPDATE tblledger SET BalanceThis01=BalanceThis13, BalanceThis02=0, BalanceThis03=0, BalanceThis04=0, BalanceThis05=0, BalanceThis06=0, BalanceThis07=0, BalanceThis08=0, BalanceThis09=0, BalanceThis10=0, BalanceThis11=0, BalanceThis12=0, BalanceThis13=0, BudgetNext01=0, BudgetNext02=0, BudgetNext03=0, BudgetNext04=0, BudgetNext05=0, BudgetNext06=0, BudgetNext07=0, BudgetNext08=0, BudgetNext09=0, BudgetNext10=0, BudgetNext11=0, BudgetNext12=0, BudgetNext13=0;", cancellationToken);

                // SALESMAN BALANCES
                await ExecuteAsync(connection, transaction, @"UPDATE tblsalesman SET BalanceLast01=BalanceThis01, BalanceLast02=BalanceThis02, BalanceLast03=BalanceThis03, BalanceLast04=BalanceThis04, BalanceLast05=BalanceThis05, BalanceLast06=BalanceThis06, BalanceLast07=BalanceThis07, BalanceLast08=BalanceThis08, BalanceLast09=BalanceThis09, BalanceLast10=BalanceThis10, BalanceLast11=BalanceThis11, BalanceLast12=BalanceThis12, BalanceLast13=BalanceThis13;", cancellationToken);
                await ExecuteAsync(connection, transaction, @"UPDATE tblsalesman SET BalanceThis01=BalanceThis13, BalanceThis02=0, BalanceThis03=0, BalanceThis04=0, BalanceThis05=0, BalanceThis06=0, BalanceThis07=0, BalanceThis08=0, BalanceThis09=0, BalanceThis10=0, BalanceThis11=0, BalanceThis12=0, BalanceThis13=0;", cancellationToken);

                // ARCHIVE / BACKUP OF LEDGER TRANSACTIONS: intentionally not done here.
                // The original controller supplied by the user had archive-table creation commented out.

                // ADVANCE FINANCIAL PERIODS
                await ExecuteAsync(connection, transaction, @"UPDATE tblledgerparameters SET
                    PeriodStart01Last=PeriodStart01This, PeriodStart02Last=PeriodStart02This, PeriodStart03Last=PeriodStart03This, PeriodStart04Last=PeriodStart04This, PeriodStart05Last=PeriodStart05This, PeriodStart06Last=PeriodStart06This, PeriodStart07Last=PeriodStart07This, PeriodStart08Last=PeriodStart08This, PeriodStart09Last=PeriodStart09This, PeriodStart10Last=PeriodStart10This, PeriodStart11Last=PeriodStart11This, PeriodStart12Last=PeriodStart12This, PeriodStart13Last=PeriodStart13This,
                    PeriodEnd01Last=PeriodEnd01This, PeriodEnd02Last=PeriodEnd02This, PeriodEnd03Last=PeriodEnd03This, PeriodEnd04Last=PeriodEnd04This, PeriodEnd05Last=PeriodEnd05This, PeriodEnd06Last=PeriodEnd06This, PeriodEnd07Last=PeriodEnd07This, PeriodEnd08Last=PeriodEnd08This, PeriodEnd09Last=PeriodEnd09This, PeriodEnd10Last=PeriodEnd10This, PeriodEnd11Last=PeriodEnd11This, PeriodEnd12Last=PeriodEnd12This, PeriodEnd13Last=PeriodEnd13This,
                    PeriodDesc01Last=PeriodDesc01This, PeriodDesc02Last=PeriodDesc02This, PeriodDesc03Last=PeriodDesc03This, PeriodDesc04Last=PeriodDesc04This, PeriodDesc05Last=PeriodDesc05This, PeriodDesc06Last=PeriodDesc06This, PeriodDesc07Last=PeriodDesc07This, PeriodDesc08Last=PeriodDesc08This, PeriodDesc09Last=PeriodDesc09This, PeriodDesc10Last=PeriodDesc10This, PeriodDesc11Last=PeriodDesc11This, PeriodDesc12Last=PeriodDesc12This, PeriodDesc13Last=PeriodDesc13This;", cancellationToken);
                await ExecuteAsync(connection, transaction, BuildAdvancePeriodsSql(), cancellationToken);

                await transaction.CommitAsync(cancellationToken);
                _logger.LogInformation("Year end completed successfully for {YearStart}.", request.YearStartDate);
                return Ok(new { success = true, message = "Year end completed successfully.", yearEndDate, nextYearStartDate = request.YearStartDate.Date.AddYears(1) });
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync(cancellationToken);
                _logger.LogError(ex, "Year-end processing failed.");
                return StatusCode(500, new { success = false, message = "Year-end processing failed. Transactional changes were rolled back." });
            }
        }

        private static async Task<(DateTime Start, DateTime End)?> GetConfiguredYearAsync(
            MySqlConnection connection, MySqlTransaction? transaction, CancellationToken cancellationToken)
        {
            const string sql = @"SELECT PeriodStart01This AS YearStartDate, PeriodEnd13This AS YearEndDate FROM tblledgerparameters LIMIT 1;";
            await using var command = new MySqlCommand(sql, connection, transaction);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken)) return null;
            return (reader.GetDateTime("YearStartDate"), reader.GetDateTime("YearEndDate"));
        }

        private static async Task<List<FinancialPeriodDto>> LoadPeriodsAsync(MySqlConnection connection, CancellationToken cancellationToken)
        {
            var periods = new List<FinancialPeriodDto>();
            const string sql = @"
                SELECT 1 AS PeriodNumber, PeriodDesc01This AS Description, PeriodStart01This AS StartDate, PeriodEnd01This AS EndDate, (CURDATE() BETWEEN PeriodStart01This AND PeriodEnd01This) AS IsCurrent FROM tblledgerparameters
                UNION ALL SELECT 2, PeriodDesc02This, PeriodStart02This, PeriodEnd02This, (CURDATE() BETWEEN PeriodStart02This AND PeriodEnd02This) FROM tblledgerparameters
                UNION ALL SELECT 3, PeriodDesc03This, PeriodStart03This, PeriodEnd03This, (CURDATE() BETWEEN PeriodStart03This AND PeriodEnd03This) FROM tblledgerparameters
                UNION ALL SELECT 4, PeriodDesc04This, PeriodStart04This, PeriodEnd04This, (CURDATE() BETWEEN PeriodStart04This AND PeriodEnd04This) FROM tblledgerparameters
                UNION ALL SELECT 5, PeriodDesc05This, PeriodStart05This, PeriodEnd05This, (CURDATE() BETWEEN PeriodStart05This AND PeriodEnd05This) FROM tblledgerparameters
                UNION ALL SELECT 6, PeriodDesc06This, PeriodStart06This, PeriodEnd06This, (CURDATE() BETWEEN PeriodStart06This AND PeriodEnd06This) FROM tblledgerparameters
                UNION ALL SELECT 7, PeriodDesc07This, PeriodStart07This, PeriodEnd07This, (CURDATE() BETWEEN PeriodStart07This AND PeriodEnd07This) FROM tblledgerparameters
                UNION ALL SELECT 8, PeriodDesc08This, PeriodStart08This, PeriodEnd08This, (CURDATE() BETWEEN PeriodStart08This AND PeriodEnd08This) FROM tblledgerparameters
                UNION ALL SELECT 9, PeriodDesc09This, PeriodStart09This, PeriodEnd09This, (CURDATE() BETWEEN PeriodStart09This AND PeriodEnd09This) FROM tblledgerparameters
                UNION ALL SELECT 10, PeriodDesc10This, PeriodStart10This, PeriodEnd10This, (CURDATE() BETWEEN PeriodStart10This AND PeriodEnd10This) FROM tblledgerparameters
                UNION ALL SELECT 11, PeriodDesc11This, PeriodStart11This, PeriodEnd11This, (CURDATE() BETWEEN PeriodStart11This AND PeriodEnd11This) FROM tblledgerparameters
                UNION ALL SELECT 12, PeriodDesc12This, PeriodStart12This, PeriodEnd12This, (CURDATE() BETWEEN PeriodStart12This AND PeriodEnd12This) FROM tblledgerparameters
                UNION ALL SELECT 13, PeriodDesc13This, PeriodStart13This, PeriodEnd13This, (CURDATE() BETWEEN PeriodStart13This AND PeriodEnd13This) FROM tblledgerparameters
                ORDER BY PeriodNumber;";
            await using var command = new MySqlCommand(sql, connection);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                periods.Add(new FinancialPeriodDto
                {
                    PeriodNumber = reader.GetInt32("PeriodNumber"),
                    Description = reader.IsDBNull(reader.GetOrdinal("Description")) ? "" : reader.GetString("Description"),
                    StartDate = reader.GetDateTime("StartDate"),
                    EndDate = reader.GetDateTime("EndDate"),
                    IsCurrent = !reader.IsDBNull(reader.GetOrdinal("IsCurrent")) && Convert.ToBoolean(reader["IsCurrent"])
                });
            }
            return periods;
        }

        private static async Task<List<TrialBalanceDto>> GetUnbalancedStoresAsync(MySqlConnection connection, MySqlTransaction? transaction, CancellationToken cancellationToken)
        {
            var list = new List<TrialBalanceDto>();
            const string sql = @"
                SELECT l.Store, m.description AS StoreName,
                    ROUND(SUM(Balance
                      + BalanceThis01 + BalanceThis02 + BalanceThis03 + BalanceThis04
                      + BalanceThis05 + BalanceThis06 + BalanceThis07 + BalanceThis08
                      + BalanceThis09 + BalanceThis10 + BalanceThis11 + BalanceThis12 + BalanceThis13
                      + BalanceLast01 + BalanceLast02 + BalanceLast03 + BalanceLast04
                      + BalanceLast05 + BalanceLast06 + BalanceLast07 + BalanceLast08
                      + BalanceLast09 + BalanceLast10 + BalanceLast11 + BalanceLast12 + BalanceLast13), 2) AS TrialBalance
                FROM tblledger l
                JOIN tblmultistore m ON l.Store=m.code
                WHERE l.Store <> '000' AND RIGHT(l.Number,3)='000'
                GROUP BY l.Store,m.description
                HAVING TrialBalance <> 0;";
            await using var command = new MySqlCommand(sql, connection, transaction);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                list.Add(new TrialBalanceDto
                {
                    Store = reader.GetString("Store"),
                    StoreName = reader.IsDBNull(reader.GetOrdinal("StoreName")) ? "" : reader.GetString("StoreName"),
                    TrialBalance = reader.GetDecimal("TrialBalance")
                });
            return list;
        }

        private static async Task<List<RetainedIncomeDto>> GetRetainedIncomeAsync(MySqlConnection connection, MySqlTransaction? transaction, CancellationToken cancellationToken)
        {
            var list = new List<RetainedIncomeDto>();
            const string sql = @"
                SELECT l.Store, m.retained_income AS RetainedAcc,
                    SUM(BalanceThis01 + BalanceThis02 + BalanceThis03 + BalanceThis04
                      + BalanceThis05 + BalanceThis06 + BalanceThis07 + BalanceThis08
                      + BalanceThis09 + BalanceThis10 + BalanceThis11 + BalanceThis12 + BalanceThis13) AS NetResult
                FROM tblledger l
                JOIN tblmultistore m ON l.Store=m.code
                WHERE RIGHT(l.Number,3)='000' AND l.Store <> '000'
                  AND l.Category IN ('I40','I35','I30','I25','I20','I15','I10','I05')
                GROUP BY l.Store,m.retained_income;";
            await using var command = new MySqlCommand(sql, connection, transaction);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                list.Add(new RetainedIncomeDto
                {
                    Store = reader.GetString("Store"),
                    RetainedAcc = reader.IsDBNull(reader.GetOrdinal("RetainedAcc")) ? null : reader.GetString("RetainedAcc"),
                    NetResult = reader.IsDBNull(reader.GetOrdinal("NetResult")) ? 0m : reader.GetDecimal("NetResult")
                });
            return list;
        }

        private static async Task ExecuteAsync(MySqlConnection connection, MySqlTransaction transaction, string sql,
            CancellationToken cancellationToken, params (string Name, object? Value)[] parameters)
        {
            await using var command = new MySqlCommand(sql, connection, transaction);
            foreach (var parameter in parameters)
                command.Parameters.AddWithValue(parameter.Name, parameter.Value ?? DBNull.Value);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        private static string BuildAdvancePeriodsSql()
        {
            var assignments = new List<string>();
            for (var i = 1; i <= 13; i++)
            {
                assignments.Add($"PeriodStart{i:00}This=DATE_ADD(PeriodStart{i:00}This, INTERVAL 1 YEAR)");
                assignments.Add($"PeriodDesc{i:00}This=MONTHNAME(DATE_ADD(PeriodStart{i:00}This, INTERVAL 1 YEAR))");
            }
            for (var i = 1; i <= 13; i++)
                assignments.Add($"PeriodEnd{i:00}This=DATE_ADD(PeriodEnd{i:00}This, INTERVAL 1 YEAR)");
            return "UPDATE tblledgerparameters SET " + string.Join(", ", assignments) + ";";
        }
    }

    public sealed class RunYearEndRequest
    {
        public DateTime YearStartDate { get; set; }
        public List<string> CompletedChecks { get; set; } = new();
    }

    public sealed class FinancialPeriodDto
    {
        public int PeriodNumber { get; set; }
        public string Description { get; set; } = "";
        public DateTime StartDate { get; set; }
        public DateTime EndDate { get; set; }
        public bool IsCurrent { get; set; }
    }

    public sealed class TrialBalanceDto
    {
        public string Store { get; set; } = "";
        public string StoreName { get; set; } = "";
        public decimal TrialBalance { get; set; }
    }

    public sealed class RetainedIncomeDto
    {
        public string Store { get; set; } = "";
        public string? RetainedAcc { get; set; }
        public decimal NetResult { get; set; }
    }
}
