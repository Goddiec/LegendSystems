using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LegendSystems.API.Authentication;

public sealed record CentralLoginRequest(string? Email, string? Password)
{

    public override string ToString() => nameof(CentralLoginRequest);
}

public sealed record CentralResetRequest(string? Email, string? Code, string? Password, string? ConfirmPassword)
{
    public override string ToString() => nameof(CentralResetRequest);
}

public sealed record CentralPasswordChangeRequest(string? CurrentPassword, string? Password, string? ConfirmPassword)
{
    public override string ToString() => nameof(CentralPasswordChangeRequest);
}

public sealed record CentralProfile(ulong Id, string FirstName, string LastName, string Email, bool HasCompany);

public sealed class CentralSessionTokens(string access, string refresh, DateTime accessExpiry, DateTime refreshExpiry)
{
    public string Access { get; } = access;
    public string Refresh { get; } = refresh;
    public DateTime AccessExpiry { get; } = accessExpiry;
    public DateTime RefreshExpiry { get; } = refreshExpiry;
}

public sealed record CentralLoginResult(string Status, CentralSessionTokens? Tokens = null);

public interface ICentralSessions
{
    Task<CentralLoginResult> LoginAsync(CentralLoginRequest request, CancellationToken ct);
    Task<CentralSessionTokens?> RefreshAsync(string? token, CancellationToken ct);
    Task LogoutAsync(string? token, CancellationToken ct);
    Task<CentralProfile?> ProfileAsync(string? token, CancellationToken ct);
    Task RecoverAsync(string? email, CancellationToken ct);
    Task<bool> ResetAsync(CentralResetRequest request, CancellationToken ct);
    Task<bool> ChangePasswordAsync(string? credential, CentralPasswordChangeRequest request, CancellationToken ct);
}

internal interface IRecoveryDelivery
{
    void QueueRecovery(string address, string code, DateTime expiresAt);
}

internal sealed record CentralOriginRules(HashSet<string> Origins, bool AllowDevelopmentLoopback = false)
{
    public bool Allows(HttpRequest request) =>
        request.Headers.Origin.Count == 1 &&
        IsAllowedOrigin(request.Headers.Origin.ToString(), Origins, AllowDevelopmentLoopback) &&
        request.Headers["X-BackOffice-Central"].Count == 1 &&
        request.Headers["X-BackOffice-Central"].ToString() == "1";

    internal static bool IsAllowedOrigin(string? origin, HashSet<string> origins, bool allowDevelopmentLoopback)
    {
        if (string.IsNullOrWhiteSpace(origin) || !Uri.TryCreate(origin, UriKind.Absolute, out var uri))
            return false;
        if (!string.IsNullOrEmpty(uri.UserInfo) || uri.AbsolutePath != "/" ||
            !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
            return false;
        if (origins.Contains(origin) || origins.Contains(uri.GetLeftPart(UriPartial.Authority)))
            return true;
        return allowDevelopmentLoopback &&
            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) &&
            uri.IsLoopback;
    }
}

internal static class CentralTokenBoundary
{
    public const string Identity = "boi_";
    public const string Refresh = "bor_";
    public const string FutureCompany = "bow_";

    public static string Create(string purpose) => purpose + Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    public static byte[] Digest(string token) => SHA256.HashData(Encoding.ASCII.GetBytes(token));
    public static bool Is(string? token, string purpose) => token is { Length: 68 } &&
        token.StartsWith(purpose, StringComparison.Ordinal) && token.AsSpan(4).IndexOfAnyExcept("0123456789ABCDEF") < 0;

    // Future validated Web-company credentials must supply a server-side assignment,
    // a company alias and local user ID. No Phase 3 route accepts this token purpose.
    public static bool AllowsCompany(CentralAccount account, CentralCompanyAssignment assignment,
        ulong tokenCompanyId, ulong tokenLocalUserId, string approvedDatabase, string? header, DateTime now) =>
        assignment.Allows(account, tokenCompanyId, now) && tokenLocalUserId == assignment.LocalUserId &&
        !string.IsNullOrEmpty(approvedDatabase) && string.Equals(approvedDatabase, header, StringComparison.Ordinal);

    public static Task RestrictOperationalUse(HttpContext context, RequestDelegate next)
    {
        var authorization = context.Request.Headers.Authorization.ToString();
        if (!context.Request.Path.StartsWithSegments("/api/central-auth") &&
            authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            var value = authorization[7..].Trim();
            if (value.StartsWith("bap_", StringComparison.Ordinal) ||
                value.StartsWith(Identity, StringComparison.Ordinal) || value.StartsWith(Refresh, StringComparison.Ordinal) ||
                value.StartsWith(FutureCompany, StringComparison.Ordinal))
            {
                context.RequestServices.GetRequiredService<Microsoft.Extensions.Logging.ILogger<HttpContext>>()
                    .LogWarning("Central credential purpose rejected at the operational boundary.");
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return Task.CompletedTask;
            }
        }
        return next(context);
    }
}
