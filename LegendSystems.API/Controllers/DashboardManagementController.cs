using LegendSystems.API.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;
using System.Text.Json;
using System.Linq;
using System.Text.RegularExpressions;

namespace LegendSystems.API.Controllers
{
    [ApiController]
    [Route("api/dashboard-management")]
    [Authorize]
    public sealed class DashboardManagementController : ControllerBase
    {
        private readonly ILogger<DashboardManagementController> _logger;

        private static readonly HashSet<string> AllowedDashboards = new(StringComparer.OrdinalIgnoreCase)
        {
            "Dashboard", "Treasury Dashboard", "Products Dashboard", "Inventory Dashboard",
            "Sales Dashboard", "Finance Dashboard", "Procurement Dashboard",
            "Manufacturing Dashboard", "HR Dashboard", "CRM Dashboard"
        };

        public DashboardManagementController(ILogger<DashboardManagementController> logger)
        { _logger = logger; }

        private CompanyScope? ValidatedCompany => HttpContext.Items[OperationalCompanySessions.ScopeItem] as CompanyScope;
        private IActionResult? ValidateCompany() => ValidatedCompany is null ? Forbid() : null;
        private MySqlConnection CreateConnection() => throw new InvalidOperationException("A central company session is required.");
        private int? CurrentUserId => ValidatedCompany is { } scope && scope.ErpUser > 0 && scope.ErpUser <= int.MaxValue ? (int)scope.ErpUser : null;
        private string CurrentUsername => ValidatedCompany?.Username ?? "";
        private Task<bool> CanManageDashboardsAsync(MySqlConnection cn, CancellationToken ct) =>
            Task.FromResult(ValidatedCompany is { } scope && scope.Permissions.TryGetValue("ERPUserGroups", out var permission) && permission == 1);

        private IActionResult ForbiddenDashboardManagement() => StatusCode(403, new
        { success = false, message = "You do not have permission to manage dashboard configuration. ERPUserGroups permission is required." });

        // GET api/dashboard-management/lookups
        [HttpGet("lookups")]
        [CompanyOperation("GET", "ERPUserGroups")]
        public async Task<IActionResult> GetLookups(CancellationToken ct)
        {
            var error = ValidateCompany(); if (error != null) return error;
            try
            {
                await using var cn = await CompanyOperationalConnection.OpenAsync(HttpContext, CreateConnection, ct);
                if (!await CanManageDashboardsAsync(cn, ct)) return ForbiddenDashboardManagement();
                var roles = new List<object>();
                await using (var cmd = new MySqlCommand("SELECT CAST(code AS UNSIGNED) AS id, TRIM(name) AS name FROM tblusergroups WHERE code REGEXP '^[0-9]+$' AND name IS NOT NULL AND TRIM(name)<>'' ORDER BY name", cn))
                await using (var rd = await cmd.ExecuteReaderAsync(ct))
                    while (await rd.ReadAsync(ct)) roles.Add(new { id = Convert.ToInt32(rd["id"]), name = Convert.ToString(rd["name"]) });

                var users = new List<object>();
                const string userSql = @"SELECT idx AS id, username, COALESCE(NULLIF(TRIM(description),''), username) AS displayName, group_id AS groupId
                                         FROM tblusers WHERE IFNULL(blocked,0)=0 ORDER BY displayName LIMIT 1000";
                await using (var cmd = new MySqlCommand(userSql, cn))
                await using (var rd = await cmd.ExecuteReaderAsync(ct))
                    while (await rd.ReadAsync(ct)) users.Add(new { id = Convert.ToInt32(rd["id"]), username = Convert.ToString(rd["username"]), displayName = Convert.ToString(rd["displayName"]), groupId = rd["groupId"] == DBNull.Value ? (int?)null : Convert.ToInt32(rd["groupId"]) });

                return Ok(new { success = true, data = new { roles, users } });
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return StatusCode(499); }
            catch (Exception ex) { _logger.LogError(ex, "Dashboard management lookups failed."); return StatusCode(500, new { success = false, message = "Unable to load dashboard role and user lists." }); }
        }

