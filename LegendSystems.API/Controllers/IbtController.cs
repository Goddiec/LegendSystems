using LegendSystems.API.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MySqlConnector;

namespace LegendSystems.API.Controllers
{
    [ApiController]
    [Route("api/ibt")]
    [Authorize]
    public class IbtController : ControllerBase
    {
        private CompanyScope? Scope => HttpContext.Items[OperationalCompanySessions.ScopeItem] as CompanyScope;
        private bool HasAccess => Scope is { } scope &&
            scope.Permissions.TryGetValue("ERPProcessIBT", out var permission) && permission == 1;

        private bool StoresAllowed(string from, string to) =>
            Scope is { } scope && scope.Stores.Contains(from, StringComparer.Ordinal) &&
            scope.Stores.Contains(to, StringComparer.Ordinal);

        private string CurrentUsername() => Scope?.Username ?? string.Empty;

        private Task<MySqlConnection> OpenCompanyAsync(CancellationToken ct) =>
            CompanyOperationalConnection.OpenAsync(HttpContext,
                () => throw new InvalidOperationException("A validated company scope is required."), ct);

        // Only stores assigned to the authenticated user in tbluserstores are returned.
        [HttpGet("stores")]
        [CompanyOperation("GET", "ERPProcessIBT")]
        public async Task<IActionResult> GetUserStores(CancellationToken ct)
        {
            if (!HasAccess) return Forbid();
            var username = CurrentUsername().Trim();
            if (string.IsNullOrWhiteSpace(username)) return Unauthorized(new { success = false, message = "Unable to identify the logged-in username." });
            try
            {
                await using var cn = await OpenCompanyAsync(ct);
                const string sql = @"
                    SELECT us.store AS code, COALESCE(NULLIF(TRIM(s.alias), ''), NULLIF(TRIM(s.description), ''), us.store) AS name
                    FROM tbluserstores us
                    LEFT JOIN tblmultistore s ON s.code = us.store
                    WHERE LOWER(us.username) = LOWER(@username)
                    ORDER BY us.ID;";
                var stores = new List<(string Code, string Name)>();
                await using (var cmd = new MySqlCommand(sql, cn))
                {
                    cmd.Parameters.AddWithValue("@username", username);
                    await using var rd = await cmd.ExecuteReaderAsync(ct);
                    while (await rd.ReadAsync(ct))
                        stores.Add((Convert.ToString(rd["code"]) ?? "", Convert.ToString(rd["name"]) ?? ""));
                }
                if (HttpContext.Items[OperationalCompanySessions.ScopeItem] is CompanyScope scope)
                    stores = stores.Where(x => scope.Stores.Contains(x.Code, StringComparer.Ordinal)).ToList();
                if (stores.Count == 0) return Ok(new { success = true, data = Array.Empty<object>(), message = "No stores are assigned to this username." });
                var data = stores.Select(x => new { code = x.Code, name = x.Name }).ToList();
                var defaultTo = stores.Count > 1 ? stores[1].Code : stores[0].Code;
                return Ok(new { success = true, data, defaultStoreFrom = stores[0].Code, defaultStoreTo = defaultTo });
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return StatusCode(499); }
            catch (Exception) { return StatusCode(500, new { success = false, message = "Unable to load your assigned stores." }); }
        }

        // PeriodQty is the current SOH at Store From; UnitCost is the selected period's cost.
        [HttpGet("item-details")]
        [CompanyOperation("GET", "ERPProcessIBT", "itemCode", "store", "period", StoreQuery = "store")]
        public async Task<IActionResult> GetItemDetails([FromQuery] string itemCode, [FromQuery] string store, [FromQuery] int period, CancellationToken ct)
        {
            if (!HasAccess) return Forbid();
            itemCode = (itemCode ?? string.Empty).Trim(); store = (store ?? string.Empty).Trim();
            if (itemCode.Length == 0 || store.Length == 0) return BadRequest(new { success = false, message = "Item code and Store From are required." });
            if (!Scope!.Stores.Contains(store, StringComparer.Ordinal)) return Forbid();
            if (period < 1 || period > 13) return BadRequest(new { success = false, message = "Financial period must be between 1 and 13." });
            var costColumn = $"cost_this_{period:D2}";
            var sql = $@"
                SELECT m.group_num AS GroupNumber,
                        ((qty_buy_last + qty_adjust_last + opening_qty + qty_buy_this_01 + qty_buy_this_02 + qty_buy_this_03 + qty_buy_this_04 + qty_buy_this_05 + qty_buy_this_06 + qty_buy_this_07 + qty_buy_this_08 + qty_buy_this_09 + qty_buy_this_10 + qty_buy_this_11 + qty_buy_this_12 + qty_buy_this_13 + qty_adjust_this_01 + qty_adjust_this_02 + qty_adjust_this_03 + qty_adjust_this_04 + qty_adjust_this_05 + qty_adjust_this_06 + qty_adjust_this_07 + qty_adjust_this_08 + qty_adjust_this_09 + qty_adjust_this_10 + qty_adjust_this_11 + qty_adjust_this_12 + qty_adjust_this_13) - (qty_sell_this_01 + qty_sell_this_02 + qty_sell_this_03 + qty_sell_this_04 + qty_sell_this_05 + qty_sell_this_06 + qty_sell_this_07 + qty_sell_this_08 + qty_sell_this_09 + qty_sell_this_10 + qty_sell_this_11 + qty_sell_this_12 + qty_sell_this_13 + qty_sell_last)) AS PeriodQty,
                       COALESCE(m.{costColumn},0) AS UnitCost,
                       COALESCE(g.adjustments,'') AS ContraAccount
                FROM tblmultistoretrn m
                LEFT JOIN tblgroups g ON g.code=m.group_num AND g.store=m.store_code
                WHERE m.item_code=@itemCode AND m.store_code=@store LIMIT 1;";
            try
            {
                await using var cn = await OpenCompanyAsync(ct);
                await using var cmd = new MySqlCommand(sql, cn);
                cmd.Parameters.AddWithValue("@itemCode", itemCode); cmd.Parameters.AddWithValue("@store", store);
                await using var rd = await cmd.ExecuteReaderAsync(ct);
                if (!await rd.ReadAsync(ct)) return NotFound(new { success = false, message = $"Item '{itemCode}' is not set up in Store From '{store}'." });
                return Ok(new { success = true, data = new { groupNumber = Convert.ToString(rd["GroupNumber"]), periodQty = Convert.ToDecimal(rd["PeriodQty"]), unitCost = Convert.ToDecimal(rd["UnitCost"]), contraAccount = Convert.ToString(rd["ContraAccount"]) } });
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return StatusCode(499); }
            catch (Exception) { return StatusCode(500, new { success = false, message = "Unable to load item details." }); }
        }

