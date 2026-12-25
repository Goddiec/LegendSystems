using LegendSystems.API.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;
using LegendSystems.API.DTOs;
using LegendSystems.API.Data;
using LegendSystems.API.Services;
using System.Data;
using System.Security.Claims;

namespace LegendSystems.API.Controllers
{
    public sealed class CashbookSaveRequestDto
    {
        public string? DocNumber { get; set; }
        public string UserID { get; set; } = string.Empty;
        public string CashbookAccount { get; set; } = string.Empty;
        public string Store { get; set; } = string.Empty;
        public string BatchType { get; set; } = string.Empty;
        public List<CashbookSaveLineDto> Transactions { get; set; } = new();
    }

    public sealed class CashbookSaveLineDto
    {
        public DateTime Date { get; set; }
        public string GCS { get; set; } = "G";
        public string Account { get; set; } = string.Empty;
        public string Reference { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public decimal BankAmount { get; set; }
        public decimal Discount { get; set; }
        public string TaxType { get; set; } = string.Empty;
    }

    public sealed class CashbookTransactionDto
    {
        public string Date { get; set; } = string.Empty;
        public string Account { get; set; } = string.Empty;
        public string Reference { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public decimal Credit { get; set; }
        public decimal Discount { get; set; }
        public string TaxType { get; set; } = string.Empty;
        public string GCS { get; set; } = "G";
    }
    [ApiController]
    [Route("api/cashbook")]
    [Authorize]
    public sealed class CashBookController : ControllerBase
    {
        private readonly ILogger<CashBookController> _logger;
        private readonly CashbookPostingService _postingService;

        public CashBookController(
            ILogger<CashBookController> logger,
            CashbookPostingService postingService)
        {
            _logger = logger;
            _postingService = postingService;
        }

        private Task<MySqlConnection> OpenCompanyAsync(CancellationToken ct) =>
            CompanyOperationalConnection.OpenAsync(HttpContext,
                () => throw new InvalidOperationException("A validated company session is required."), ct);

        // POST api/cashbook/post-payments
        [HttpPost("post-payments")]
        public Task<IActionResult> PostPayments([FromBody] PostPaymentBatchRequestDto request, CancellationToken cancellationToken)
            => PostBatchCore(request, isReceipt: false, cancellationToken);

        // POST api/cashbook/post-receipts
        [HttpPost("post-receipts")]
        public Task<IActionResult> PostReceipts([FromBody] PostPaymentBatchRequestDto request, CancellationToken cancellationToken)
            => PostBatchCore(request, isReceipt: true, cancellationToken);

        private Task<IActionResult> PostBatchCore(PostPaymentBatchRequestDto request, bool isReceipt, CancellationToken cancellationToken)
        {
            if (request == null) return Task.FromResult<IActionResult>(BadRequest(new { success = false, message = "Posting details are required." }));
            // Posting remains disabled until the financial posting service is audited.
            return Task.FromResult<IActionResult>(StatusCode(403, new { success = false, message = "Cashbook posting is pending central authentication validation." }));
        }

