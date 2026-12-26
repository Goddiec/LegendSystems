using LegendSystems.API.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;
using System.Globalization;
using System.Text.Json;

namespace LegendSystems.API.Controllers
{
    [ApiController]
    [Route("api/suppliers-details")]
    [Authorize]
    public sealed class SuppliersDetailsController : ControllerBase
    {
        private readonly ILogger<SuppliersDetailsController> _logger;

        // Only supplier master fields are editable here. Financial balances,
        // purchasing history, IDs and accounting values remain protected.
        private static readonly HashSet<string> EditableColumns = new(StringComparer.OrdinalIgnoreCase)
        {
            "Description", "Category", "TaxCode", "Contact", "Email", "Telephone", "Cellphone", "Fax", "TaxNumber",
            "UserDefine1", "UserDefine2", "UserDefine3", "UserDefine4", "UserDefine5",
            "Address1", "Address2", "Address3", "Address4", "Address5", "Address6", "Address7", "Address8", "Address9",
            "Postal1", "Postal2", "Postal3", "Postal4", "Postal5", "Postal6", "Postal7", "Postal8", "Postal9",
            "Blocked", "CreditLimit", "PayOut", "Incl", "accNumber", "accName", "accHolderID", "bankName", "accType",
            "branchCode", "accHolderRel", "bankStatement", "ckNum", "payment_terms", "early_payment_terms", "open_item",
            "t1", "t2", "t3", "t4", "t5", "t6", "t7", "t8", "t9", "t10", "Status", "approved", "sync_to_store",
            "prod_lead_time", "transit_time", "customs_clear_time", "expected_delays_buffer", "itt", "currency_type",
            "current_rate", "supplier_tpin", "reliability_percent", "order_cost"
        };

        private static readonly HashSet<string> ProtectedColumns = new(StringComparer.OrdinalIgnoreCase)
        {
            "ID", "Code", "Store", "Balance", "Balance01", "Balance02", "Balance03", "Balance04", "Balance05",
            "Balance06", "Balance07", "Balance08", "Balance09", "Balance10", "Balance11", "Balance12", "Balance13",
            "LastBalance01", "LastBalance02", "LastBalance03", "LastBalance04", "LastBalance05", "LastBalance06",
            "LastBalance07", "LastBalance08", "LastBalance09", "LastBalance10", "LastBalance11", "LastBalance12", "LastBalance13",
            "PurchBal01", "PurchBal02", "PurchBal03", "PurchBal04", "PurchBal05", "PurchBal06", "PurchBal07", "PurchBal08",
            "PurchBal09", "PurchBal10", "PurchBal11", "PurchBal12", "PurchBal13", "LastPurchBal01", "LastPurchBal02",
            "LastPurchBal03", "LastPurchBal04", "LastPurchBal05", "LastPurchBal06", "LastPurchBal07", "LastPurchBal08",
            "LastPurchBal09", "LastPurchBal10", "LastPurchBal11", "LastPurchBal12", "LastPurchBal13"
        };

        public SuppliersDetailsController(
            ILogger<SuppliersDetailsController> logger)
        {
            _logger = logger;
        }

        private void LogInfo(string message, params object?[] args)
        {
            _logger.LogInformation(message, args);
            Console.WriteLine("[SUPPLIERS API] " + string.Format(CultureInfo.InvariantCulture, message, args));
        }

        private void LogError(Exception ex, string message, params object?[] args)
        {
            _logger.LogError(ex, message, args);
            Console.WriteLine("[SUPPLIERS API ERROR] " + string.Format(CultureInfo.InvariantCulture, message, args));
            Console.WriteLine(ex.ToString());
        }

        private IActionResult? ValidateCompanyAccess(string? store = null)
        {
            var scope = CompanyAssignedStores.Resolve(HttpContext);
            if (scope is null || !scope.Permissions.TryGetValue("ERPEditSupplier", out var permission) || permission != 1)
                return StatusCode(403, new { success = false, message = "Supplier access is not authorized." });
            if (!string.IsNullOrWhiteSpace(store) && !CompanyAssignedStores.Allows(scope, store.Trim()))
                return StatusCode(403, new { success = false, message = "Store access is not authorized." });
            return null;
        }

