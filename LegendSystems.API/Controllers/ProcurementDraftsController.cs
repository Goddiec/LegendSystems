using System.Text.Json;
using LegendSystems.API.Authentication;
using LegendSystems.API.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;

namespace LegendSystems.API.Controllers;

[ApiController]
[Authorize]
[Route("api/procurement")]
public sealed class ProcurementDraftsController(IConfiguration configuration) : ControllerBase
{
    public sealed record SaveDraft(string Store, long Revision, JsonElement Draft);

    [HttpPost("packing/preview")]
    [CompanyOperation("POST", "ERPPurchaseOrder", MaxBodyBytes = 262144)]
    [RequestSizeLimit(262144)]
    public IActionResult Pack(ProcurementPackingRequest request, CancellationToken ct)
    {
        if (Scope() is not { } scope) return Forbid();
        var country = request.DestinationCountry?.Trim().ToUpperInvariant();
        if (country is not null && (country.Length != 2 || !country.All(char.IsAsciiLetterUpper)))
            return BadRequest(new { message = "Use a two-letter destination country code." });
        var limit = country is null ? null : configuration.GetValue<decimal?>($"Procurement:Companies:{scope.Company.Id}:PayloadLimitsKg:{country}");
        try { return Ok(ProcurementPacking.Pack(request, limit, ct)); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
    }

    [HttpPost("demand/preview")]
    [CompanyOperation("POST", "ERPPurchaseOrder", MaxBodyBytes = 2048)]
    [RequestSizeLimit(2048)]
    public async Task<IActionResult> Demand(ProcurementDemandRequest request, CancellationToken ct)
    {
        if (Scope() is not { } scope || !CompanyAssignedStores.Allows(scope, request.Store)) return Forbid();
        if (!ProcurementDemand.Valid(request))
            return BadRequest(new { message = "Provide an item, date and valid forecasting windows." });

        await using var db = await OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, isReadOnly: true, ct);
        MySqlCommand Query(string sql)
        {
            var command = new MySqlCommand(sql, db, tx) { CommandTimeout = 8 };
            command.Parameters.AddWithValue("@store", request.Store.Trim());
            command.Parameters.AddWithValue("@item", request.ItemCode.Trim());
            return command;
        }
        decimal available;
        string? description;
        await using (var stock = Query("""
            SELECT DISTINCT AvailableQuantity, Description
            FROM view_stock_on_hand_detailed
            WHERE BINARY store_code=BINARY @store AND ItemCode=@item AND COALESCE(blocked,0)=0
            LIMIT 2
            """))
        await using (var reader = await stock.ExecuteReaderAsync(ct))
        {
            if (!await reader.ReadAsync(ct)) return NotFound(new { message = "The item has no active inventory record in this store." });
            if (reader.IsDBNull(0)) return Conflict(new { message = "The ERP stock record has no available quantity." });
            available = Convert.ToDecimal(reader.GetValue(0));
            description = reader.IsDBNull(1) ? null : reader.GetString(1);
            if (await reader.ReadAsync(ct)) return Conflict(new { message = "The ERP stock view has conflicting rows for this item and store." });
        }
        await using var sales = Query("""
            SELECT COALESCE(SUM(quantity),0) FROM tblsaleslines
            WHERE BINARY store=BINARY @store AND item_code=@item AND type='I'
              AND CAST(doc_type AS UNSIGNED) IN (1,2)
              AND sale_date>=@from AND sale_date<@until
            """);
        sales.Parameters.AddWithValue("@from", request.Through.AddDays(1-request.HistoryDays).ToDateTime(TimeOnly.MinValue));
        sales.Parameters.AddWithValue("@until", request.Through.AddDays(1).ToDateTime(TimeOnly.MinValue));
        var netUnits = Convert.ToDecimal(await sales.ExecuteScalarAsync(ct));
        return Ok(ProcurementDemand.Calculate(request, available, netUnits, description));
    }