        // GET api/cashbook/taxes
        // Returns both the tax code (stored in tbljournals.TaxType) and its description.
        [HttpGet("taxes")]
        [CompanyOperation("GET", "ERPProcessCashbook")]
        public async Task<IActionResult> GetCashbookTaxes(CancellationToken cancellationToken)
        {
            const string sql = @"
                SELECT tax_code AS TaxCode, tax_description AS TaxDescription
                FROM tbltaxtypes
                WHERE tax_description IS NOT NULL
                  AND tax_description <> ''
                ORDER BY tax_code;";

            var scope = CompanyAssignedStores.Resolve(HttpContext);
            if (scope is null) return Forbid();

            try
            {
                var taxes = new List<object>();

                await using var connection = await OpenCompanyAsync(cancellationToken);

                await using var command = new MySqlCommand(sql, connection);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);

                while (await reader.ReadAsync(cancellationToken))
                {
                    taxes.Add(new
                    {
                        taxCode = ReadString(reader, "TaxCode"),
                        taxDescription = ReadString(reader, "TaxDescription")
                    });
                }

                return Ok(new
                {
                    success = true,
                    data = taxes
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unable to load Cashbook tax types.");
                return StatusCode(StatusCodes.Status500InternalServerError, new
                {
                    success = false,
                    message = "Unable to load tax types. Check the API log for details."
                });
            }
        }

        // GET api/cashbook/cashbooksettings?store=000
        // Also supports the older /settings route.
        [HttpGet("cashbooksettings")]
        [HttpGet("settings")]
        [CompanyOperation("GET", "ERPProcessCashbook", "store", StoreQuery = "store")]
        public async Task<IActionResult> GetCashBookSettings(
            [FromQuery] string? store,
            CancellationToken cancellationToken)
        {
            var scope = CompanyAssignedStores.Resolve(HttpContext);
            if (scope is null) return Forbid();

            store = store?.Trim();
            if (!CompanyAssignedStores.Allows(scope, store)) return Forbid();

            try
            {
                await using var connection = await OpenCompanyAsync(cancellationToken);

                var result = new CashBookSettingsResponseDto();

                // Store list
                const string storesSql = @"
                    SELECT
                        code AS Code,
                        IFNULL(NULLIF(TRIM(alias), ''), TRIM(description)) AS Description
                    FROM tblmultistore
                    WHERE COALESCE(TRIM(description), '') <> ''
                    ORDER BY code;";

                await using (var command = new MySqlCommand(storesSql, connection))
                await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
                {
                    while (await reader.ReadAsync(cancellationToken))
                    {
                        if (!CompanyAssignedStores.Allows(scope, ReadString(reader, "Code"))) continue;
                        result.Stores.Add(new CashbookStoreDto
                        {
                            Code = ReadString(reader, "Code"),
                            Description = ReadString(reader, "Description")
                        });
                    }
                }

                // Global cashbook defaults
                const string defaultsSql = @"
                    SELECT
                        cashbook_last_year AS CashbookLastYear,
                        default_pay AS DefaultPay,
                        default_rec AS DefaultRec,
                        cashbookTax AS CashbookTax,
                        cashbookAcc AS CashbookAcc
                    FROM tblledgerparameters
                    LIMIT 1;";

                await using (var command = new MySqlCommand(defaultsSql, connection))
                await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
                {
                    if (await reader.ReadAsync(cancellationToken))
                    {
                        result.CashbookLastYear = ReadNullableDecimal(reader, "CashbookLastYear");
                        result.DefaultPay = ReadString(reader, "DefaultPay");
                        result.DefaultRec = ReadString(reader, "DefaultRec");
                        result.CashbookTax = ReadString(reader, "CashbookTax");
                        result.CashbookAcc = ReadString(reader, "CashbookAcc");
                    }
                }

                // Tax codes
                const string taxesSql = @"
                    SELECT tax_code AS Code, tax_description AS Description
                    FROM tbltaxtypes
                    WHERE COALESCE(TRIM(tax_description), '') <> ''
                    ORDER BY tax_code;";

                await using (var command = new MySqlCommand(taxesSql, connection))
                await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
                {
                    while (await reader.ReadAsync(cancellationToken))
                    {
                        result.Taxes.Add(new TaxDto
                        {
                            Code = ReadString(reader, "Code"),
                            Description = ReadString(reader, "Description")
                        });
                    }
                }

                // Bank/cash accounts for the selected store
                const string cashbooksSql = @"
                    SELECT
                        Number,
                        CONCAT(SUBSTR(Number, 1, 4), '/', SUBSTR(Number, 5, 3)) AS FormattedNumber,
                        Description
                    FROM tblledger
                    WHERE Category = 'B60'
                      AND Store = @store
                    ORDER BY Number;";

                await using (var command = new MySqlCommand(cashbooksSql, connection))
                {
                    command.Parameters.Add("@store", MySqlDbType.VarChar).Value = store;
                    await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                    while (await reader.ReadAsync(cancellationToken))
                    {
                        result.Cashbooks.Add(ReadCashbookLedger(reader));
                    }
                }

                // Prefer the configured default account when it belongs to this store.
                if (!string.IsNullOrWhiteSpace(result.CashbookAcc))
                {
                    result.SelectedCashbook = result.Cashbooks.FirstOrDefault(x =>
                        string.Equals(x.Number, result.CashbookAcc, StringComparison.OrdinalIgnoreCase));
                }

                // If the configured default is not assigned to this store, use the first valid account.
                result.SelectedCashbook ??= result.Cashbooks.FirstOrDefault();

                return Ok(new
                {
                    success = true,
                    data = result,
                    // Keep the legacy top-level response shape used by the existing Cashbook page.
                    result.CashbookLastYear,
                    result.DefaultPay,
                    result.DefaultRec,
                    result.CashbookTax,
                    result.CashbookAcc,
                    result.Stores,
                    result.Taxes,
                    result.Cashbooks,
                    result.SelectedCashbook
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unable to load Cashbook settings for store {Store}.", store);
                return StatusCode(StatusCodes.Status500InternalServerError, new
                {
                    success = false,
                    message = "Unable to load Cashbook settings. Check the API log for details."
                });
            }
        }

        // GET api/cashbook/balance?ledgerNumber=8400000&store=000
        [HttpGet("balance")]
        [CompanyOperation("GET", "ERPProcessCashbook", "ledgerNumber", "store", StoreQuery = "store")]
        public async Task<IActionResult> GetCashbookBalance(
            [FromQuery] string ledgerNumber,
            [FromQuery] string? store,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(ledgerNumber))
            {
                return BadRequest(new { success = false, message = "Ledger number is required." });
            }

            var scope = CompanyAssignedStores.Resolve(HttpContext);
            if (scope is null) return Forbid();

            if (!CompanyAssignedStores.Allows(scope, store)) return Forbid();
            const string sql = @"
                SELECT
                    Description,
                    COALESCE(Balance, 0) AS OpeningBalance,
                    (
                        COALESCE(BalanceThis01, 0) + COALESCE(BalanceThis02, 0) +
                        COALESCE(BalanceThis03, 0) + COALESCE(BalanceThis04, 0) +
                        COALESCE(BalanceThis05, 0) + COALESCE(BalanceThis06, 0) +
                        COALESCE(BalanceThis07, 0) + COALESCE(BalanceThis08, 0) +
                        COALESCE(BalanceThis09, 0) + COALESCE(BalanceThis10, 0) +
                        COALESCE(BalanceThis11, 0) + COALESCE(BalanceThis12, 0) +
                        COALESCE(BalanceThis13, 0) +
                        COALESCE(BalanceLast01, 0) + COALESCE(BalanceLast02, 0) +
                        COALESCE(BalanceLast03, 0) + COALESCE(BalanceLast04, 0) +
                        COALESCE(BalanceLast05, 0) + COALESCE(BalanceLast06, 0) +
                        COALESCE(BalanceLast07, 0) + COALESCE(BalanceLast08, 0) +
                        COALESCE(BalanceLast09, 0) + COALESCE(BalanceLast10, 0) +
                        COALESCE(BalanceLast11, 0) + COALESCE(BalanceLast12, 0) +
                        COALESCE(BalanceLast13, 0) + COALESCE(Balance, 0)
                    ) AS Balance
                FROM tblledger
                WHERE Number = @number
                  AND Store = @store
                LIMIT 1;";

            try
            {
                await using var connection = await OpenCompanyAsync(cancellationToken);
                await using var command = new MySqlCommand(sql, connection);
                command.Parameters.Add("@number", MySqlDbType.VarChar).Value = ledgerNumber.Trim();
                command.Parameters.Add("@store", MySqlDbType.VarChar).Value =
                    string.IsNullOrWhiteSpace(store) ? DBNull.Value : store.Trim();

                await using var reader = await command.ExecuteReaderAsync(CommandBehavior.SingleRow, cancellationToken);
                if (!await reader.ReadAsync(cancellationToken))
                {
                    return NotFound(new
                    {
                        success = false,
                        message = "The selected Cashbook account was not found for this store."
                    });
                }

                var result = new CashbookBalanceResultDto
                {
                    Description = ReadString(reader, "Description"),
                    OpeningBalance = ReadDecimal(reader, "OpeningBalance"),
                    Balance = ReadDecimal(reader, "Balance")
                };

                return Ok(new { success = true, data = result, result.Description, result.OpeningBalance, result.Balance });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unable to load Cashbook balance for ledger {LedgerNumber} and store {Store}.", ledgerNumber, store);
                return StatusCode(StatusCodes.Status500InternalServerError, new
                {
                    success = false,
                    message = "Unable to load the Cashbook balance. Check the API log for details."
                });
            }
        }

        private static string NormalizeCashbookAccount(string? value)
        {
            return new string((value ?? string.Empty).Where(char.IsLetterOrDigit).ToArray());
        }

        // POST api/cashbook/transactions
        // Saves the current Cashbook entry grid as one document in tbljournals.
        [HttpPost("transactions")]
        [CompanyOperation("POST", "ERPProcessCashbook", MaxBodyBytes = 1048576)]
        [RequestSizeLimit(1048576)]
        public async Task<IActionResult> SaveCashbookTransactions(
            [FromBody] CashbookSaveRequestDto request,
            CancellationToken cancellationToken)
        {
            if (request == null || request.Transactions == null || request.Transactions.Count == 0)
                return BadRequest(new { success = false, message = "At least one transaction is required." });
            var scopedUser = CompanyAssignedStores.Resolve(HttpContext);
            if (scopedUser is null || !CompanyAssignedStores.Allows(scopedUser, request.Store)) return Forbid();
            if (!await CompanyLicensingPolicy.CheckAsync(HttpContext, scopedUser)) return new EmptyResult();
            request.UserID = scopedUser.Username;
            if (string.IsNullOrWhiteSpace(request.UserID) || string.IsNullOrWhiteSpace(request.CashbookAccount) || string.IsNullOrWhiteSpace(request.Store))
                return BadRequest(new { success = false, message = "Username, Cashbook Account and Store are required." });

            foreach (var line in request.Transactions)
            {
                if (line.Date == default || string.IsNullOrWhiteSpace(line.Account) ||
                    string.IsNullOrWhiteSpace(line.Reference) || string.IsNullOrWhiteSpace(line.Description) || line.BankAmount <= 0)
                    return BadRequest(new { success = false, message = "Every line must have a date, account, reference, description and Bank Amount greater than zero." });
            }

            var transactionType = string.Equals(request.BatchType, "Receipts", StringComparison.OrdinalIgnoreCase) ? 2 :
                string.Equals(request.BatchType, "Payments", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            if (transactionType == 0)
                return BadRequest(new { success = false, message = "BatchType must be Payments or Receipts." });

            var normalizedCashbookAccount = NormalizeCashbookAccount(request.CashbookAccount);
            if (string.IsNullOrWhiteSpace(normalizedCashbookAccount))
                return BadRequest(new { success = false, message = "Cashbook Account is invalid." });

            var scope = CompanyAssignedStores.Resolve(HttpContext);
            if (scope is null) return Forbid();

            var docNumber = string.IsNullOrWhiteSpace(request.DocNumber)
                ? "CB" + DateTime.Now.ToString("yyyyMMddHHmmssfff")
                : request.DocNumber.Trim();
            const string sql = @"
                INSERT INTO tbljournals
                    (DocNumber, `Date`, Account, `Reference`, `Description`, Debit, Credit,
                     Contra, Store, `Type`, GCS, TaxType, Discount, UserID,
                     CashbookAccount, DateCaptured)
                VALUES
                    (@docNumber, @date, @account, @reference, @description, 0.00, @credit,
                     @contra, @store, @type, @gcs, @taxType, @discount, @userID,
                     @cashbookAccount, CURDATE());";

            try
            {
                await using var connection = await OpenCompanyAsync(cancellationToken);
                await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
                if (scope is not null)
                {
                    await using var bankAccount = new MySqlCommand(
                        "SELECT 1 FROM tblledger WHERE Number=@number AND Store=@store AND Category='B60' LIMIT 1",
                        connection, transaction);
                    bankAccount.Parameters.AddWithValue("@number", normalizedCashbookAccount);
                    bankAccount.Parameters.AddWithValue("@store", request.Store.Trim());
                    if (await bankAccount.ExecuteScalarAsync(cancellationToken) is null)
                        return BadRequest(new { success = false, message = "Select a cashbook account in the assigned store." });
                }
                try
                {
                    // The GET endpoint returns ALL pending rows for this user/account/store,
                    // which may include legacy rows with NULL DocNumber or several older
                    // document numbers. Replace that complete pending selection atomically
                    // to avoid appending a duplicate copy on every auto-save.
                    const string updateSql = @"
                        DELETE FROM tbljournals
                        WHERE UserID = @userID
                          AND REPLACE(REPLACE(REPLACE(TRIM(CashbookAccount), '/', ''), '-', ''), ' ', '') = @cashbookAccount
                          AND Store = @store
                          AND COALESCE(Status, 0) = 0
                          AND CAST(`Type` AS UNSIGNED) = @type;";
                    await using (var updateCommand = new MySqlCommand(updateSql, connection, (MySqlTransaction)transaction))
                    {
                        updateCommand.Parameters.Add("@userID", MySqlDbType.VarChar).Value = request.UserID.Trim();
                        updateCommand.Parameters.Add("@cashbookAccount", MySqlDbType.VarChar).Value = normalizedCashbookAccount;
                        updateCommand.Parameters.Add("@store", MySqlDbType.VarChar).Value = request.Store.Trim();
                        updateCommand.Parameters.Add("@type", MySqlDbType.Int32).Value = transactionType;
                        await updateCommand.ExecuteNonQueryAsync(cancellationToken);
                    }

                    foreach (var line in request.Transactions)
                    {
                        await using var command = new MySqlCommand(sql, connection, (MySqlTransaction)transaction);
                        command.Parameters.Add("@docNumber", MySqlDbType.VarChar).Value = docNumber;
                        command.Parameters.Add("@date", MySqlDbType.Date).Value = line.Date.Date;
                        command.Parameters.Add("@account", MySqlDbType.VarChar).Value = line.Account.Trim();
                        command.Parameters.Add("@reference", MySqlDbType.VarChar).Value = line.Reference.Trim();
                        command.Parameters.Add("@description", MySqlDbType.VarChar).Value = line.Description.Trim();
                        command.Parameters.Add("@credit", MySqlDbType.Decimal).Value = line.BankAmount;
                        command.Parameters.Add("@contra", MySqlDbType.VarChar).Value = normalizedCashbookAccount;
                        command.Parameters.Add("@store", MySqlDbType.VarChar).Value = request.Store.Trim();
                        command.Parameters.Add("@type", MySqlDbType.Int32).Value = transactionType;
                        command.Parameters.Add("@gcs", MySqlDbType.VarChar).Value = string.IsNullOrWhiteSpace(line.GCS) ? "G" : line.GCS.Trim().ToUpperInvariant();
                        command.Parameters.Add("@taxType", MySqlDbType.VarChar).Value = line.TaxType ?? string.Empty;
                        command.Parameters.Add("@discount", MySqlDbType.Decimal).Value = line.Discount;
                        command.Parameters.Add("@userID", MySqlDbType.VarChar).Value = request.UserID.Trim();
                        command.Parameters.Add("@cashbookAccount", MySqlDbType.VarChar).Value = normalizedCashbookAccount;
                        await command.ExecuteNonQueryAsync(cancellationToken);
                    }
                    await LegendSystems.API.Services.AuditTrailService.RecordOperationAsync(connection, transaction,
                        HttpContext, request.Store.Trim(), "", "Finance", "Saved", "Cashbook batch",
                        "Cashbook lines saved for processing", cancellationToken);
                    await transaction.CommitAsync(cancellationToken);
                }
                catch
                {
                    await transaction.RollbackAsync(cancellationToken);
                    throw;
                }

                return Ok(new { success = true, docNumber, savedCount = request.Transactions.Count });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unable to save Cashbook document {DocNumber} for user {UserID}.", docNumber, request.UserID);
                return StatusCode(StatusCodes.Status500InternalServerError, new { success = false, message = "Unable to save Cashbook transactions. Check the API log for details." });
            }
        }

        // GET api/cashbook/transactions?userID=...&cashbookAccount=...&store=...
        // Returns the most recently saved document for this user/account/store combination.
        [HttpGet("transactions")]
        [CompanyOperation("GET", "ERPProcessCashbook", "cashbookAccount", "userID", "batchType", "store", StoreQuery = "store")]
        public async Task<IActionResult> GetCashbookTransactions(
            [FromQuery] string userID,
            [FromQuery] string cashbookAccount,
            [FromQuery] string store,
            [FromQuery] string batchType,
            CancellationToken cancellationToken)
        {
            var identity = CompanyAssignedStores.Resolve(HttpContext);
            if (identity is null || !CompanyAssignedStores.Allows(identity, store)) return Forbid();
            userID = identity.Username;
            if (string.IsNullOrWhiteSpace(userID) || string.IsNullOrWhiteSpace(cashbookAccount) || string.IsNullOrWhiteSpace(store))
                return BadRequest(new { success = false, message = "Username, Cashbook Account and Store are required." });

            var transactionType = string.Equals(batchType, "Receipts", StringComparison.OrdinalIgnoreCase) ? 2 :
                string.Equals(batchType, "Payments", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            if (transactionType == 0)
                return BadRequest(new { success = false, message = "BatchType must be Payments or Receipts." });

            var normalizedCashbookAccount = NormalizeCashbookAccount(cashbookAccount);
            if (string.IsNullOrWhiteSpace(normalizedCashbookAccount))
                return BadRequest(new { success = false, message = "Cashbook Account is invalid." });

            var scope = CompanyAssignedStores.Resolve(HttpContext);
            if (scope is null) return Forbid();

            // CashbookAccount is sent to this endpoint as the plain ledger number,
            // e.g. 8400000 (not the display format 8400/000).
            // Keep the database-side normalisation so older rows containing separators
            // are still found, while new rows are stored as 8400000.
            const string sql = @"
                SELECT
                    j.DocNumber,
                    DATE_FORMAT(j.`Date`, '%Y-%m-%d') AS TransactionDate,
                    j.Account,
                    j.`Reference`,
                    j.`Description`,
                    COALESCE(j.Credit, 0.00) AS Credit,
                    COALESCE(j.Discount, 0.00) AS Discount,
                    COALESCE(j.TaxType, '') AS TaxType,
                    COALESCE(j.GCS, 'G') AS GCS
                FROM tbljournals AS j
                WHERE TRIM(j.UserID) = @UserID
                  AND REPLACE(REPLACE(REPLACE(TRIM(j.CashbookAccount), '/', ''), '-', ''), ' ', '') = @CashbookAccount
                  AND TRIM(j.Store) = @Store
                  AND COALESCE(j.Status, 0) = 0
                  AND CAST(j.`Type` AS UNSIGNED) = @type
                ORDER BY j.ID ASC;";

            try
            {
                var items = new List<CashbookTransactionDto>();
                string? docNumber = null;
                await using var connection = await OpenCompanyAsync(cancellationToken);

                _logger.LogInformation(
                    "Loading Cashbook rows from database {Database} for UserID={UserID}, CashbookAccount={CashbookAccount}, Store={Store}, Status=0.",
                    connection.Database, userID.Trim(), normalizedCashbookAccount, store.Trim());

                await using var command = new MySqlCommand(sql, connection);
                command.Parameters.Add("@userID", MySqlDbType.VarChar).Value = userID.Trim();
                command.Parameters.Add("@cashbookAccount", MySqlDbType.VarChar).Value = normalizedCashbookAccount;
                command.Parameters.Add("@store", MySqlDbType.VarChar).Value = store.Trim();
                command.Parameters.Add("@type", MySqlDbType.Int32).Value = transactionType;
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    docNumber ??= ReadString(reader, "DocNumber");
                    items.Add(new CashbookTransactionDto
                    {
                        Date = reader["TransactionDate"] == DBNull.Value ? string.Empty : Convert.ToDateTime(reader["TransactionDate"]).ToString("yyyy-MM-dd"),
                        Account = ReadString(reader, "Account"),
                        Reference = ReadString(reader, "Reference"),
                        Description = ReadString(reader, "Description"),
                        Credit = ReadDecimal(reader, "Credit"),
                        Discount = ReadDecimal(reader, "Discount"),
                        TaxType = ReadString(reader, "TaxType"),
                        GCS = ReadString(reader, "GCS")
                    });
                }
                return Ok(new { success = true, docNumber, data = items });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unable to load Cashbook transactions for user {UserID}, account {Account}, store {Store}.", userID, cashbookAccount, store);
                return StatusCode(StatusCodes.Status500InternalServerError, new { success = false, message = "Unable to load Cashbook transactions. Check the API log for details." });
            }
        }

        private static CashBookLedgerDto ReadCashbookLedger(MySqlDataReader reader)
        {
            return new CashBookLedgerDto
            {
                Number = ReadString(reader, "Number"),
                FormattedNumber = ReadString(reader, "FormattedNumber"),
                Description = ReadString(reader, "Description")
            };
        }

        private static string ReadString(MySqlDataReader reader, string column)
        {
            var value = reader[column];
            return value == DBNull.Value ? string.Empty : Convert.ToString(value) ?? string.Empty;
        }

        private static decimal ReadDecimal(MySqlDataReader reader, string column)
        {
            var value = reader[column];
            return value == DBNull.Value ? 0m : Convert.ToDecimal(value);
        }

        private static decimal? ReadNullableDecimal(MySqlDataReader reader, string column)
        {
            var value = reader[column];
            return value == DBNull.Value ? null : Convert.ToDecimal(value);
        }
    }

    public sealed class CashBookSettingsResponseDto
    {
        public decimal? CashbookLastYear { get; set; }
        public string DefaultPay { get; set; } = string.Empty;
        public string DefaultRec { get; set; } = string.Empty;
        public string CashbookTax { get; set; } = string.Empty;
        public string CashbookAcc { get; set; } = string.Empty;
        public List<CashbookStoreDto> Stores { get; set; } = new();
        public List<TaxDto> Taxes { get; set; } = new();
        public List<CashBookLedgerDto> Cashbooks { get; set; } = new();
        public CashBookLedgerDto? SelectedCashbook { get; set; }
    }

    public sealed class CashbookStoreDto
    {
        public string Code { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
    }

    public sealed class TaxDto
    {
        public string Code { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
    }

    public sealed class CashBookLedgerDto
    {
        public string Number { get; set; } = string.Empty;
        public string FormattedNumber { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
    }

    public sealed class CashbookBalanceResultDto
    {
        public string Description { get; set; } = string.Empty;
        public decimal OpeningBalance { get; set; }
        public decimal Balance { get; set; }
    }
}