        private Task<MySqlConnection> OpenConnectionAsync(CancellationToken ct)
            => CompanyOperationalConnection.OpenAsync(HttpContext,
                () => throw new InvalidOperationException("A validated company scope is required."), ct);

        // GET api/suppliers-details/list?storeCode=001&search=
        [HttpGet]
        [HttpGet("list")]
        [CompanyOperation("GET", "ERPEditSupplier", "storeCode", "search")]
        public async Task<IActionResult> GetSuppliers(
            [FromQuery] string? storeCode,
            [FromQuery] string? search = null,
            CancellationToken cancellationToken = default)
        {
            var companyHeaderError = ValidateCompanyAccess(storeCode);
            if (companyHeaderError != null)
                return companyHeaderError;

            var scope = CompanyAssignedStores.Resolve(HttpContext)!;
            var sql = $@"
                SELECT s.ID, s.Code, s.Description, s.Category,
                       CONCAT(s.Category, ' - ', COALESCE(c.sup_cat_description,'')) AS CategoryName,
                       s.Store, s.Blocked, s.Contact, s.Telephone, s.Cellphone, s.Email,
                       COALESCE(s.Balance,0) AS Balance, COALESCE(s.CreditLimit,0) AS CreditLimit,
                       s.Address1, s.Address2, s.Address3, s.Address4, s.Address5
                FROM tblsuppliers s
                LEFT JOIN tblsuppliercategories c ON s.Category = c.sup_cat_code
                WHERE (@StoreCode = '' OR s.Store = @StoreCode)
                  AND (@Search = '' OR s.Code LIKE @Like OR s.Description LIKE @Like)
                {CompanyAssignedStores.Filter(scope, "s.Store")}
                ORDER BY s.Code, s.Description LIMIT 2000;";

            try
            {
                var store = (storeCode ?? string.Empty).Trim();
                var term = (search ?? string.Empty).Trim();
                LogInfo("Loading supplier list. Store={0}; SearchTermPresent={1}", store, !string.IsNullOrWhiteSpace(term));

                await using var con = await OpenConnectionAsync(cancellationToken);
                await using var cmd = new MySqlCommand(sql, con);
                CompanyAssignedStores.Bind(cmd, scope);
                cmd.Parameters.AddWithValue("@StoreCode", store);
                cmd.Parameters.AddWithValue("@Search", term);
                cmd.Parameters.AddWithValue("@Like", $"%{term}%");

                await using var rd = await cmd.ExecuteReaderAsync(cancellationToken);
                var rows = new List<Dictionary<string, object?>>();
                while (await rd.ReadAsync(cancellationToken))
                    rows.Add(ReadRow(rd));

                LogInfo("Supplier list loaded successfully. Store={0}; Records={1}", store, rows.Count);
                return Ok(new { success = true, data = rows });
            }
            catch (Exception ex)
            {
                LogError(ex, "Failed to load supplier list. Store={0}", storeCode ?? string.Empty);
                return StatusCode(500, new { success = false, message = "Unable to load suppliers." });
            }
        }

