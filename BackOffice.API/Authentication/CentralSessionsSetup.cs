using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using MySqlConnector;

namespace BackOffice.API.Authentication;

internal static class CentralSessionsSetup
{
    public const string CorsPolicy = "CentralWeb";
    public const string IdentityPolicy = "CentralWebIdentity";
    public const string FutureCompanyPolicy = "CentralWebCompany";
    internal const string AccessCookie = "__Secure-BackOfficeCentral";
    internal const string ProfileItem = "BackOffice.CentralProfile";

    public static void Add(WebApplicationBuilder builder, bool useLocalCredentials)
    {
        var settings = builder.Configuration.GetSection("CentralSessions");
        var origins = settings.GetSection("AllowedOrigins").GetChildren()
            .Select(item => item.Value?.Trim())
            .Where(value => Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
                (uri.Scheme == Uri.UriSchemeHttps ||
                    (builder.Environment.IsDevelopment() && uri.IsLoopback && uri.Scheme == Uri.UriSchemeHttp)) &&
                string.IsNullOrEmpty(uri.UserInfo) &&
                string.Equals(value, uri.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase))
            .OfType<string>()
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        builder.Services.AddSingleton(new CentralOriginRules(origins));
        builder.Services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, CentralCookieHandler>(IdentityPolicy, _ => { });
        builder.Services.AddAuthorization(options =>
        {
            options.AddPolicy(IdentityPolicy, policy => policy.AddAuthenticationSchemes(IdentityPolicy).RequireAuthenticatedUser());
            options.AddPolicy(FutureCompanyPolicy, policy => policy.RequireAssertion(_ => false));
        });
        builder.Services.AddCors(options => options.AddPolicy(CorsPolicy, policy =>
            policy.WithOrigins(origins.ToArray()).WithMethods("GET", "POST")
                .WithHeaders("Content-Type", "X-BackOffice-Central", "X-BackOffice-Restore-Confirm").WithExposedHeaders("X-Backup-SHA256").AllowCredentials()));

        if (useLocalCredentials || !bool.TryParse(settings["Enabled"], out var enabled) || !enabled || origins.Count == 0)
            return;

        var days = int.TryParse(settings["RefreshDays"], out var count) && count is >= 1 and <= 30 ? count : 7;
        builder.Services.AddSingleton<ICentralSessions>(provider => new CentralSessions(
            provider.GetRequiredService<CentralAuthStore>(), new CentralPasswordHasher(), TimeProvider.System,
            TimeSpan.FromDays(days), provider.GetService<CentralOtpMailQueue>()));
    }
}

internal sealed class CentralCookieHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder,
    IEnumerable<ICentralSessions> services) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var service = services.SingleOrDefault();
        if (service is null || !Request.IsHttps ||
            !Request.Cookies.TryGetValue(CentralSessionsSetup.AccessCookie, out var credential))
            return AuthenticateResult.NoResult();
        CentralProfile? profile;
        try { profile = await service.ProfileAsync(credential, Context.RequestAborted); }
        catch (Exception error) when (error is MySqlException or InvalidOperationException)
        {
            return AuthenticateResult.Fail("Central identity unavailable.");
        }
        if (profile is null) return AuthenticateResult.NoResult();
        Context.Items[CentralSessionsSetup.ProfileItem] = profile;
        var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier,
            profile.Id.ToString(System.Globalization.CultureInfo.InvariantCulture))], CentralSessionsSetup.IdentityPolicy);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.Headers.CacheControl = "no-store";
        return base.HandleChallengeAsync(properties);
    }
}
