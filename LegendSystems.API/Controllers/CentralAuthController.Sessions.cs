using LegendSystems.API.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Cors;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using MySqlConnector;

namespace LegendSystems.API.Controllers;

public sealed partial class CentralAuthController
{
    private const string AccessCookie = CentralSessionsSetup.AccessCookie;
    private const string RefreshCookie = "__Secure-LegendSystemsRefresh";

    [HttpPost("login")]
    [EnableCors(CentralSessionsSetup.CorsPolicy)]
    [EnableRateLimiting(CentralRegistrationSetup.PasswordSignInLimit)]
    public Task<IActionResult> Login(CentralLoginRequest request, CancellationToken ct) => SessionAction(async service =>
    {
        var result = await service.LoginAsync(request, ct);
        if (result.Tokens is { } tokens)
        {
            SetCookies(tokens);
            return Ok(new { status = "Success" });
        }
        var message = result.Status switch
        {
            "VerificationRequired" => "Verify your email before signing in.",
            "PendingApproval" => "Your account is awaiting management approval.",
            "Locked" => "Your account is temporarily locked. Try again later.",
            "Blocked" => "Your account is suspended or inactive. Contact your administrator.",
            _ => "The email address or password is incorrect."
        };
        return StatusCode(result.Status == "InvalidCredentials" ? 401 : 403, new { status = result.Status, message });
    });

    [HttpPost("refresh")]
    [EnableCors(CentralSessionsSetup.CorsPolicy)]
    [EnableRateLimiting(CentralRegistrationSetup.VerificationLimit)]
    public Task<IActionResult> Refresh(CancellationToken ct) => SessionAction(async service =>
    {
        var tokens = await service.RefreshAsync(Request.Cookies[RefreshCookie], ct);
        if (tokens is null)
        {
            ClearCookies();
            return Unauthorized(new { message = "Your session expired. Sign in again." });
        }
        SetCookies(tokens);
        return Ok(new { status = "Success" });
    });

    [HttpPost("logout")]
    [EnableCors(CentralSessionsSetup.CorsPolicy)]
    [EnableRateLimiting(CentralRegistrationSetup.VerificationLimit)]
    public Task<IActionResult> Logout(CancellationToken ct) => SessionAction(async service =>
    {
        await service.LogoutAsync(Request.Cookies[RefreshCookie], ct);
        ClearCookies();
        return NoContent();
    });

    [HttpGet("me")]
    [Authorize(Policy = CentralSessionsSetup.IdentityPolicy)]
    [EnableCors(CentralSessionsSetup.CorsPolicy)]
    [EnableRateLimiting(CentralRegistrationSetup.VerificationLimit)]
    public IActionResult Me()
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(HttpContext.Items[CentralSessionsSetup.ProfileItem]);
    }

    [HttpPost("forgot-password")]
    [EnableCors(CentralSessionsSetup.CorsPolicy)]
    [EnableRateLimiting(CentralRegistrationSetup.RecoveryLimit)]
    public Task<IActionResult> ForgotPassword(CentralEmailRequest request, CancellationToken ct) => SessionAction(async service =>
    {
        await service.RecoverAsync(request.Email, ct);
        return Accepted(new { message = "If the account can receive a recovery code, it will be sent to that address." });
    });

    [HttpPost("reset-password")]
    [EnableCors(CentralSessionsSetup.CorsPolicy)]
    [EnableRateLimiting(CentralRegistrationSetup.RecoveryLimit)]
    public Task<IActionResult> ResetPassword(CentralResetRequest request, CancellationToken ct) => SessionAction(async service =>
    {
        if (!await service.ResetAsync(request, ct))
            return BadRequest(new { message = "The code is invalid or expired, or the new passwords do not meet the requirements." });
        ClearCookies();
        return Ok(new { message = "Password changed. Sign in with your new password." });
    });

    [HttpPost("change-password")]
    [Authorize(Policy = CentralSessionsSetup.IdentityPolicy)]
    [EnableCors(CentralSessionsSetup.CorsPolicy)]
    [EnableRateLimiting(CentralRegistrationSetup.VerificationLimit)]
    public Task<IActionResult> ChangePassword(CentralPasswordChangeRequest request, CancellationToken ct) => SessionAction(async service =>
    {
        if (!await service.ChangePasswordAsync(Request.Cookies[AccessCookie], request, ct))
            return BadRequest(new { message = "Check the current password, confirmation and password length." });
        ClearCookies();
        return Ok(new { message = "Password changed. Sign in with your new password." });
    });

    private async Task<IActionResult> SessionAction(Func<ICentralSessions, Task<IActionResult>> run)
    {
        Response.Headers.CacheControl = "no-store";
        if (_sessions is null)
        {
            var logger = HttpContext.RequestServices
                .GetRequiredService<ILogger<CentralAuthController>>();

            logger.LogError(
                "Central authentication service is not registered. " +
                "Check CentralSessions configuration.");

            return StatusCode(503, new
            {
                message = UnavailableMessage(
                    "Central Web sign-in is currently unavailable.")
            });
        }
        if (!Request.IsHttps)
            return StatusCode(403, new { message = "Central Web sessions require HTTPS." });
        if (!HttpMethods.IsGet(Request.Method) &&
            !HttpContext.RequestServices.GetRequiredService<CentralOriginRules>().Allows(Request))
            return StatusCode(403, new { message = "This Web origin is not allowed to make session requests." });
        try { return await run(_sessions); }
        catch (Exception error) when (error is MySqlException or InvalidOperationException or
            InvalidCastException or FormatException or OverflowException or System.Security.Cryptography.CryptographicException)
        {
            var logger = HttpContext.RequestServices
                .GetRequiredService<ILogger<CentralAuthController>>();

            logger.LogError(
                "Central authentication session action {Action} failed with {ErrorType}, MySQL number {MySqlNumber}.",
                ControllerContext.ActionDescriptor?.ActionName, error.GetType().Name, (error as MySqlException)?.Number);

            if (error is MySqlException mysqlError)
                InstallationDiagnostics.LogDatabaseFailure(logger,
                    HttpContext.RequestServices.GetRequiredService<IConfiguration>(), mysqlError);

            return StatusCode(503, new
            {
                message = UnavailableMessage(
                    "Central Web sign-in is currently unavailable.")
            });
        }
    }

    private CookieOptions Cookie(DateTime? expires = null) => new()
    {
        Path = "/api/central-auth",
        HttpOnly = true,
        Secure = true,
        SameSite = HttpContext.RequestServices.GetRequiredService<IWebHostEnvironment>().IsDevelopment()
            ? SameSiteMode.None : SameSiteMode.Strict,
        Expires = expires is null ? null : new DateTimeOffset(expires.Value, TimeSpan.Zero)
    };

    private void SetCookies(CentralSessionTokens tokens)
    {
        Response.Cookies.Append(AccessCookie, tokens.Access, Cookie(tokens.AccessExpiry));
        Response.Cookies.Append(RefreshCookie, tokens.Refresh, Cookie(tokens.RefreshExpiry));
    }

    private void ClearCookies()
    {
        Response.Cookies.Delete(AccessCookie, Cookie());
        Response.Cookies.Delete(RefreshCookie, Cookie());
    }
}