        // GET api/suppliers-details/details?id=123 OR ?storeCode=001&supplierCode=ABC
        [HttpGet("details")]
        [CompanyOperation("GET", "ERPEditSupplier", "id", "storeCode", "supplierCode")]
        public async Task<IActionResult> GetSupplierDetails(
            [FromQuery] int? id,
            [FromQuery] string? storeCode,
            [FromQuery] string? supplierCode,
            CancellationToken ct)
        {
            var companyHeaderError = ValidateCompanyAccess(storeCode);
            if (companyHeaderError != null)
                return companyHeaderError;

            if ((!id.HasValue || id <= 0) &&
                (string.IsNullOrWhiteSpace(storeCode) || string.IsNullOrWhiteSpace(supplierCode)))
            {
                LogInfo("Supplier details request rejected: supplier ID or store/code pair was not supplied.");
                return BadRequest(new { success = false, message = "Supplier ID, or store code and supplier code, are required." });
            }

            var scope = HttpContext.Items[OperationalCompanySessions.ScopeItem] as CompanyScope;
            var where = id.HasValue && id > 0 ? "s.ID = @ID" : "s.Store = @Store AND s.Code = @Code";
            if (scope is not null)
            {
                where += CompanyAssignedStores.Filter(scope, "s.Store");
                if (id is > 0 && !string.IsNullOrWhiteSpace(storeCode))
                    where += " AND s.Store = @Store";
            }
            var sql = $@"SELECT s.*, CONCAT(s.Category, ' - ', COALESCE(c.sup_cat_description,'')) AS CategoryName
                         FROM tblsuppliers s
                         LEFT JOIN tblsuppliercategories c ON s.Category = c.sup_cat_code
                         WHERE {where} LIMIT 2;";
            try
            {
                LogInfo("Loading supplier details. ID={0}; Store={1}; Code={2}", id?.ToString() ?? "(not supplied)", storeCode ?? "", supplierCode ?? "");
                await using var con = await OpenConnectionAsync(ct);
                await using var cmd = new MySqlCommand(sql, con);
                if (id.HasValue && id > 0)
                {
                    cmd.Parameters.AddWithValue("@ID", id.Value);
                    if (scope is not null && !string.IsNullOrWhiteSpace(storeCode))
                        cmd.Parameters.AddWithValue("@Store", storeCode.Trim());
                }
                else
                {
                    cmd.Parameters.AddWithValue("@Store", storeCode!.Trim());
                    cmd.Parameters.AddWithValue("@Code", supplierCode!.Trim().ToUpperInvariant());
                }

                CompanyAssignedStores.Bind(cmd, scope);

                await using var rd = await cmd.ExecuteReaderAsync(ct);
                if (!await rd.ReadAsync(ct))
                {
                    LogInfo("Supplier details not found. ID={0}; Store={1}; Code={2}", id?.ToString() ?? "", storeCode ?? "", supplierCode ?? "");
                    return NotFound(new { success = false, message = "Supplier was not found." });
                }

                var data = ReadRow(rd);
                if (await rd.ReadAsync(ct))
                {
                    LogInfo("Duplicate supplier records detected for details request. ID={0}; Store={1}; Code={2}", id?.ToString() ?? "", storeCode ?? "", supplierCode ?? "");
                    return Conflict(new { success = false, message = "Duplicate supplier records found. Use the supplier ID." });
                }

                LogInfo("Supplier details loaded successfully. Code={0}; Store={1}", data.GetValueOrDefault("Code"), data.GetValueOrDefault("Store"));
                return Ok(new { success = true, data });
            }
            catch (Exception ex)
            {
                LogError(ex, "Failed to load supplier details. ID={0}; Store={1}; Code={2}", id?.ToString() ?? "", storeCode ?? "", supplierCode ?? "");
                return StatusCode(500, new { success = false, message = "Unable to load supplier details." });
            }
        }

        // GET api/suppliers-details/categories
        [HttpGet("categories")]
        [CompanyOperation("GET", "ERPEditSupplier")]
        public async Task<IActionResult> GetCategories(CancellationToken ct)
        {
            var companyHeaderError = ValidateCompanyAccess();
            if (companyHeaderError != null)
                return companyHeaderError;

            const string sql = @"SELECT sup_cat_code AS code,
                                        sup_cat_description AS description,
                                        CONCAT(sup_cat_code, ' - ', sup_cat_description) AS categoryName
                                 FROM tblsuppliercategories ORDER BY sup_cat_code;";
            try
            {
                LogInfo("Loading supplier categories.");
                await using var con = await OpenConnectionAsync(ct);
                await using var cmd = new MySqlCommand(sql, con);
                await using var rd = await cmd.ExecuteReaderAsync(ct);
                var rows = new List<Dictionary<string, object?>>();
                while (await rd.ReadAsync(ct)) rows.Add(ReadRow(rd));
                LogInfo("Supplier categories loaded. Records={0}", rows.Count);
                return Ok(new { success = true, data = rows });
            }
            catch (Exception ex)
            {
                LogError(ex, "Failed to load supplier categories.");
                return StatusCode(500, new { success = false, message = "Unable to load supplier categories." });
            }
        }