    [HttpGet("drafts")]
    [CompanyOperation("GET", "ERPPurchaseOrder", "page")]
    public async Task<IActionResult> List(int page = 1, CancellationToken ct = default)
    {
        if (Scope(costs: true) is not { } scope) return Forbid();
        if (page is < 1 or > 1000) return BadRequest();
        const int pageSize = 20;
        await using var db = await OpenAsync(ct);
        await using var command = Command(db, scope, """
            SELECT plan_id, store, revision, draft FROM tblprocurementpldraft
            WHERE actor_id=@actor
            """ + CompanyAssignedStores.Filter(scope, "BINARY store") + " ORDER BY updated_at DESC,plan_id LIMIT 21 OFFSET @offset");
        command.Parameters.AddWithValue("@offset", (page - 1) * pageSize);
        var drafts = new List<object>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (drafts.Count <= pageSize && await reader.ReadAsync(ct))
        {
            using var doc = JsonDocument.Parse(reader.GetString(3));
            drafts.Add(new { id = Convert.ToString(reader.GetValue(0), System.Globalization.CultureInfo.InvariantCulture), store = reader.GetString(1), revision = reader.GetInt64(2), draft = doc.RootElement.Clone() });
        }
        return Ok(new { drafts = drafts.Take(pageSize), hasMore = drafts.Count > pageSize });
    }

    [HttpPut("drafts/{id:guid}")]
    [CompanyOperation("PUT", "ERPPurchaseOrder", MaxBodyBytes = 131072)]
    [RequestSizeLimit(131072)]
    public async Task<IActionResult> Save(Guid id, SaveDraft request, CancellationToken ct)
    {
        if (Scope(costs: true) is not { } scope || !CompanyAssignedStores.Allows(scope, request.Store)) return Forbid();
        if (id == Guid.Empty || request.Revision < 0 || request.Revision == long.MaxValue ||
            request.Draft.ValueKind != JsonValueKind.Object ||
            !request.Draft.TryGetProperty("desc", out var description) || description.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(description.GetString()) || description.GetString()!.Length > 240 ||
            !request.Draft.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array || items.GetArrayLength() > 1000)
            return BadRequest(new { message = "A description and up to 1,000 draft items are required." });

        await using var db = await OpenAsync(ct);
        var sql = request.Revision == 0
            ? "INSERT INTO tblprocurementpldraft (plan_id,store,actor_id,draft) VALUES (@id,@store,@actor,@draft)"
            : """
                UPDATE tblprocurementpldraft SET draft=@draft,revision=revision+1,updated_at=UTC_TIMESTAMP(6)
                WHERE plan_id=@id AND actor_id=@actor AND BINARY store=BINARY @store AND revision=@revision
                """;
        await using var command = Command(db, scope, sql);
        command.Parameters.AddWithValue("@id", id.ToString("D"));
        command.Parameters.AddWithValue("@store", request.Store.Trim());
        command.Parameters.AddWithValue("@draft", request.Draft.GetRawText());
        command.Parameters.AddWithValue("@revision", request.Revision);
        try
        {
            if (await command.ExecuteNonQueryAsync(ct) == 1) return Ok(new { id, revision = request.Revision + 1 });
        }
        catch (MySqlException ex) when (ex.Number == 1062) { }
        return Conflict(new { message = "The draft changed or is unavailable. Reload the register before saving." });
    }

    [HttpDelete("drafts/{id:guid}")]
    [CompanyOperation("DELETE", "ERPPurchaseOrder", "revision")]
    public async Task<IActionResult> Delete(Guid id, long revision, CancellationToken ct)
    {
        if (Scope(costs: true) is not { } scope) return Forbid();
        if (revision <= 0) return BadRequest();
        await using var db = await OpenAsync(ct);
        await using var command = Command(db, scope, """
            DELETE FROM tblprocurementpldraft WHERE plan_id=@id AND actor_id=@actor AND revision=@revision
            """ + CompanyAssignedStores.Filter(scope, "BINARY store"));
        command.Parameters.AddWithValue("@id", id.ToString("D"));
        command.Parameters.AddWithValue("@revision", revision);
        return await command.ExecuteNonQueryAsync(ct) == 1 ? NoContent() :
            Conflict(new { message = "The draft changed or is unavailable." });
    }

    private CompanyScope? Scope(bool costs = false)
    {
        var scope = CompanyAssignedStores.Resolve(HttpContext);
        return scope is not null && scope.Permissions.TryGetValue("ERPPurchaseOrder", out var purchasing) && purchasing == 1 &&
            (!costs || scope.Permissions.TryGetValue("ERPHideCostPrice", out var hide) && hide == 0) ? scope : null;
    }

    private Task<MySqlConnection> OpenAsync(CancellationToken ct) =>
        CompanyOperationalConnection.OpenAsync(HttpContext,
            () => throw new InvalidOperationException("A validated company is required."), ct);

    private static MySqlCommand Command(MySqlConnection db, CompanyScope scope, string sql)
    {
        var command = new MySqlCommand(sql, db) { CommandTimeout = 8 };
        command.Parameters.AddWithValue("@actor", scope.ErpUser);
        CompanyAssignedStores.Bind(command, scope);
        return command;
    }
}