        public sealed class IbtLineInput
        {
            public string ItemCode { get; set; } = "";
            public string Description { get; set; } = "";
            public string Reference { get; set; } = "";
            public decimal Quantity { get; set; }
            public decimal PeriodQty { get; set; }
            public decimal UnitCost { get; set; }
            public string ContraAccount { get; set; } = "";
        }
        public sealed class SaveIbtLinesRequest
        {
            public string Period { get; set; } = "";
            public string PeriodEndDate { get; set; } = "";
            public bool IsCurrentPeriod { get; set; }
            public string StoreFrom { get; set; } = "";
            public string StoreTo { get; set; } = "";
            public List<IbtLineInput> Lines { get; set; } = new();
        }

        [HttpGet("pending-lines")]
        [CompanyOperation("GET", "ERPProcessIBT", "storeFrom", "storeTo", StoreQuery = "storeFrom")]
        public async Task<IActionResult> GetPendingLines([FromQuery] string storeFrom, [FromQuery] string storeTo, CancellationToken ct)
        {
            if (!HasAccess) return Forbid();
            var username = CurrentUsername().Trim();
            if (username.Length == 0) return Unauthorized(new { success = false, message = "Unable to identify the logged-in username." });
            storeFrom = (storeFrom ?? string.Empty).Trim();
            storeTo = (storeTo ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(storeFrom) || string.IsNullOrWhiteSpace(storeTo))
                return BadRequest(new { success = false, message = "Both Store From and Store To are required." });
            if (HttpContext.Items[OperationalCompanySessions.ScopeItem] is CompanyScope scope &&
                (!scope.Stores.Contains(storeFrom, StringComparer.Ordinal) || !scope.Stores.Contains(storeTo, StringComparer.Ordinal)))
                return StatusCode(403, new { success = false, message = "Both stores must be assigned to your user." });
            if (string.Equals(storeFrom, storeTo, StringComparison.OrdinalIgnoreCase))
                return BadRequest(new { success = false, message = "Store From and Store To must be different." });
            try
            {
                await using var cn = await OpenCompanyAsync(ct);
                const string sql = @"SELECT ID AS Id, Period, Account, Description, Reference, Store, StoreTo, Date,
                                            QtyIn, PeriodQty, UnitCost, Contra, COALESCE(costIncrease,0) AS CostIncrease
                                     FROM tbljournals
                                     WHERE Type='22' AND Status=0
                                       AND Store=@storeFrom AND StoreTo=@storeTo
                                       AND LOWER(UserID)=LOWER(@username)
                                     ORDER BY ID;";
                var rows = new List<object>();
                await using var cmd = new MySqlCommand(sql, cn);
                cmd.Parameters.AddWithValue("@storeFrom", storeFrom);
                cmd.Parameters.AddWithValue("@storeTo", storeTo);
                cmd.Parameters.AddWithValue("@username", username);
                await using var rd = await cmd.ExecuteReaderAsync(ct);
                while (await rd.ReadAsync(ct))
                {
                    rows.Add(new
                    {
                        id = Convert.ToInt32(rd["Id"]),
                        period = Convert.ToString(rd["Period"]),
                        itemCode = Convert.ToString(rd["Account"]),
                        description = Convert.ToString(rd["Description"]),
                        reference = Convert.ToString(rd["Reference"]),
                        storeFrom = Convert.ToString(rd["Store"]),
                        storeTo = Convert.ToString(rd["StoreTo"]),
                        date = Convert.ToDateTime(rd["Date"]).ToString("yyyy-MM-dd"),
                        quantity = Convert.ToDecimal(rd["QtyIn"]),
                        periodQty = Convert.ToDecimal(rd["PeriodQty"]),
                        unitCost = Convert.ToDecimal(rd["UnitCost"]),
                        contraAccount = Convert.ToString(rd["Contra"]),
                        costIncrease = Convert.ToDecimal(rd["CostIncrease"])
                    });
                }
                return Ok(new { success = true, data = rows, username, storeFrom, storeTo });
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return StatusCode(499); }
            catch (Exception) { return StatusCode(500, new { success = false, message = "Unable to load pending IBT lines." }); }
        }

