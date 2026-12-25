using LegendSystems.API.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using MySqlConnector;

namespace LegendSystems.API.Controllers
{
    [ApiController]
    [Route("api/sales-reps")]
    [Authorize]
    public sealed class SalesRepDetailsController : ControllerBase, IAsyncActionFilter
    {
        private readonly ILogger<SalesRepDetailsController> _logger;

        public SalesRepDetailsController(ILogger<SalesRepDetailsController> logger)
        {
            _logger = logger;
        }

        [NonAction]
        public async Task OnActionExecutionAsync(
            ActionExecutingContext context,
            ActionExecutionDelegate next)
        {
            var scope = CompanyAssignedStores.Resolve(context.HttpContext);
            if (scope is null || !scope.Permissions.TryGetValue("ERPChangeRep", out var allowed) || allowed != 1)
            {
                context.Result = new ForbidResult();
                return;
            }
            await next();
        }

        private MySqlConnection CreateConnection() =>
            throw new InvalidOperationException("A central company session is required.");

        private IActionResult HandleError(Exception ex, string operation)
        {
            _logger.LogError(ex, "Sales representative API error while attempting to {Operation}.", operation);
            return StatusCode(500, new { success = false, message = $"Unable to {operation}. Check the API log for details." });
        }

        private const string SelectColumns = "SELECT * FROM tblsalesman ";

