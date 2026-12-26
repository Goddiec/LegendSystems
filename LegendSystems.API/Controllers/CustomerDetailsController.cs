using LegendSystems.API.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;
using System.Globalization;
using System.Text.Json;

namespace LegendSystems.API.Controllers
{
    [ApiController]
    [Route("api/customer-details")]
    [Authorize]
    public sealed class CustomerDetailsController : ControllerBase
    {
        private readonly ILogger<CustomerDetailsController> _logger;

        // Only customer master fields are editable. IDs, balances, transaction history,
        // posting fields and audit fields are intentionally excluded.
        private static readonly string[] EditableColumns =
        {
            "Description", "Category", "Address01", "Address02", "Address03", "Address04", "Address05",
            "Address06", "Address07", "Address08", "Address09",
            "PhysicalAddress1", "PhysicalAddress2", "PhysicalAddress3", "PhysicalAddress4", "PhysicalAddress5",
            "PhysicalAddress6", "PhysicalAddress7", "PhysicalAddress8", "PhysicalAddress9",
            "TaxCode", "Blocked", "Discount", "Creditlimit", "PriceRegime", "Cellphone", "Tel", "Fax", "Email",
            "TaxRef", "UserDefined1", "UserDefined2", "UserDefined3", "UserDefined4", "UserDefined5", "UserDefined6",
            "Freight", "Ship", "DocPrint", "DocContact", "StatePrint", "StateContact", "notes", "SalesRep",
            "EmailDoc", "discount_type", "on_hold", "open_item", "CustomerName", "VatNumber", "Birthday", "Title",
            "LayBye", "RegNumber", "OrderNumber", "terms", "approved", "reference", "bank_payment_reference", "job_tile", "birth_day",
            "hide_credit_limit", "PromoCode", "bale", "pack", "supportNr", "category_type", "paidto", "enabled",
            "supportpackage", "support", "nrofdevices", "ck_number", "cgic_fee", "max_discount", "first_name",
            "last_name", "gender", "ethnicity", "id_number", "employment_status", "loyalty_tier", "contact_method",
            "card_number", "loyaltyID", "bitconnectReferralCode", "lpo_number", "marketing_lead", "marketing_code",
            "tpin_number", "cnpjNumber", "ieNumber", "ieIndicator", "company_uf", "municipality_code"
        };

        public CustomerDetailsController(ILogger<CustomerDetailsController> logger)
        {
            _logger = logger;
        }