        [HttpPost("pending-lines")]
        [CompanyOperation("POST", "ERPProcessIBT", MaxBodyBytes = 1048576)]
        public async Task<IActionResult> SavePendingLines([FromBody] SaveIbtLinesRequest req, CancellationToken ct)
        {
            if (!HasAccess) return Forbid();
            var username = CurrentUsername().Trim();
            if (username.Length == 0) return Unauthorized(new { success = false, message = "Unable to identify the logged-in username." });
            if (req == null || req.Lines == null || req.Lines.Count == 0) return BadRequest(new { success = false, message = "At least one IBT line is required." });
            if (string.IsNullOrWhiteSpace(req.StoreFrom) || string.IsNullOrWhiteSpace(req.StoreTo) || req.StoreFrom == req.StoreTo) return BadRequest(new { success = false, message = "Select different Store From and Store To stores." });
            if (!StoresAllowed(req.StoreFrom, req.StoreTo)) return Forbid();
            if (!int.TryParse(new string((req.Period ?? "").TakeWhile(char.IsDigit).ToArray()), out var period) || period < 1 || period > 13) return BadRequest(new { success = false, message = "Invalid financial period." });
            DateTime postingDate;
            if (req.IsCurrentPeriod) postingDate = DateTime.Today;
            else if (DateTime.TryParse(req.PeriodEndDate, CultureInfo.InvariantCulture, DateTimeStyles.None, out var periodEnd)) postingDate = new DateTime(periodEnd.Year, periodEnd.Month, DateTime.DaysInMonth(periodEnd.Year, periodEnd.Month));
            else return BadRequest(new { success = false, message = "The selected non-current period end date is invalid." });
            try
            {
                await using var cn = await OpenCompanyAsync(ct);
                await using var tx = await cn.BeginTransactionAsync(ct);
                // Enforce that both stores are assigned to this username; never trust client-supplied identity.
                const string accessSql = @"SELECT COUNT(DISTINCT store) FROM tbluserstores WHERE LOWER(username)=LOWER(@username) AND store IN (@fromStore,@toStore);";
                await using (var access = new MySqlCommand(accessSql, cn, (MySqlTransaction)tx))
                {
                    access.Parameters.AddWithValue("@username", username); access.Parameters.AddWithValue("@fromStore", req.StoreFrom); access.Parameters.AddWithValue("@toStore", req.StoreTo);
                    if (Convert.ToInt32(await access.ExecuteScalarAsync(ct)) != 2) { await tx.RollbackAsync(ct); return Forbid(); }
                }
                const string insertSql = @"INSERT INTO tbljournals (Period,Date,Account,Reference,Description,Contra,Type,QtyIn,PeriodQty,UnitCost,Value,Store,StoreTo,UserID,Status,DateCaptured)
                                           VALUES (@period,@date,@account,@reference,@description,@contra,'22',@qty,@periodQty,@unitCost,@value,@store,@storeTo,@username,0,CURDATE());";
                var saved = 0;
                foreach (var line in req.Lines)
                {
                    if (string.IsNullOrWhiteSpace(line.ItemCode) || string.IsNullOrWhiteSpace(line.Reference) || line.Quantity <= 0) { await tx.RollbackAsync(ct); return BadRequest(new { success = false, message = "Each line needs an item, Reference and Quantity greater than zero." }); }
                    await using var cmd = new MySqlCommand(insertSql, cn, (MySqlTransaction)tx);
                    cmd.Parameters.AddWithValue("@period", period.ToString(CultureInfo.InvariantCulture)); cmd.Parameters.AddWithValue("@date", postingDate.Date);
                    cmd.Parameters.AddWithValue("@account", line.ItemCode.Trim()); cmd.Parameters.AddWithValue("@reference", line.Reference.Trim()); cmd.Parameters.AddWithValue("@description", line.Description ?? "");
                    cmd.Parameters.AddWithValue("@contra", line.ContraAccount ?? ""); cmd.Parameters.AddWithValue("@qty", line.Quantity); cmd.Parameters.AddWithValue("@periodQty", line.PeriodQty);
                    cmd.Parameters.AddWithValue("@unitCost", line.UnitCost); cmd.Parameters.AddWithValue("@value", line.Quantity * line.UnitCost);
                    cmd.Parameters.AddWithValue("@store", req.StoreFrom); cmd.Parameters.AddWithValue("@storeTo", req.StoreTo); cmd.Parameters.AddWithValue("@username", username);
                    await cmd.ExecuteNonQueryAsync(ct); saved++;
                }
                await tx.CommitAsync(ct);
                return Ok(new { success = true, message = $"{saved} IBT line(s) saved successfully.", saved });
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return StatusCode(499); }
            catch (Exception) { return StatusCode(500, new { success = false, message = "Unable to save IBT lines." }); }
        }

        public sealed class SaveIbtLineRequest
        {
            public long Id { get; set; }
            public string Period { get; set; } = "";
            public string PeriodEndDate { get; set; } = "";
            public bool IsCurrentPeriod { get; set; }
            public string StoreFrom { get; set; } = "";
            public string StoreTo { get; set; } = "";
            public string ItemCode { get; set; } = "";
            public string Description { get; set; } = "";
            public string Reference { get; set; } = "";
            public decimal Quantity { get; set; }
            public decimal PeriodQty { get; set; }
            public decimal UnitCost { get; set; }
            public string ContraAccount { get; set; } = "";
            public string Date { get; set; } = "";
            public decimal CostIncrease { get; set; }
        }