        // POST api/suppliers-details/create
        [HttpPost("create")]
        [CompanyOperation("POST", "ERPEditSupplier", MaxBodyBytes = 65536)]
        public async Task<IActionResult> CreateSupplier([FromBody] JsonElement payload, CancellationToken ct)
        {
            var companyHeaderError = ValidateCompanyAccess();
            if (companyHeaderError != null)
                return companyHeaderError;
            if (payload.ValueKind != JsonValueKind.Object)
                return BadRequest(new { success = false, message = "A supplier object is required." });
            if (!CompanyAssignedStores.Resolve(HttpContext)!.ErpAdministrator)
                return StatusCode(403, new { success = false, message = "Supplier master changes require an ERP administrator." });


            LogInfo("Create supplier request received.");
            if (payload.ValueKind != JsonValueKind.Object)
            {
                LogInfo("Create supplier rejected: payload is not a JSON object. PayloadKind={0}", payload.ValueKind);
                return BadRequest(new { success = false, message = "A supplier object is required." });
            }

            var code = GetString(payload, "Code").Trim().ToUpperInvariant();
            var store = GetString(payload, "Store").Trim();
            var storeError = ValidateCompanyAccess(store);
            if (storeError != null) return storeError;
            var description = GetString(payload, "Description").Trim();
            var category = GetString(payload, "Category").Trim();

            // Log only identifiers and field names. Do not log bank, address or contact values.
            var suppliedFields = payload.EnumerateObject().Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            LogInfo("Create supplier payload summary. Code={0}; Store={1}; Category={2}; DescriptionPresent={3}; Fields={4}",
                code, store, category, !string.IsNullOrWhiteSpace(description), string.Join(", ", suppliedFields));

            if (code.Length == 0)
            {
                LogInfo("Create supplier validation failed: supplier number is empty.");
                return BadRequest(new { success = false, message = "Supplier number is required." });
            }
            if (description.Length == 0)
            {
                LogInfo("Create supplier validation failed: description is empty. Code={0}", code);
                return BadRequest(new { success = false, message = "Supplier description is required." });
            }
            if (store.Length == 0)
            {
                LogInfo("Create supplier validation failed: store is empty. Code={0}", code);
                return BadRequest(new { success = false, message = "A store must be selected." });
            }
            if (category.Length == 0)
            {
                LogInfo("Create supplier validation failed: category is empty. Code={0}", code);
                return BadRequest(new { success = false, message = "A supplier category must be selected." });
            }

            try
            {
                LogInfo("Opening database connection for supplier create. Code={0}; Store={1}", code, store);
                await using var con = await OpenConnectionAsync(ct);
                LogInfo("Database connection opened. Code={0}; Store={1}", code, store);

                await using var tx = await con.BeginTransactionAsync(ct);
                LogInfo("Database transaction started. Code={0}; Store={1}", code, store);

                await using (var check = new MySqlCommand(
                    "SELECT COUNT(*) FROM tblsuppliers WHERE Store=@Store AND Code=@Code", con, tx))
                {
                    check.Parameters.AddWithValue("@Store", store);
                    check.Parameters.AddWithValue("@Code", code);
                    var existing = Convert.ToInt32(await check.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture);
                    LogInfo("Duplicate supplier check completed. Code={0}; Store={1}; ExistingCount={2}", code, store, existing);
                    if (existing > 0)
                    {
                        await tx.RollbackAsync(ct);
                        LogInfo("Create supplier stopped: supplier code already exists in this store. Code={0}; Store={1}", code, store);
                        return Conflict(new { success = false, message = "A supplier with this number already exists in the selected store." });
                    }
                }

                await using (var check = new MySqlCommand(
                    "SELECT COUNT(*) FROM tblsuppliercategories WHERE sup_cat_code=@Category", con, tx))
                {
                    check.Parameters.AddWithValue("@Category", category);
                    var categoryCount = Convert.ToInt32(await check.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture);
                    LogInfo("Supplier category check completed. Category={0}; MatchCount={1}", category, categoryCount);
                    if (categoryCount == 0)
                    {
                        await tx.RollbackAsync(ct);
                        LogInfo("Create supplier stopped: category does not exist. Category={0}", category);
                        return BadRequest(new { success = false, message = "The selected supplier category does not exist." });
                    }
                }

                LogInfo("Reading allowed supplier columns from database schema. Code={0}", code);
                var fields = await GetPayloadFieldsAsync(con, tx, payload, ct);
                LogInfo("Allowed supplier fields resolved. Code={0}; FieldCount={1}; Columns={2}",
                    code, fields.Count, string.Join(", ", fields.Select(f => f.Key)));

                var cols = new List<string> { "Code", "Store" };
                var pars = new List<string> { "@Code", "@Store" };
                await using var insert = new MySqlCommand { Connection = con, Transaction = tx };
                insert.Parameters.AddWithValue("@Code", code);
                insert.Parameters.AddWithValue("@Store", store);

                var i = 0;
                foreach (var field in fields)
                {
                    var parameter = "@p" + i++;
                    cols.Add($"`{field.Key}`");
                    pars.Add(parameter);
                    AddTypedParameter(insert, parameter, field.Key, field.Value);
                }

                insert.CommandText = $"INSERT INTO tblsuppliers ({string.Join(",", cols)}) VALUES ({string.Join(",", pars)}); SELECT LAST_INSERT_ID();";
                LogInfo("Executing supplier INSERT. Code={0}; Store={1}; ColumnCount={2}; Columns={3}",
                    code, store, cols.Count, string.Join(", ", cols));

                var insertResult = await insert.ExecuteScalarAsync(ct);
                var newId = Convert.ToInt32(insertResult, CultureInfo.InvariantCulture);
                LogInfo("Supplier INSERT executed. NewID={0}; Code={1}; Store={2}", newId, code, store);

                await tx.CommitAsync(ct);
                LogInfo("Supplier transaction committed successfully. NewID={0}; Code={1}; Store={2}", newId, code, store);

                return Ok(new { success = true, id = newId, message = "Supplier created successfully." });
            }
            catch (MySqlException ex)
            {
                Console.WriteLine("========== SUPPLIER CREATE MYSQL EXCEPTION ==========");
                Console.WriteLine($"Supplier Code: {code}");
                Console.WriteLine($"Store: {store}");
                Console.WriteLine($"Category: {category}");
                Console.WriteLine($"MySQL Error Number: {ex.Number}");
                Console.WriteLine($"SQL State: {ex.SqlState}");
                Console.WriteLine($"Message: {ex.Message}");
                Console.WriteLine(ex.ToString());
                Console.WriteLine("======================================================");
                LogError(ex, "MySQL error creating supplier. Code={0}; Store={1}; Category={2}; Number={3}; SQLState={4}",
                    code, store, category, ex.Number, ex.SqlState);

                if (ex.Number == 1062)
                    return Conflict(new { success = false, message = "A supplier with this number conflicts with an existing unique database record.", mysqlErrorNumber = ex.Number });

                return StatusCode(500, new
                {
                    success = false,
                    message = "Unable to create supplier."
                });
            }
            catch (Exception ex)
            {
                Console.WriteLine("========== SUPPLIER CREATE GENERAL EXCEPTION ==========");
                Console.WriteLine($"Supplier Code: {code}");
                Console.WriteLine($"Store: {store}");
                Console.WriteLine($"Category: {category}");
                Console.WriteLine($"Error Type: {ex.GetType().FullName}");
                Console.WriteLine($"Message: {ex.Message}");
                Console.WriteLine(ex.ToString());
                Console.WriteLine("========================================================");
                LogError(ex, "Unexpected error creating supplier. Code={0}; Store={1}; Category={2}", code, store, category);
                return StatusCode(500, new
                {
                    success = false,
                    message = "Unable to create supplier."
                });
            }
        }

