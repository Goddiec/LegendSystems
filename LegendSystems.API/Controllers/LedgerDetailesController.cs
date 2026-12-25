using LegendSystems.API.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;
using System.Globalization;

namespace LegendSystems.API.Controllers
{
    [ApiController]
    [Route("api/ledger-details")]
    [Authorize]
    public sealed class LedgerDetailesController : ControllerBase
    {
        private readonly ILogger<LedgerDetailesController> _logger;

        public LedgerDetailesController(ILogger<LedgerDetailesController> logger)
        {
            _logger = logger;
        }

        private CompanyScope? Scope => HttpContext.Items[OperationalCompanySessions.ScopeItem] as CompanyScope;
        private bool HasAccess => Scope is { } scope &&
            scope.Permissions.TryGetValue("ERPEditGL", out var permission) && permission == 1;
        private bool AllowsStore(string store) => Scope is { } scope &&
            scope.Stores.Contains(store, StringComparer.Ordinal);

        private Task<MySqlConnection> OpenConnectionAsync(CancellationToken ct) =>
            CompanyOperationalConnection.OpenAsync(HttpContext,
                () => throw new InvalidOperationException("A validated company scope is required."), ct);

        private void LogError(string operation, Exception ex)
        {
            _logger.LogError(ex, "[LEDGER API] {Operation} failed. TraceId={TraceId}", operation, HttpContext.TraceIdentifier);
            Console.WriteLine($"========== [LEDGER API] {operation} FAILED | TraceId={HttpContext.TraceIdentifier} ==========");
            Console.WriteLine(ex);
            Console.WriteLine("================================================================================");
        }

        private static string NormalizeStore(string? store)
        {
            var value = (store ?? string.Empty).Trim();
            // The UI may send either 001 or the display text "001 - BitDenver".
            if (value.Length >= 3) value = value.Substring(0, 3);
            if (value.Length != 3 || !value.All(char.IsLetterOrDigit))
                throw new ArgumentException("Invalid store. Select a valid store before saving.");
            return value.ToUpperInvariant();
        }