        // Save one IBT line immediately. ID=0 inserts; an existing ID updates that same pending line.
        [HttpPost("pending-lines/line")]
        [CompanyOperation("POST", "ERPProcessIBT", MaxBodyBytes = 65536)]
        public async Task<IActionResult> SavePendingLine([FromBody] SaveIbtLineRequest req, CancellationToken ct)
        {
            if (!HasAccess) return Forbid();
            var username = CurrentUsername().Trim();
            if (username.Length == 0) return Unauthorized(new { success = false, message = "Unable to identify the logged-in username." });
            if (req == null) return BadRequest(new { success = false, message = "Line data is required." });
            if (req.Quantity <= 0 || req.UnitCost < 0 || req.Id < 0) return BadRequest(new { success = false, message = "Invalid quantity, cost or line ID." });
            if (string.IsNullOrWhiteSpace(req.ItemCode) || string.IsNullOrWhiteSpace(req.Reference))
                return BadRequest(new { success = false, message = "Item and Reference are required." });
            if (string.IsNullOrWhiteSpace(req.StoreFrom) || string.IsNullOrWhiteSpace(req.StoreTo) || req.StoreFrom == req.StoreTo)
                return BadRequest(new { success = false, message = "Select different Store From and Store To stores." });
            if (!int.TryParse(new string((req.Period ?? "").TakeWhile(char.IsDigit).ToArray()), out var period) || period < 1 || period > 13)
                return BadRequest(new { success = false, message = "Invalid financial period." });

            DateTime postingDate;
            if (DateTime.TryParse(req.Date, CultureInfo.InvariantCulture, DateTimeStyles.None, out var lineDate)) postingDate = lineDate.Date;
            else if (req.IsCurrentPeriod) postingDate = DateTime.Today;
            else if (DateTime.TryParse(req.PeriodEndDate, CultureInfo.InvariantCulture, DateTimeStyles.None, out var periodEnd)) postingDate = periodEnd.Date;
            else return BadRequest(new { success = false, message = "The line date is invalid." });

            if (!StoresAllowed(req.StoreFrom, req.StoreTo)) return Forbid();
            try
            {
                await using var cn = await OpenCompanyAsync(ct);
                await using var tx = await cn.BeginTransactionAsync(ct);

                const string accessSql = @"SELECT COUNT(DISTINCT store) FROM tbluserstores WHERE LOWER(username)=LOWER(@username) AND store IN (@fromStore,@toStore);";
                await using (var access = new MySqlCommand(accessSql, cn, (MySqlTransaction)tx))
                {
                    access.Parameters.AddWithValue("@username", username);
                    access.Parameters.AddWithValue("@fromStore", req.StoreFrom);
                    access.Parameters.AddWithValue("@toStore", req.StoreTo);
                    if (Convert.ToInt32(await access.ExecuteScalarAsync(ct)) != 2)
                    {
                        await tx.RollbackAsync(ct);
                        return Forbid();
                    }
                }

                long id = req.Id;
                var newQty = req.PeriodQty - req.Quantity;
                var value = req.Quantity * req.UnitCost;
                if (id > 0)
                {
                    const string existsSql = @"SELECT ID FROM tbljournals WHERE ID=@id AND Type='22' AND Status=0 AND UserID=@username AND Store=@store AND StoreTo=@storeTo FOR UPDATE;";
                    await using (var exists = new MySqlCommand(existsSql, cn, (MySqlTransaction)tx))
                    {
                        exists.Parameters.AddWithValue("@id", id);
                        exists.Parameters.AddWithValue("@username", username);
                        exists.Parameters.AddWithValue("@store", req.StoreFrom);
                        exists.Parameters.AddWithValue("@storeTo", req.StoreTo);
                        if (await exists.ExecuteScalarAsync(ct) is null)
                        {
                            await tx.RollbackAsync(ct);
                            return NotFound(new { success = false, message = "Pending IBT journal line was not found for this user." });
                        }
                    }
                    const string updateSql = @"UPDATE tbljournals SET Period=@period, Date=@date, Account=@account, Reference=@reference,
                        Description=@description, Contra=@contra, QtyIn=@qty, QtyOut=0, PeriodQty=@periodQty, UnitCost=@unitCost,
                        NewQty=@newQty, Value=@value, Store=@store, StoreTo=@storeTo, costIncrease=@costIncrease
                        WHERE ID=@id AND Type='22' AND Status=0 AND UserID=@username AND Store=@store AND StoreTo=@storeTo;";
                    await using var cmd = new MySqlCommand(updateSql, cn, (MySqlTransaction)tx);
                    AddLineParameters(cmd, req, username, period, postingDate, newQty, value);
                    cmd.Parameters.AddWithValue("@id", id);
                    await cmd.ExecuteNonQueryAsync(ct);
                }
                else
                {
                    const string insertSql = @"INSERT INTO tbljournals
                        (Period,Date,Account,Reference,Description,Contra,Type,QtyIn,QtyOut,PeriodQty,UnitCost,NewQty,Value,Store,StoreTo,UserID,Status,DateCaptured,costIncrease)
                        VALUES (@period,@date,@account,@reference,@description,@contra,'22',@qty,0,@periodQty,@unitCost,@newQty,@value,@store,@storeTo,@username,0,CURDATE(),@costIncrease);";
                    await using var cmd = new MySqlCommand(insertSql, cn, (MySqlTransaction)tx);
                    AddLineParameters(cmd, req, username, period, postingDate, newQty, value);
                    await cmd.ExecuteNonQueryAsync(ct);
                    id = cmd.LastInsertedId;
                }

                await tx.CommitAsync(ct);
                return Ok(new { success = true, id, message = "IBT line saved successfully." });
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return StatusCode(499); }
            catch (Exception)
            {
                return StatusCode(500, new { success = false, message = "Unable to save IBT line." });
            }
        }

        // Delete a pending IBT line belonging to the logged-in user only.
        // Posted journals (Status != 0) cannot be deleted through this endpoint.
        [HttpDelete("pending-lines/{id:long}")]
        [CompanyOperation("DELETE", "ERPProcessIBT")]
        public async Task<IActionResult> DeletePendingLine(long id, CancellationToken ct)
        {
            if (!HasAccess) return Forbid();
            var username = CurrentUsername().Trim();
            if (username.Length == 0)
                return Unauthorized(new { success = false, message = "Unable to identify the logged-in username." });
            if (id <= 0)
                return BadRequest(new { success = false, message = "A valid pending journal line ID is required." });

            try
            {
                await using var cn = await OpenCompanyAsync(ct);
                var sql = @"DELETE FROM tbljournals
                    WHERE ID=@id AND Type='22' AND Status=0 AND UserID=@username
                    AND EXISTS (SELECT 1 FROM tbluserstores u WHERE LOWER(u.username)=LOWER(@username) AND u.store=tbljournals.Store)
                    AND EXISTS (SELECT 1 FROM tbluserstores u WHERE LOWER(u.username)=LOWER(@username) AND u.store=tbljournals.StoreTo)";
                var assigned = (HttpContext.Items[OperationalCompanySessions.ScopeItem] as CompanyScope)?.Stores.ToArray();
                if (assigned != null)
                {
                    if (assigned.Length == 0) return Forbid();
                    var keys = string.Join(",", assigned.Select((_, i) => "@allowed" + i));
                    sql += $" AND Store IN ({keys}) AND StoreTo IN ({keys})";
                }
                await using var cmd = new MySqlCommand(sql, cn);
                cmd.Parameters.AddWithValue("@id", id);
                cmd.Parameters.AddWithValue("@username", username);
                if (assigned != null) for (int i = 0; i < assigned.Length; i++) cmd.Parameters.AddWithValue("@allowed" + i, assigned[i]);
                var affected = await cmd.ExecuteNonQueryAsync(ct);
                if (affected == 0)
                    return NotFound(new { success = false, message = "Pending IBT line was not found, does not belong to your login, or has already been posted." });

                return Ok(new { success = true, id, message = "Pending IBT line deleted successfully." });
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return StatusCode(499); }
            catch (Exception)
            {
                return StatusCode(500, new { success = false, message = "Unable to delete pending IBT line." });
            }
        }