        // PUT api/suppliers-details/update?id=123 OR ?storeCode=001&supplierCode=ABC
        [HttpPut("update")]
        [CompanyOperation("PUT", "ERPEditSupplier", "id", "storeCode", "supplierCode", MaxBodyBytes = 65536)]
        public async Task<IActionResult> UpdateSupplier(
            [FromQuery] int? id,
            [FromQuery] string? storeCode,
            [FromQuery] string? supplierCode,
            [FromBody] JsonElement payload,
            CancellationToken ct)
        {
            var companyHeaderError = ValidateCompanyAccess(storeCode);
            if (companyHeaderError != null)
                return companyHeaderError;
            if (payload.ValueKind != JsonValueKind.Object)
                return BadRequest(new { success = false, message = "A supplier object is required." });
            if (!CompanyAssignedStores.Resolve(HttpContext)!.ErpAdministrator)
                return StatusCode(403, new { success = false, message = "Supplier master changes require an ERP administrator." });


            if ((!id.HasValue || id <= 0) &&
                (string.IsNullOrWhiteSpace(storeCode) || string.IsNullOrWhiteSpace(supplierCode)))
                return BadRequest(new { success = false, message = "Supplier ID, or store code and supplier code, are required." });

            try
            {
                LogInfo("Updating supplier. ID={0}; Store={1}; Code={2}", id?.ToString() ?? "", storeCode ?? "", supplierCode ?? "");
                await using var con = await OpenConnectionAsync(ct);
                await using var tx = await con.BeginTransactionAsync(ct);
                var fields = await GetPayloadFieldsAsync(con, tx, payload, ct);
                if (fields.Count == 0)
                    return BadRequest(new { success = false, message = "No editable supplier fields were supplied." });

                var scope = CompanyAssignedStores.Resolve(HttpContext)!;
                var where = id.HasValue && id > 0 ? "ID=@ID" : "Store=@Store AND Code=@Code";
                where += CompanyAssignedStores.Filter(scope, "Store");
                if (id is > 0 && !string.IsNullOrWhiteSpace(storeCode)) where += " AND Store=@Store";
                await using var cmd = new MySqlCommand { Connection = con, Transaction = tx };
                var i = 0;
                var sets = new List<string>();
                foreach (var field in fields)
                {
                    var parameter = "@p" + i++;
                    sets.Add($"`{field.Key}`={parameter}");
                    AddTypedParameter(cmd, parameter, field.Key, field.Value);
                }

                if (id.HasValue && id > 0)
                {
                    cmd.Parameters.AddWithValue("@ID", id.Value);
                    if (!string.IsNullOrWhiteSpace(storeCode)) cmd.Parameters.AddWithValue("@Store", storeCode.Trim());
                }
                else
                {
                    cmd.Parameters.AddWithValue("@Store", storeCode!.Trim());
                    cmd.Parameters.AddWithValue("@Code", supplierCode!.Trim().ToUpperInvariant());
                }

                CompanyAssignedStores.Bind(cmd, scope);
                await using (var check = new MySqlCommand($"SELECT ID FROM tblsuppliers WHERE {where} LIMIT 2 FOR UPDATE", con, tx))
                {
                    foreach (MySqlParameter parameter in cmd.Parameters)
                        if (!parameter.ParameterName.StartsWith("@p", StringComparison.Ordinal))
                            check.Parameters.AddWithValue(parameter.ParameterName, parameter.Value);
                    await using var reader = await check.ExecuteReaderAsync(ct);
                    if (!await reader.ReadAsync(ct)) return NotFound(new { success = false, message = "Supplier was not found." });
                    if (await reader.ReadAsync(ct)) return Conflict(new { success = false, message = "Duplicate supplier records found. Use the supplier ID." });
                }
                cmd.CommandText = $"UPDATE tblsuppliers SET {string.Join(",", sets)} WHERE {where};";
                LogInfo("Executing supplier UPDATE. FieldCount={0}; Fields={1}", fields.Count, string.Join(", ", fields.Select(f => f.Key)));
                var affected = await cmd.ExecuteNonQueryAsync(ct);
                LogInfo("Supplier UPDATE completed. AffectedRows={0}", affected);
                if (affected == 0)
                    return NotFound(new { success = false, message = "Supplier was not found or no values changed." });

                await tx.CommitAsync(ct);
                return Ok(new { success = true, message = "Supplier updated successfully." });
            }
            catch (Exception ex)
            {
                LogError(ex, "Failed to update supplier. ID={0}; Store={1}; Code={2}", id?.ToString() ?? "", storeCode ?? "", supplierCode ?? "");
                return StatusCode(500, new { success = false, message = "Unable to update supplier. Check the API console for details." });
            }
        }