        private static string BuildNumber(LedgerSaveRequest request)
        {
            var main = (request.MainAccount ?? string.Empty).Trim().ToUpperInvariant();
            var sub = (request.SubAccount ?? string.Empty).Trim().ToUpperInvariant();

            if (main.Length != 4 || sub.Length != 3 ||
                !main.All(char.IsLetterOrDigit) || !sub.All(char.IsLetterOrDigit))
                throw new ArgumentException("Main Account No. must contain exactly 4 letters/numbers and Sub Account No. exactly 3 letters/numbers.");

            var number = string.Concat(main, sub);
            if (number.Length != 7)
                throw new ArgumentException("The combined ledger account number must contain exactly 7 characters.");

            if (!string.IsNullOrWhiteSpace(request.Number) &&
                !string.Equals(request.Number.Trim(), number, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("The supplied Number does not match Main Account No. + Sub Account No.");

            return number;
        }

        private static object DbValue(string? value) =>
            string.IsNullOrWhiteSpace(value) ? DBNull.Value : value.Trim().ToUpperInvariant();

        private static bool IsValidBudgetColumn(string? column)
        {
            if (string.IsNullOrWhiteSpace(column)) return false;
            foreach (var prefix in new[] { "BudgetThis", "BudgetLast", "BudgetNext" })
            {
                if (!column.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                var suffix = column.Substring(prefix.Length);
                return suffix.Length == 2 && int.TryParse(suffix, NumberStyles.None,
                    CultureInfo.InvariantCulture, out var month) && month >= 1 && month <= 13;
            }
            return false;
        }

        private static async Task<List<Dictionary<string, object?>>> ReadRowsAsync(
            MySqlConnection cn, string sql, CancellationToken ct)
        {
            var rows = new List<Dictionary<string, object?>>();
            await using var cmd = new MySqlCommand(sql, cn);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                for (var i = 0; i < reader.FieldCount; i++)
                    row[reader.GetName(i)] = await reader.IsDBNullAsync(i, ct) ? null : reader.GetValue(i);
                rows.Add(row);
            }
            return rows;
        }

        private static void AddMasterParameters(MySqlCommand cmd, LedgerSaveRequest request, string number, string store)
        {
            cmd.Parameters.Add("@Number", MySqlDbType.VarChar, 7).Value = number;
            cmd.Parameters.Add("@Description", MySqlDbType.VarChar, 500).Value = (request.Description ?? string.Empty).Trim().ToUpperInvariant();
            cmd.Parameters.Add("@Category", MySqlDbType.VarChar, 10).Value = DbValue(request.Category);
            cmd.Parameters.Add("@SubCategory", MySqlDbType.VarChar, 10).Value = DbValue(request.SubCategory);
            cmd.Parameters.Add("@LastCategory", MySqlDbType.VarChar, 10).Value = DbValue(request.LastCategory);
            cmd.Parameters.Add("@DefaultTax", MySqlDbType.VarChar, 10).Value = DbValue(request.DefaultTax);
            cmd.Parameters.Add("@TaxType", MySqlDbType.VarChar, 10).Value = DbValue(request.TaxType ?? request.DefaultTax);
            cmd.Parameters.Add("@Store", MySqlDbType.VarChar, 3).Value = store;
            cmd.Parameters.Add("@Blocked", MySqlDbType.Int32).Value = request.Blocked ? 1 : 0;
            cmd.Parameters.Add("@SendToStore", MySqlDbType.Int32).Value = request.SendToStore ? 1 : 0;
            cmd.Parameters.Add("@Status", MySqlDbType.Int32).Value = request.Status;
        }

        private static void AddBudgetParameters(MySqlCommand cmd, LedgerSaveRequest request,
            List<string>? insertColumns = null, List<string>? insertValues = null, List<string>? updateSets = null)
        {
            if (request.Budgets == null) return;
            foreach (var pair in request.Budgets)
            {
                if (!IsValidBudgetColumn(pair.Key)) continue;
                var column = pair.Key;
                if (insertColumns != null && insertValues != null)
                {
                    insertColumns.Add($"`{column}`");
                    insertValues.Add($"@{column}");
                }
                if (updateSets != null) updateSets.Add($"`{column}`=@{column}");
                cmd.Parameters.Add($"@{column}", MySqlDbType.Decimal).Value = pair.Value;
            }
        }

        [AllowAnonymous]
        [HttpGet("ping")]
        public IActionResult Ping()
        {
            _logger.LogInformation("[LEDGER API] Ping reached. TraceId={TraceId}", HttpContext.TraceIdentifier);
            return Ok(new { success = true, controller = nameof(LedgerDetailesController), route = "/api/ledger-details", traceId = HttpContext.TraceIdentifier });
        }

        // GET /api/ledger-details/list?storeCode=001&search=
        [HttpGet("list")]
        [CompanyOperation("GET", "ERPEditGL", "storeCode", "search")]
        public async Task<IActionResult> GetList([FromQuery] string? storeCode = null,
            [FromQuery] string? search = null, CancellationToken ct = default)
        {
            if (!HasAccess) return Forbid();
            try
            {
                var store = string.IsNullOrWhiteSpace(storeCode) ? string.Empty : NormalizeStore(storeCode);
                if (store.Length != 0 && !AllowsStore(store)) return Forbid();
                var sql = $@"
SELECT l.ID, l.Number, l.Description, l.Category,
       CONCAT(l.Category, ' - ', COALESCE(e.Description,'')) AS CategoryName,
       l.SubCategory, l.LastCategory, l.DefaultTax, l.TaxType, l.Store,
       l.Blocked, l.SendToStore, l.Status
FROM tblledger l
LEFT JOIN tblentrytype e ON l.Category=e.Code
WHERE (@Store='' OR l.Store=@Store){CompanyAssignedStores.Filter(Scope, "l.Store")}
  AND (@Search='' OR l.Number LIKE @Like OR l.Description LIKE @Like)
ORDER BY l.Number, l.ID
LIMIT 5000;";
                await using var cn = await OpenConnectionAsync(ct);
                await using var cmd = new MySqlCommand(sql, cn);
                cmd.Parameters.AddWithValue("@Store", store);
                CompanyAssignedStores.Bind(cmd, Scope);
                cmd.Parameters.AddWithValue("@Search", (search ?? string.Empty).Trim());
                cmd.Parameters.AddWithValue("@Like", "%" + (search ?? string.Empty).Trim() + "%");
                var rows = new List<Dictionary<string, object?>>();
                await using var reader = await cmd.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                {
                    var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                    for (var i = 0; i < reader.FieldCount; i++)
                        row[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i);
                    rows.Add(row);
                }
                _logger.LogInformation("[LEDGER API] List loaded {Count} accounts. Store={Store}, Search={Search}", rows.Count, store, search);
                return Ok(new { success = true, data = rows, count = rows.Count });
            }
            catch (Exception ex) { LogError("List", ex); return StatusCode(500, new { success = false, message = "Unable to complete ledger operation.", traceId = HttpContext.TraceIdentifier }); }
        }

        // GET /api/ledger-details/details?number=1000011&store=001
        [HttpGet("details")]
        [CompanyOperation("GET", "ERPEditGL", "id", "number", "store")]
        public async Task<IActionResult> GetDetails([FromQuery] int? id = null, [FromQuery] string? number = null, [FromQuery] string? store = null, CancellationToken ct = default)
        {
            if (!HasAccess) return Forbid();
            try
            {
                // Backward compatible with the existing page's details?id=... call.
                // New callers can use the composite key: details?number=1000011&store=001.
                var scope = Scope;
                var byScopedId = id is > 0 && string.IsNullOrWhiteSpace(number);
                if (!string.IsNullOrWhiteSpace(store))
                {
                    store = NormalizeStore(store);
                    if (!AllowsStore(store)) return Forbid();
                }
                number = (number ?? string.Empty).Trim().ToUpperInvariant();
                if (!byScopedId)
                {
                    store = NormalizeStore(store);
                    if (!AllowsStore(store)) return Forbid();
                    if (number.Length != 7)
                        return BadRequest(new { success = false, message = "A 7-character account Number is required." });
                }

                var where = byScopedId ? "l.ID=@ID" : "l.Number=@Number AND l.Store=@Store";
                if (byScopedId && !string.IsNullOrWhiteSpace(store)) where += " AND l.Store=@Store";
                var assignedStores = CompanyAssignedStores.Filter(scope, "l.Store");
                var sql = $@"
SELECT l.*,
       CONCAT(l.Category, ' - ', COALESCE(e.Description,'')) AS CategoryName,
       CONCAT(l.DefaultTax, ' - ', COALESCE(t.tax_description,'')) AS TaxTypeName,
       CONCAT(l.SubCategory, ' - ', COALESCE(sc.description,'')) AS SubCategoryName,
       CONCAT(l.LastCategory, ' - ', COALESCE(lc.description,'')) AS LastCategoryName
FROM tblledger l
LEFT JOIN tblentrytype e ON l.Category=e.Code
LEFT JOIN tbltaxtypes t ON l.DefaultTax=t.tax_code
LEFT JOIN tblentrytypecat sc ON l.SubCategory=sc.code AND l.Category=sc.entry_code
LEFT JOIN tblentrytypesub lc ON l.LastCategory=lc.code AND l.Category=lc.entry_code AND l.SubCategory=lc.cat_code
WHERE {where}{assignedStores}
LIMIT 1;";
                await using var cn = await OpenConnectionAsync(ct);
                await using var cmd = new MySqlCommand(sql, cn);
                if (byScopedId) cmd.Parameters.AddWithValue("@ID", id);
                else cmd.Parameters.AddWithValue("@Number", number);
                if (!string.IsNullOrWhiteSpace(store)) cmd.Parameters.AddWithValue("@Store", store.Trim());
                CompanyAssignedStores.Bind(cmd, scope);
                await using var reader = await cmd.ExecuteReaderAsync(ct);
                if (!await reader.ReadAsync(ct)) return NotFound(new { success = false, message = "Ledger account was not found for the supplied Number and Store." });
                var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                for (var i = 0; i < reader.FieldCount; i++)
                    row[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i);
                return Ok(new { success = true, data = row });
            }
            catch (ArgumentException ex) { return BadRequest(new { success = false, message = ex.Message }); }
            catch (Exception ex) { LogError("Details", ex); return StatusCode(500, new { success = false, message = "Unable to complete ledger operation.", traceId = HttpContext.TraceIdentifier }); }
        }

        [HttpGet("lookups")]
        [CompanyOperation("GET", "ERPEditGL")]
        public async Task<IActionResult> GetLookups(CancellationToken ct = default)
        {
            if (!HasAccess) return Forbid();
            try
            {
                await using var cn = await OpenConnectionAsync(ct);
                var categories = await ReadRowsAsync(cn, "SELECT Code AS code, Description AS description FROM tblentrytype ORDER BY Description", ct);
                var subCategories = await ReadRowsAsync(cn, "SELECT code, entry_code, description FROM tblentrytypecat ORDER BY description", ct);
                var lastCategories = await ReadRowsAsync(cn, "SELECT code, entry_code, cat_code, description FROM tblentrytypesub ORDER BY description", ct);
                var taxes = await ReadRowsAsync(cn, "SELECT tax_code AS code, tax_description AS description, tax_value AS value FROM tbltaxtypes ORDER BY tax_description", ct);
                return Ok(new { success = true, categories, subCategories, lastCategories, taxes });
            }
            catch (Exception ex) { LogError("Lookups", ex); return StatusCode(500, new { success = false, message = "Unable to complete ledger operation.", traceId = HttpContext.TraceIdentifier }); }
        }

        // Uses the store master table used by BackOffice: code + alias/description.
        [HttpGet("stores")]
        [CompanyOperation("GET", "ERPEditGL")]
        public async Task<IActionResult> GetStores(CancellationToken ct = default)
        {
            if (!HasAccess) return Forbid();
            try
            {
                const string sql = @"
SELECT code, COALESCE(NULLIF(alias,''), description) AS displayName, description
FROM tblmultistore
ORDER BY code;";
                await using var cn = await OpenConnectionAsync(ct);
                var stores = (await ReadRowsAsync(cn, sql, ct))
                    .Where(row => AllowsStore(Convert.ToString(row["code"]) ?? "")).ToList();
                return Ok(new { success = true, data = stores });
            }
            catch (Exception ex) { LogError("Stores", ex); return StatusCode(500, new { success = false, message = "Unable to complete ledger operation.", traceId = HttpContext.TraceIdentifier }); }
        }

        public sealed class LedgerSaveRequest
        {
            public string? MainAccount { get; set; }
            public string? SubAccount { get; set; }
            public string? Number { get; set; }
            public string? Description { get; set; }
            public string? Store { get; set; }
            public string? Category { get; set; }
            public string? SubCategory { get; set; }
            public string? LastCategory { get; set; }
            public string? DefaultTax { get; set; }
            public string? TaxType { get; set; }
            public bool Blocked { get; set; }
            public bool SendToStore { get; set; }
            public int Status { get; set; }
            public Dictionary<string, decimal>? Budgets { get; set; }
        }

        // POST /api/ledger-details/create
        [HttpPost("create")]
        [CompanyOperation("POST", "ERPEditGL", MaxBodyBytes = 65536)]
        public async Task<IActionResult> Create([FromBody] LedgerSaveRequest request, CancellationToken ct = default)
        {
            if (!HasAccess) return Forbid();
            string number = string.Empty;
            string store = string.Empty;
            try
            {
                if (request == null) return BadRequest(new { success = false, message = "Request body is required." });
                number = BuildNumber(request);
                store = NormalizeStore(request.Store);
                if (!AllowsStore(store)) return Forbid();
                if (string.IsNullOrWhiteSpace(request.Description)) return BadRequest(new { success = false, message = "Account description is required." });

                _logger.LogInformation("[LEDGER API] CREATE started. Number={Number}, Store={Store}, TraceId={TraceId}", number, store, HttpContext.TraceIdentifier);
                await using var cn = await OpenConnectionAsync(ct);
                await using var tx = await cn.BeginTransactionAsync(ct);

                const string duplicateSql = "SELECT COUNT(*) FROM tblledger WHERE Number=@Number AND Store=@Store";
                await using (var check = new MySqlCommand(duplicateSql, cn, tx))
                {
                    check.Parameters.AddWithValue("@Number", number);
                    check.Parameters.AddWithValue("@Store", store);
                    if (Convert.ToInt32(await check.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture) > 0)
                        return Conflict(new { success = false, message = "This account number already exists in the selected store." });
                }

                var columns = new List<string> { "`Number`", "`Description`", "`Category`", "`SubCategory`", "`LastCategory`", "`DefaultTax`", "`TaxType`", "`Store`", "`Blocked`", "`SendToStore`", "`Status`" };
                var values = new List<string> { "@Number", "@Description", "@Category", "@SubCategory", "@LastCategory", "@DefaultTax", "@TaxType", "@Store", "@Blocked", "@SendToStore", "@Status" };
                await using var cmd = new MySqlCommand { Connection = cn, Transaction = tx };
                AddMasterParameters(cmd, request, number, store);
                AddBudgetParameters(cmd, request, columns, values);
                cmd.CommandText = $"INSERT INTO tblledger ({string.Join(",", columns)}) VALUES ({string.Join(",", values)}); SELECT LAST_INSERT_ID();";
                var idObject = await cmd.ExecuteScalarAsync(ct);
                var newId = Convert.ToInt32(idObject, CultureInfo.InvariantCulture);
                await tx.CommitAsync(ct);

                _logger.LogInformation("[LEDGER API] CREATE successful. ID={ID}, Number={Number}, Store={Store}", newId, number, store);
                return Ok(new { success = true, id = newId, number, store, message = "Ledger account created." });
            }
            catch (ArgumentException ex) { return BadRequest(new { success = false, message = ex.Message }); }
            catch (MySqlException ex) { LogError($"Create Number={number}, Store={store}", ex); return StatusCode(500, new { success = false, message = "Unable to complete ledger operation.", traceId = HttpContext.TraceIdentifier }); }
            catch (Exception ex) { LogError($"Create Number={number}, Store={store}", ex); return StatusCode(500, new { success = false, message = "Unable to complete ledger operation.", traceId = HttpContext.TraceIdentifier }); }
        }


        // PUT /api/ledger-details/update
        // Record is identified by Number + Store, NOT ID.
        [HttpPut("update")]
        [CompanyOperation("PUT", "ERPEditGL", MaxBodyBytes = 65536)]
        public async Task<IActionResult> Update(
            [FromBody] LedgerSaveRequest request,
            CancellationToken ct = default)
        {
            if (!HasAccess) return Forbid();
            string number = string.Empty;
            string store = string.Empty;

            try
            {
                if (request == null)
                {
                    return BadRequest(new
                    {
                        success = false,
                        message = "Request body is required."
                    });
                }

                // Use the actual Number supplied by the frontend.
                number = (request.Number ?? string.Empty)
                    .Trim()
                    .ToUpperInvariant();

                store = NormalizeStore(request.Store);
                if (!AllowsStore(store)) return Forbid();

                if (string.IsNullOrWhiteSpace(number))
                {
                    return BadRequest(new
                    {
                        success = false,
                        message = "Ledger account number is required."
                    });
                }

                // Main Account + Sub Account must agree with Number when supplied.
                if (!string.IsNullOrWhiteSpace(request.MainAccount) &&
                    !string.IsNullOrWhiteSpace(request.SubAccount))
                {
                    string calculatedNumber = BuildNumber(request);

                    if (!string.Equals(number, calculatedNumber,
                        StringComparison.OrdinalIgnoreCase))
                    {
                        return BadRequest(new
                        {
                            success = false,
                            message = "The supplied ledger number does not match Main Account and Sub Account."
                        });
                    }
                }

                if (string.IsNullOrWhiteSpace(request.Description))
                {
                    return BadRequest(new
                    {
                        success = false,
                        message = "Account description is required."
                    });
                }

                _logger.LogInformation(
                    "[LEDGER API] UPDATE started. Number={Number}, Store={Store}, TraceId={TraceId}",
                    number, store, HttpContext.TraceIdentifier);

                await using var cn = await OpenConnectionAsync(ct);
                await using var tx = await cn.BeginTransactionAsync(ct);

                // Confirm that the account exists using its composite key.
                const string existsSql = @"
            SELECT COUNT(*)
            FROM tblledger
            WHERE Number = @Number
              AND Store = @Store";

                await using (var exists = new MySqlCommand(existsSql, cn, tx))
                {
                    exists.Parameters.AddWithValue("@Number", number);
                    exists.Parameters.AddWithValue("@Store", store);

                    int count = Convert.ToInt32(
                        await exists.ExecuteScalarAsync(ct),
                        CultureInfo.InvariantCulture);

                    if (count > 1) return Conflict(new { success = false, message = "Duplicate ledger account records exist in the selected store." });
                    if (count == 0)
                    {
                        await tx.RollbackAsync(ct);

                        return NotFound(new
                        {
                            success = false,
                            message = $"Ledger account {number} was not found in store {store}."
                        });
                    }
                }

                var sets = new List<string>
        {
            "`Description` = @Description",
            "`Category` = @Category",
            "`SubCategory` = @SubCategory",
            "`LastCategory` = @LastCategory",
            "`DefaultTax` = @DefaultTax",
            "`TaxType` = @TaxType",
            "`Blocked` = @Blocked",
            "`SendToStore` = @SendToStore",
            "`Status` = @Status"
        };

                await using var cmd = new MySqlCommand
                {
                    Connection = cn,
                    Transaction = tx
                };

                // Bind all master fields, including Number and Store.
                AddMasterParameters(cmd, request, number, store);

                // Add the budget fields to the UPDATE statement.
                AddBudgetParameters(cmd, request, updateSets: sets);

                cmd.CommandText = $@"
            UPDATE tblledger
            SET {string.Join(", ", sets)}
            WHERE Number = @Number
              AND Store = @Store";

                int affected = await cmd.ExecuteNonQueryAsync(ct);

                // Verify that the account still exists and the update can be read.
                const string verifySql = @"
            SELECT
                Number,
                Store,
                Description,
                Blocked,
                SendToStore,
                Status
            FROM tblledger
            WHERE Number = @Number
              AND Store = @Store
            LIMIT 1";

                await using (var verify = new MySqlCommand(verifySql, cn, tx))
                {
                    verify.Parameters.AddWithValue("@Number", number);
                    verify.Parameters.AddWithValue("@Store", store);

                    await using var reader = await verify.ExecuteReaderAsync(ct);

                    if (!await reader.ReadAsync(ct))
                    {
                        await reader.CloseAsync();

                        await tx.RollbackAsync(ct);

                        return StatusCode(500, new
                        {
                            success = false,
                            message = "Update completed but the account could not be verified."
                        });
                    }

                    _logger.LogInformation(
                        "[LEDGER API] UPDATE verified. RowsAffected={RowsAffected}, Number={Number}, Store={Store}, Description={Description}, Blocked={Blocked}, SendToStore={SendToStore}, Status={Status}",
                        affected,
                        reader["Number"],
                        reader["Store"],
                        reader["Description"],
                        reader["Blocked"],
                        reader["SendToStore"],
                        reader["Status"]);
                }

                await tx.CommitAsync(ct);

                _logger.LogInformation(
                    "[LEDGER API] UPDATE successful. RowsAffected={RowsAffected}, Number={Number}, Store={Store}",
                    affected, number, store);

                return Ok(new
                {
                    success = true,
                    number,
                    store,
                    affectedRows = affected,
                    message = "Ledger account updated and verified."
                });
            }
            catch (ArgumentException ex)
            {
                return BadRequest(new
                {
                    success = false,
                    message = ex.Message
                });
            }
            catch (MySqlException ex)
            {
                LogError($"Update Number={number}, Store={store}", ex);

                return StatusCode(500, new
                {
                    success = false,
                    message = "Unable to complete ledger operation.",

                    traceId = HttpContext.TraceIdentifier
                });
            }
            catch (Exception ex)
            {
                LogError($"Update Number={number}, Store={store}", ex);

                return StatusCode(500, new
                {
                    success = false,
                    message = "Unable to complete ledger operation.",
                    traceId = HttpContext.TraceIdentifier
                });
            }
        }


        // Returns the 13 current-year and 13 previous-year ledger balances for one account/store.
        [HttpGet("balances")]
        [CompanyOperation("GET", "ERPEditGL", "number", "store")]
        public async Task<IActionResult> GetBalances([FromQuery] string? number, [FromQuery] string? store, CancellationToken ct = default)
        {
            if (!HasAccess) return Forbid();
            try
            {
                number = (number ?? string.Empty).Trim().ToUpperInvariant();
                if (number.Length != 7)
                    return BadRequest(new { success = false, message = "A 7-character ledger account Number is required (Main Account + Sub Account)." });

                store = NormalizeStore(store);
                if (!AllowsStore(store)) return Forbid();

                var columns = new List<string>();
                for (var i = 1; i <= 13; i++)
                {
                    var suffix = i.ToString("00", CultureInfo.InvariantCulture);
                    columns.Add($"BalanceThis{suffix}");
                    columns.Add($"BalanceLast{suffix}");
                }

                var sql = $"SELECT {string.Join(", ", columns.Select(c => $"`{c}`"))} FROM tblledger WHERE `Number` = @Number AND `Store` = @Store LIMIT 1";
                await using var cn = await OpenConnectionAsync(ct);
                await using var cmd = new MySqlCommand(sql, cn);
                cmd.Parameters.AddWithValue("@Number", number);
                cmd.Parameters.AddWithValue("@Store", store);

                await using var reader = await cmd.ExecuteReaderAsync(ct);
                if (!await reader.ReadAsync(ct))
                    return Ok(new { success = true, data = (object?)null, number, store, message = "No ledger balance record was found for this account and store." });

                var balances = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
                foreach (var column in columns)
                    balances[column] = reader[column] == DBNull.Value ? 0m : Convert.ToDecimal(reader[column], CultureInfo.InvariantCulture);

                return Ok(new { success = true, data = balances, number, store });
            }
            catch (ArgumentException ex)
            {
                return BadRequest(new { success = false, message = ex.Message });
            }
            catch (MySqlException ex)
            {
                LogError("Get ledger balances", ex);
                return StatusCode(500, new { success = false, message = "Unable to complete ledger operation.", traceId = HttpContext.TraceIdentifier });
            }
            catch (Exception ex)
            {
                LogError("Get ledger balances", ex);
                return StatusCode(500, new { success = false, message = "Unable to complete ledger operation.", traceId = HttpContext.TraceIdentifier });
            }
        }

        // DELETE supports the composite key and the legacy id query used by older pages.
        [HttpDelete("delete")]
        public IActionResult Delete([FromQuery] string? number = null, [FromQuery] string? store = null, [FromQuery] int? id = null)
        {
            return StatusCode(403, new { success = false, message = "Ledger account deletion is disabled pending accounting reference validation." });
        }

        private async Task<IActionResult> DeleteCore([FromQuery] string? number = null, [FromQuery] string? store = null,
            [FromQuery] int? id = null, CancellationToken ct = default)
        {
            if (!HasAccess) return Forbid();
            try
            {
                await using var cn = await OpenConnectionAsync(ct);
                MySqlCommand cmd;
                if (!string.IsNullOrWhiteSpace(number) && !string.IsNullOrWhiteSpace(store))
                {
                    number = number.Trim().ToUpperInvariant();
                    store = NormalizeStore(store);
                    if (!AllowsStore(store)) return Forbid();
                    if (number.Length != 7) return BadRequest(new { success = false, message = "A 7-character account Number is required." });
                    cmd = new MySqlCommand("DELETE FROM tblledger WHERE Number=@Number AND Store=@Store", cn);
                    cmd.Parameters.AddWithValue("@Number", number);
                    cmd.Parameters.AddWithValue("@Store", store);
                }
                else if (id.HasValue)
                {
                    // Compatibility only. New delete calls should send number + store.
                    cmd = new MySqlCommand("DELETE FROM tblledger WHERE Number=(SELECT x.Number FROM (SELECT Number FROM tblledger WHERE ID=@ID) x) AND Store=(SELECT y.Store FROM (SELECT Store FROM tblledger WHERE ID=@ID) y)", cn);
                    cmd.Parameters.AddWithValue("@ID", id.Value);
                }
                else return BadRequest(new { success = false, message = "Supply Number and Store to delete the ledger account." });
                cmd.CommandText += CompanyAssignedStores.Filter(Scope, "Store");
                CompanyAssignedStores.Bind(cmd, Scope);
                await using var deleteCommand = cmd;
                var affected = await cmd.ExecuteNonQueryAsync(ct);
                if (affected == 0) return NotFound(new { success = false, message = "Ledger account was not found for the supplied Number and Store." });
                _logger.LogInformation("[LEDGER API] DELETE successful. Number={Number}, Store={Store}", number, store);
                return Ok(new { success = true, number, store, message = "Ledger account deleted." });
            }
            catch (ArgumentException ex) { return BadRequest(new { success = false, message = ex.Message }); }
            catch (MySqlException ex) { LogError("Delete", ex); return Conflict(new { success = false, message = "This ledger account may be in use and cannot be deleted." }); }
            catch (Exception ex) { LogError("Delete", ex); return StatusCode(500, new { success = false, message = "Unable to complete ledger operation.", traceId = HttpContext.TraceIdentifier }); }
        }
    }
}