        // GET api/dashboard-management/configuration?scopeType=role&scopeTarget=2
        [HttpGet("configuration")]
        [CompanyOperation("GET", "ERPUserGroups", "scopeType", "scopeTarget")]
        public async Task<IActionResult> GetConfiguration([FromQuery] string scopeType = "company", [FromQuery] string? scopeTarget = null, CancellationToken ct = default)
        {
            var error = ValidateCompany(); if (error != null) return error;
            if (!ValidateScope(scopeType, scopeTarget, out var normalized, out var targetError)) return BadRequest(new { success = false, message = targetError });
            scopeTarget = normalized == "company" ? "0" : scopeTarget;
            try
            {
                await using var cn = await CompanyOperationalConnection.OpenAsync(HttpContext, CreateConnection, ct);
                if (!await CanManageDashboardsAsync(cn, ct)) return ForbiddenDashboardManagement();
                const string sql = @"SELECT id, scope_type AS scopeType, scope_target AS scopeTarget, default_dashboard AS defaultDashboard,
                    fallback_dashboard AS fallbackDashboard, remember_last AS rememberLast, inherit_role AS inheritRole,
                    default_period AS defaultPeriod, default_store AS defaultStore, refresh_interval AS refreshInterval,
                    dashboard_layout AS dashboardLayout, quick_links AS quickLinks, show_alerts AS showAlerts, allowed_dashboards AS allowedDashboards,
                    updated_by AS updatedBy, updated_at AS updatedAt
                    FROM tbldashboardconfiguration WHERE scope_type=@scopeType AND scope_target <=> @scopeTarget LIMIT 1";
                await using var cmd = new MySqlCommand(sql, cn);
                cmd.Parameters.AddWithValue("@scopeType", normalized); cmd.Parameters.AddWithValue("@scopeTarget", (object?)scopeTarget ?? DBNull.Value);
                await using var rd = await cmd.ExecuteReaderAsync(ct);
                if (!await rd.ReadAsync(ct)) return Ok(new { success = true, data = DefaultConfiguration(normalized, scopeTarget) });
                var data = new
                {
                    id = Convert.ToInt64(rd["id"]),
                    scopeType = Convert.ToString(rd["scopeType"]),
                    scopeTarget = rd["scopeTarget"] == DBNull.Value ? null : Convert.ToString(rd["scopeTarget"]),
                    defaultDashboard = Convert.ToString(rd["defaultDashboard"]),
                    fallbackDashboard = Convert.ToString(rd["fallbackDashboard"]),
                    rememberLast = Convert.ToBoolean(rd["rememberLast"]),
                    inheritRole = Convert.ToBoolean(rd["inheritRole"]),
                    defaultPeriod = Convert.ToString(rd["defaultPeriod"]),
                    defaultStore = VisibleStore(Convert.ToString(rd["defaultStore"])),
                    refreshInterval = Convert.ToInt32(rd["refreshInterval"]),
                    dashboardLayout = Convert.ToString(rd["dashboardLayout"]),
                    quickLinks = Convert.ToBoolean(rd["quickLinks"]),
                    showAlerts = Convert.ToBoolean(rd["showAlerts"]),
                    allowedDashboards = ParseDashboardList(Convert.ToString(rd["allowedDashboards"])),
                    updatedBy = Convert.ToString(rd["updatedBy"]),
                    updatedAt = Convert.ToDateTime(rd["updatedAt"])
                };
                return Ok(new { success = true, data });
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return StatusCode(499); }
            catch (Exception ex) { _logger.LogError(ex, "Dashboard configuration load failed."); return StatusCode(500, new { success = false, message = "Unable to load dashboard configuration." }); }
        }