        // DELETE api/suppliers-details/delete?id=123 OR ?storeCode=001&supplierCode=ABC
        [HttpDelete("delete")]
        public IActionResult DeleteSupplier([FromQuery] int? id, [FromQuery] string? storeCode,
            [FromQuery] string? supplierCode, CancellationToken ct)
            => StatusCode(403, new { success = false, message = "Permanent supplier deletion is temporarily restricted." });

        private static async Task<List<KeyValuePair<string, JsonElement>>> GetPayloadFieldsAsync(
            MySqlConnection con,
            MySqlTransaction? tx,
            JsonElement payload,
            CancellationToken ct)
        {
            if (payload.ValueKind != JsonValueKind.Object)
                throw new ArgumentException("A supplier object is required.");

            var schema = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            await using (var cmd = new MySqlCommand(
                "SELECT COLUMN_NAME FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='tblsuppliers'", con, tx))
            await using (var rd = await cmd.ExecuteReaderAsync(ct))
            {
                while (await rd.ReadAsync(ct))
                    schema.Add(rd.GetString(0));
            }

            var result = new List<KeyValuePair<string, JsonElement>>();
            foreach (var property in payload.EnumerateObject())
            {
                if (!EditableColumns.Contains(property.Name) ||
                    ProtectedColumns.Contains(property.Name) ||
                    !schema.Contains(property.Name))
                    continue;

                var actualColumn = schema.First(x => x.Equals(property.Name, StringComparison.OrdinalIgnoreCase));
                result.Add(new KeyValuePair<string, JsonElement>(actualColumn, property.Value));
            }

            return result;
        }