        // GET api/customer-details/list?storeCode=001&search=mason
        [HttpGet("list")]
        [CompanyOperation("GET", "ERPEditCustomer", "storeCode", "search")]
        public async Task<IActionResult> GetCustomers(
            [FromQuery] string? storeCode,
            [FromQuery] string? search,
            CancellationToken cancellationToken)
        {
            if (!HasAccess) return Denied();
            if (!string.IsNullOrWhiteSpace(storeCode) && !AllowsStore(storeCode)) return Denied();
            var scope = CurrentScope!;
            string sql = $@"
                SELECT c.ID, c.Code, c.Description, c.Category,
                       CONCAT(c.Category, ' - ', COALESCE(x.cust_cat_description, '')) AS CategoryName,
                       c.Store, c.Blocked, c.Cellphone, c.Tel, c.Email, c.balance, c.Creditlimit
                FROM tblcustomers c
                LEFT JOIN tblcustomercategories x ON c.Category = x.cust_cat_code
                WHERE (@StoreCode = '' OR c.Store = @StoreCode)
                  AND (@Search = '' OR c.Code LIKE @SearchLike OR c.Description LIKE @SearchLike)
                {CompanyAssignedStores.Filter(scope, "c.Store")}
                ORDER BY c.Code, c.Description
                LIMIT 1000;";

            try
            {
                await using var connection = await OpenConnectionAsync(cancellationToken);
                await using var command = new MySqlCommand(sql, connection);
                string store = (storeCode ?? string.Empty).Trim();
                string term = (search ?? string.Empty).Trim();
                command.Parameters.AddWithValue("@StoreCode", store);
                command.Parameters.AddWithValue("@Search", term);
                command.Parameters.AddWithValue("@SearchLike", $"%{term}%");
                CompanyAssignedStores.Bind(command, scope);

                var rows = new List<Dictionary<string, object?>>();
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken)) rows.Add(ReadRow(reader));
                return Ok(new { success = true, data = rows });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load customers for store {StoreCode}.", storeCode);
                return StatusCode(500, new { success = false, message = "Unable to load customers." });
            }
        }

        // GET api/customer-details/details?id=123 OR ?storeCode=001&customerCode=MAS003
        [HttpGet("details")]
        [CompanyOperation("GET", "ERPEditCustomer", "id", "storeCode", "customerCode")]
        public async Task<IActionResult> GetCustomerDetails(
            [FromQuery] int? id,
            [FromQuery] string? storeCode,
            [FromQuery] string? customerCode,
            CancellationToken cancellationToken)
        {
            if (!HasAccess) return Denied();
            if ((!id.HasValue || id.Value <= 0) &&
                (string.IsNullOrWhiteSpace(storeCode) || string.IsNullOrWhiteSpace(customerCode)))
                return BadRequest(new { success = false, message = "Customer ID, or store code and customer code, are required." });

            if (!string.IsNullOrWhiteSpace(storeCode) && !AllowsStore(storeCode)) return Denied();
            var scope = CurrentScope!;
            string where = id.HasValue && id.Value > 0
                ? "c.ID = @CustomerID"
                : "c.Store = @StoreCode AND c.Code = @CustomerCode";
            if (scope is not null)
            {
                where += CompanyAssignedStores.Filter(scope, "c.Store");
                if (id is > 0 && !string.IsNullOrWhiteSpace(storeCode))
                    where += " AND c.Store = @StoreCode";
            }
            string sql = $@"
                SELECT c.*,
                       CONCAT(c.Category, ' - ', COALESCE(x.cust_cat_description, '')) AS CategoryName
                FROM tblcustomers c
                LEFT JOIN tblcustomercategories x ON c.Category = x.cust_cat_code
                WHERE {where}
                LIMIT 2;";

            try
            {
                await using var connection = await OpenConnectionAsync(cancellationToken);
                await using var command = new MySqlCommand(sql, connection);
                if (id.HasValue && id.Value > 0)
                {
                    command.Parameters.AddWithValue("@CustomerID", id.Value);
                    if (scope is not null && !string.IsNullOrWhiteSpace(storeCode))
                        command.Parameters.AddWithValue("@StoreCode", storeCode.Trim());
                }
                else
                {
                    command.Parameters.AddWithValue("@StoreCode", storeCode!.Trim());
                    command.Parameters.AddWithValue("@CustomerCode", customerCode!.Trim());
                }

                CompanyAssignedStores.Bind(command, scope);

                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                if (!await reader.ReadAsync(cancellationToken))
                    return NotFound(new { success = false, message = "Customer was not found." });

                var customer = ReadRow(reader);
                if (await reader.ReadAsync(cancellationToken))
                    return Conflict(new { success = false, message = "Duplicate customer records found. Use the customer ID." });

                return Ok(new { success = true, data = customer });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load customer details. ID={CustomerId}, Store={StoreCode}, Code={CustomerCode}", id, storeCode, customerCode);
                return StatusCode(500, new { success = false, message = "Unable to load customer details." });
            }
        }

        // GET api/customer-details/categories
        [HttpGet("categories")]
        [CompanyOperation("GET", "ERPEditCustomer")]
        public async Task<IActionResult> GetCategories(CancellationToken cancellationToken)
        {
            if (!HasAccess) return Denied();
            const string sql = @"
                SELECT cust_cat_code AS code,
                       cust_cat_description AS description,
                       CONCAT(cust_cat_code, ' - ', cust_cat_description) AS categoryName
                FROM tblcustomercategories
                ORDER BY cust_cat_code;";
            try
            {
                await using var connection = await OpenConnectionAsync(cancellationToken);
                await using var command = new MySqlCommand(sql, connection);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                var rows = new List<Dictionary<string, object?>>();
                while (await reader.ReadAsync(cancellationToken)) rows.Add(ReadRow(reader));
                return Ok(new { success = true, data = rows });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load customer categories.");
                return StatusCode(500, new { success = false, message = "Unable to load customer categories." });
            }
        }

        // POST api/customer-details/create
        [HttpPost("create")]
        [CompanyOperation("POST", "ERPEditCustomer", MaxBodyBytes = 65536)]
        public async Task<IActionResult> CreateCustomer(
            [FromBody] JsonElement payload,
            CancellationToken cancellationToken)
        {
            if (!HasAccess) return Denied();
            if (payload.ValueKind != JsonValueKind.Object)
                return BadRequest(new { success = false, message = "A customer object is required." });

            string code = GetString(payload, "Code");
            string store = GetString(payload, "Store");
            string description = GetString(payload, "Description");
            string category = GetString(payload, "Category");

            if (string.IsNullOrWhiteSpace(code))
                return BadRequest(new { success = false, message = "Customer number is required." });
            if (string.IsNullOrWhiteSpace(description))
                return BadRequest(new { success = false, message = "Customer description is required." });
            if (string.IsNullOrWhiteSpace(store))
                return BadRequest(new { success = false, message = "A store must be selected." });
            if (!AllowsStore(store)) return Denied();
            if (string.IsNullOrWhiteSpace(category))
                return BadRequest(new { success = false, message = "A customer category must be selected." });

            try
            {
                await using var connection = await OpenConnectionAsync(cancellationToken);
                await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

                await using (var duplicate = new MySqlCommand(
                    "SELECT COUNT(*) FROM tblcustomers WHERE Store = @Store AND Code = @Code;", connection, transaction))
                {
                    duplicate.Parameters.AddWithValue("@Store", store.Trim());
                    duplicate.Parameters.AddWithValue("@Code", code.Trim());
                    if (Convert.ToInt32(await duplicate.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture) > 0)
                        return Conflict(new { success = false, message = "A customer with this number already exists in the selected store." });
                }

                await using (var categoryCheck = new MySqlCommand(
                    "SELECT COUNT(*) FROM tblcustomercategories WHERE cust_cat_code = @Category;", connection, transaction))
                {
                    categoryCheck.Parameters.AddWithValue("@Category", category.Trim());
                    if (Convert.ToInt32(await categoryCheck.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture) == 0)
                        return BadRequest(new { success = false, message = "The selected customer category does not exist." });
                }

                var fields = GetEditablePayloadFields(payload);
                var columnTypes = await GetColumnTypesAsync(connection, transaction, fields.Select(x => x.Column), cancellationToken);
                if (fields.Any(x => x.Column == "bank_payment_reference") && !columnTypes.ContainsKey("bank_payment_reference"))
                    return Conflict(new { success = false, message = "Customer payment reference migration is required." });

                var insertColumns = new List<string> { "Code", "Store" };
                var parameterNames = new List<string> { "@Code", "@Store" };
                await using var insert = new MySqlCommand { Connection = connection, Transaction = transaction };
                insert.Parameters.AddWithValue("@Code", code.Trim());
                insert.Parameters.AddWithValue("@Store", store.Trim());

                int index = 0;
                foreach (var field in fields)
                {
                    if (!columnTypes.TryGetValue(field.Column, out var columnType))
                        continue; // Ignore fields not present in this database's tblcustomers schema.

                    string parameterName = $"@p{index++}";
                    insertColumns.Add(field.Column);
                    parameterNames.Add(parameterName);
                    AddJsonParameter(insert, parameterName, field.Column, field.Value, columnType);
                }

                insert.CommandText = $"INSERT INTO tblcustomers ({string.Join(", ", insertColumns.Select(x => $"`{x}`"))}) VALUES ({string.Join(", ", parameterNames)});";
                await insert.ExecuteNonQueryAsync(cancellationToken);
                long newId = insert.LastInsertedId;
                await transaction.CommitAsync(cancellationToken);
                return Ok(new { success = true, id = newId, code = code.Trim(), store = store.Trim(), message = "Customer created successfully." });
            }
            catch (ArgumentException ex)
            {
                _logger.LogWarning(ex, "Invalid customer input while creating {CustomerCode}.", code);
                return BadRequest(new { success = false, message = ex.Message });
            }
            catch (MySqlException ex) when (ex.Number == 1062 && ex.Message.Contains("ux_customer_bank_payment_ref", StringComparison.OrdinalIgnoreCase))
            {
                return Conflict(new { success = false, message = "This bank payment reference is already assigned to another customer." });
            }
            catch (MySqlException ex) when (ex.Number == 1062)
            {
                _logger.LogWarning(ex, "Duplicate customer {CustomerCode} in store {StoreCode}.", code, store);
                return Conflict(new { success = false, message = "A customer with this number already exists in the selected store." });
            }
            catch (MySqlException ex) when (ex.Number == 1292 || ex.Number == 1366 || ex.Number == 1265)
            {
                _logger.LogWarning(ex, "Invalid customer field value while creating {CustomerCode}.", code);
                return BadRequest(new { success = false, message = "A customer field has an invalid date or numeric value. Check the entered values." });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to create customer {CustomerCode} for store {StoreCode}.", code, store);
                return StatusCode(500, new { success = false, message = "Unable to create customer. Check the API log for details." });
            }
        }

        // PUT api/customer-details/update?id=123 OR ?storeCode=001&customerCode=MAS003
        [HttpPut("update")]
        [CompanyOperation("PUT", "ERPEditCustomer", "id", "storeCode", "customerCode", MaxBodyBytes = 65536)]
        public async Task<IActionResult> UpdateCustomer(
            [FromQuery] int? id,
            [FromQuery] string? storeCode,
            [FromQuery] string? customerCode,
            [FromBody] JsonElement payload,
            CancellationToken cancellationToken)
        {
            if (!HasAccess) return Denied();
            if ((!id.HasValue || id.Value <= 0) &&
                (string.IsNullOrWhiteSpace(storeCode) || string.IsNullOrWhiteSpace(customerCode)))
                return BadRequest(new { success = false, message = "Customer ID, or store code and customer code, are required." });
            if (payload.ValueKind != JsonValueKind.Object)
                return BadRequest(new { success = false, message = "A customer object is required." });

            if (!string.IsNullOrWhiteSpace(storeCode) && !AllowsStore(storeCode)) return Denied();
            var scope = CurrentScope!;
            var fields = GetEditablePayloadFields(payload);
            if (fields.Count == 0)
                return BadRequest(new { success = false, message = "No editable customer fields were supplied." });

            try
            {
                await using var connection = await OpenConnectionAsync(cancellationToken);
                var columnTypes = await GetColumnTypesAsync(connection, null, fields.Select(x => x.Column), cancellationToken);
                if (fields.Any(x => x.Column == "bank_payment_reference") && !columnTypes.ContainsKey("bank_payment_reference"))
                    return Conflict(new { success = false, message = "Customer payment reference migration is required." });
                var validFields = fields.Where(x => columnTypes.ContainsKey(x.Column)).ToList();
                if (validFields.Count == 0)
                    return BadRequest(new { success = false, message = "No supplied fields exist in the customer database table." });

                string whereClause = id.HasValue && id.Value > 0
                    ? "ID = @CustomerID"
                    : "Store = @StoreCode AND Code = @CustomerCode";
                if (id is > 0 && !string.IsNullOrWhiteSpace(storeCode))
                    whereClause += " AND Store = @StoreCode";
                whereClause += CompanyAssignedStores.Filter(scope, "Store");
                var setParts = validFields.Select((x, i) => $"`{x.Column}` = @p{i}").ToArray();
                string sql = $"UPDATE tblcustomers SET {string.Join(", ", setParts)} WHERE {whereClause};";
                await using var command = new MySqlCommand(sql, connection);
                if (id.HasValue && id.Value > 0)
                    command.Parameters.AddWithValue("@CustomerID", id.Value);
                else
                {
                    command.Parameters.AddWithValue("@StoreCode", storeCode!.Trim());
                    command.Parameters.AddWithValue("@CustomerCode", customerCode!.Trim());
                }

                if (id is > 0 && !string.IsNullOrWhiteSpace(storeCode))
                    command.Parameters.AddWithValue("@StoreCode", storeCode.Trim());
                CompanyAssignedStores.Bind(command, scope);
                for (int i = 0; i < validFields.Count; i++)
                    AddJsonParameter(command, $"@p{i}", validFields[i].Column, validFields[i].Value, columnTypes[validFields[i].Column]);

                int affected = await command.ExecuteNonQueryAsync(cancellationToken);
                if (affected == 0)
                {
                    string verifySql = $"SELECT COUNT(*) FROM tblcustomers WHERE {whereClause};";
                    await using var verify = new MySqlCommand(verifySql, connection);
                    if (id.HasValue && id.Value > 0)
                        verify.Parameters.AddWithValue("@CustomerID", id.Value);
                    else
                    {
                        verify.Parameters.AddWithValue("@StoreCode", storeCode!.Trim());
                        verify.Parameters.AddWithValue("@CustomerCode", customerCode!.Trim());
                    }
                    if (id is > 0 && !string.IsNullOrWhiteSpace(storeCode))
                        verify.Parameters.AddWithValue("@StoreCode", storeCode.Trim());
                    CompanyAssignedStores.Bind(verify, scope);
                    if (Convert.ToInt32(await verify.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture) == 0)
                        return NotFound(new { success = false, message = "Customer was not found." });
                }

                return Ok(new { success = true, message = "Customer updated successfully." });
            }
            catch (ArgumentException ex)
            {
                _logger.LogWarning(ex, "Invalid customer input while updating customer.");
                return BadRequest(new { success = false, message = ex.Message });
            }
            catch (MySqlException ex) when (ex.Number == 1062)
            {
                return Conflict(new { success = false, message = "The bank payment reference or another unique customer field is already in use." });
            }
            catch (MySqlException ex) when (ex.Number == 1292 || ex.Number == 1366 || ex.Number == 1265)
            {
                _logger.LogWarning(ex, "Invalid customer field value while updating customer.");
                return BadRequest(new { success = false, message = "A customer field has an invalid date or numeric value. Check the entered values." });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to update customer.");
                return StatusCode(500, new { success = false, message = "Unable to update customer." });
            }
        }

        // DELETE api/customer-details/delete?storeCode=001&customerCode=MAS003
        // Only deletes a customer with zero balance. Foreign-key restrictions remain enforced by MySQL.
        [HttpDelete("delete")]
        [CompanyOperation("DELETE", "ERPEditCustomer", "storeCode", "customerCode")]
        public async Task<IActionResult> DeleteCustomer(
            [FromQuery] string storeCode,
            [FromQuery] string customerCode,
            CancellationToken cancellationToken)
        {
            if (!HasAccess) return Denied();
            if (string.IsNullOrWhiteSpace(storeCode) || string.IsNullOrWhiteSpace(customerCode))
                return BadRequest(new { success = false, message = "Store code and customer code are required." });

            if (!AllowsStore(storeCode)) return Denied();

            try
            {
                await using var connection = await OpenConnectionAsync(cancellationToken);
                await using var command = new MySqlCommand(@"
                    DELETE FROM tblcustomers
                    WHERE Store = @StoreCode AND Code = @CustomerCode
                      AND COALESCE(balance, 0) = 0;", connection);
                command.Parameters.AddWithValue("@StoreCode", storeCode.Trim());
                command.Parameters.AddWithValue("@CustomerCode", customerCode.Trim());
                int affected = await command.ExecuteNonQueryAsync(cancellationToken);
                if (affected > 0)
                    return Ok(new { success = true, message = "Customer deleted successfully." });

                await using var check = new MySqlCommand(@"
                    SELECT balance FROM tblcustomers
                    WHERE Store = @StoreCode AND Code = @CustomerCode LIMIT 1;", connection);
                check.Parameters.AddWithValue("@StoreCode", storeCode.Trim());
                check.Parameters.AddWithValue("@CustomerCode", customerCode.Trim());
                object? balance = await check.ExecuteScalarAsync(cancellationToken);
                if (balance == null)
                    return NotFound(new { success = false, message = "Customer was not found." });
                return Conflict(new { success = false, message = "This customer has an outstanding balance and cannot be deleted." });
            }
            catch (MySqlException ex) when (ex.Number == 1451 || ex.Number == 1452)
            {
                _logger.LogWarning(ex, "Customer {CustomerCode} in store {StoreCode} is referenced by other records.", customerCode, storeCode);
                return Conflict(new { success = false, message = "This customer is linked to other records and cannot be deleted." });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to delete customer {CustomerCode} for store {StoreCode}.", customerCode, storeCode);
                return StatusCode(500, new { success = false, message = "Unable to delete customer." });
            }
        }

        private static List<(string Column, JsonElement Value)> GetEditablePayloadFields(JsonElement payload)
        {
            var fields = new List<(string Column, JsonElement Value)>();
            foreach (var property in payload.EnumerateObject())
            {
                string? column = EditableColumns.FirstOrDefault(x =>
                    string.Equals(x, property.Name, StringComparison.OrdinalIgnoreCase));
                if (column != null && !fields.Any(x => x.Column.Equals(column, StringComparison.OrdinalIgnoreCase)))
                    fields.Add((column, property.Value));
            }
            return fields;
        }

        // Read actual MySQL column types so empty numeric/date inputs are converted correctly,
        // rather than relying on a guessed list of numeric fields.
        private static async Task<Dictionary<string, ColumnInfo>> GetColumnTypesAsync(
            MySqlConnection connection,
            MySqlTransaction? transaction,
            IEnumerable<string> columns,
            CancellationToken cancellationToken)
        {
            string[] names = columns.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var result = new Dictionary<string, ColumnInfo>(StringComparer.OrdinalIgnoreCase);
            if (names.Length == 0) return result;

            var parameterNames = names.Select((_, i) => $"@c{i}").ToArray();
            string sql = $@"
                SELECT COLUMN_NAME, DATA_TYPE, IS_NULLABLE, COLUMN_DEFAULT
                FROM INFORMATION_SCHEMA.COLUMNS
                WHERE TABLE_SCHEMA = DATABASE()
                  AND TABLE_NAME = 'tblcustomers'
                  AND COLUMN_NAME IN ({string.Join(",", parameterNames)});";
            await using var command = new MySqlCommand(sql, connection, transaction);
            for (int i = 0; i < names.Length; i++)
                command.Parameters.AddWithValue(parameterNames[i], names[i]);

            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                result[reader.GetString("COLUMN_NAME")] = new ColumnInfo(
                    reader.GetString("DATA_TYPE").ToLowerInvariant(),
                    reader.GetString("IS_NULLABLE").Equals("YES", StringComparison.OrdinalIgnoreCase),
                    reader.IsDBNull(reader.GetOrdinal("COLUMN_DEFAULT")) ? null : reader.GetValue(reader.GetOrdinal("COLUMN_DEFAULT")));
            }
            return result;
        }

        private sealed record ColumnInfo(string DataType, bool IsNullable, object? DefaultValue);

        private static void AddJsonParameter(
            MySqlCommand command,
            string parameterName,
            string columnName,
            JsonElement value,
            ColumnInfo column)
        {
            string textValue = value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : value.ToString();
            bool empty = value.ValueKind == JsonValueKind.Null || value.ValueKind == JsonValueKind.Undefined ||
                         (value.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(textValue));
            string type = column.DataType;

            if (columnName.Equals("bank_payment_reference", StringComparison.OrdinalIgnoreCase))
            {
                if (value.ValueKind != JsonValueKind.String && value.ValueKind != JsonValueKind.Null)
                    throw new ArgumentException("Bank payment reference must be text.");
                string reference = textValue.Trim().ToUpperInvariant();
                if (reference.Length > 100 || reference.Any(char.IsControl))
                    throw new ArgumentException("Bank payment reference must be at most 100 characters and contain no control characters.");
                command.Parameters.AddWithValue(parameterName, reference.Length == 0 ? (object)DBNull.Value : reference);
                return;
            }

            // The requested default is applied for blank Birthday on BOTH create and edit.
            if (columnName.Equals("Birthday", StringComparison.OrdinalIgnoreCase) && empty)
            {
                command.Parameters.Add(parameterName, MySqlDbType.Date).Value = new DateTime(2000, 1, 1);
                return;
            }

            if (IsDateType(type))
            {
                if (empty)
                {
                    command.Parameters.Add(parameterName, type == "date" ? MySqlDbType.Date : MySqlDbType.DateTime).Value = DBNull.Value;
                    return;
                }
                if (!DateTime.TryParse(textValue, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out DateTime date) &&
                    !DateTime.TryParse(textValue, CultureInfo.CurrentCulture, DateTimeStyles.AllowWhiteSpaces, out date))
                    throw new ArgumentException($"{columnName} must contain a valid date.");
                command.Parameters.Add(parameterName, type == "date" ? MySqlDbType.Date : MySqlDbType.DateTime).Value = date;
                return;
            }

            if (IsNumericType(type))
            {
                if (empty)
                {
                    object emptyValue = column.IsNullable ? DBNull.Value :
                        column.DefaultValue != null ? ConvertNumericDefault(column.DefaultValue, type, columnName) : NumericZero(type);
                    command.Parameters.AddWithValue(parameterName, emptyValue);
                    return;
                }

                if (!TryConvertNumeric(value, type, out object numericValue))
                    throw new ArgumentException($"{columnName} must contain a valid numeric value.");
                command.Parameters.AddWithValue(parameterName, numericValue);
                return;
            }

            if (type == "bit" || type == "boolean")
            {
                if (empty)
                {
                    command.Parameters.AddWithValue(parameterName, column.IsNullable ? DBNull.Value : 0);
                    return;
                }
                bool boolValue = value.ValueKind == JsonValueKind.True ||
                    (value.ValueKind == JsonValueKind.String && bool.TryParse(textValue, out bool parsed) && parsed) ||
                    textValue == "1";
                command.Parameters.AddWithValue(parameterName, boolValue ? 1 : 0);
                return;
            }

            command.Parameters.AddWithValue(parameterName, empty ? (object)string.Empty : textValue);
        }

        private static bool IsDateType(string type) =>
            type is "date" or "datetime" or "timestamp";

        private static bool IsNumericType(string type) =>
            type is "tinyint" or "smallint" or "mediumint" or "int" or "integer" or "bigint" or
            "decimal" or "numeric" or "float" or "double" or "real" or "year";

        private static bool TryConvertNumeric(JsonElement value, string type, out object result)
        {
            result = 0;
            string textValue = value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : value.ToString();
            if (type is "tinyint" or "smallint" or "mediumint" or "int" or "integer" or "bigint" or "year")
            {
                if (long.TryParse(textValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out long integer) ||
                    long.TryParse(textValue, NumberStyles.Integer, CultureInfo.CurrentCulture, out integer))
                {
                    result = integer;
                    return true;
                }
                return false;
            }
            if (decimal.TryParse(textValue, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal decimalValue) ||
                decimal.TryParse(textValue, NumberStyles.Number, CultureInfo.CurrentCulture, out decimalValue))
            {
                result = decimalValue;
                return true;
            }
            if (double.TryParse(textValue, NumberStyles.Float, CultureInfo.InvariantCulture, out double doubleValue))
            {
                result = doubleValue;
                return true;
            }
            return false;
        }

        private static object ConvertNumericDefault(object value, string type, string columnName)
        {
            string text = Convert.ToString(value, CultureInfo.InvariantCulture) ?? "0";
            if (type is "tinyint" or "smallint" or "mediumint" or "int" or "integer" or "bigint" or "year")
                return long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long integer) ? integer : 0L;
            return decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal number) ? number : 0m;
        }

        private static object NumericZero(string type) =>
            type is "tinyint" or "smallint" or "mediumint" or "int" or "integer" or "bigint" or "year" ? 0L : 0m;

        private CompanyScope? CurrentScope => HttpContext.Items[OperationalCompanySessions.ScopeItem] as CompanyScope;

        private bool HasAccess => CurrentScope is { } scope &&
            scope.Permissions.TryGetValue("ERPEditCustomer", out var permission) && permission == 1;

        private bool AllowsStore(string? store) => CurrentScope is { } scope &&
            !string.IsNullOrWhiteSpace(store) && CompanyAssignedStores.Allows(scope, store.Trim());

        private IActionResult Denied() => StatusCode(403, new { success = false, message = "Customer access denied." });

        private Task<MySqlConnection> OpenConnectionAsync(CancellationToken cancellationToken) =>
            CompanyOperationalConnection.OpenAsync(HttpContext,
                () => throw new InvalidOperationException("A validated company scope is required."), cancellationToken);

        private static Dictionary<string, object?> ReadRow(MySqlDataReader reader)
        {
            var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < reader.FieldCount; i++)
                row[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i);
            return row;
        }

        private static string GetString(JsonElement payload, string propertyName)
        {
            JsonElement value = default;
            bool found = payload.TryGetProperty(propertyName, out value);
            if (!found)
            {
                foreach (var property in payload.EnumerateObject())
                {
                    if (property.Name.Equals(propertyName, StringComparison.OrdinalIgnoreCase))
                    {
                        value = property.Value;
                        found = true;
                        break;
                    }
                }
            }
            if (!found || value.ValueKind == JsonValueKind.Null) return string.Empty;
            return value.ValueKind == JsonValueKind.String ? (value.GetString() ?? string.Empty).Trim() : value.ToString().Trim();
        }
    }
}
