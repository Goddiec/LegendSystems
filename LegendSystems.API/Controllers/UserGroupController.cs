using LegendSystems.API.Authentication;
using System.Data;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;

namespace LegendSystems.API.Controllers
{
    [ApiController]
    [Route("api/usergroups")]
    [Authorize]
    public sealed class UserGroupController : ControllerBase
    {
        private readonly ILogger<UserGroupController> _logger;

        // Only these legacy permission columns may be read or updated through this API.
        private static readonly string[] PermissionColumns =
        {
            "POSCashSales",
            "POSCardSales",
            "POSAccountSales",
            "POSPayout",
            "POSRefundTaxShift",
            "POSLineDiscount",
            "POSSalesDiscount",
            "POSPriceOverRide",
            "POSSelectPrice",
            "POSCashWithdrawal",
            "POSAccessCashup",
            "POSShowCashupTotals",
            "POSVoidLine",
            "POSVoidSale",
            "POSOpenDrawer",
            "POSTogglePrinter",
            "POSReprintDocument",
            "POSAllowSaveSale",
            "POSExitPOS",
            "POSSplitTender",
            "POSAllowPriceChange",
            "ERPProcessCashbook",
            "ERPEditItem",
            "ERPInventoryJournal",
            "ERPJournalEntry",
            "ERPStocktake",
            "ERPShowQty",
            "ERPEditCustomer",
            "ERPCustomerCategory",
            "ERPTaxinvoice",
            "ERPCreditNote",
            "ERPQuotation",
            "ERPSalesOrder",
            "ERPCustomerDicount",
            "ERPCustomerLineDiscount",
            "ERPEditSupplier",
            "ERPSupplierCategory",
            "ERPPurchaseOrder",
            "ERPSupplierInvoice",
            "ERPGRN",
            "ERPReturnDebit",
            "ERPSupplierDiscount",
            "ERPSupplierLineDiscount",
            "ERPEditGL",
            "ERPBudget",
            "ERPApproveGL",
            "ERPItemCategory",
            "ERPPriceChange",
            "ERPReports",
            "ERPZoomSupplier",
            "ERPZoomCustomer",
            "ERPZoomGL",
            "ERPZoomItem",
            "ERPParameters",
            "ERPUserAccount",
            "ERPUserGroups",
            "ERPRunYearEnd",
            "ERPImportPasteldb",
            "ERPCRM",
            "ERPMarketing",
            "ERPAirTime",
            "ERPKIP",
            "ERPOrderApp",
            "ERPLogistics",
            "ERPSupport",
            "ERPProudction",
            "ERPAI",
            "ERPPOS",
            "ERPRestoreBackup",
            "ERPEditStore",
            "ERPEditProcessDates",
            "ERPEditSellingPrice",
            "ERPAllTransactions",
            "POSAllowNegativeStock",
            "ERPProcurementManagement",
            "ERPRemoveOnHold",
            "ERPBankRecon",
            "ERPBulkEdit",
            "ERPProforma",
            "POSCreditNote",
            "POSReprintInvoice",
            "ERPAllCustomers",
            "ERPGlobalDiscount",
            "ERPLineDiscount",
            "ERPFloat",
            "ERPCashup",
            "ERPBlindCashup",
            "ERPReference",
            "POSCopyInvoice",
            "ERPMRP",
            "ERPCopyInvoice",
            "ERPHideCostPrice",
            "ERPCloseCashup",
            "ERPProcessInventoryJournal",
            "ERPProcessIBT",
            "ERPReportsGeneralLedger",
            "ERPReportsCustomers",
            "ERPReportsSuppliers",
            "ERPReportsInventory",
            "ERPReportsPOS",
            "ERPReportsLaybye",
            "ERPReportsPayouts",
            "ERPReportsSystemAuditTrail", "ERPViewAuditTrail", "ERPViewAuditDetails", "ERPExportAuditTrail", "ERPViewSecurityAudit",
            "ERPReportsVoidItemListing",
            "ERPReportsUserListing",
            "ERPReportsCashupSummary",
            "ERPGRNPriceChange",
            "ERPChangeRep",
            "ERPSerialAddEdit",
            "ERPEnableDisableCust",
            "ERPCustomerDoc",
            "ERPCustomerAnalysis",
            "ERPCustomerDetailedLedger",
            "ERPCustomerBalance",
            "ERPOutstandingQuote",
            "ERPCustomerMonthly",
            "ERPCustomerList",
            "ERPCreditLimit",
            "ERPEditTaxInvoice",
            "ERPUpSell",
            "ERPAIChat",
            "ERPAIInsight",
            "ERPBTMode",
            "ERPFinancialDash",
            "ERPCustomerEditOnly",
            "ERPDeleteDoc"
        };

