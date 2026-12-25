using LegendSystems.API.Authentication;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using MySqlConnector;
using System.Text.Json;

namespace LegendSystems.API.Controllers
{
    [ApiController]
    [Route("api/multistore")]
    [Authorize]
    public class MultiStoreController : ControllerBase, IAsyncActionFilter
    {
        private readonly ILogger<MultiStoreController> _logger;

        public MultiStoreController(
            ILogger<MultiStoreController> logger)
        {
            _logger = logger;
        }

        [NonAction]
        public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
        {
            if (CompanyAssignedStores.Resolve(context.HttpContext) is not CompanyScope scope ||
                !scope.Permissions.TryGetValue("ERPEditStore", out var permission) || permission != 1)
            {
                context.Result = new StatusCodeResult(403);
                return;
            }

            await next();
        }

        // Only these database columns can be inserted or updated
        // through this controller. ID and flag are handled separately.
        private static readonly string[] EditableColumns =
        {
            "code", "description",
            "address_1", "address_2", "address_3", "address_4",
            "address_5", "address_6", "address_7", "address_8",
            "tel", "cell", "email",
            "tax_invoice", "credit_note", "quotation", "sales_order",
            "purchase_order", "supplier_invoice", "grn",
            "returndebit", "payout", "proforma",
            "Info1", "Info2", "Info3", "Info4", "Info5",
            "code_1", "code_2", "code_3", "code_4", "code_5",
            "code_6", "code_7", "code_8", "code_9", "code_10",
            "code_11", "code_12",
            "BankDetails", "Message1", "Message2", "Message3",
            "CurrencySymbol", "BOMCode", "interStore", "Status",
            "square_meter", "BaseCurrency", "systemCulture",
            "currencyNumber", "alias", "is_alias",
            "foreign", "country", "disabled", "category",
            "tax_regime", "cnpj_number", "ie_number", "company_uf",
            "retained_income", "storeRegion", "WhatsAppNumber",
            "latitude", "longitude", "estimated_cost"
        };

        private static readonly HashSet<string> AllowedColumns =
            new(EditableColumns, StringComparer.OrdinalIgnoreCase);

        private Task<MySqlConnection> OpenConnectionAsync(CancellationToken ct) =>
            CompanyOperationalConnection.OpenAsync(HttpContext,
                () => throw new InvalidOperationException("A validated company session is required."), ct);

        private CompanyScope Scope =>
            CompanyAssignedStores.Resolve(HttpContext) ?? throw new InvalidOperationException("Company scope required.");

        private static object? ReadJsonValue(JsonElement element)
        {
            return element.ValueKind switch
            {
                JsonValueKind.Null => DBNull.Value,
                JsonValueKind.Undefined => DBNull.Value,
                JsonValueKind.String => element.GetString(),
                JsonValueKind.True => 1,
                JsonValueKind.False => 0,
                JsonValueKind.Number => element.TryGetInt64(out var i)
                    ? i
                    : element.TryGetDecimal(out var d)
                        ? d
                        : element.GetDouble(),
                _ => throw new ArgumentException(
                    "Only simple text, number, boolean and null values are supported.")
            };
        }

        private static Dictionary<string, object?> ReadRecord(
            MySqlDataReader reader)
        {
            var result = new Dictionary<string, object?>(
                StringComparer.OrdinalIgnoreCase);

            for (var i = 0; i < reader.FieldCount; i++)
            {
                var name = reader.GetName(i);

                // Do not return the flag BLOB in normal API responses.
                if (name.Equals("flag", StringComparison.OrdinalIgnoreCase))
                    continue;

                result[name] = reader.IsDBNull(i)
                    ? null
                    : reader.GetValue(i);
            }

            return result;
        }

        private static Dictionary<string, object?> ReadRequest(
            JsonElement body,
            bool includeCode)
        {
            if (body.ValueKind != JsonValueKind.Object)
                throw new ArgumentException("A JSON object is required.");

            var values = new Dictionary<string, object?>(
                StringComparer.OrdinalIgnoreCase);

            foreach (var property in body.EnumerateObject())
            {
                var column = EditableColumns.FirstOrDefault(
                    x => x.Equals(property.Name,
                        StringComparison.OrdinalIgnoreCase));

                if (column == null)
                    continue;

                if (!includeCode &&
                    column.Equals("code", StringComparison.OrdinalIgnoreCase))
                    continue;

                values[column] = ReadJsonValue(property.Value);
            }

            return values;
        }

        [HttpGet("capabilities")]
        [CompanyOperation("GET", "ERPEditStore")]
        public IActionResult Capabilities() => Ok(new
        {
            canCreate = Scope.ErpAdministrator,
            canUpdate = true,
            canEditRestrictedFields = Scope.ErpAdministrator,
            canDelete = false
        });

