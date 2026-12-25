using System.Text.RegularExpressions;
using LegendSystems.API.Authentication;
using LegendSystems.API.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;

namespace LegendSystems.API.Controllers;

[ApiController]
[Authorize]
[Route("api/head-office-sync")]
public sealed class HeadOfficeSyncController : ControllerBase
{
    private readonly IConfiguration configuration;
    public HeadOfficeSyncController(IConfiguration configuration)
    {
        this.configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
    }

    private bool CanManage()
    {
        var scope = CompanyAssignedStores.Resolve(HttpContext);
        return Request.IsHttps && scope is { ErpAdministrator: true } &&
               scope.Permissions.TryGetValue("ERPParameters", out var permitted) && permitted == 1 &&
               string.Equals(scope.Company.Database, configuration["HeadOfficeSync:DatabaseName"], StringComparison.OrdinalIgnoreCase);
    }

    private async Task<MySqlConnection> OpenHoAsync(CancellationToken ct)
    {
        var builder = new MySqlConnectionStringBuilder(configuration.GetConnectionString("DefaultConnection"));
        builder.Database = configuration["HeadOfficeSync:DatabaseName"];
        var db = new MySqlConnection(builder.ConnectionString);
        await db.OpenAsync(ct);
        return db;
    }

    [HttpGet("sources")]
    [CompanyOperation("GET", "ERPParameters")]
    public async Task<IActionResult> Sources(CancellationToken ct)
    {
        if (!CanManage()) return Forbid();
        await using var db = await OpenHoAsync(ct);
        await using var command = new MySqlCommand("SELECT source_schema,display_name,enabled,updated_at,store FROM tblhosyncsources ORDER BY display_name", db);
        var sources = new List<object>();
        await using var rows = await command.ExecuteReaderAsync(ct);
        while (await rows.ReadAsync(ct)) sources.Add(new
        {
            database = rows.GetString(0), name = rows.GetString(1),
            enabled = rows.GetBoolean(2), updatedAt = rows.GetDateTime(3),
            store = rows.IsDBNull(4) ? "" : rows.GetString(4)
        });
        return Ok(new { sources });
    }

    public sealed record SourceChange(string Database, string DisplayName, bool Enabled, string Store);

    [HttpPost("sources")]
    [CompanyOperation("POST", "ERPParameters", MaxBodyBytes = 4096)]
    public async Task<IActionResult> SaveSource([FromBody] SourceChange request, CancellationToken ct)
    {
        if (!CanManage()) return Forbid();
        if (!Regex.IsMatch(request.Database ?? "", @"\A[A-Za-z0-9_]{1,64}\z") ||
            request.DisplayName is null or { Length: < 1 or > 150 } ||
            string.IsNullOrWhiteSpace(request.Store) || request.Store.Trim().Length > 45 ||
            string.Equals(request.Database, configuration["HeadOfficeSync:DatabaseName"], StringComparison.OrdinalIgnoreCase))
            return BadRequest(new { message = "Invalid source database, display name or HO store code." });

        // Source enablement is managed exclusively through tblhosyncsources.enabled.
        // No central company-registration check is performed.
        await using var db = await OpenHoAsync(ct);
        await using var command = new MySqlCommand("""
            INSERT INTO tblhosyncsources(source_schema,display_name,enabled,store)
            VALUES(@schema,@name,@enabled,@store)
            ON DUPLICATE KEY UPDATE display_name=VALUES(display_name),enabled=VALUES(enabled),store=VALUES(store)
            """, db);
        command.Parameters.AddWithValue("@schema", request.Database);
        command.Parameters.AddWithValue("@name", request.DisplayName.Trim());
        command.Parameters.AddWithValue("@enabled", request.Enabled);
        command.Parameters.AddWithValue("@store", request.Store.Trim());
        await command.ExecuteNonQueryAsync(ct);
        return Ok(new { message = "Source configuration saved." });
    }

    [HttpGet("recent")]
    [CompanyOperation("GET", "ERPParameters")]
    public async Task<IActionResult> Recent(CancellationToken ct)
    {
        if (!CanManage()) return Forbid();
        await using var db = await OpenHoAsync(ct);
        await using var command = new MySqlCommand("""
            SELECT source_schema,source_document_number,ho_document_number,doc_type,source_line_count,transferred_at
            FROM tblhosyncdocuments ORDER BY id DESC LIMIT 100
            """, db);
        var documents = new List<object>();
        await using var rows = await command.ExecuteReaderAsync(ct);
        while (await rows.ReadAsync(ct)) documents.Add(new
        {
            source = rows.GetString(0), originalDoc = rows.GetString(1),
            hoDoc = rows.GetString(2), documentType = rows.GetInt32(3),
            lineCount = rows.GetInt32(4), transferredAt = rows.GetDateTime(5)
        });
        return Ok(new { documents });
    }
}
