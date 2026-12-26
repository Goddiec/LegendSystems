using LegendSystems.API.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;
namespace LegendSystems.API.Controllers;
public sealed partial class CentralAdminController
{
    public sealed record ModuleInput(string Code, string Name, string? Description, long? CategoryId, int Order, bool Active);
    public sealed record CategoryInput(string Name, int Order);
    [Authorize(Policy = CentralPlatformSecurity.Owner)]
    [HttpGet("module-registry")]
    public Task<IActionResult> ModuleRegistryList(CancellationToken ct) => ManageLicences(nameof(ModuleRegistryList), null, false, async store => {
        await using var db = store.CreateConnection(); await db.OpenAsync(ct);
        var modules = await ModuleRegistry.ListAsync(db, null, ct);
        var categories = new List<object>();
        await using var q = CompanyLicensingStore.Command(db, null, "SELECT id,category_name,display_order FROM tblmodulecategories ORDER BY display_order,category_name");
        await using var r = await q.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) categories.Add(new { id = r.GetInt64(0), name = r.GetString(1), order = r.GetInt32(2) });
        return Ok(new { modules, categories });
    });
    [Authorize(Policy = CentralPlatformSecurity.Owner)]
    [HttpPost("module-registry/{id:long}")]
    public Task<IActionResult> SaveModule(long id, ModuleInput input, CancellationToken ct) => ManageLicences(nameof(SaveModule), id, true, async store => {
        if (id < 0 || string.IsNullOrWhiteSpace(input.Name) || input.Name.Trim().Length > 150 || input.Description?.Length > 500 || input.Code is null || !System.Text.RegularExpressions.Regex.IsMatch(input.Code, @"\A[a-z][a-z0-9_-]{0,31}\z") || input.Order < 0) return BadRequest(new { message = "Check module code, name and order." });
        await using var db = store.CreateConnection(); await db.OpenAsync(ct);
        await using var q = CompanyLicensingStore.Command(db, null, id == 0 ? "INSERT INTO tblmodules(module_code,module_name,description,category_id,display_order,is_active) VALUES(@code,@name,@description,@category,@order,@active)" : "UPDATE tblmodules SET module_name=@name,description=@description,category_id=@category,display_order=@order,is_active=@active WHERE id=@id AND module_code=@code", ("id", id), ("code", input.Code), ("name", input.Name.Trim()), ("description", input.Description), ("category", input.CategoryId), ("order", input.Order), ("active", input.Active));
        try { if (await q.ExecuteNonQueryAsync(ct) == 0) return NotFound(); return Ok(); } catch (MySqlException e) when (e.Number is 1062 or 1452) { return Conflict(new { message = "Duplicate module code or invalid category." }); }
    });
    [Authorize(Policy = CentralPlatformSecurity.Owner)]
    [HttpPost("module-registry/categories/{id:long}")]
    public Task<IActionResult> SaveModuleCategory(long id, CategoryInput input, CancellationToken ct) => ManageLicences(nameof(SaveModuleCategory), id, true, async store => {
        if (id < 0 || string.IsNullOrWhiteSpace(input.Name) || input.Name.Trim().Length > 100 || input.Order < 0) return BadRequest();
        await using var db = store.CreateConnection(); await db.OpenAsync(ct);
        await using var q = CompanyLicensingStore.Command(db, null, id == 0 ? "INSERT INTO tblmodulecategories(category_name,display_order) VALUES(@name,@order)" : "UPDATE tblmodulecategories SET category_name=@name,display_order=@order WHERE id=@id", ("id", id), ("name", input.Name.Trim()), ("order", input.Order));
        try { if (await q.ExecuteNonQueryAsync(ct) == 0) return NotFound(); return Ok(); } catch (MySqlException e) when (e.Number == 1062) { return Conflict(new { message = "Category already exists." }); }
    });
}
