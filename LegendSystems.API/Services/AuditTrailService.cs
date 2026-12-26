using System.Text.Json;
using LegendSystems.API.Authentication;
using MySqlConnector;

namespace LegendSystems.API.Services;

internal static class AuditTrailService
{
    // Capture only explicitly approved fields. Cost, credentials, recipes and
    // arbitrary request/model data never enter the audit payload.
    internal static async Task<Dictionary<string, string?>?> ReadProductAsync(MySqlConnection connection,
        MySqlTransaction transaction, string item, string store, CancellationToken ct)
    {
        await using var command = new MySqlCommand("""
            SELECT i.description_1, i.blocked, i.category_main, i.category_sub, i.category_last,
                   i.cate_Four AS cate_Four, t.group_num, t.selling_excl_1, t.selling_excl_2, t.selling_excl_3,
                   t.selling_excl_4, t.selling_excl_5, t.selling_excl_6, t.selling_excl_7, t.selling_excl_8,
                   t.selling_excl_9, t.selling_excl_10, t.special_price_excl
            FROM tblinventory i LEFT JOIN tblmultistoretrn t ON t.item_code=i.item_code AND t.store_code=@store
            WHERE i.item_code=@item
            FOR UPDATE
            """, connection, transaction);
        command.Parameters.AddWithValue("@item", item);
        command.Parameters.AddWithValue("@store", store);
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;
        var values = new Dictionary<string, string?>(StringComparer.Ordinal);
        for (int i = 0; i < reader.FieldCount; i++)
            values[reader.GetName(i)] = reader.IsDBNull(i) ? null :
                Convert.ToString(reader.GetValue(i), System.Globalization.CultureInfo.InvariantCulture);
        return values;
    }

    internal static async Task RecordProductAsync(MySqlConnection connection, MySqlTransaction transaction,
        CompanyScope scope, string store, string item, string traceId,
        Dictionary<string, string?>? previous, Dictionary<string, string?> current, CancellationToken ct)
    {
        previous = previous is null ? null : RedactProduct(previous);
        current = RedactProduct(current);
        var changed = current.Where(pair => previous is null || !previous.TryGetValue(pair.Key, out var old) || old != pair.Value)
            .Select(pair => pair.Key).ToArray();
        if (previous is not null && changed.Length == 0) return;
        await WriteAsync(connection, transaction, scope, store, item, traceId, "Inventory",
            previous is null ? "Created" : "Modified", "Product", "Product saved", previous, current, changed, ct);
    }

    private static readonly HashSet<string> AuditableProductFields = new(
        Enumerable.Range(1, 10).Select(index => $"selling_excl_{index}")
            .Concat(["description_1", "blocked", "category_main", "category_sub", "category_last",
                "cate_Four", "group_num", "special_price_excl"]), StringComparer.Ordinal);

    internal static Dictionary<string, string?> RedactProduct(Dictionary<string, string?> values) =>
        values.Where(pair => AuditableProductFields.Contains(pair.Key))
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);

    internal static Task RecordOperationAsync(MySqlConnection connection, MySqlTransaction transaction,
        HttpContext request, string store, string reference, string module, string action, string entityType,
        string description, CancellationToken ct)
    {
        var scope = CompanyAssignedStores.Resolve(request)
            ?? throw new UnauthorizedAccessException("A validated company session is required.");
        return WriteAsync(connection, transaction, scope, store, reference, request.TraceIdentifier, module,
            action, entityType, description, null, null, [], ct);
    }

    // Company-wide sales representative master data has no store attribution.
    internal static Task RecordSalesRepAsync(MySqlConnection connection, MySqlTransaction transaction,
        HttpContext request, string reference, string action, string description, CancellationToken ct)
    {
        var scope = CompanyAssignedStores.Resolve(request)
            ?? throw new UnauthorizedAccessException("A validated company session is required.");
        if (!scope.Permissions.TryGetValue("ERPChangeRep", out var allowed) || allowed != 1)
            throw new UnauthorizedAccessException("Sales representative maintenance permission is required.");
        return WriteAsync(connection, transaction, scope, "", reference, request.TraceIdentifier,
            "Sales", action, "Sales representative", description, null, null, [], ct, companyLevelSalesRep: true);
    }

    private static async Task WriteAsync(MySqlConnection connection, MySqlTransaction transaction,
        CompanyScope scope, string store, string reference, string traceId, string module, string action,
        string entityType, string description, Dictionary<string, string?>? previous,
        Dictionary<string, string?>? current, string[] changed, CancellationToken ct, bool companyLevelSalesRep = false)
    {
        if (!ReferenceEquals(transaction.Connection, connection) ||
            (!companyLevelSalesRep && !CompanyAssignedStores.Allows(scope, store)) ||
            !string.Equals(scope.Company.Database, connection.Database, StringComparison.Ordinal))
            throw new UnauthorizedAccessException("The audit event must match the authenticated company and assigned store.");

        await using var command = new MySqlCommand("""
            INSERT INTO tblsystemaudit(occurred_utc,actor_id,username,store,category,module,action,entity_type,reference_code,
                description,source,correlation_id,status,old_values,new_values,changed_fields)
            VALUES(UTC_TIMESTAMP(6),@actor,@username,@store,'Data Changes',@module,@action,@entity,@reference,
                @description,'ERP',@trace,'Success',@old,@new,@changed)
            """, connection, transaction);
        command.Parameters.AddWithValue("@actor", scope.ErpUser);
        command.Parameters.AddWithValue("@username", scope.Username[..Math.Min(scope.Username.Length, 128)]);
        command.Parameters.AddWithValue("@store", store);
        command.Parameters.AddWithValue("@module", module);
        command.Parameters.AddWithValue("@action", action);
        command.Parameters.AddWithValue("@entity", entityType);
        command.Parameters.AddWithValue("@reference", reference[..Math.Min(reference.Length, 128)]);
        command.Parameters.AddWithValue("@description", description);
        command.Parameters.AddWithValue("@trace", traceId[..Math.Min(traceId.Length, 128)]);
        command.Parameters.AddWithValue("@old", previous is null ? DBNull.Value : JsonSerializer.Serialize(previous));
        command.Parameters.AddWithValue("@new", current is null ? DBNull.Value : JsonSerializer.Serialize(current));
        command.Parameters.AddWithValue("@changed", JsonSerializer.Serialize(changed));
        await command.ExecuteNonQueryAsync(ct);
    }
}