        internal static IReadOnlyList<string> SupportedPermissionColumns => PermissionColumns;

        public UserGroupController(
            ILogger<UserGroupController> logger)
        {
            _logger = logger;
        }

        private IActionResult? ValidateCompanyScope()
        {
            var scope = HttpContext.Items[OperationalCompanySessions.ScopeItem] as CompanyScope;
            if (scope is null || !scope.ErpAdministrator ||
                !scope.Permissions.TryGetValue("ERPUserGroups", out var permission) || permission != 1)
                return StatusCode(403, new { success = false, message = "ERP administrator and user group permission are required." });
            return null;
        }

        private MySqlConnection CreateConnection() =>
            throw new InvalidOperationException("A validated central company session is required.");

        // Resolve the permission columns that actually exist in the connected company's
        // tblusergroups table. Different company databases may have different legacy
        // permission columns, so querying every possible column can cause MySQL error 1054.
        private async Task<List<string>> GetExistingPermissionColumnsAsync(
            MySqlConnection connection,
            CancellationToken cancellationToken,
            MySqlTransaction? transaction = null)
        {
            const string sql = @"
				SELECT COLUMN_NAME
				FROM INFORMATION_SCHEMA.COLUMNS
				WHERE TABLE_SCHEMA = DATABASE()
				  AND TABLE_NAME = 'tblusergroups';";

            var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            await using var command = new MySqlCommand(sql, connection, transaction);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);

            while (await reader.ReadAsync(cancellationToken))
                existing.Add(reader.GetString(0));

            return PermissionColumns.Where(existing.Contains).ToList();
        }

        private static object EmptyNavigation() => new
        {
            exists = false,
            id = 0,
            code = 1,
            name = ""
        };

