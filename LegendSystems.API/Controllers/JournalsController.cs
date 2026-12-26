using LegendSystems.API.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace LegendSystems.API.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    [Authorize]
    public class JournalsController : ControllerBase
    {
        private CompanyScope? Scope => CompanyAssignedStores.Resolve(HttpContext);
        private bool HasAccess => Scope is { } scope &&
            scope.Permissions.TryGetValue("ERPProcessInventoryJournal", out var permission) && permission == 1;
        private string GetUsername() => Scope?.Username ?? "";
        private bool AllowsStore(string store) => Scope is { } scope &&
            store.Length == 3 && CompanyAssignedStores.Allows(scope, store);

        [HttpPost("stock-adjustments")]
        [CompanyOperation("POST", "ERPProcessInventoryJournal", MaxBodyBytes = 1048576)]
        [RequestSizeLimit(1048576)]
        public async Task<IActionResult> SaveStockAdjustments([FromBody] SaveStockAdjustmentRequest request, CancellationToken cancellationToken)
        {
            if (!HasAccess) return Forbid();
            var username = GetUsername();
            if (string.IsNullOrWhiteSpace(username))
                return Unauthorized(new { success = false, message = "The authenticated username could not be determined from the login token." });
            if (request == null || request.Rows == null || request.Rows.Count == 0)
                return BadRequest(new { success = false, message = "At least one adjustment line is required." });

            var store = (request.Store ?? "").Trim();
            var period = (request.Period ?? "").Trim();
            if (store.Length != 3 || period.Length != 2)
                return BadRequest(new { success = false, message = "A valid store and two-character financial period are required." });
            if (!AllowsStore(store)) return Forbid();
            if (!int.TryParse(period, NumberStyles.None, CultureInfo.InvariantCulture, out var periodNumber) || periodNumber < 1 || periodNumber > 13)
                return BadRequest(new { success = false, message = "Invalid financial period." });

            DateTime postingDate;
            if (request.IsCurrent)
                postingDate = DateTime.Today;
            else if (!DateTime.TryParse(request.PeriodEnd, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out postingDate))
                return BadRequest(new { success = false, message = "The selected non-current period has an invalid end date." });

            const string sql = @"INSERT INTO tbljournals
                (`Period`, `Date`, `Account`, `Reference`, `Description`, `Contra`, `Store`, `Type`,
                 `QtyIn`, `QtyOut`, `PeriodQty`, `Average`, `UnitCost`, `NewQty`, `Value`, `UserID`, `Status`)
                VALUES
                (@period, @date, @account, @reference, @description, @contra, @store, '21',
                 @qtyIn, @qtyOut, @periodQty, @average, @unitCost, @newQty, @value, @userId, 0);";

            await using var connection = await CompanyOperationalConnection.OpenAsync(
                HttpContext, () => throw new InvalidOperationException("A central company session is required."), cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            try
            {
                var inserted = 0;
                foreach (var row in request.Rows)
                {
                    if (row == null || string.IsNullOrWhiteSpace(row.ItemCode)) continue;
                    if (string.IsNullOrWhiteSpace(row.ContraAccount))
                        throw new InvalidOperationException($"Item {row.ItemCode} has no contra account configured in tblgroups.");

                    var qtyIn = Math.Abs(row.QtyIn);
                    var qtyOut = Math.Abs(row.QtyOut);
                    var signedValue = (qtyIn - qtyOut) * row.UnitCost;
                    var newQty = row.PeriodQty + qtyIn - qtyOut;

                    await using var command = new MySqlCommand(sql, connection, transaction);
                    command.Parameters.AddWithValue("@period", period);
                    command.Parameters.AddWithValue("@date", postingDate.Date);
                    command.Parameters.AddWithValue("@account", row.ItemCode.Trim());
                    command.Parameters.AddWithValue("@reference", (object?)row.Reference?.Trim() ?? DBNull.Value);
                    command.Parameters.AddWithValue("@description", (object?)row.Description?.Trim() ?? DBNull.Value);
                    command.Parameters.AddWithValue("@contra", row.ContraAccount.Trim());
                    command.Parameters.AddWithValue("@store", store);
                    command.Parameters.AddWithValue("@qtyIn", qtyIn);
                    command.Parameters.AddWithValue("@qtyOut", qtyOut);
                    command.Parameters.AddWithValue("@periodQty", row.PeriodQty);
                    command.Parameters.AddWithValue("@average", row.Average);
                    command.Parameters.AddWithValue("@unitCost", row.UnitCost);
                    command.Parameters.AddWithValue("@newQty", newQty);
                    command.Parameters.AddWithValue("@value", signedValue);
                    command.Parameters.AddWithValue("@userId", username);
                    await command.ExecuteNonQueryAsync(cancellationToken);
                    inserted++;
                }
                if (inserted == 0) throw new InvalidOperationException("No valid adjustment lines were supplied.");
                await transaction.CommitAsync(cancellationToken);
                return Ok(new { success = true, message = $"{inserted} stock adjustment line(s) saved.", data = new { inserted, period, date = postingDate.ToString("yyyy-MM-dd"), store, userId = username } });
            }
            catch (Exception)
            {
                await transaction.RollbackAsync(cancellationToken);
                return BadRequest(new { success = false, message = "Stock adjustment save failed." });
            }
        }

        // Save or update one adjustment line immediately as the user works.
        [HttpPost("stock-adjustments/line")]
        [CompanyOperation("POST", "ERPProcessInventoryJournal", MaxBodyBytes = 1048576)]
        [RequestSizeLimit(1048576)]
        public async Task<IActionResult> SaveStockAdjustmentLine([FromBody] SaveStockAdjustmentLineRequest request, CancellationToken cancellationToken)
        {
            if (!HasAccess) return Forbid();
            var username = GetUsername();
            if (string.IsNullOrWhiteSpace(username)) return Unauthorized(new { success = false, message = "The authenticated username could not be determined from the login token." });
            if (request == null || request.Row == null || string.IsNullOrWhiteSpace(request.Row.ItemCode))
                return BadRequest(new { success = false, message = "A valid item is required." });

            var store = (request.Store ?? "").Trim();
            var period = (request.Period ?? "").Trim();
            if (store.Length != 3 || period.Length != 2) return BadRequest(new { success = false, message = "Select a valid store and financial period." });
            if (!AllowsStore(store)) return Forbid();
            if (!int.TryParse(period, NumberStyles.None, CultureInfo.InvariantCulture, out var periodNumber) || periodNumber < 1 || periodNumber > 13)
                return BadRequest(new { success = false, message = "Invalid financial period." });
            var row = request.Row;
            if (string.IsNullOrWhiteSpace(row.ContraAccount)) return BadRequest(new { success = false, message = $"Item {row.ItemCode} has no adjustment contra account configured." });

            DateTime postingDate;
            if (request.IsCurrent) postingDate = DateTime.Today;
            else if (!DateTime.TryParse(request.PeriodEnd, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out postingDate))
                return BadRequest(new { success = false, message = "The selected period end date is invalid." });

            var qtyIn = Math.Abs(row.QtyIn); var qtyOut = Math.Abs(row.QtyOut);
            var newQty = row.PeriodQty + qtyIn - qtyOut;
            var value = (qtyIn - qtyOut) * row.UnitCost;
            await using var connection = await CompanyOperationalConnection.OpenAsync(
                HttpContext, () => throw new InvalidOperationException("A central company session is required."), cancellationToken);
            long id = request.Id;
            if (id > 0)
            {
                const string updateSql = @"UPDATE tbljournals SET `Period`=@period, `Date`=@date, Account=@account, Reference=@reference,
                    Description=@description, Contra=@contra, Store=@store, QtyIn=@qtyIn, QtyOut=@qtyOut, PeriodQty=@periodQty,
                    Average=@average, UnitCost=@unitCost, NewQty=@newQty, `Value`=@value
                    WHERE ID=@id AND UserID=@userId AND `Type`='21' AND Status=0 AND Store=@store;";
                await using var cmd = new MySqlCommand(updateSql, connection);
                AddLineParameters(cmd, row, period, postingDate, store, username, qtyIn, qtyOut, newQty, value);
                cmd.Parameters.AddWithValue("@id", id);
                var affected = await cmd.ExecuteNonQueryAsync(cancellationToken);
                if (affected == 0)
                {
                    await using var exists = new MySqlCommand(@"SELECT COUNT(*) FROM tbljournals WHERE ID=@id AND UserID=@userId AND `Type`='21' AND Status=0 AND Store=@store;", connection);
                    exists.Parameters.AddWithValue("@id", id); exists.Parameters.AddWithValue("@userId", username); exists.Parameters.AddWithValue("@store", store);
                    if (Convert.ToInt32(await exists.ExecuteScalarAsync(cancellationToken)) == 0)
                        return NotFound(new { success = false, message = "The pending adjustment line could not be found or is no longer editable." });
                }
            }
            else
            {
                const string insertSql = @"INSERT INTO tbljournals (`Period`,`Date`,Account,Reference,Description,Contra,Store,`Type`,QtyIn,QtyOut,PeriodQty,Average,UnitCost,NewQty,`Value`,UserID,Status)
                    VALUES (@period,@date,@account,@reference,@description,@contra,@store,'21',@qtyIn,@qtyOut,@periodQty,@average,@unitCost,@newQty,@value,@userId,0);";
                await using var cmd = new MySqlCommand(insertSql, connection);
                AddLineParameters(cmd, row, period, postingDate, store, username, qtyIn, qtyOut, newQty, value);
                await cmd.ExecuteNonQueryAsync(cancellationToken);
                id = cmd.LastInsertedId;
            }
            return Ok(new { success = true, message = "Adjustment line saved.", data = new { id } });
        }

        [HttpDelete("stock-adjustments/line/{id:long}")]
        [CompanyOperation("DELETE", "ERPProcessInventoryJournal", "store", StoreQuery = "store")]
        public async Task<IActionResult> DeleteStockAdjustmentLine(long id, [FromQuery] string store, CancellationToken cancellationToken)
        {
            if (!HasAccess) return Forbid();
            var username = GetUsername();
            if (string.IsNullOrWhiteSpace(username)) return Unauthorized(new { success = false, message = "Unauthorised." });
            store = (store ?? "").Trim();
            if (!AllowsStore(store)) return Forbid();
            await using var connection = await CompanyOperationalConnection.OpenAsync(
                HttpContext, () => throw new InvalidOperationException("A central company session is required."), cancellationToken);
            await using var cmd = new MySqlCommand(@"DELETE FROM tbljournals WHERE ID=@id AND Store=@store AND UserID=@userId AND `Type`='21' AND Status=0;", connection);
            cmd.Parameters.AddWithValue("@id", id); cmd.Parameters.AddWithValue("@store", store); cmd.Parameters.AddWithValue("@userId", username);
            var affected = await cmd.ExecuteNonQueryAsync(cancellationToken);
            return affected > 0 ? Ok(new { success = true }) : NotFound(new { success = false, message = "Pending adjustment line not found." });
        }

        private static void AddLineParameters(MySqlCommand cmd, StockAdjustmentJournalLine row, string period, DateTime postingDate, string store, string username, decimal qtyIn, decimal qtyOut, decimal newQty, decimal value)
        {
            cmd.Parameters.AddWithValue("@period", period); cmd.Parameters.AddWithValue("@date", postingDate.Date);
            cmd.Parameters.AddWithValue("@account", row.ItemCode!.Trim()); cmd.Parameters.AddWithValue("@reference", (object?)row.Reference?.Trim() ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@description", (object?)row.Description?.Trim() ?? DBNull.Value); cmd.Parameters.AddWithValue("@contra", row.ContraAccount!.Trim());
            cmd.Parameters.AddWithValue("@store", store); cmd.Parameters.AddWithValue("@qtyIn", qtyIn); cmd.Parameters.AddWithValue("@qtyOut", qtyOut);
            cmd.Parameters.AddWithValue("@periodQty", row.PeriodQty); cmd.Parameters.AddWithValue("@average", row.Average); cmd.Parameters.AddWithValue("@unitCost", row.UnitCost);
            cmd.Parameters.AddWithValue("@newQty", newQty); cmd.Parameters.AddWithValue("@value", value); cmd.Parameters.AddWithValue("@userId", username);
        }


        // Posts all pending normal stock-adjustment lines for the authenticated user and store.
        // All inventory, ledger and journal updates are committed or rolled back together.
        [HttpPost("stock-adjustments/post")]
        [CompanyOperation("POST", "ERPProcessInventoryJournal", MaxBodyBytes = 1048576)]
        [RequestSizeLimit(1048576)]
        public Task<IActionResult> PostStockAdjustments(
            [FromBody] PostStockAdjustmentsRequest request, CancellationToken cancellationToken)
        {
            return PostStockAdjustmentsCore(request, cancellationToken);
        }

        private async Task<IActionResult> PostStockAdjustmentsCore(
            PostStockAdjustmentsRequest request, CancellationToken cancellationToken)
        {
            if (!HasAccess) return Forbid();
            var username = GetUsername();
            if (string.IsNullOrWhiteSpace(username))
                return Unauthorized(new { success = false, message = "The authenticated username could not be determined from the login token." });

            var store = (request?.Store ?? "").Trim();
            if (store.Length != 3)
                return BadRequest(new { success = false, message = "A valid store code is required." });
            if (!AllowsStore(store)) return Forbid();

            await using var connection = await CompanyOperationalConnection.OpenAsync(
                HttpContext, () => throw new InvalidOperationException("A central company session is required."), cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

            try
            {
                // Lock the pending journal rows so two requests cannot post the same batch concurrently.
                var lines = new List<PendingStockAdjustment>();
                const string pendingSql = @"
                    SELECT ID, `Period`, `Date`, Account, Reference, Description, Contra,
                           Store, QtyIn, QtyOut, PeriodQty, Average, UnitCost, NewQty, `Value`
                    FROM tbljournals
                    WHERE Store = @store AND UserID = @userId
                      AND `Type` = '21' AND Status = 0
                    ORDER BY ID
                    FOR UPDATE;";

                await using (var cmd = new MySqlCommand(pendingSql, connection, (MySqlTransaction)transaction))
                {
                    cmd.Parameters.AddWithValue("@store", store);
                    cmd.Parameters.AddWithValue("@userId", username);
                    await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
                    while (await reader.ReadAsync(cancellationToken))
                    {
                        lines.Add(new PendingStockAdjustment
                        {
                            Id = Convert.ToInt64(reader["ID"]),
                            Period = Convert.ToString(reader["Period"]) ?? "",
                            Date = Convert.ToDateTime(reader["Date"]),
                            ItemCode = Convert.ToString(reader["Account"]) ?? "",
                            Reference = Convert.ToString(reader["Reference"]) ?? "",
                            Description = Convert.ToString(reader["Description"]) ?? "",
                            ContraAccount = Convert.ToString(reader["Contra"]) ?? "",
                            QtyIn = Convert.ToDecimal(reader["QtyIn"]),
                            QtyOut = Convert.ToDecimal(reader["QtyOut"]),
                            PeriodQty = Convert.ToDecimal(reader["PeriodQty"]),
                            Average = Convert.ToDecimal(reader["Average"]),
                            UnitCost = Convert.ToDecimal(reader["UnitCost"]),
                            NewQty = Convert.ToDecimal(reader["NewQty"]),
                            Value = Convert.ToDecimal(reader["Value"])
                        });
                    }
                }

                if (lines.Count == 0)
                {
                    await transaction.RollbackAsync(cancellationToken);
                    return BadRequest(new { success = false, message = "There are no pending stock adjustments to post for this store." });
                }

                var posted = 0;
                foreach (var line in lines)
                {
                    // The period is used as part of a column name, so strictly validate it first.
                    if (!int.TryParse(line.Period, NumberStyles.None, CultureInfo.InvariantCulture, out var periodNumber)
                        || periodNumber < 1 || periodNumber > 13)
                        throw new InvalidOperationException($"Journal {line.Id} has invalid financial period '{line.Period}'.");

                    var period = periodNumber.ToString("D2", CultureInfo.InvariantCulture);
                    if (string.IsNullOrWhiteSpace(line.ItemCode))
                        throw new InvalidOperationException($"Journal {line.Id} has no item code.");
                    if (string.IsNullOrWhiteSpace(line.ContraAccount))
                        throw new InvalidOperationException($"Journal {line.Id} has no adjustment account.");

                    var qtyDifference = line.QtyIn - line.QtyOut;
                    // Use the value saved on the pending journal. It represents signed quantity x unit cost.
                    var adjustmentValue = line.Value;

                    // Resolve the item's inventory group and its inventory control account.
                    string? groupNumber;
                    await using (var groupCmd = new MySqlCommand(@"
                        SELECT group_num
                        FROM tblmultistoretrn
                        WHERE item_code = @item AND store_code = @store
                        LIMIT 1;", connection, (MySqlTransaction)transaction))
                    {
                        groupCmd.Parameters.AddWithValue("@item", line.ItemCode);
                        groupCmd.Parameters.AddWithValue("@store", store);
                        groupNumber = Convert.ToString(await groupCmd.ExecuteScalarAsync(cancellationToken));
                    }

                    if (string.IsNullOrWhiteSpace(groupNumber))
                        throw new InvalidOperationException($"No inventory group is configured for item '{line.ItemCode}' in store '{store}'.");

                    string? inventoryAccount;
                    await using (var accountCmd = new MySqlCommand(@"
                        SELECT inventory
                        FROM tblgroups
                        WHERE code = @code AND store = @store
                        LIMIT 1;", connection, (MySqlTransaction)transaction))
                    {
                        accountCmd.Parameters.AddWithValue("@code", groupNumber);
                        accountCmd.Parameters.AddWithValue("@store", store);
                        inventoryAccount = Convert.ToString(await accountCmd.ExecuteScalarAsync(cancellationToken));
                    }

                    if (string.IsNullOrWhiteSpace(inventoryAccount))
                        throw new InvalidOperationException($"The inventory control account is missing for group '{groupNumber}' in store '{store}'.");

                    var adjustmentAccount = line.ContraAccount.Trim();
                    inventoryAccount = inventoryAccount.Trim();
                    ValidateLedgerAccount(inventoryAccount, "inventory", line.ItemCode);
                    ValidateLedgerAccount(adjustmentAccount, "adjustment", line.ItemCode);

                    // Preserve the legacy normal-adjustment audit trail.
                    await using (var salesLineCmd = new MySqlCommand(@"
                        INSERT INTO tblsaleslines
                            (doc_number, item_code, description, quantity, sale_date,
                             cost_price, doc_type, store)
                        VALUES
                            (@doc, @item, @description, @qty, @date, @cost, 20, @store);",
                        connection, (MySqlTransaction)transaction))
                    {
                        salesLineCmd.Parameters.AddWithValue("@doc", line.Reference);
                        salesLineCmd.Parameters.AddWithValue("@item", line.ItemCode);
                        salesLineCmd.Parameters.AddWithValue("@description", line.Description);
                        salesLineCmd.Parameters.AddWithValue("@qty", qtyDifference);
                        salesLineCmd.Parameters.AddWithValue("@date", line.Date.Date);
                        salesLineCmd.Parameters.AddWithValue("@cost", line.UnitCost);
                        salesLineCmd.Parameters.AddWithValue("@store", store);
                        await salesLineCmd.ExecuteNonQueryAsync(cancellationToken);
                    }

                    await using (var ibtCmd = new MySqlCommand(@"
                        INSERT INTO tblibt
                            (ItemCode, Qty, StoreFrom, StoreTo, Ref, UserID, Date, Type, Cost)
                        VALUES
                            (@item, @qty, @store, @store, @reference, @userId, @date, 2, @cost);",
                        connection, (MySqlTransaction)transaction))
                    {
                        ibtCmd.Parameters.AddWithValue("@item", line.ItemCode);
                        ibtCmd.Parameters.AddWithValue("@qty", qtyDifference);
                        ibtCmd.Parameters.AddWithValue("@store", store);
                        ibtCmd.Parameters.AddWithValue("@reference", line.Reference);
                        ibtCmd.Parameters.AddWithValue("@userId", username);
                        ibtCmd.Parameters.AddWithValue("@date", line.Date.Date);
                        // Legacy implementation stores the adjustment line value in tblibt.Cost.
                        ibtCmd.Parameters.AddWithValue("@cost", adjustmentValue);
                        await ibtCmd.ExecuteNonQueryAsync(cancellationToken);
                    }

                    // Debit/credit pair: inventory receives the signed value; contra receives its inverse.
                    await InsertAdjustmentLedgerTransaction(
                        connection, (MySqlTransaction)transaction, inventoryAccount, adjustmentAccount,
                        period, line, store, qtyDifference, adjustmentValue, "19", cancellationToken);

                    await UpdateLedgerBalance(
                        connection, (MySqlTransaction)transaction, inventoryAccount,
                        period, adjustmentValue, store, cancellationToken, line.ItemCode);

                    await InsertAdjustmentLedgerTransaction(
                        connection, (MySqlTransaction)transaction, adjustmentAccount, inventoryAccount,
                        period, line, store, qtyDifference, -adjustmentValue, "419", cancellationToken);

                    await UpdateLedgerBalance(
                        connection, (MySqlTransaction)transaction, adjustmentAccount,
                        period, -adjustmentValue, store, cancellationToken, line.ItemCode);

                    var stockColumn = $"qty_adjust_this_{period}";
                    await using (var stockCmd = new MySqlCommand($@"
                        UPDATE tblmultistoretrn
                        SET {stockColumn} = COALESCE({stockColumn}, 0) + @qty,
                            t1=0, t2=0, t3=0, t4=0, t5=0,
                            t6=0, t7=0, t8=0, t9=0, t10=0
                        WHERE item_code = @item AND store_code = @store;",
                        connection, (MySqlTransaction)transaction))
                    {
                        stockCmd.Parameters.AddWithValue("@qty", qtyDifference);
                        stockCmd.Parameters.AddWithValue("@item", line.ItemCode);
                        stockCmd.Parameters.AddWithValue("@store", store);
                        if (await stockCmd.ExecuteNonQueryAsync(cancellationToken) != 1)
                            throw new InvalidOperationException($"Stock record for item '{line.ItemCode}' could not be updated.");
                    }

                    await using (var closeCmd = new MySqlCommand(@"
                        UPDATE tbljournals
                        SET Status = 1
                        WHERE ID = @id AND Store = @store AND UserID = @userId
                          AND `Type` = '21' AND Status = 0;",
                        connection, (MySqlTransaction)transaction))
                    {
                        closeCmd.Parameters.AddWithValue("@id", line.Id);
                        closeCmd.Parameters.AddWithValue("@store", store);
                        closeCmd.Parameters.AddWithValue("@userId", username);
                        if (await closeCmd.ExecuteNonQueryAsync(cancellationToken) != 1)
                            throw new InvalidOperationException($"Journal line {line.Id} was changed or posted by another process. Nothing was posted.");
                    }

                    posted++;
                }

                await transaction.CommitAsync(cancellationToken);
                return Ok(new
                {
                    success = true,
                    message = $"{posted} stock adjustment line(s) posted successfully.",
                    data = new { posted, store, userId = username }
                });
            }
            catch (Exception)
            {
                await transaction.RollbackAsync(cancellationToken);
                return StatusCode(500, new { success = false, message = "Stock adjustment posting failed. No changes were committed." });
            }
        }

        private static void ValidateLedgerAccount(string account, string accountType, string itemCode)
        {
            if (string.IsNullOrWhiteSpace(account) || account.Length < 4)
                throw new InvalidOperationException($"The {accountType} account '{account}' for item '{itemCode}' is invalid.");
        }

        private static async Task InsertAdjustmentLedgerTransaction(
            MySqlConnection connection, MySqlTransaction transaction,
            string account, string linkedAccount, string period,
            PendingStockAdjustment line, string store, decimal qty,
            decimal amount, string type, CancellationToken cancellationToken)
        {
            await using var cmd = new MySqlCommand(@"
                INSERT INTO tblledgertrn
                    (GDC, Acc, Per, Date, Type, Reference, Amount, Store, Tax,
                     Description, LinkAcc, ProductCode, qty)
                VALUES
                    ('G', @account, @period, @date, @type, @reference, @amount,
                     @store, 0.00, @description, @linkAccount, @item, @qty);",
                connection, transaction);
            cmd.Parameters.AddWithValue("@account", account);
            cmd.Parameters.AddWithValue("@period", period);
            cmd.Parameters.AddWithValue("@date", line.Date.Date);
            cmd.Parameters.AddWithValue("@type", type);
            cmd.Parameters.AddWithValue("@reference", line.Reference);
            cmd.Parameters.AddWithValue("@amount", amount);
            cmd.Parameters.AddWithValue("@store", store);
            cmd.Parameters.AddWithValue("@description", line.Description);
            cmd.Parameters.AddWithValue("@linkAccount", linkedAccount);
            cmd.Parameters.AddWithValue("@item", line.ItemCode);
            cmd.Parameters.AddWithValue("@qty", qty);
            await cmd.ExecuteNonQueryAsync(cancellationToken);
        }

        private static async Task UpdateLedgerBalance(
            MySqlConnection connection, MySqlTransaction transaction,
            string account, string period, decimal amount, string store,
            CancellationToken cancellationToken, string itemCode)
        {
            var balanceColumn = $"BalanceThis{period}";

            // The legacy ledger structure updates the control account as well as the
            // detailed account when the account is not itself a control account.
            var accountsToUpdate = new List<string>();
            if (!account.EndsWith("000", StringComparison.Ordinal))
            {
                if (account.Length < 4)
                    throw new InvalidOperationException($"Ledger account '{account}' for item '{itemCode}' is invalid.");
                accountsToUpdate.Add(account.Substring(0, account.Length - 3) + "000");
            }
            accountsToUpdate.Add(account);

            foreach (var ledgerAccount in accountsToUpdate.Distinct(StringComparer.Ordinal))
            {
                await using var cmd = new MySqlCommand($@"
                    UPDATE tblledger
                    SET {balanceColumn} = COALESCE({balanceColumn}, 0) + @amount
                    WHERE Number = @account AND Store = @store;",
                    connection, transaction);
                cmd.Parameters.AddWithValue("@amount", amount);
                cmd.Parameters.AddWithValue("@account", ledgerAccount);
                cmd.Parameters.AddWithValue("@store", store);
                if (await cmd.ExecuteNonQueryAsync(cancellationToken) != 1)
                    throw new InvalidOperationException($"Ledger account '{ledgerAccount}' is missing for item '{itemCode}' in store '{store}'.");
            }
        }

        private sealed class PendingStockAdjustment
        {
            public long Id { get; set; }
            public string Period { get; set; } = "";
            public DateTime Date { get; set; }
            public string ItemCode { get; set; } = "";
            public string Reference { get; set; } = "";
            public string Description { get; set; } = "";
            public string ContraAccount { get; set; } = "";
            public decimal QtyIn { get; set; }
            public decimal QtyOut { get; set; }
            public decimal PeriodQty { get; set; }
            public decimal Average { get; set; }
            public decimal UnitCost { get; set; }
            public decimal NewQty { get; set; }
            public decimal Value { get; set; }
        }

        public sealed class PostStockAdjustmentsRequest
        {
            public string? Store { get; set; }
        }

        [HttpGet("stock-adjustments/pending")]
        [CompanyOperation("GET", "ERPProcessInventoryJournal", "store", StoreQuery = "store")]
        public async Task<IActionResult> GetPendingStockAdjustments([FromQuery] string store, CancellationToken cancellationToken)
        {
            if (!HasAccess) return Forbid();
            var username = GetUsername();
            if (string.IsNullOrWhiteSpace(username)) return Unauthorized(new { success = false, message = "The authenticated username could not be determined from the login token." });
            if (string.IsNullOrWhiteSpace(store) || store.Trim().Length != 3)
                return BadRequest(new { success = false, message = "A valid store code is required." });

            store = store.Trim();
            if (!AllowsStore(store)) return Forbid();

            const string sql = @"SELECT ID, `Period`, `Date`, Account, Reference, Description, Contra, Store,
                       QtyIn, QtyOut, PeriodQty, Average, UnitCost, NewQty, `Value`
                FROM tbljournals
                WHERE Store = @store AND UserID = @userId AND `Type` = '21' AND Status = 0
                ORDER BY ID;";

            var rows = new List<object>();
            await using var connection = await CompanyOperationalConnection.OpenAsync(
                HttpContext, () => throw new InvalidOperationException("A central company session is required."), cancellationToken);
            await using var command = new MySqlCommand(sql, connection);
            command.Parameters.AddWithValue("@store", store);
            command.Parameters.AddWithValue("@userId", username);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                rows.Add(new
                {
                    id = reader.GetInt32("ID"),
                    period = reader["Period"]?.ToString(),
                    date = Convert.ToDateTime(reader["Date"]).ToString("yyyy-MM-dd"),
                    account = reader["Account"]?.ToString(),
                    reference = reader["Reference"]?.ToString(),
                    description = reader["Description"]?.ToString(),
                    contra = reader["Contra"]?.ToString(),
                    store = reader["Store"]?.ToString(),
                    qtyIn = Convert.ToDecimal(reader["QtyIn"]),
                    qtyOut = Convert.ToDecimal(reader["QtyOut"]),
                    periodQty = Convert.ToDecimal(reader["PeriodQty"]),
                    average = Convert.ToDecimal(reader["Average"]),
                    unitCost = Convert.ToDecimal(reader["UnitCost"]),
                    newQty = Convert.ToDecimal(reader["NewQty"]),
                    value = Convert.ToDecimal(reader["Value"])
                });
            }
            return Ok(new { success = true, data = rows });
        }
    }

    public class SaveStockAdjustmentLineRequest : SaveStockAdjustmentRequest
    {
        public long Id { get; set; }
        public StockAdjustmentJournalLine? Row { get; set; }
    }

    public class SaveStockAdjustmentRequest
    {
        public string? Period { get; set; }
        public bool IsCurrent { get; set; }
        public string? PeriodEnd { get; set; }
        public string? Store { get; set; }
        public List<StockAdjustmentJournalLine>? Rows { get; set; }
    }

    public class StockAdjustmentJournalLine
    {
        public string? ItemCode { get; set; }
        public string? Description { get; set; }
        public string? ContraAccount { get; set; }
        public string? Reference { get; set; }
        public decimal QtyIn { get; set; }
        public decimal QtyOut { get; set; }
        public decimal PeriodQty { get; set; }
        public decimal Average { get; set; }
        public decimal UnitCost { get; set; }
        public decimal NewQty { get; set; }
        public decimal Value { get; set; }
    }
}