        private static void AddTypedParameter(MySqlCommand cmd, string name, string column, JsonElement value)
        {
            var isEmpty = value.ValueKind == JsonValueKind.Null ||
                          value.ValueKind == JsonValueKind.Undefined ||
                          (value.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(value.GetString()));

            var decimalColumn = column.Equals("CreditLimit", StringComparison.OrdinalIgnoreCase) ||
                                column.EndsWith("_time", StringComparison.OrdinalIgnoreCase) ||
                                column.Equals("current_rate", StringComparison.OrdinalIgnoreCase) ||
                                column.Equals("reliability_percent", StringComparison.OrdinalIgnoreCase) ||
                                column.Equals("order_cost", StringComparison.OrdinalIgnoreCase);

            var integerColumn = column.Equals("Blocked", StringComparison.OrdinalIgnoreCase) ||
                                column.Equals("Incl", StringComparison.OrdinalIgnoreCase) ||
                                column.Equals("open_item", StringComparison.OrdinalIgnoreCase) ||
                                column.Equals("Status", StringComparison.OrdinalIgnoreCase) ||
                                column.Equals("approved", StringComparison.OrdinalIgnoreCase) ||
                                column.Equals("sync_to_store", StringComparison.OrdinalIgnoreCase) ||
                                (column.Length >= 2 && column[0] == 't' && column.Skip(1).All(char.IsDigit));

            if (isEmpty)
            {
                // Empty numeric values are sent as zero; empty text values remain empty strings.
                cmd.Parameters.AddWithValue(name, (decimalColumn || integerColumn) ? 0 : string.Empty);
                return;
            }

            var raw = value.ValueKind == JsonValueKind.String ? value.GetString()! : value.ToString();
            if (decimalColumn)
            {
                if (!decimal.TryParse(raw, NumberStyles.Any, CultureInfo.InvariantCulture, out var dec))
                    throw new ArgumentException($"Invalid numeric value for {column}: '{raw}'.");
                cmd.Parameters.AddWithValue(name, dec);
                return;
            }

            if (integerColumn)
            {
                if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number))
                    throw new ArgumentException($"Invalid numeric value for {column}: '{raw}'.");
                cmd.Parameters.AddWithValue(name, number);
                return;
            }

            cmd.Parameters.AddWithValue(name, raw);
        }

        private static string GetString(JsonElement obj, string name)
        {
            return obj.TryGetProperty(name, out var property)
                ? (property.ValueKind == JsonValueKind.String ? property.GetString() ?? string.Empty : property.ToString())
                : string.Empty;
        }

        private static Dictionary<string, object?> ReadRow(MySqlDataReader reader)
        {
            var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < reader.FieldCount; i++)
                row[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i);
            return row;
        }
    }
}
