using System.Collections.Concurrent;
using LegendSystems.API.Authentication;

namespace LegendSystems.API.Services;

// Fast rejection for this API/worker. MySQL table locks are the cross-process
// boundary and drain already running statements before cutover.
internal static class CompanyRestoreMaintenance
{
    private static readonly ConcurrentDictionary<string, byte> Restoring = new(StringComparer.OrdinalIgnoreCase);

    internal static bool Enter(string database) => Restoring.TryAdd(database, 0);
    internal static void Exit(string database) => Restoring.TryRemove(database, out _);
    internal static bool IsRestoring(string? database) => database is not null && Restoring.ContainsKey(database);

    internal static async Task GuardAsync(HttpContext context, RequestDelegate next)
    {
        var database = CompanyAssignedStores.Resolve(context)?.Company.Database
            ?? context.Request.Headers["X-Company"].FirstOrDefault();
        if (IsRestoring(database) && !context.Request.Path.StartsWithSegments("/api/central-admin"))
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            await context.Response.WriteAsJsonAsync(new { message = "This company is undergoing database restore." });
            return;
        }
        await next(context);
    }
}
