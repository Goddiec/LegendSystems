using MySqlConnector;
namespace LegendSystems.API.Authentication;
internal sealed record RegisteredModule(long Id, string Code, string Name, string? Description, long? CategoryId, string Category, int Order, bool Active);
internal static class ModuleRegistry
{
    internal static async Task<List<RegisteredModule>> ListAsync(MySqlConnection db, MySqlTransaction? tx, CancellationToken ct)
    {
        var result = new List<RegisteredModule>();
        await using var q = CompanyLicensingStore.Command(db, tx, "SELECT m.id,m.module_code,m.module_name,m.description,m.category_id,COALESCE(c.category_name,'Other'),m.display_order,m.is_active FROM tblmodules m LEFT JOIN tblmodulecategories c ON c.id=m.category_id ORDER BY c.display_order,m.display_order,m.module_name");
        await using var r = await q.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) result.Add(new(r.GetInt64(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3), r.IsDBNull(4) ? null : r.GetInt64(4), r.GetString(5), r.GetInt32(6), r.GetBoolean(7)));
        return result;
    }
}