        private static void AddLineParameters(MySqlCommand cmd, SaveIbtLineRequest req, string username, int period, DateTime postingDate, decimal newQty, decimal value)
        {
            cmd.Parameters.AddWithValue("@period", period.ToString(CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("@date", postingDate);
            cmd.Parameters.AddWithValue("@account", req.ItemCode.Trim());
            cmd.Parameters.AddWithValue("@reference", req.Reference.Trim());
            cmd.Parameters.AddWithValue("@description", req.Description ?? "");
            cmd.Parameters.AddWithValue("@contra", req.ContraAccount ?? "");
            cmd.Parameters.AddWithValue("@qty", req.Quantity);
            cmd.Parameters.AddWithValue("@periodQty", req.PeriodQty);
            cmd.Parameters.AddWithValue("@unitCost", req.UnitCost);
            cmd.Parameters.AddWithValue("@newQty", newQty);
            cmd.Parameters.AddWithValue("@value", value);
            cmd.Parameters.AddWithValue("@store", req.StoreFrom);
            cmd.Parameters.AddWithValue("@storeTo", req.StoreTo);
            cmd.Parameters.AddWithValue("@username", username);
            cmd.Parameters.AddWithValue("@costIncrease", req.CostIncrease);
        }

        public sealed class PostIbtBatchRequest
        {
            public string StoreFrom { get; set; } = "";
            public string StoreTo { get; set; } = "";
            public List<long> LineIds { get; set; } = new();
            public decimal DeliveryFee { get; set; }
            public string BatchReference { get; set; } = "";
        }

        private sealed class PendingIbtRow
        {
            public long Id;
            public string ItemCode = "";
            public string Description = "";
            public string Reference = "";
            public DateTime Date;
            public int Period;
            public decimal Qty;
            public decimal UnitCost;
            public decimal Value;
        }

        private sealed class IbtGroupAccounts
        {
            public string Inventory = "";
            public string Ibt = "";
            public string IbtDelivery = "";
        }

        private static async Task<int> ExecuteIbtSql(MySqlConnection cn, MySqlTransaction tx, string sql, CancellationToken ct, params (string Name, object Value)[] parameters)
        {
            await using var cmd = new MySqlCommand(sql, cn, tx);
            foreach (var p in parameters) cmd.Parameters.AddWithValue(p.Name, p.Value ?? DBNull.Value);
            var affected = await cmd.ExecuteNonQueryAsync(ct);
            if (affected == 0) throw new InvalidOperationException("Required IBT posting row was not found or updated.");
            return affected;
        }

        private static async Task UpdateIbtLedgerBalance(MySqlConnection cn, MySqlTransaction tx, string account, string store, int period, decimal amount, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(account)) throw new InvalidOperationException($"A ledger account is not configured for store '{store}'.");
            var column = $"BalanceThis{period:D2}"; // period is validated to 1..13 before this method is called.
            if (account.Length >= 4 && !account.EndsWith("000", StringComparison.Ordinal))
            {
                var parent = account.Substring(0, 4) + "000";
                await ExecuteIbtSql(cn, tx, $"UPDATE tblledger SET `{column}`=COALESCE(`{column}`,0)+@amount WHERE Number=@account AND Store=@store", ct,
                    ("@amount", amount), ("@account", parent), ("@store", store));
            }
            await ExecuteIbtSql(cn, tx, $"UPDATE tblledger SET `{column}`=COALESCE(`{column}`,0)+@amount WHERE Number=@account AND Store=@store", ct,
                ("@amount", amount), ("@account", account), ("@store", store));
        }

        private static async Task InsertIbtLedgerTransaction(MySqlConnection cn, MySqlTransaction tx, string account, int period, DateTime date,
            string reference, decimal amount, string store, string description, string linkAccount, CancellationToken ct)
        {
            const string sql = @"INSERT INTO tblledgertrn
                (GDC,Acc,Per,Date,Type,Reference,Amount,Store,Tax,Description,LinkAcc,ProductCode,qty)
                VALUES ('G',@account,@period,@date,'420',@reference,@amount,@store,0,@description,@linkAccount,'',0);";
            await ExecuteIbtSql(cn, tx, sql, ct,
                ("@account", account), ("@period", period), ("@date", date), ("@reference", reference),
                ("@amount", amount), ("@store", store), ("@description", description ?? ""), ("@linkAccount", linkAccount ?? ""));
        }

        private static async Task<IbtGroupAccounts> GetIbtGroupAccounts(MySqlConnection cn, MySqlTransaction tx, string itemCode, string store, CancellationToken ct)
        {
            const string sql = @"SELECT g.inventory,g.ibt,g.ibt_delivery
                FROM tblmultistoretrn m
                INNER JOIN tblgroups g ON g.code=m.group_num AND g.store=m.store_code
                WHERE m.item_code=@itemCode AND m.store_code=@store LIMIT 1;";
            await using var cmd = new MySqlCommand(sql, cn, tx);
            cmd.Parameters.AddWithValue("@itemCode", itemCode);
            cmd.Parameters.AddWithValue("@store", store);
            await using var rd = await cmd.ExecuteReaderAsync(ct);
            if (!await rd.ReadAsync(ct)) throw new InvalidOperationException($"Item '{itemCode}' or its group account mapping was not found in store '{store}'.");
            return new IbtGroupAccounts
            {
                Inventory = Convert.ToString(rd["inventory"])?.Trim() ?? "",
                Ibt = Convert.ToString(rd["ibt"])?.Trim() ?? "",
                IbtDelivery = Convert.ToString(rd["ibt_delivery"])?.Trim() ?? ""
            };
        }

        // Posts all pending Type 22 journals for this user's selected store pair.
        // The browser supplies only the delivery fee; all GL accounts are resolved from tblgroups.
        [HttpPost("post-batch")]
        [CompanyOperation("POST", "ERPProcessIBT", MaxBodyBytes = 65536)]
        public Task<IActionResult> PostIbtBatch([FromBody] PostIbtBatchRequest req, CancellationToken ct)
        {
            return PostIbtBatchCore(req, ct);
        }

        private async Task<IActionResult> PostIbtBatchCore(PostIbtBatchRequest req, CancellationToken ct)
        {
            if (!HasAccess) return Forbid();
            var username = CurrentUsername().Trim();
            if (username.Length == 0) return Unauthorized(new { success = false, message = "Unable to identify the logged-in username." });
            if (req == null || string.IsNullOrWhiteSpace(req.StoreFrom) || string.IsNullOrWhiteSpace(req.StoreTo) || req.StoreFrom == req.StoreTo)
                return BadRequest(new { success = false, message = "Select different Store From and Store To stores." });
            if (req.DeliveryFee < 0) return BadRequest(new { success = false, message = "Delivery fee cannot be negative." });

            if (!StoresAllowed(req.StoreFrom, req.StoreTo)) return Forbid();
            try
            {
                await using var cn = await OpenCompanyAsync(ct);
                await using var tx = await cn.BeginTransactionAsync(ct);

                // Verify both stores are assigned to the authenticated user.
                await using (var access = new MySqlCommand(@"SELECT COUNT(DISTINCT store) FROM tbluserstores
                    WHERE LOWER(username)=LOWER(@username) AND store IN (@storeFrom,@storeTo)", cn, tx))
                {
                    access.Parameters.AddWithValue("@username", username);
                    access.Parameters.AddWithValue("@storeFrom", req.StoreFrom.Trim());
                    access.Parameters.AddWithValue("@storeTo", req.StoreTo.Trim());
                    if (Convert.ToInt32(await access.ExecuteScalarAsync(ct)) != 2)
                    {
                        await tx.RollbackAsync(ct);
                        return Forbid();
                    }
                }

                var pending = new List<PendingIbtRow>();
                const string pendingSql = @"SELECT ID,Account,Description,Reference,Date,Period,QtyIn,UnitCost,Value
                    FROM tbljournals WHERE Type='22' AND Status=0 AND Store=@storeFrom AND StoreTo=@storeTo
                    AND LOWER(UserID)=LOWER(@username) ORDER BY ID FOR UPDATE;";
                await using (var cmd = new MySqlCommand(pendingSql, cn, tx))
                {
                    cmd.Parameters.AddWithValue("@storeFrom", req.StoreFrom.Trim());
                    cmd.Parameters.AddWithValue("@storeTo", req.StoreTo.Trim());
                    cmd.Parameters.AddWithValue("@username", username);
                    await using var rd = await cmd.ExecuteReaderAsync(ct);
                    while (await rd.ReadAsync(ct))
                    {
                        var periodText = Convert.ToString(rd["Period"]) ?? "";
                        if (!int.TryParse(periodText, out var p) || p < 1 || p > 13)
                            throw new InvalidOperationException($"Pending IBT journal {rd["ID"]} has an invalid period '{periodText}'.");
                        pending.Add(new PendingIbtRow
                        {
                            Id = Convert.ToInt64(rd["ID"]),
                            ItemCode = Convert.ToString(rd["Account"]) ?? "",
                            Description = Convert.ToString(rd["Description"]) ?? "",
                            Reference = Convert.ToString(rd["Reference"]) ?? "",
                            Date = Convert.ToDateTime(rd["Date"]).Date,
                            Period = p,
                            Qty = Convert.ToDecimal(rd["QtyIn"]),
                            UnitCost = Convert.ToDecimal(rd["UnitCost"]),
                            Value = Convert.ToDecimal(rd["Value"])
                        });
                    }
                }
                if (pending.Count == 0)
                {
                    await tx.RollbackAsync(ct);
                    return BadRequest(new { success = false, message = "There are no pending IBT lines to post for the selected stores." });
                }
                if (HttpContext.Items[OperationalCompanySessions.ScopeItem] is CompanyScope &&
                    (req.LineIds == null || req.LineIds.Count != pending.Count || !req.LineIds.ToHashSet().SetEquals(pending.Select(x => x.Id))))
                    return Conflict(new { success = false, message = "Pending batch changed. Reload before posting." });
                if (pending.Any(x => x.Qty <= 0 || string.IsNullOrWhiteSpace(x.ItemCode)))
                    throw new InvalidOperationException("One or more pending IBT lines has an invalid item or quantity.");
                if (pending.Select(x => x.Period).Distinct().Count() != 1 || pending.Select(x => x.Date).Distinct().Count() != 1)
                    throw new InvalidOperationException("All pending lines in an IBT batch must have the same financial period and posting date.");

                int period = pending[0].Period;
                DateTime postingDate = pending[0].Date;
                await using (var periodCheck = new MySqlCommand($"SELECT COUNT(*) FROM tblledgerparameters WHERE @date BETWEEN DATE(PeriodStart{period:D2}This) AND DATE(PeriodEnd{period:D2}This)", cn, tx))
                {
                    periodCheck.Parameters.AddWithValue("@date", postingDate);
                    if (Convert.ToInt32(await periodCheck.ExecuteScalarAsync(ct)) != 1)
                        throw new InvalidOperationException("Posting date is outside the selected financial period.");
                }
                decimal totalValue = pending.Sum(x => x.Value);
                if (totalValue <= 0) throw new InvalidOperationException("The IBT batch value must be greater than zero.");

                // Allocate the entered batch delivery fee proportionally by each line's transfer value.
                decimal allocatedSoFar = 0m;
                var deliveryById = new Dictionary<long, decimal>();
                for (int i = 0; i < pending.Count; i++)
                {
                    var row = pending[i];
                    decimal allocated = i == pending.Count - 1
                        ? req.DeliveryFee - allocatedSoFar
                        : Math.Round(req.DeliveryFee * row.Value / totalValue, 2, MidpointRounding.AwayFromZero);
                    allocatedSoFar += allocated;
                    deliveryById[row.Id] = allocated;
                }

                // Lock and reserve the next IBT document number.
                int batchNumber;
                await using (var numberCmd = new MySqlCommand("SELECT number FROM tblibtnumbers ORDER BY number DESC LIMIT 1 FOR UPDATE", cn, tx))
                {
                    var value = await numberCmd.ExecuteScalarAsync(ct);
                    batchNumber = value == null || value == DBNull.Value ? 0 : Convert.ToInt32(value);
                }
                if (batchNumber <= 0) throw new InvalidOperationException("Invalid IBT number configuration in tblibtnumbers.");

                decimal totalDelivery = req.DeliveryFee;
                var firstDescription = string.IsNullOrWhiteSpace(req.BatchReference) ? "Inter Branch Transfer" : req.BatchReference.Trim();
                var ledgerBatches = new Dictionary<string, (string Account, string Store, string Description, string LinkAccount, decimal Amount)>();
                void AddLedgerBatch(string account, string store, string description, string linkAccount, decimal amount)
                {
                    var key = string.Join("|", account, store, description, linkAccount);
                    if (ledgerBatches.TryGetValue(key, out var existing))
                        ledgerBatches[key] = (existing.Account, existing.Store, existing.Description, existing.LinkAccount, existing.Amount + amount);
                    else
                        ledgerBatches[key] = (account, store, description, linkAccount, amount);
                }

                foreach (var row in pending)
                {
                    await using (var stock = new MySqlCommand(@"SELECT ((COALESCE(qty_buy_last,0) + COALESCE(qty_adjust_last,0) + COALESCE(opening_qty,0) + COALESCE(qty_buy_this_01,0) + COALESCE(qty_buy_this_02,0) + COALESCE(qty_buy_this_03,0) + COALESCE(qty_buy_this_04,0) + COALESCE(qty_buy_this_05,0) + COALESCE(qty_buy_this_06,0) + COALESCE(qty_buy_this_07,0) + COALESCE(qty_buy_this_08,0) + COALESCE(qty_buy_this_09,0) + COALESCE(qty_buy_this_10,0) + COALESCE(qty_buy_this_11,0) + COALESCE(qty_buy_this_12,0) + COALESCE(qty_buy_this_13,0) + COALESCE(qty_adjust_this_01,0) + COALESCE(qty_adjust_this_02,0) + COALESCE(qty_adjust_this_03,0) + COALESCE(qty_adjust_this_04,0) + COALESCE(qty_adjust_this_05,0) + COALESCE(qty_adjust_this_06,0) + COALESCE(qty_adjust_this_07,0) + COALESCE(qty_adjust_this_08,0) + COALESCE(qty_adjust_this_09,0) + COALESCE(qty_adjust_this_10,0) + COALESCE(qty_adjust_this_11,0) + COALESCE(qty_adjust_this_12,0) + COALESCE(qty_adjust_this_13,0)) - (COALESCE(qty_sell_this_01,0) + COALESCE(qty_sell_this_02,0) + COALESCE(qty_sell_this_03,0) + COALESCE(qty_sell_this_04,0) + COALESCE(qty_sell_this_05,0) + COALESCE(qty_sell_this_06,0) + COALESCE(qty_sell_this_07,0) + COALESCE(qty_sell_this_08,0) + COALESCE(qty_sell_this_09,0) + COALESCE(qty_sell_this_10,0) + COALESCE(qty_sell_this_11,0) + COALESCE(qty_sell_this_12,0) + COALESCE(qty_sell_this_13,0) + COALESCE(qty_sell_last,0))) FROM tblmultistoretrn WHERE item_code=@item AND store_code=@store FOR UPDATE", cn, tx))
                    {
                        stock.Parameters.AddWithValue("@item", row.ItemCode);
                        stock.Parameters.AddWithValue("@store", req.StoreFrom.Trim());
                        var available = await stock.ExecuteScalarAsync(ct);
                        if (available == null || available == DBNull.Value || Convert.ToDecimal(available) < row.Qty)
                            throw new InvalidOperationException($"Insufficient stock for {row.ItemCode}.");
                    }
                    // Validate the saved transfer cost against the locked source stock record.
                    // A stale or altered cost must be refreshed before posting.
                    await using (var costCheck = new MySqlCommand($"SELECT COALESCE(cost_this_{period:D2},0) FROM tblmultistoretrn WHERE item_code=@item AND store_code=@store FOR UPDATE", cn, tx))
                    {
                        costCheck.Parameters.AddWithValue("@item", row.ItemCode);
                        costCheck.Parameters.AddWithValue("@store", req.StoreFrom.Trim());
                        var sourceCost = await costCheck.ExecuteScalarAsync(ct);
                        if (sourceCost == null || sourceCost == DBNull.Value ||
                            row.UnitCost < 0 || row.Value < 0 ||
                            row.UnitCost != Convert.ToDecimal(sourceCost) ||
                            Math.Round(row.Value, 2, MidpointRounding.AwayFromZero) != Math.Round(row.Qty * row.UnitCost, 2, MidpointRounding.AwayFromZero))
                        {
                            await tx.RollbackAsync(ct);
                            return Conflict(new { success = false, message = $"Transfer cost for '{row.ItemCode}' is invalid or has changed. Refresh the item cost and save the line before posting." });
                        }
                    }
                    var fromAccounts = await GetIbtGroupAccounts(cn, tx, row.ItemCode, req.StoreFrom.Trim(), ct);
                    var toAccounts = await GetIbtGroupAccounts(cn, tx, row.ItemCode, req.StoreTo.Trim(), ct);
                    if (string.IsNullOrWhiteSpace(fromAccounts.Inventory) || string.IsNullOrWhiteSpace(toAccounts.Inventory) ||
                        string.IsNullOrWhiteSpace(fromAccounts.Ibt) || string.IsNullOrWhiteSpace(toAccounts.Ibt) ||
                        string.IsNullOrWhiteSpace(fromAccounts.IbtDelivery))
                        throw new InvalidOperationException($"Missing inventory, IBT or IBT delivery account mapping for item '{row.ItemCode}'. Check tblgroups for both stores.");

                    decimal lineDelivery = deliveryById[row.Id];
                    decimal unitDelivery = row.Qty == 0 ? 0 : lineDelivery / row.Qty;
                    decimal landedUnitCost = row.UnitCost + unitDelivery;
                    decimal landedValue = row.Value + lineDelivery;

                    await ExecuteIbtSql(cn, tx, @"INSERT INTO tblsaleslines
                        (doc_number,item_code,description,quantity,sale_date,cost_price,doc_type,store)
                        VALUES (@reference,@item,@description,@qty,@date,@cost,21,@store)", ct,
                        ("@reference", row.Reference), ("@item", row.ItemCode), ("@description", row.Description),
                        ("@qty", -row.Qty), ("@date", row.Date), ("@cost", row.UnitCost), ("@store", req.StoreFrom.Trim()));

                    await ExecuteIbtSql(cn, tx, @"INSERT INTO tblsaleslines
                        (doc_number,item_code,description,quantity,sale_date,cost_price,doc_type,store)
                        VALUES (@reference,@item,@description,@qty,@date,@cost,21,@store)", ct,
                        ("@reference", row.Reference), ("@item", row.ItemCode), ("@description", row.Description),
                        ("@qty", row.Qty), ("@date", row.Date), ("@cost", landedUnitCost), ("@store", req.StoreTo.Trim()));

                    await ExecuteIbtSql(cn, tx, @"INSERT INTO tblibt
                        (ItemCode,Qty,StoreFrom,StoreTo,Ref,UserID,Date,Type,Cost,doc_num)
                        VALUES (@item,@qty,@fromStore,@toStore,@reference,@username,@date,3,@cost,@batch)", ct,
                        ("@item", row.ItemCode), ("@qty", row.Qty), ("@fromStore", req.StoreFrom.Trim()),
                        ("@toStore", req.StoreTo.Trim()), ("@reference", row.Reference), ("@username", username),
                        ("@date", row.Date), ("@cost", row.Value), ("@batch", batchNumber));

                    await UpdateIbtLedgerBalance(cn, tx, fromAccounts.Inventory, req.StoreFrom.Trim(), period, -row.Value, ct);
                    await UpdateIbtLedgerBalance(cn, tx, toAccounts.Inventory, req.StoreTo.Trim(), period, landedValue, ct);
                    await UpdateIbtLedgerBalance(cn, tx, fromAccounts.Ibt, req.StoreFrom.Trim(), period, landedValue, ct);
                    await UpdateIbtLedgerBalance(cn, tx, toAccounts.Ibt, req.StoreTo.Trim(), period, -landedValue, ct);
                    if (lineDelivery != 0)
                        await UpdateIbtLedgerBalance(cn, tx, fromAccounts.IbtDelivery, req.StoreFrom.Trim(), period, -lineDelivery, ct);

                    // Aggregate the GL transaction journal by account; different item groups can map to different accounts.
                    AddLedgerBatch(fromAccounts.Inventory, req.StoreFrom.Trim(), firstDescription, fromAccounts.Ibt, -row.Value);
                    AddLedgerBatch(fromAccounts.Ibt, req.StoreFrom.Trim(), firstDescription, fromAccounts.Inventory, landedValue);
                    AddLedgerBatch(toAccounts.Inventory, req.StoreTo.Trim(), firstDescription, toAccounts.Ibt, landedValue);
                    AddLedgerBatch(toAccounts.Ibt, req.StoreTo.Trim(), firstDescription, toAccounts.Inventory, -landedValue);
                    if (lineDelivery != 0)
                        AddLedgerBatch(fromAccounts.IbtDelivery, req.StoreFrom.Trim(), "IBT Delivery Fee", fromAccounts.Ibt, -lineDelivery);

                    string periodColumn = $"qty_adjust_this_{period:D2}";
                    await ExecuteIbtSql(cn, tx, $@"UPDATE tblmultistoretrn SET status=0, `{periodColumn}`=COALESCE(`{periodColumn}`,0)-@qty,
                        t1=0,t2=0,t3=0,t4=0,t5=0,t6=0,t7=0,t8=0,t9=0,t10=0
                        WHERE item_code=@item AND store_code=@store", ct,
                        ("@qty", row.Qty), ("@item", row.ItemCode), ("@store", req.StoreFrom.Trim()));

                    await ExecuteIbtSql(cn, tx, $@"UPDATE tblmultistoretrn SET status=0,last_purchase_date=@date,
                        last_purchase_amnt=@landedCost,cost_this_13=@landedCost,`cost_this_{period:D2}`=@landedCost,
                        `{periodColumn}`=COALESCE(`{periodColumn}`,0)+@qty,
                        t1=0,t2=0,t3=0,t4=0,t5=0,t6=0,t7=0,t8=0,t9=0,t10=0
                        WHERE item_code=@item AND store_code=@store", ct,
                        ("@date", row.Date), ("@landedCost", landedUnitCost), ("@qty", row.Qty),
                        ("@item", row.ItemCode), ("@store", req.StoreTo.Trim()));

                    await ExecuteIbtSql(cn, tx, "UPDATE tbljournals SET Status=1 WHERE ID=@id AND Type='22' AND Status=0 AND LOWER(UserID)=LOWER(@username)", ct,
                        ("@id", row.Id), ("@username", username));
                }

                string ledgerReference = "IBT#" + postingDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                foreach (var entry in ledgerBatches.Values.Where(x => x.Amount != 0))
                    await InsertIbtLedgerTransaction(cn, tx, entry.Account, period, postingDate, ledgerReference, entry.Amount,
                        entry.Store, entry.Description, entry.LinkAccount, ct);

                await ExecuteIbtSql(cn, tx, "UPDATE tblibtnumbers SET number=number+1", ct);
                await LegendSystems.API.Services.AuditTrailService.RecordOperationAsync(cn, tx, HttpContext,
                    req.StoreFrom.Trim(), ledgerReference, "Inventory", "Posted", "Stock transfer", "Stock transfer sent", ct);
                await LegendSystems.API.Services.AuditTrailService.RecordOperationAsync(cn, tx, HttpContext,
                    req.StoreTo.Trim(), ledgerReference, "Inventory", "Posted", "Stock transfer", "Stock transfer received", ct);
                await tx.CommitAsync(ct);
                return Ok(new
                {
                    success = true,
                    message = "IBT batch posted successfully.",
                    batchNumber,
                    lineCount = pending.Count,
                    totalValue,
                    deliveryFee = totalDelivery,
                    landedValue = totalValue + totalDelivery
                });
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return StatusCode(499); }
            catch (Exception)
            {
                return StatusCode(500, new
                {
                    success = false,
                    message = "IBT posting failed. No changes were committed."
                });
            }
        }

    }
}
