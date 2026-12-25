using System.Data;
using System.Drawing;
using LegendSystems.API.Authentication;
using DevExpress.XtraReports.UI;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;

namespace LegendSystems.API.Controllers;

[ApiController]
[Authorize]
[Route("api/audit-trail")]
public sealed class AuditTrailController : ControllerBase
{
    private const string ViewPermission = "ERPViewAuditTrail";
    private const string DetailsPermission = "ERPViewAuditDetails";
    private const int PageSize = 50;

    [HttpGet]
    [CompanyOperation("GET", ViewPermission, "from", "to", "user", "store", "module", "action", "status", "category", "search", "page")]
    public async Task<IActionResult> List(DateOnly from, DateOnly to, string? user, string? store, string? module,
        string? action, string? status, string? category, string? search, int page = 1, CancellationToken ct = default)
    {
        if (CompanyAssignedStores.Resolve(HttpContext) is not { } scope || !Can(scope, ViewPermission))
            return Forbid();
        if ((store is not null && !CompanyAssignedStores.Allows(scope, store)) ||
            (category == "Security" && !Can(scope, "ERPViewSecurityAudit"))) return Forbid();
        if (from.Year < 1000 || to == DateOnly.MaxValue || from > to || to.DayNumber - from.DayNumber > 366 ||
            page is < 1 or > 20000 || new[] { user, store, module, action, status, category, search }.Any(x => x?.Length > 128))
            return BadRequest(new { message = "Supply a valid date range, filters and page." });

        await using var db = await OpenAsync(ct);
        const string where = """
            WHERE occurred_utc >= @from AND occurred_utc < @to
              AND (@security=1 OR category<>'Security')
              AND (@user IS NULL OR username=@user)
              AND (@store IS NULL OR store=@store)
              AND (@module IS NULL OR module=@module)
              AND (@action IS NULL OR action=@action)
              AND (@status IS NULL OR status=@status)
              AND (@category IS NULL OR category=@category)
              AND (@search IS NULL OR LOCATE(@search,reference_code)>0 OR LOCATE(@search,description)>0)
            """;
        string scopedWhere = where + CompanyAssignedStores.Filter(scope, "store");
        void Bind(MySqlCommand command)
        {
            foreach (var (name, value) in new (string, object?)[]
            {
                ("from", from.ToDateTime(TimeOnly.MinValue)), ("to", to.AddDays(1).ToDateTime(TimeOnly.MinValue)),
                ("security", Can(scope, "ERPViewSecurityAudit") ? 1 : 0),
                ("user", user), ("store", store), ("module", module), ("action", action), ("status", status),
                ("category", category), ("search", search)
            })
                command.Parameters.AddWithValue("@" + name, value ?? DBNull.Value);
            CompanyAssignedStores.Bind(command, scope);
        }

        long total, created, modified, security;
        await using (var counts = new MySqlCommand("""
            SELECT COUNT(*),COUNT(CASE WHEN action='Created' THEN 1 END),
                COUNT(CASE WHEN action='Modified' THEN 1 END),COUNT(CASE WHEN category='Security' THEN 1 END)
            FROM tblsystemaudit
            """ + " " + scopedWhere, db))
        {
            Bind(counts);
            await using var reader = await counts.ExecuteReaderAsync(ct);
            await reader.ReadAsync(ct);
            total = reader.GetInt64(0); created = reader.GetInt64(1); modified = reader.GetInt64(2); security = reader.GetInt64(3);
        }

        await using var rows = new MySqlCommand("""
            SELECT id,occurred_utc,username,store,category,module,action,reference_code,description,status
            FROM tblsystemaudit
            """ + " " + scopedWhere + " ORDER BY occurred_utc DESC, id DESC LIMIT @limit OFFSET @offset", db);
        Bind(rows);
        rows.Parameters.AddWithValue("@limit", PageSize);
        rows.Parameters.AddWithValue("@offset", (page - 1) * PageSize);
        var data = new List<AuditSummary>();
        await using (var reader = await rows.ExecuteReaderAsync(ct))
            while (await reader.ReadAsync(ct))
                data.Add(new AuditSummary(reader.GetInt64(0).ToString(System.Globalization.CultureInfo.InvariantCulture),
                    DateTime.SpecifyKind(reader.GetDateTime(1), DateTimeKind.Utc), reader.GetString(2), reader.GetString(3),
                    reader.GetString(4), reader.GetString(5), reader.GetString(6), reader.GetString(7), reader.GetString(8), reader.GetString(9)));
        return Ok(new AuditPage(total, created, modified, security, page, PageSize, data));
    }