        // GET: api/multistore/list
        [HttpGet("list")]
        [CompanyOperation("GET", "ERPEditStore")]
        public async Task<IActionResult> GetList(
            CancellationToken cancellationToken)
        {
            try
            {
                var scope = CompanyAssignedStores.Resolve(HttpContext);
                await using var connection = await OpenConnectionAsync(cancellationToken);

                var sql = @"SELECT code, description FROM tblmultistore WHERE 1=1" +
                    CompanyAssignedStores.Filter(scope, "code") + " ORDER BY code;";

                await using var command =
                    new MySqlCommand(sql, connection);
                CompanyAssignedStores.Bind(command, scope);

                await using var reader =
                    await command.ExecuteReaderAsync(cancellationToken);

                var stores = new List<Dictionary<string, object?>>();

                while (await reader.ReadAsync(cancellationToken))
                    stores.Add(ReadRecord(reader));

                return Ok(new
                {
                    success = true,
                    message = "Stores loaded successfully.",
                    data = stores
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading stores.");

                return StatusCode(500, new
                {
                    success = false,
                    message = "Unable to load stores."
                });
            }
        }

        // GET: api/multistore/details/001
        [HttpGet("details/{code}")]
        [CompanyOperation("GET", "ERPEditStore")]
        public async Task<IActionResult> GetDetails(
            string code,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(code))
                return BadRequest(new
                {
                    success = false,
                    message = "Store code is required."
                });

            try
            {
                var scope = CompanyAssignedStores.Resolve(HttpContext);
                await using var connection = await OpenConnectionAsync(cancellationToken);

                var sql = @"SELECT * FROM tblmultistore WHERE code = @Code" +
                    CompanyAssignedStores.Filter(scope, "code") + " LIMIT 2;";

                await using var command =
                    new MySqlCommand(sql, connection);
                CompanyAssignedStores.Bind(command, scope);

                command.Parameters.AddWithValue("@Code", code.Trim());

                await using var reader =
                    await command.ExecuteReaderAsync(cancellationToken);

                if (!await reader.ReadAsync(cancellationToken))
                    return NotFound(new
                    {
                        success = false,
                        message = "Store not found."
                    });

                var store = ReadRecord(reader);

                if (await reader.ReadAsync(cancellationToken))
                    return Conflict(new
                    {
                        success = false,
                        message = "More than one store has this code. Store codes must be unique."
                    });

                return Ok(new
                {
                    success = true,
                    message = "Store loaded successfully.",
                    data = store
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "Error loading store {StoreCode}.", code);

                return StatusCode(500, new
                {
                    success = false,
                    message = "Unable to load store details."
                });
            }
        }

        // POST: api/multistore/create
        [HttpPost("create")]
        [CompanyOperation("POST", "ERPEditStore", MaxBodyBytes = 65536)]
        public async Task<IActionResult> Create(
            [FromBody] JsonElement body,
            CancellationToken cancellationToken)
        {
            try
            {
                if (!Scope.ErpAdministrator) return StatusCode(403);
                var values = ReadRequest(body, includeCode: true);

                if (!values.TryGetValue("code", out var codeValue) ||
                    codeValue == null ||
                    codeValue == DBNull.Value ||
                    string.IsNullOrWhiteSpace(codeValue.ToString()))
                {
                    return BadRequest(new
                    {
                        success = false,
                        message = "Store code is required."
                    });
                }

                values["code"] = codeValue.ToString()!.Trim();
                if (values["code"] is not string newCode || newCode.Length != 3 ||
                    !newCode.All(c => char.IsAsciiLetterOrDigit(c)))
                    return BadRequest(new { success = false, message = "Store code must contain three letters or digits." });

                await using var connection = await OpenConnectionAsync(cancellationToken);

                var columns = values.Keys.ToList();

                var columnSql = string.Join(", ",
                    columns.Select(x => $"`{x}`"));

                var parameterSql = string.Join(", ",
                    columns.Select((x, i) => $"@p{i}"));

                var sql = $@"
                    INSERT INTO tblmultistore ({columnSql})
                    VALUES ({parameterSql});";

                await using var command =
                    new MySqlCommand(sql, connection);

                for (var i = 0; i < columns.Count; i++)
                {
                    command.Parameters.AddWithValue(
                        $"@p{i}", values[columns[i]] ?? DBNull.Value);
                }

                await command.ExecuteNonQueryAsync(cancellationToken);

                return Ok(new
                {
                    success = true,
                    message = "Store created successfully.",
                    code = values["code"]
                });
            }
            catch (MySqlException ex) when (ex.Number == 1062)
            {
                return Conflict(new
                {
                    success = false,
                    message = "This store code or one of its document prefixes is already in use."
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
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error creating store.");

                return StatusCode(500, new
                {
                    success = false,
                    message = "Unable to create store."
                });
            }
        }

        // PUT: api/multistore/update/001
        [HttpPut("update/{code}")]
        [CompanyOperation("PUT", "ERPEditStore", MaxBodyBytes = 65536)]
        public async Task<IActionResult> Update(
            string code,
            [FromBody] JsonElement body,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(code))
                return BadRequest(new
                {
                    success = false,
                    message = "Store code is required."
                });

            try
            {
                // Code supplied in the body is deliberately ignored.
                // The route code identifies the existing store.
                if (!CompanyAssignedStores.Allows(Scope, code.Trim())) return StatusCode(403);
                var values = ReadRequest(body, includeCode: false);
                // Document counters and prefixes require a separately reviewed maintenance workflow.
                foreach (var key in new[] { "tax_invoice", "credit_note", "quotation", "sales_order",
                    "purchase_order", "supplier_invoice", "grn", "returndebit", "payout", "proforma",
                    "code_1", "code_2", "code_3", "code_4", "code_5", "code_6", "code_7", "code_8",
                    "code_9", "code_10", "code_11", "code_12" })
                    values.Remove(key);
                if (!Scope.ErpAdministrator && values.Keys.Any(k =>
                    new[] { "disabled", "Status", "interStore", "BaseCurrency", "CurrencySymbol",
                        "currencyNumber", "foreign", "country", "tax_regime", "retained_income",
                        "BankDetails", "BOMCode" }.Contains(k, StringComparer.OrdinalIgnoreCase)))
                    return StatusCode(403);

                if (values.Count == 0)
                    return BadRequest(new
                    {
                        success = false,
                        message = "No editable store fields were supplied."
                    });

                await using var connection = await OpenConnectionAsync(cancellationToken);

                var setSql = string.Join(", ",
                    values.Keys.Select((x, i) => $"`{x}` = @p{i}"));

                var sql = $@"
                    UPDATE tblmultistore
                    SET {setSql}
                    WHERE code = @OriginalCode" + CompanyAssignedStores.Filter(Scope, "code") + ";";

                await using var command =
                    new MySqlCommand(sql, connection);

                CompanyAssignedStores.Bind(command, Scope);
                var index = 0;

                foreach (var item in values)
                {
                    command.Parameters.AddWithValue(
                        $"@p{index++}", item.Value ?? DBNull.Value);
                }

                command.Parameters.AddWithValue(
                    "@OriginalCode", code.Trim());

                var affected =
                    await command.ExecuteNonQueryAsync(cancellationToken);

                if (affected == 0)
                {
                    // An unchanged record can also report zero affected rows.
                    await using var check = new MySqlCommand(
                        "SELECT COUNT(*) FROM tblmultistore WHERE code = @Code;",
                        connection);

                    check.Parameters.AddWithValue("@Code", code.Trim());

                    var exists = Convert.ToInt32(
                        await check.ExecuteScalarAsync(cancellationToken));

                    if (exists == 0)
                        return NotFound(new
                        {
                            success = false,
                            message = "Store not found."
                        });
                }

                return Ok(new
                {
                    success = true,
                    message = "Store updated successfully.",
                    code = code.Trim()
                });
            }
            catch (MySqlException ex) when (ex.Number == 1062)
            {
                return Conflict(new
                {
                    success = false,
                    message = "One of the document prefixes is already assigned to another store."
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
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "Error updating store {StoreCode}.", code);

                return StatusCode(500, new
                {
                    success = false,
                    message = "Unable to update store."
                });
            }
        }

        // DELETE: api/multistore/delete/001
        [HttpDelete("delete/{code}")]
        public IActionResult Delete(string code, CancellationToken cancellationToken) =>
            StatusCode(403, new { success = false, message = "Store deletion is disabled pending dependency validation." });

        // Retained for review; not exposed as an action.
        private async Task<IActionResult> DeleteCore(
            string code,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(code))
                return BadRequest(new
                {
                    success = false,
                    message = "Store code is required."
                });

            try
            {
                await using var connection = await OpenConnectionAsync(cancellationToken);

                const string sql = @"
                    DELETE FROM tblmultistore
                    WHERE code = @Code;";

                await using var command =
                    new MySqlCommand(sql, connection);

                command.Parameters.AddWithValue("@Code", code.Trim());

                var affected =
                    await command.ExecuteNonQueryAsync(cancellationToken);

                if (affected == 0)
                    return NotFound(new
                    {
                        success = false,
                        message = "Store not found."
                    });

                return Ok(new
                {
                    success = true,
                    message = "Store deleted successfully."
                });
            }
            catch (MySqlException ex) when (ex.Number == 1451)
            {
                return Conflict(new
                {
                    success = false,
                    message = "This store cannot be deleted because other records reference it."
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "Error deleting store {StoreCode}.", code);

                return StatusCode(500, new
                {
                    success = false,
                    message = "Unable to delete store."
                });
            }
        }
    }
}
