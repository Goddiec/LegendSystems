using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using MySqlConnector;

namespace LegendSystems.API.Authentication;

internal sealed class PlatformCookieHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    internal const string CookieName = "__Secure-LegendSystemsPlatform";
    internal const string ActorItem = "BackOffice.PlatformActor";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var platform = Context.RequestServices.GetService<PlatformAdministration>();
        if (!Request.IsHttps || platform is null || !Request.Cookies.TryGetValue(CookieName, out var token))
            return AuthenticateResult.NoResult();
        PlatformActor? actor;
        try { actor = await platform.ActorAsync(token, Context.RequestAborted); }
        catch (MySqlException) { return AuthenticateResult.Fail("Platform identity unavailable."); }
        if (actor is null) return AuthenticateResult.NoResult();

        Context.Items[ActorItem] = actor;
        var identity = new ClaimsIdentity([
            new Claim(ClaimTypes.NameIdentifier, actor.UserId.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new Claim(ClaimTypes.Role, actor.Owner ? CentralPlatformSecurity.Owner : CentralPlatformSecurity.Admin),
            new Claim("amr", "mfa")
        ], CentralPlatformSecurity.IdentityType);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name));
    }
}