        private static async Task<object?> ReadBasicAsync(
            MySqlConnection connection,
            string sql,
            CancellationToken cancellationToken,
            MySqlParameter? parameter = null)
        {
            await using var command = new MySqlCommand(sql, connection);
            if (parameter != null) command.Parameters.Add(parameter);

            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken)) return null;

            return new
            {
                exists = true,
                id = Convert.ToInt32(reader["ID"]),
                code = reader["code"] == DBNull.Value ? 0 : Convert.ToInt32(reader["code"]),
                name = reader["name"]?.ToString() ?? ""
            };
        }

        [HttpGet("list")]
        [CompanyOperation("GET", "ERPUserGroups")]
        public async Task<IActionResult> GetUserGroups(CancellationToken cancellationToken)
        {
            var scopeError = ValidateCompanyScope();
            if (scopeError != null)
                return scopeError;

            try
            {
                await using var connection = await CompanyOperationalConnection.OpenAsync(
                    HttpContext, CreateConnection, cancellationToken);

                const string sql = @"
                    SELECT ID, code, COALESCE(name, '') AS name
                    FROM tblusergroups
                    ORDER BY name, ID;";

                await using var command = new MySqlCommand(sql, connection);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);

                var groups = new List<object>();
                while (await reader.ReadAsync(cancellationToken))
                {
                    groups.Add(new
                    {
                        id = Convert.ToInt32(reader["ID"]),
                        code = reader["code"] == DBNull.Value ? 0 : Convert.ToInt32(reader["code"]),
                        name = reader["name"]?.ToString() ?? ""
                    });
                }

                return Ok(new { success = true, data = groups });
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load user groups.");
                return StatusCode(500, new { success = false, message = "Unable to load user groups." });
            }
        }

        [HttpGet("{id:int}")]
        [CompanyOperation("GET", "ERPUserGroups")]
        public async Task<IActionResult> GetUserGroup(int id, CancellationToken cancellationToken)
        {
            var scopeError = ValidateCompanyScope();
            if (scopeError != null)
                return scopeError;

            try
            {
                await using var connection = await CompanyOperationalConnection.OpenAsync(
                    HttpContext, CreateConnection, cancellationToken);

                var existingColumns = await GetExistingPermissionColumnsAsync(connection, cancellationToken);
                var selectedColumns = existingColumns.Count == 0
                    ? string.Empty
                    : ", " + string.Join(", ", existingColumns.Select(c => $"`{c}`"));

                var sql = $@"SELECT ID, code, COALESCE(name, '') AS name{selectedColumns}
                             FROM tblusergroups WHERE ID = @id LIMIT 1;";

                var data = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                await using (var command = new MySqlCommand(sql, connection))
                {
                    command.Parameters.AddWithValue("@id", id);
                    await using var reader = await command.ExecuteReaderAsync(cancellationToken);

                    if (!await reader.ReadAsync(cancellationToken))
                        return NotFound(new { success = false, message = "User group not found." });

                    data["id"] = Convert.ToInt32(reader["ID"]);
                    data["code"] = reader["code"] == DBNull.Value ? 0 : Convert.ToInt32(reader["code"]);
                    data["name"] = reader["name"]?.ToString() ?? "";

                    // Return every permission expected by the page. Missing legacy columns
                    // are represented as false and are safely ignored during updates.
                    foreach (var column in PermissionColumns)
                        data[column] = false;

                    foreach (var column in existingColumns)
                        data[column] = reader[column] != DBNull.Value && Convert.ToBoolean(reader[column]);
                }

                return Ok(new { success = true, data });
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load user group {UserGroupId}.", id);
                return StatusCode(500, new { success = false, message = "Unable to load user group." });
            }
        }

        [HttpGet("first")]
        [CompanyOperation("GET", "ERPUserGroups")]
        public async Task<IActionResult> GetFirstUserGroup(CancellationToken cancellationToken) =>
            await NavigateAsync("SELECT ID, code, name FROM tblusergroups ORDER BY ID ASC LIMIT 1",
                cancellationToken);

        [HttpGet("last")]
        [CompanyOperation("GET", "ERPUserGroups")]
        public async Task<IActionResult> GetLastUserGroup(CancellationToken cancellationToken) =>
            await NavigateAsync("SELECT ID, code, name FROM tblusergroups ORDER BY ID DESC LIMIT 1",
                cancellationToken);

        [HttpGet("previous/{id:int}")]
        [CompanyOperation("GET", "ERPUserGroups")]
        public async Task<IActionResult> GetPreviousUserGroup(int id, CancellationToken cancellationToken) =>
            await NavigateAsync("SELECT ID, code, name FROM tblusergroups WHERE ID < @id ORDER BY ID DESC LIMIT 1",
                cancellationToken, new MySqlParameter("@id", id));

        [HttpGet("next/{id:int}")]
        [CompanyOperation("GET", "ERPUserGroups")]
        public async Task<IActionResult> GetNextUserGroup(int id, CancellationToken cancellationToken) =>
            await NavigateAsync("SELECT ID, code, name FROM tblusergroups WHERE ID > @id ORDER BY ID ASC LIMIT 1",
                cancellationToken, new MySqlParameter("@id", id));

        private async Task<IActionResult> NavigateAsync(
            string sql,
            CancellationToken cancellationToken,
            MySqlParameter? parameter = null)
        {
            var scopeError = ValidateCompanyScope();
            if (scopeError != null)
                return scopeError;

            try
            {
                await using var connection = await CompanyOperationalConnection.OpenAsync(
                    HttpContext, CreateConnection, cancellationToken);
                var result = await ReadBasicAsync(connection, sql, cancellationToken, parameter);
                return Ok(result ?? EmptyNavigation());
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                _logger.LogError(ex, "User group navigation failed.");
                return StatusCode(500, new { success = false, message = "Unable to navigate user groups." });
            }
        }

        [HttpPost("create")]
        [CompanyOperation("POST", "ERPUserGroups", MaxBodyBytes = 65536)]
        public async Task<IActionResult> CreateUserGroup([FromBody] JsonElement request, CancellationToken cancellationToken)
        {
            var companyHeaderError = ValidateCompanyScope();
            if (companyHeaderError != null)
                return companyHeaderError;

            var name = GetString(request, "name")?.Trim();
            if (string.IsNullOrWhiteSpace(name))
                return BadRequest(new { success = false, message = "Group description is required." });

            await using var connection = await CompanyOperationalConnection.OpenAsync(HttpContext, CreateConnection, cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

            try
            {
                await using (var existsCommand = new MySqlCommand(
                    "SELECT COUNT(*) FROM tblusergroups WHERE LOWER(TRIM(name)) = LOWER(TRIM(@name));",
                    connection, (MySqlTransaction)transaction))
                {
                    existsCommand.Parameters.AddWithValue("@name", name);
                    if (Convert.ToInt32(await existsCommand.ExecuteScalarAsync(cancellationToken)) > 0)
                    {
                        await transaction.RollbackAsync(cancellationToken);
                        return Ok(new { success = true, alreadyExists = true, message = "User group already exists." });
                    }
                }

                int nextCode;
                await using (var codeCommand = new MySqlCommand(
                    "SELECT COALESCE(MAX(CAST(code AS SIGNED)), 0) + 1 FROM tblusergroups FOR UPDATE;",
                    connection, (MySqlTransaction)transaction))
                {
                    nextCode = Convert.ToInt32(await codeCommand.ExecuteScalarAsync(cancellationToken));
                }

                var columns = await GetExistingPermissionColumnsAsync(connection, cancellationToken, transaction);
                var columnSql = string.Concat(columns.Select(c => $", `{c}`"));
                var valueSql = string.Concat(columns.Select(c => $", @{c}"));
                long newId;
                await using (var insert = new MySqlCommand(
                    $"INSERT INTO tblusergroups (code, name{columnSql}) VALUES (@code, @name{valueSql});",
                    connection, (MySqlTransaction)transaction))
                {
                    insert.Parameters.AddWithValue("@code", nextCode);
                    insert.Parameters.AddWithValue("@name", name);
                    foreach (var column in columns)
                        insert.Parameters.AddWithValue("@" + column,
                            TryGetProperty(request, column, out var value) && ReadBoolean(value) ? 1 : 0);
                    await insert.ExecuteNonQueryAsync(cancellationToken);
                    newId = insert.LastInsertedId;
                }

                await transaction.CommitAsync(cancellationToken);
                return Ok(new { success = true, alreadyExists = false, code = nextCode, id = newId, message = "User group created successfully." });
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                await transaction.RollbackAsync(cancellationToken);
                _logger.LogError(ex, "Failed to create user group {GroupName}.", name);
                return StatusCode(500, new { success = false, message = "Unable to create user group." });
            }
        }

        [HttpPost("update")]
        [CompanyOperation("POST", "ERPUserGroups", MaxBodyBytes = 65536)]
        public async Task<IActionResult> UpdateUserGroup([FromBody] JsonElement request, CancellationToken cancellationToken)
        {
            var companyHeaderError = ValidateCompanyScope();
            if (companyHeaderError != null)
                return companyHeaderError;

            var id = GetInt(request, "id");
            var name = GetString(request, "name")?.Trim();

            if (id <= 0)
                return BadRequest(new { success = false, message = "A valid user group ID is required." });
            if (string.IsNullOrWhiteSpace(name))
                return BadRequest(new { success = false, message = "Group name is required." });

            try
            {
                await using var connection = await CompanyOperationalConnection.OpenAsync(HttpContext, CreateConnection, cancellationToken);

                var existingColumns = await GetExistingPermissionColumnsAsync(connection, cancellationToken);
                var suppliedColumns = existingColumns
                    .Where(c => TryGetProperty(request, c, out _))
                    .ToList();

                await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
                await using (var target = new MySqlCommand("SELECT code FROM tblusergroups WHERE ID = @id FOR UPDATE;", connection, transaction))
                {
                    target.Parameters.AddWithValue("@id", id);
                    var code = await target.ExecuteScalarAsync(cancellationToken);
                    if (code == null || code == DBNull.Value)
                        return NotFound(new { success = false, message = "User group not found." });
                    var scope = (CompanyScope)HttpContext.Items[OperationalCompanySessions.ScopeItem]!;
                    if (Convert.ToInt32(code) == scope.ErpGroupId &&
                        TryGetProperty(request, "ERPUserGroups", out var ownPermission) && !ReadBoolean(ownPermission))
                        return Conflict(new { success = false, message = "You cannot remove your own user group management permission." });
                }

                var assignments = new List<string> { "`name` = @name" };
                foreach (var column in suppliedColumns)
                    assignments.Add($"`{column}` = @{column}");

                var sql = $"UPDATE tblusergroups SET {string.Join(", ", assignments)} WHERE ID = @id;";

                await using var command = new MySqlCommand(sql, connection, transaction);
                command.Parameters.AddWithValue("@name", name);
                command.Parameters.AddWithValue("@id", id);

                foreach (var column in suppliedColumns)
                {
                    TryGetProperty(request, column, out var value);
                    command.Parameters.AddWithValue("@" + column, ReadBoolean(value) ? 1 : 0);
                }

                var affected = await command.ExecuteNonQueryAsync(cancellationToken);
                if (affected == 0)
                {
                    await using var check = new MySqlCommand(
                        "SELECT COUNT(*) FROM tblusergroups WHERE ID = @id;", connection, transaction);
                    check.Parameters.AddWithValue("@id", id);
                    if (Convert.ToInt32(await check.ExecuteScalarAsync(cancellationToken)) == 0)
                        return NotFound(new { success = false, message = "User group not found." });
                }

                await transaction.CommitAsync(cancellationToken);
                return Ok(new { success = true, message = "User group updated successfully." });
            }
            catch (MySqlException ex) when (ex.Number == 1062)
            {
                return Conflict(new { success = false, message = "A user group with that name already exists." });
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to update user group {UserGroupId}.", id);
                return StatusCode(500, new { success = false, message = "Unable to update user group." });
            }
        }

        [HttpPost("delete")]
        [CompanyOperation("POST", "ERPUserGroups", MaxBodyBytes = 65536)]
        public async Task<IActionResult> DeleteUserGroup([FromBody] JsonElement request, CancellationToken cancellationToken)
        {
            var companyHeaderError = ValidateCompanyScope();
            if (companyHeaderError != null)
                return companyHeaderError;

            var id = GetInt(request, "id");
            var name = GetString(request, "name")?.Trim();

            if (id <= 0 && string.IsNullOrWhiteSpace(name))
                return BadRequest(new { success = false, message = "User group ID or name is required." });

            try
            {
                await using var connection = await CompanyOperationalConnection.OpenAsync(HttpContext, CreateConnection, cancellationToken);

                await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
                int targetId, targetCode;
                await using (var target = new MySqlCommand(
                    id > 0 ? "SELECT ID, code FROM tblusergroups WHERE ID = @id FOR UPDATE;" :
                    "SELECT ID, code FROM tblusergroups WHERE name = @name FOR UPDATE;", connection, transaction))
                {
                    if (id > 0) target.Parameters.AddWithValue("@id", id);
                    else target.Parameters.AddWithValue("@name", name);
                    await using var reader = await target.ExecuteReaderAsync(cancellationToken);
                    if (!await reader.ReadAsync(cancellationToken))
                        return NotFound(new { success = false, message = "User group not found." });
                    targetId = Convert.ToInt32(reader["ID"]);
                    targetCode = Convert.ToInt32(reader["code"]);
                    if (await reader.ReadAsync(cancellationToken))
                        return Conflict(new { success = false, message = "Multiple groups match. Select a group by ID." });
                }
                var scope = (CompanyScope)HttpContext.Items[OperationalCompanySessions.ScopeItem]!;
                if (targetCode == scope.ErpGroupId)
                    return Conflict(new { success = false, message = "You cannot delete your own user group." });
                await using (var assigned = new MySqlCommand(
                    "SELECT COUNT(*) FROM tblusers WHERE group_id = @code;", connection, transaction))
                {
                    assigned.Parameters.AddWithValue("@code", targetCode);
                    if (Convert.ToInt64(await assigned.ExecuteScalarAsync(cancellationToken)) > 0)
                        return Conflict(new { success = false, message = "Reassign all users before deleting this group." });
                }
                await using var command = new MySqlCommand("DELETE FROM tblusergroups WHERE ID = @id;", connection, transaction);
                command.Parameters.AddWithValue("@id", targetId);
                await command.ExecuteNonQueryAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                return Ok(new { success = true, message = "User group deleted successfully." });
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to delete user group {UserGroupId}.", id);
                return StatusCode(500, new { success = false, message = "Unable to delete user group." });
            }
        }

        [HttpGet("user-groups")]
        [CompanyOperation("GET", "ERPUserGroups")]
        public async Task<IActionResult> GetUserGroupsForLookup(CancellationToken cancellationToken)
        {
            var scopeError = ValidateCompanyScope();
            if (scopeError != null)
                return scopeError;

            try
            {
                await using var connection = await CompanyOperationalConnection.OpenAsync(
                    HttpContext, CreateConnection, cancellationToken);
                const string sql = "SELECT code AS Number, name AS Description FROM tblusergroups ORDER BY name;";
                await using var command = new MySqlCommand(sql, connection);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                var rows = new List<object>();
                while (await reader.ReadAsync(cancellationToken))
                {
                    rows.Add(new
                    {
                        number = reader["Number"] == DBNull.Value ? 0 : Convert.ToInt32(reader["Number"]),
                        description = reader["Description"]?.ToString() ?? ""
                    });
                }
                return Ok(rows);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load user group lookup.");
                return StatusCode(500, new { success = false, message = "Unable to load user group lookup." });
            }
        }

        private static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
        {
            if (element.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in element.EnumerateObject())
                {
                    if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                    {
                        value = property.Value;
                        return true;
                    }
                }
            }
            value = default;
            return false;
        }

        private static string? GetString(JsonElement element, string name) =>
            TryGetProperty(element, name, out var value) && value.ValueKind != JsonValueKind.Null
                ? value.ToString()
                : null;

        private static int GetInt(JsonElement element, string name) =>
            TryGetProperty(element, name, out var value) && int.TryParse(value.ToString(), out var result)
                ? result
                : 0;

        private static bool ReadBoolean(JsonElement value) =>
            value.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.Number => value.TryGetInt32(out var n) && n != 0,
                JsonValueKind.String => bool.TryParse(value.GetString(), out var b) ? b :
                    value.GetString() == "1",
                _ => false
            };
    }
}
