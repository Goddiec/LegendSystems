using LegendSystems.API.Authentication;
using Microsoft.AspNetCore.Http;

internal static class CorsConnectivityChecks
{
    internal static void Run(Action<bool, string> check)
    {
        // When local DPAPI initialization fails, Program passes false to the configured provider.
        foreach (var enabled in new[] { false, true })
        {
            var builder = Microsoft.AspNetCore.Builder.WebApplication.CreateBuilder(
                new Microsoft.AspNetCore.Builder.WebApplicationOptions { EnvironmentName = "Development" });
            builder.Configuration["CentralAuth:UseLocalCredentials"] = "true";
            builder.Configuration["CentralSessions:Enabled"] = enabled.ToString();
            CentralSessionsSetup.Add(builder, useLocalCredentials: false);
            check(builder.Services.Count(d => d.ServiceType == typeof(ICentralSessions)) == (enabled ? 1 : 0),
                $"Configured fallback honors CentralSessions:Enabled={enabled} after local setup fails");
        }

        var configured = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "https://localhost:7155",
            "https://localhost:7115"
        };

        check(CentralOriginRules.IsAllowedOrigin("https://localhost:7155", configured, false),
            "Configured ERP origin is accepted");
        check(CentralOriginRules.IsAllowedOrigin("https://localhost:7115", configured, false),
            "Configured POS origin is accepted");
        check(!CentralOriginRules.IsAllowedOrigin("https://localhost:7155", new HashSet<string>(), false),
            "Production rejects an unconfigured loopback origin");
        check(CentralOriginRules.IsAllowedOrigin("https://localhost:7155", new HashSet<string>(), true),
            "Development accepts the ERP loopback origin");
        check(CentralOriginRules.IsAllowedOrigin("https://localhost:7115", new HashSet<string>(), true),
            "Development accepts the POS loopback origin");
        check(!CentralOriginRules.IsAllowedOrigin("https://evil.example", configured, true),
            "Development still rejects a non-loopback origin");
        check(!CentralOriginRules.IsAllowedOrigin("https://localhost:7155/central-login.html", configured, true),
            "Origins with a path are rejected");

        var development = new CentralOriginRules([], AllowDevelopmentLoopback: true);
        check(development.Allows(Request("https://localhost:7155", "1")),
            "Development central login accepts the ERP origin and compatibility header");
        check(development.Allows(Request("https://localhost:7115", "1")),
            "Development central login accepts the POS origin and compatibility header");
        check(!development.Allows(Request("https://localhost:7155", null)),
            "Central login still requires X-BackOffice-Central");
        check(!new CentralOriginRules([], AllowDevelopmentLoopback: false).Allows(Request("https://localhost:7155", "1")),
            "Production central login rejects loopback when no origins are configured");
    }

    private static HttpRequest Request(string origin, string? centralHeader)
    {
        var context = new DefaultHttpContext();
        context.Request.Headers.Origin = origin;
        if (centralHeader is not null)
            context.Request.Headers["X-BackOffice-Central"] = centralHeader;
        return context.Request;
    }
}