        // PUT api/dashboard-management/configuration
        [HttpPut("configuration")]
        [CompanyOperation("PUT", "ERPUserGroups", MaxBodyBytes = 16384)]
        [RequestSizeLimit(16384)]
        public async Task<IActionResult> SaveConfiguration([FromBody] DashboardConfigurationRequest request, CancellationToken ct)
        {
            var error = ValidateCompany(); if (error != null) return error;
            if (request == null)
            {
                return BadRequest(new
                {
                    success = false,
                    message = "Configuration is required."
                });
            }

            if (!ValidateScope(request.ScopeType, request.ScopeTarget, out var scope, out var targetError))
            {
                return BadRequest(new
                {
                    success = false,
                    message = targetError
                });
            }
            if (!AllowedDashboards.Contains(request.DefaultDashboard ?? "") || !AllowedDashboards.Contains(request.FallbackDashboard ?? ""))
                return BadRequest(new { success = false, message = "The selected default or fallback dashboard is not supported." });
            if (request.DefaultPeriod is not ("current-month" or "previous-month" or "current-quarter" or "current-year" or "last-30-days"))
                return BadRequest(new { success = false, message = "Invalid default reporting period." });
            request.AllowedDashboards ??= new List<string> { "Dashboard" };
            request.AllowedDashboards = request.AllowedDashboards
                .Where(x => !string.IsNullOrWhiteSpace(x) && AllowedDashboards.Contains(x))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (!request.AllowedDashboards.Contains("Dashboard", StringComparer.OrdinalIgnoreCase))
                request.AllowedDashboards.Insert(0, "Dashboard");
            if (!request.AllowedDashboards.Contains(request.DefaultDashboard, StringComparer.OrdinalIgnoreCase))
                return BadRequest(new { success = false, message = "The default dashboard must be enabled in Dashboard access." });
            if (!request.AllowedDashboards.Contains(request.FallbackDashboard, StringComparer.OrdinalIgnoreCase))
                return BadRequest(new { success = false, message = "The fallback dashboard must be enabled in Dashboard access." });
            if (request.RefreshInterval < 0 || request.RefreshInterval > 3600)
                return BadRequest(new { success = false, message = "Refresh interval must be between 0 and 3600 seconds." });
            if (request.DefaultStore?.Length > 20 || request.DashboardLayout is not ("standard" or "compact" or "wide"))
                return BadRequest(new { success = false, message = "Invalid store or dashboard layout setting." });
            if (ValidatedCompany is not null && !string.IsNullOrWhiteSpace(request.DefaultStore) &&
                VisibleStore(request.DefaultStore).Length == 0)
                return StatusCode(403, new { success = false, message = "The default store must be assigned to your ERP account." });
            request.ScopeTarget = scope == "company" ? "0" : request.ScopeTarget;
            try
            {
                await using var cn = await CompanyOperationalConnection.OpenAsync(HttpContext, CreateConnection, ct);
                if (!await CanManageDashboardsAsync(cn, ct)) return ForbiddenDashboardManagement();
                await using var tx = await cn.BeginTransactionAsync(ct);
                const string sql = @"INSERT INTO tbldashboardconfiguration
                    (scope_type,scope_target,default_dashboard,fallback_dashboard,allowed_dashboards,remember_last,inherit_role,default_period,default_store,refresh_interval,dashboard_layout,quick_links,show_alerts,updated_by,updated_at)
                    VALUES (@scopeType,@scopeTarget,@defaultDashboard,@fallbackDashboard,@allowedDashboards,@rememberLast,@inheritRole,@defaultPeriod,@defaultStore,@refreshInterval,@dashboardLayout,@quickLinks,@showAlerts,@updatedBy,UTC_TIMESTAMP())
                    ON DUPLICATE KEY UPDATE default_dashboard=VALUES(default_dashboard),fallback_dashboard=VALUES(fallback_dashboard),allowed_dashboards=VALUES(allowed_dashboards),remember_last=VALUES(remember_last),inherit_role=VALUES(inherit_role),default_period=VALUES(default_period),default_store=VALUES(default_store),refresh_interval=VALUES(refresh_interval),dashboard_layout=VALUES(dashboard_layout),quick_links=VALUES(quick_links),show_alerts=VALUES(show_alerts),updated_by=VALUES(updated_by),updated_at=UTC_TIMESTAMP()";
                await using (var cmd = new MySqlCommand(sql, cn, (MySqlTransaction)tx))
                {
                    cmd.Parameters.AddWithValue("@scopeType", scope); cmd.Parameters.AddWithValue("@scopeTarget", (object?)request.ScopeTarget ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@defaultDashboard", request.DefaultDashboard); cmd.Parameters.AddWithValue("@fallbackDashboard", request.FallbackDashboard);
                    cmd.Parameters.AddWithValue("@allowedDashboards", JsonSerializer.Serialize(request.AllowedDashboards));
                    cmd.Parameters.AddWithValue("@rememberLast", request.RememberLast); cmd.Parameters.AddWithValue("@inheritRole", request.InheritRole);
                    cmd.Parameters.AddWithValue("@defaultPeriod", request.DefaultPeriod); cmd.Parameters.AddWithValue("@defaultStore", request.DefaultStore ?? "");
                    cmd.Parameters.AddWithValue("@refreshInterval", request.RefreshInterval); cmd.Parameters.AddWithValue("@dashboardLayout", request.DashboardLayout);
                    cmd.Parameters.AddWithValue("@quickLinks", request.QuickLinks); cmd.Parameters.AddWithValue("@showAlerts", request.ShowAlerts);
                    cmd.Parameters.AddWithValue("@updatedBy", CurrentUsername);
                    await cmd.ExecuteNonQueryAsync(ct);
                }
                await using (var audit = new MySqlCommand(@"INSERT INTO tbldashboardconfigurationaudit(scope_type,scope_target,action_name,configuration_json,changed_by,changed_at) VALUES(@scopeType,@scopeTarget,'SAVE',@json,@changedBy,UTC_TIMESTAMP())", cn, (MySqlTransaction)tx))
                {
                    audit.Parameters.AddWithValue("@scopeType", scope); audit.Parameters.AddWithValue("@scopeTarget", (object?)request.ScopeTarget ?? DBNull.Value);
                    audit.Parameters.AddWithValue("@json", JsonSerializer.Serialize(request)); audit.Parameters.AddWithValue("@changedBy", CurrentUsername);
                    await audit.ExecuteNonQueryAsync(ct);
                }
                await tx.CommitAsync(ct);
                return Ok(new { success = true, message = "Dashboard configuration saved successfully." });
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return StatusCode(499); }
            catch (Exception ex) { _logger.LogError(ex, "Dashboard configuration save failed."); return StatusCode(500, new { success = false, message = "Unable to save dashboard configuration." }); }
        }

        private string VisibleStore(string? value)
        {
            var code = value?.Trim() ?? "";
            return ValidatedCompany is { } scope && !scope.Stores.Contains(code, StringComparer.Ordinal) ? "" : code;
        }

        // GET api/dashboard-management/my-configuration
        // Resolves user override first, then role default, then company default.
        [HttpGet("my-configuration")]
        [CompanyOperation("GET", "dashboard-self-configuration")]
        public async Task<IActionResult> GetMyConfiguration(CancellationToken ct)
        {
            var error = ValidateCompany(); if (error != null) return error;
            if (CurrentUserId == null) return Unauthorized(new { success = false, message = "Unable to identify the signed-in user." });
            try
            {
                await using var cn = await CompanyOperationalConnection.OpenAsync(HttpContext, CreateConnection, ct);
                const string sql = @"SELECT c.id,COALESCE(c.scope_type,'company') AS scopeType,COALESCE(c.scope_target,'0') AS scopeTarget,
                    COALESCE(c.default_dashboard,'Dashboard') AS defaultDashboard,COALESCE(c.fallback_dashboard,'Dashboard') AS fallbackDashboard,
                    COALESCE(c.remember_last,0) AS rememberLast,COALESCE(c.inherit_role,1) AS inheritRole,
                    COALESCE(c.default_period,'current-month') AS defaultPeriod,COALESCE(c.default_store,'') AS defaultStore,
                    COALESCE(c.refresh_interval,0) AS refreshInterval,COALESCE(c.dashboard_layout,'standard') AS dashboardLayout,
                    COALESCE(c.quick_links,1) AS quickLinks,COALESCE(c.show_alerts,1) AS showAlerts,c.allowed_dashboards AS allowedDashboards,
                    IFNULL(g.ERPFinancialDash,0) AS canTreasuryDashboard
                    FROM tblusers u LEFT JOIN tblusergroups g ON CAST(g.code AS UNSIGNED)=u.group_id AND g.code REGEXP '^[0-9]+$' LEFT JOIN tbldashboardconfiguration c ON
                    (c.scope_type='user' AND c.scope_target=CAST(u.idx AS CHAR)) OR
                    (c.scope_type='role' AND c.scope_target=CAST(u.group_id AS CHAR)) OR
                    (c.scope_type='company' AND c.scope_target='0')
                    WHERE u.idx=@userId AND IFNULL(u.blocked,1)=0 ORDER BY FIELD(c.scope_type,'user','role','company') LIMIT 1";
                await using var cmd = new MySqlCommand(sql, cn); cmd.Parameters.AddWithValue("@userId", CurrentUserId.Value);
                await using var rd = await cmd.ExecuteReaderAsync(ct);
                if (!await rd.ReadAsync(ct)) return Ok(new { success = true, data = DefaultConfiguration("company", null) });
                var assigned = ParseDashboardList(rd["allowedDashboards"] == DBNull.Value ? null : Convert.ToString(rd["allowedDashboards"]));
                var effective = assigned.Where(d => d.Equals("Dashboard", StringComparison.OrdinalIgnoreCase) ||
                    (d.Equals("Treasury Dashboard", StringComparison.OrdinalIgnoreCase) && ValidatedCompany!.Permissions.TryGetValue("ERPFinancialDash", out var financialPermission) && financialPermission == 1)).ToList();
                if (!effective.Contains("Dashboard", StringComparer.OrdinalIgnoreCase)) effective.Insert(0, "Dashboard");
                var preferred = Convert.ToString(rd["defaultDashboard"]) ?? "Dashboard";
                var fallback = Convert.ToString(rd["fallbackDashboard"]) ?? "Dashboard";
                var result = new { scopeType = Convert.ToString(rd["scopeType"]), scopeTarget = rd["scopeTarget"] == DBNull.Value ? null : Convert.ToString(rd["scopeTarget"]), defaultDashboard = effective.Contains(preferred, StringComparer.OrdinalIgnoreCase) ? preferred : (effective.Contains(fallback, StringComparer.OrdinalIgnoreCase) ? fallback : "Dashboard"), fallbackDashboard = effective.Contains(fallback, StringComparer.OrdinalIgnoreCase) ? fallback : "Dashboard", allowedDashboards = effective, rememberLast = Convert.ToBoolean(rd["rememberLast"]), inheritRole = Convert.ToBoolean(rd["inheritRole"]), defaultPeriod = Convert.ToString(rd["defaultPeriod"]), defaultStore = VisibleStore(Convert.ToString(rd["defaultStore"])), refreshInterval = Convert.ToInt32(rd["refreshInterval"]), dashboardLayout = Convert.ToString(rd["dashboardLayout"]), quickLinks = Convert.ToBoolean(rd["quickLinks"]), showAlerts = Convert.ToBoolean(rd["showAlerts"]) };
                return Ok(new { success = true, data = result });
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return StatusCode(499); }
            catch (Exception ex) { _logger.LogError(ex, "Could not resolve the signed-in user's dashboard configuration."); return StatusCode(500, new { success = false, message = "Unable to resolve dashboard configuration." }); }
        }

        // GET api/dashboard-management/audit?limit=50
        [HttpGet("audit")]
        [CompanyOperation("GET", "ERPUserGroups", "limit")]
        public async Task<IActionResult> GetAudit([FromQuery] int limit = 50, CancellationToken ct = default)
        {
            var error = ValidateCompany(); if (error != null) return error;
            limit = Math.Clamp(limit, 1, 200);
            try
            {
                await using var cn = await CompanyOperationalConnection.OpenAsync(HttpContext, CreateConnection, ct);
                if (!await CanManageDashboardsAsync(cn, ct)) return ForbiddenDashboardManagement();
                const string sql = @"SELECT id,scope_type AS scopeType,scope_target AS scopeTarget,action_name AS actionName,changed_by AS changedBy,changed_at AS changedAt,configuration_json AS configurationJson FROM tbldashboardconfigurationaudit ORDER BY id DESC LIMIT @limit";
                await using var cmd = new MySqlCommand(sql, cn); cmd.Parameters.AddWithValue("@limit", limit);
                var rows = new List<object>(); await using var rd = await cmd.ExecuteReaderAsync(ct);
                while (await rd.ReadAsync(ct)) rows.Add(new { id = Convert.ToInt64(rd["id"]), scopeType = Convert.ToString(rd["scopeType"]), scopeTarget = rd["scopeTarget"] == DBNull.Value ? null : Convert.ToString(rd["scopeTarget"]), actionName = Convert.ToString(rd["actionName"]), changedBy = Convert.ToString(rd["changedBy"]), changedAt = Convert.ToDateTime(rd["changedAt"]), configuration = Convert.ToString(rd["configurationJson"]) });
                return Ok(new { success = true, data = rows });
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return StatusCode(499); }
            catch (Exception ex) { _logger.LogError(ex, "Dashboard configuration audit load failed."); return StatusCode(500, new { success = false, message = "Unable to load dashboard configuration history." }); }
        }

        private static bool ValidateScope(string? type, string? target, out string normalized, out string error)
        {
            normalized = (type ?? "").Trim().ToLowerInvariant(); error = "";
            if (normalized is not ("company" or "role" or "user")) { error = "Scope type must be company, role or user."; return false; }
            if (normalized == "company") { if (!string.IsNullOrWhiteSpace(target) && target != "0") { error = "Company scope does not accept a target."; return false; } return true; }
            if (string.IsNullOrWhiteSpace(target) || target.Length > 64 || !Regex.IsMatch(target, @"^[0-9]+$")) { error = "A valid numeric role ID or user ID is required for this scope."; return false; }
            return true;
        }

        private static List<string> ParseDashboardList(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return new List<string> { "Dashboard" };
            try
            {
                var values = JsonSerializer.Deserialize<List<string>>(json) ?? new List<string>();
                var valid = values.Where(x => AllowedDashboards.Contains(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (!valid.Contains("Dashboard", StringComparer.OrdinalIgnoreCase)) valid.Insert(0, "Dashboard");
                return valid;
            }
            catch { return new List<string> { "Dashboard" }; }
        }

        private static object DefaultConfiguration(string scope, string? target) => new { scopeType = scope, scopeTarget = target, defaultDashboard = "Dashboard", fallbackDashboard = "Dashboard", allowedDashboards = new List<string> { "Dashboard" }, rememberLast = false, inheritRole = true, defaultPeriod = "current-month", defaultStore = "", refreshInterval = 0, dashboardLayout = "standard", quickLinks = true, showAlerts = true };
    }

    public sealed class DashboardConfigurationRequest
    {
        public string ScopeType { get; set; } = "company";
        public string? ScopeTarget { get; set; }
        public string DefaultDashboard { get; set; } = "Dashboard";
        public string FallbackDashboard { get; set; } = "Dashboard";
        public List<string> AllowedDashboards { get; set; } = new() { "Dashboard" };
        public bool RememberLast { get; set; }
        public bool InheritRole { get; set; } = true;
        public string DefaultPeriod { get; set; } = "current-month";
        public string? DefaultStore { get; set; }
        public int RefreshInterval { get; set; }
        public string DashboardLayout { get; set; } = "standard";
        public bool QuickLinks { get; set; } = true;
        public bool ShowAlerts { get; set; } = true;
    }
}
