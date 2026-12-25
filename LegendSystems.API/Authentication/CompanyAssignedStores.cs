using System.Text.Json;
using MySqlConnector;

namespace LegendSystems.API.Authentication;

internal static class CompanyAssignedStores
{
    internal static CompanyScope? Resolve(HttpContext context) =>
        context.Items[OperationalCompanySessions.ScopeItem] as CompanyScope;

    internal static bool Allows(CompanyScope? scope, string? store) =>
        scope is null || (!string.IsNullOrWhiteSpace(store) && scope.Stores.Contains(store.Trim(), StringComparer.Ordinal));

    // Column expressions are fixed by the calling controller.
    internal static string Filter(CompanyScope? scope, string column) =>
        scope is null ? string.Empty :
            $" AND {column} IN (SELECT code FROM JSON_TABLE(@AssignedStores, '$[*]' COLUMNS(code VARCHAR(64) PATH '$')) AS assigned)";

    internal static void Bind(MySqlCommand command, CompanyScope? scope)
    {
        if (scope is not null)
            command.Parameters.AddWithValue("@AssignedStores", JsonSerializer.Serialize(scope.Stores));
    }
}
