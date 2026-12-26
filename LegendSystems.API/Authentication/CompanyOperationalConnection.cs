using MySqlConnector;

namespace LegendSystems.API.Authentication;

internal static class CompanyOperationalConnection
{
    internal static async Task<MySqlConnection> OpenAsync(HttpContext context,
        Func<MySqlConnection> createLegacyConnection, CancellationToken ct, bool forEntityFramework = false)
    {
        if (context.Items[OperationalCompanySessions.ScopeItem] is CompanyScope scope)
            return await context.RequestServices.GetRequiredService<CompanyRegistry>()
                .OpenOperationalAsync(scope.Company, ct, forEntityFramework) ??
                throw new InvalidOperationException("The registered company connection is unavailable.");

        if (context.User.HasClaim(OperationalCompanySessions.PurposeClaim, OperationalCompanySessions.Purpose))
            throw new InvalidOperationException("A validated company scope is required for this credential.");

        var connection = createLegacyConnection();
        try
        {
            await connection.OpenAsync(ct);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }
}