        private static async Task<object?> ReadRecordAsync(MySqlConnection cn, string sql, object? parameter, CancellationToken ct)
        {
            await using var cmd = new MySqlCommand(sql, cn);
            if (parameter != null) cmd.Parameters.AddWithValue("@value", parameter);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) return null;
            var data = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < r.FieldCount; i++) data[r.GetName(i)] = await r.IsDBNullAsync(i, ct) ? null : r.GetValue(i);
            return data;
        }

        [HttpGet("list")]
        [CompanyOperation("GET", "ERPChangeRep", "search")]
        public async Task<IActionResult> List([FromQuery] string search = "", CancellationToken ct = default)
        {
            try
            {
                await using var cn = await CompanyOperationalConnection.OpenAsync(HttpContext, CreateConnection, ct);
                const string sql = @"SELECT ID, Code, Description, Blocked FROM tblsalesman
                    WHERE (@search = '' OR Code LIKE CONCAT('%', @search, '%') OR Description LIKE CONCAT('%', @search, '%'))
                    ORDER BY Code, ID";
                await using var cmd = new MySqlCommand(sql, cn); cmd.Parameters.AddWithValue("@search", search.Trim());
                var rows = new List<object>(); await using var r = await cmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct)) rows.Add(new { id = r.GetInt32("ID"), code = r.GetString("Code"), description = r.GetString("Description"), blocked = Convert.ToInt32(r["Blocked"]) });
                return Ok(new { success = true, data = rows });
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { return HandleError(ex, "load sales representatives"); }
        }

        [HttpGet("{id:int}")]
        [CompanyOperation("GET", "ERPChangeRep")]
        public async Task<IActionResult> GetById(int id, CancellationToken ct)
        {
            try
            {
                await using var cn = await CompanyOperationalConnection.OpenAsync(HttpContext, CreateConnection, ct);
                var data = await ReadRecordAsync(cn, SelectColumns + "WHERE ID = @value LIMIT 1", id, ct);
                return data == null ? NotFound(new { success = false, message = "Sales representative was not found." }) : Ok(new { success = true, data });
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { return HandleError(ex, "load sales representative"); }
        }

        [HttpGet("navigate/{direction}/{id:int?}")]
        [CompanyOperation("GET", "ERPChangeRep")]
        public async Task<IActionResult> Navigate(string direction, int? id, CancellationToken ct)
        {
            direction = direction.ToLowerInvariant();
            if ((direction is "next" or "previous") && (!id.HasValue || id.Value <= 0))
                return BadRequest(new { success = false, message = "A valid representative ID is required." });
            string sql = direction switch
            {
                "first" => SelectColumns + "ORDER BY Code, ID LIMIT 1",
                "last" => SelectColumns + "ORDER BY Code DESC, ID DESC LIMIT 1",
                "next" => SelectColumns + "WHERE (Code, ID) > (SELECT Code, ID FROM tblsalesman WHERE ID=@value) ORDER BY Code, ID LIMIT 1",
                "previous" => SelectColumns + "WHERE (Code, ID) < (SELECT Code, ID FROM tblsalesman WHERE ID=@value) ORDER BY Code DESC, ID DESC LIMIT 1",
                _ => ""
            };
            if (string.IsNullOrEmpty(sql)) return BadRequest(new { success = false, message = "Direction must be first, previous, next or last." });
            try
            {
                await using var cn = await CompanyOperationalConnection.OpenAsync(HttpContext, CreateConnection, ct);
                var data = await ReadRecordAsync(cn, sql, id, ct);
                if (data == null && direction is "next" or "previous") data = await ReadRecordAsync(cn, SelectColumns + (direction == "next" ? "ORDER BY Code DESC, ID DESC LIMIT 1" : "ORDER BY Code, ID LIMIT 1"), null, ct);
                return Ok(new { success = true, data });
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { return HandleError(ex, "navigate sales representatives"); }
        }

        [HttpPost("save")]
        [CompanyOperation("POST", "ERPChangeRep", MaxBodyBytes = 65536)]
        [RequestSizeLimit(65536)]
        public async Task<IActionResult> Save([FromBody] SalesRepDetailsRequest request, CancellationToken ct)
        {
            if (request == null || request.ID < 0 || string.IsNullOrWhiteSpace(request.Code) ||
                string.IsNullOrWhiteSpace(request.Description) || request.Blocked is not (0 or 1) ||
                request.TargetAmounts == null || request.TargetAmounts.Length != 5 ||
                request.TargetPercentages == null || request.TargetPercentages.Length != 5 ||
                request.TargetAmounts.Any(x => x < 0) || request.TargetPercentages.Any(x => x < 0 || x > 100))
                return BadRequest(new { success = false, message = "Invalid representative details, targets or commission percentages." });
            try
            {
                await using var cn = await CompanyOperationalConnection.OpenAsync(HttpContext, CreateConnection, ct);
                await using var tx = await cn.BeginTransactionAsync(ct);
                var code = request.Code.Trim();
                if (request.ID > 0)
                {
                    await using var existing = new MySqlCommand("SELECT Code FROM tblsalesman WHERE ID=@id FOR UPDATE", cn, tx);
                    existing.Parameters.AddWithValue("@id", request.ID);
                    var stored = await existing.ExecuteScalarAsync(ct);
                    if (stored == null) return NotFound(new { success = false, message = "Sales representative was not found." });
                    if (!string.Equals(Convert.ToString(stored), code, StringComparison.Ordinal))
                        return BadRequest(new { success = false, message = "Existing representative codes cannot be changed." });
                }
                else
                {
                    await using var duplicate = new MySqlCommand("SELECT ID FROM tblsalesman WHERE Code=@code LIMIT 1 FOR UPDATE", cn, tx);
                    duplicate.Parameters.AddWithValue("@code", code);
                    if (await duplicate.ExecuteScalarAsync(ct) != null)
                        return Conflict(new { success = false, message = "This sales representative Number already exists." });
                }
                var fields = new List<string> { "Description", "Blocked" };
                for (int i = 1; i <= 5; i++) { fields.Add($"TragetAmount{i:00}"); fields.Add($"TargetPer{i}"); }
                var sql = request.ID > 0
                    ? "UPDATE tblsalesman SET " + string.Join(",", fields.Select(f => $"`{f}`=@{f}")) + " WHERE ID=@id"
                    : "INSERT INTO tblsalesman (`Code`," + string.Join(",", fields.Select(f => $"`{f}`")) + ") VALUES (@code," + string.Join(",", fields.Select(f => "@" + f)) + ")";
                await using var cmd = new MySqlCommand(sql, cn, tx);
                cmd.Parameters.AddWithValue("@id", request.ID);
                cmd.Parameters.AddWithValue("@code", code);
                cmd.Parameters.AddWithValue("@Description", request.Description.Trim());
                cmd.Parameters.AddWithValue("@Blocked", request.Blocked);
                for (int i = 1; i <= 5; i++)
                {
                    cmd.Parameters.AddWithValue($"@TragetAmount{i:00}", request.TargetAmounts[i-1]);
                    cmd.Parameters.AddWithValue($"@TargetPer{i}", request.TargetPercentages[i-1]);
                }
                await cmd.ExecuteNonQueryAsync(ct);
                var savedId = request.ID > 0 ? request.ID : (int)cmd.LastInsertedId;
                await LegendSystems.API.Services.AuditTrailService.RecordSalesRepAsync(cn, tx, HttpContext,
                    code, request.ID > 0 ? "Updated" : "Created", "Sales representative maintenance", ct);
                await tx.CommitAsync(ct);
                return Ok(new { success = true, id = savedId, isUpdate = request.ID > 0, message = "Sales representative saved successfully." });
            }
            catch (MySqlException ex) when (ex.Number == 1062) { return Conflict(new { success = false, message = "This sales representative Number already exists." }); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { return HandleError(ex, "save sales representative"); }
        }

        [HttpPost("delete/{id:int}")]
        [CompanyOperation("POST", "ERPChangeRep", MaxBodyBytes = 65536)]
        [RequestSizeLimit(65536)]
        public async Task<IActionResult> Delete(int id, CancellationToken ct)
        {
            try
            {
                await using var cn = await CompanyOperationalConnection.OpenAsync(HttpContext, CreateConnection, ct);
                await using var tx = await cn.BeginTransactionAsync(ct);
                await using var cmd = new MySqlCommand("SELECT Code FROM tblsalesman WHERE ID=@id FOR UPDATE", cn, tx);
                cmd.Parameters.AddWithValue("@id", id);
                var code = await cmd.ExecuteScalarAsync(ct);
                if (code == null) return NotFound(new { success = false, message = "Sales representative was not found." });
                await using var update = new MySqlCommand("UPDATE tblsalesman SET Blocked=1 WHERE ID=@id", cn, tx);
                update.Parameters.AddWithValue("@id", id);
                await update.ExecuteNonQueryAsync(ct);
                await LegendSystems.API.Services.AuditTrailService.RecordSalesRepAsync(cn, tx, HttpContext,
                    Convert.ToString(code) ?? "", "Updated", "Sales representative blocked", ct);
                await tx.CommitAsync(ct);
                return Ok(new { success = true, message = "Sales representative blocked. Historical records retained." });
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { return HandleError(ex, "block sales representative"); }
        }
    }

    public sealed class SalesRepDetailsRequest
    {
        public int ID { get; set; }
        public string Code { get; set; } = "";
        public string Description { get; set; } = "";
        public int Blocked { get; set; }
        public decimal[] BalanceThis { get; set; } = new decimal[13];
        public decimal[] TargetThis { get; set; } = new decimal[13];
        public decimal[] BalanceLast { get; set; } = new decimal[13];
        public decimal[] TargetAmounts { get; set; } = new decimal[5];
        public decimal[] TargetPercentages { get; set; } = new decimal[5];
        public string crm_code { get; set; } = "";
        public string crm_uid { get; set; } = "";
        public string crm_name { get; set; } = "";
        public string crm_surname { get; set; } = "";
        public string crm_email { get; set; } = "";
        public string period { get; set; } = "";
        public decimal salesAmount { get; set; }
        public decimal hoursWorked { get; set; }
        public decimal newLeads { get; set; }
        public decimal newClients { get; set; }
        public decimal checkIns { get; set; }
        public decimal calls { get; set; }
    }
}