    [HttpGet("export/{format}")]
    [CompanyOperation("GET", "ERPExportAuditTrail", "from", "to", "user", "store", "module", "action", "status", "category", "search", "page")]
    public async Task<IActionResult> Export(string format, DateOnly from, DateOnly to, string? user, string? store,
        string? module, string? action, string? status, string? category, string? search, int page = 1,
        CancellationToken ct = default)
    {
        if (CompanyAssignedStores.Resolve(HttpContext) is not { } scope || !Can(scope, "ERPExportAuditTrail"))
            return Forbid();
        if (format is not ("xlsx" or "pdf")) return NotFound();

        // Export the same bounded page of summaries. Detail snapshots are never included.
        var result = await List(from, to, user, store, module, action, status, category, search, page, ct);
        if (result is not OkObjectResult { Value: AuditPage auditPage }) return result;

        using var data = new DataTable();
        string[] titles = ["UTC time", "User", "Store", "Category", "Module", "Action", "Reference", "Description", "Status"];
        float[] widths = [130, 110, 55, 110, 95, 80, 120, 260, 70];
        for (int i = 0; i < titles.Length; i++) data.Columns.Add($"Column{i}", typeof(string));
        foreach (var row in auditPage.Data)
            data.Rows.Add(row.OccurredUtc.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture),
                row.User, row.Store, row.Category, row.Module, row.Action, row.Reference, row.Description, row.Status);

        using var report = new XtraReport
        {
            DataSource = data,
            Landscape = true,
            PaperKind = System.Drawing.Printing.PaperKind.A4,
            Margins = new System.Drawing.Printing.Margins(18, 18, 24, 24)
        };
        var header = new PageHeaderBand { HeightF = 25 };
        var detail = new DetailBand { HeightF = 22 };
        report.Bands.AddRange(new Band[] { header, detail });
        float left = 0;
        for (int i = 0; i < titles.Length; i++)
        {
            header.Controls.Add(new XRLabel { Text = titles[i], BoundsF = new RectangleF(left, 0, widths[i], 24) });
            var cell = new XRLabel { BoundsF = new RectangleF(left, 0, widths[i], 22), CanGrow = true };
            cell.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", $"[Column{i}]"));
            detail.Controls.Add(cell);
            left += widths[i];
        }
        ct.ThrowIfCancellationRequested();
        using var output = new MemoryStream();
        if (format == "pdf") report.ExportToPdf(output);
        else report.ExportToXlsx(output);
        return File(output.ToArray(), format == "pdf" ? "application/pdf" :
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"audit-trail-page-{page}.{format}");
    }

    private sealed record AuditSummary(string Id, DateTime OccurredUtc, string User, string Store,
        string Category, string Module, string Action, string Reference, string Description, string Status);

    private sealed record AuditPage(long Total, long Created, long Modified, long Security,
        int Page, int PageSize, List<AuditSummary> Data);

    [HttpGet("{id:long}")]
    [CompanyOperation("GET", DetailsPermission)]
    public async Task<IActionResult> Detail(long id, CancellationToken ct)
    {
        if (CompanyAssignedStores.Resolve(HttpContext) is not { } scope || !Can(scope, ViewPermission) || !Can(scope, DetailsPermission))
            return Forbid();
        await using var db = await OpenAsync(ct);
        await using var command = new MySqlCommand("""
            SELECT old_values,new_values,changed_fields,source,correlation_id FROM tblsystemaudit
            WHERE id=@id AND (@security=1 OR category<>'Security')
            """ + CompanyAssignedStores.Filter(scope, "store"), db);
        command.Parameters.AddWithValue("@id", id);
        command.Parameters.AddWithValue("@security", Can(scope, "ERPViewSecurityAudit") ? 1 : 0);
        CompanyAssignedStores.Bind(command, scope);
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return NotFound();
        static System.Text.Json.JsonElement Json(string value) =>
            System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(value);
        return Ok(new { previous = reader.IsDBNull(0) ? null : (object)Json(reader.GetString(0)),
            current = reader.IsDBNull(1) ? null : (object)Json(reader.GetString(1)), changed = Json(reader.GetString(2)),
            source = reader.GetString(3), correlationId = reader.GetString(4) });
    }

    private Task<MySqlConnection> OpenAsync(CancellationToken ct) => CompanyOperationalConnection.OpenAsync(HttpContext,
        () => throw new UnauthorizedAccessException("A validated company session is required."), ct);

    private static bool Can(CompanyScope scope, string permission) => scope.Permissions.GetValueOrDefault(permission) == 1;
}
