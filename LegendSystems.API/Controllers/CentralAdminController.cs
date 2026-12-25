using System.Security.Cryptography;
using LegendSystems.API.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Cors;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using MySqlConnector;

namespace LegendSystems.API.Controllers;

[ApiController]
[Route("api/central-admin")]
[EnableCors(CentralSessionsSetup.CorsPolicy)]
[Authorize(AuthenticationSchemes = CentralPlatformSecurity.IdentityType, Policy = CentralPlatformSecurity.Admin)]
[RequestSizeLimit(4096)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed partial class CentralAdminController : ControllerBase
{
    private const string CookieName = PlatformCookieHandler.CookieName;

    [AllowAnonymous]
    [HttpPost("login")]
    [EnableRateLimiting(CentralRegistrationSetup.PlatformFactorLimit)]
    public Task<IActionResult> Login(PlatformCredentials request, CancellationToken ct) => Authenticate(request, "login", ct);

    [AllowAnonymous]
    [HttpPost("enroll")]
    [EnableRateLimiting(CentralRegistrationSetup.PlatformFactorLimit)]
    public Task<IActionResult> Enroll(PlatformCredentials request, CancellationToken ct) => Authenticate(request, "enroll", ct);

    [AllowAnonymous]
    [HttpPost("confirm")]
    [EnableRateLimiting(CentralRegistrationSetup.PlatformFactorLimit)]
    public Task<IActionResult> Confirm(PlatformCredentials request, CancellationToken ct) => Authenticate(request, "confirm", ct);

    [AllowAnonymous]
    [HttpPost("verify-code")]
    [EnableRateLimiting(CentralRegistrationSetup.PlatformFactorLimit)]
    public Task<IActionResult> VerifyCode(PlatformCredentials request, CancellationToken ct) =>
        Authenticate(request, "verify-code", ct);

    [AllowAnonymous]
    [HttpPost("resend-code")]
    [EnableRateLimiting(CentralRegistrationSetup.PlatformFactorLimit)]
    public Task<IActionResult> ResendCode(PlatformCredentials request, CancellationToken ct) =>
        Authenticate(request, "resend-code", ct);

    [HttpGet("me")]
    public IActionResult Me()
    {
        var actor = (PlatformActor)HttpContext.Items[PlatformCookieHandler.ActorItem]!;
        return Ok(new { actor.Name, actor.Owner });
    }

    [Authorize(Policy = CentralPlatformSecurity.Owner)]
    [HttpGet("otp-settings")]
    public Task<IActionResult> OtpSettings(CancellationToken ct) => Run(async _ =>
    {
        if (HttpContext.RequestServices.GetRequiredService<IWebHostEnvironment>().IsProduction())
        {
            var config = HttpContext.RequestServices.GetRequiredService<IConfiguration>();
            return Ok(new
            {
                production = true,
                emailOtpEnabled = config.GetValue<bool>("PlatformAdministration:EmailOtp:Enabled"),
                policy = await HttpContext.RequestServices.GetRequiredService<PlatformOtpConfiguration>().ReadAsync(ct),
                lockoutMinutes = 15
            });
        }
        return HttpContext.RequestServices.GetService<PlatformOtpConfiguration>() is { } settings
            ? Ok(await settings.ReadAsync(ct)) : NotFound();
    });

    [Authorize(Policy = CentralPlatformSecurity.Owner)]
    [HttpPost("otp-settings")]
    [EnableRateLimiting(CentralRegistrationSetup.VerificationLimit)]
    public Task<IActionResult> SaveOtpSettings(PlatformOtpOptions input, CancellationToken ct) => Run(async _ =>
    {
        if (!HasRecentFactor(CurrentActor))
            return StatusCode(403, new { message = "Sign in again with your second factor before changing OTP settings." });
        if (!(HttpContext.RequestServices.GetRequiredService<IWebHostEnvironment>().IsProduction() ? input.IsValidProduction : input.IsValid)) return BadRequest(new { message = "OTP settings are outside the supported ranges." });
        if (HttpContext.RequestServices.GetService<PlatformOtpConfiguration>() is not { } settings) return NotFound();
        await settings.SaveAsync(input, CurrentActor.UserId, ct);
        return Ok(new { message = "Email OTP settings saved." });
    });

    [HttpGet("dashboard")]
    public Task<IActionResult> Dashboard(CancellationToken ct) =>
        Run(async platform => Ok(await platform.DashboardAsync(ct)));

    [Authorize(Policy = CentralPlatformSecurity.Owner)]
    [HttpGet("email-settings")]
    public Task<IActionResult> EmailSettings() => Run(async _ =>
    {
        if (HttpContext.RequestServices.GetRequiredService<IWebHostEnvironment>().IsProduction() &&
            (!OperatingSystem.IsWindows() || HttpContext.RequestServices.GetService<CentralEmailManagement>() is null))
        {
            var smtp = HttpContext.RequestServices.GetRequiredService<IConfiguration>()
                .GetSection("PlatformAdministration:Smtp");
            var configured = CentralSmtpSettings.Create(smtp["Host"], smtp["Port"], smtp["From"],
                smtp["DisplayName"], smtp["Username"], smtp["Password"], smtp["TimeoutSeconds"], smtp["Tls"]) is not null;
            return Ok(new
            {
                managedByInstallation = true, configured,
                host = smtp["Host"], port = smtp["Port"], from = smtp["From"],
                displayName = smtp["DisplayName"], username = smtp["Username"],
                tls = true, timeoutSeconds = smtp["TimeoutSeconds"] ?? "20"
            });
        }
        return await ManageEmail(false, settings => Task.FromResult<IActionResult>(Ok(settings.Snapshot())));
    });

    [Authorize(Policy = CentralPlatformSecurity.Owner)]
    [HttpPost("email-settings/test-connection")]
    [EnableRateLimiting(CentralRegistrationSetup.VerificationLimit)]
    public Task<IActionResult> TestEmailConnection(CentralSmtpInput input, CancellationToken ct) =>
        TestEmail(input, false, ct);

    [Authorize(Policy = CentralPlatformSecurity.Owner)]
    [HttpPost("email-settings/send-test")]
    [EnableRateLimiting(CentralRegistrationSetup.VerificationLimit)]
    public Task<IActionResult> SendTestEmail(CentralSmtpInput input, CancellationToken ct) =>
        TestEmail(input, true, ct);

    [Authorize(Policy = CentralPlatformSecurity.Owner)]
    [HttpPost("email-settings/save")]
    [EnableRateLimiting(CentralRegistrationSetup.VerificationLimit)]
    public Task<IActionResult> SaveEmailSettings(CentralSmtpConfirmation input) => ManageEmail(true, settings =>
        Task.FromResult<IActionResult>(settings.Save(CurrentActor.SessionId, input.Code)
            ? Ok(new { message = "Email settings saved." })
            : BadRequest(new { message = "Enter the current confirmation code from your test email." })));

    private static bool HasRecentFactor(PlatformActor actor) =>
        (actor.EmailMfa || actor.MfaAt >= actor.SignedInAt) && actor.SignedInAt >= DateTime.UtcNow.AddMinutes(-10);

    private PlatformActor CurrentActor => (PlatformActor)HttpContext.Items[PlatformCookieHandler.ActorItem]!;

    private Task<IActionResult> TestEmail(CentralSmtpInput input, bool send, CancellationToken ct) =>
        ManageEmail(true, async settings =>
        {
            try
            {
                if (!await settings.TestAsync(input, CurrentActor.SessionId, send, ct))
                    return BadRequest(new { message = "Check the SMTP settings and approved endpoint. A new server or username requires its own password." });
                return Ok(new
                {
                    message = send
                    ? "Test email accepted by the SMTP server. Enter its confirmation code to save these settings."
                    : "Connection and STARTTLS certificate verified. Send a test email to verify credentials and delivery."
                });
            }
            catch (Exception e) when (e is System.Net.Mail.SmtpException or IOException or
                System.Net.Sockets.SocketException or System.Security.Authentication.AuthenticationException or
                OperationCanceledException or ArgumentException)
            {
                settings.Record(send ? "TestEmail" : "TestConnection", "Failed");
                return StatusCode(502, new { message = "The SMTP test failed. Check server, STARTTLS, credentials and sender permissions. Saved settings were preserved." });
            }
        });

    private Task<IActionResult> ManageEmail(bool write, Func<CentralEmailManagement, Task<IActionResult>> action) =>
        Run(async _ =>
        {
            var production = HttpContext.RequestServices.GetRequiredService<IWebHostEnvironment>().IsProduction();
            if (!OperatingSystem.IsWindows() || HttpContext.RequestServices.GetService<CentralEmailManagement>() is not { } settings)
                return StatusCode(503, new { message = production
                    ? "SMTP editing is unavailable. Check the Works Admin SMTP management settings and API startup log."
                    : "Enable the approved local SMTP configuration in PowerShell and restart the Development API." });
            var actor = CurrentActor;
            if (write && !HasRecentFactor(actor))
                return StatusCode(403, new { message = "Sign in again with your configured second factor before changing email settings." });
            if (production && write)
            {
                var store = HttpContext.RequestServices.GetRequiredService<CentralAuthStore>();
                await using var db = store.CreateConnection();
                await db.OpenAsync(HttpContext.RequestAborted);
                await using var owner = new MySqlCommand(
                    "SELECT email FROM tblusers WHERE id=@id AND email_verified=1 AND account_status='Active'", db);
                owner.Parameters.AddWithValue("@id", actor.UserId);
                if (await owner.ExecuteScalarAsync(HttpContext.RequestAborted) is not string address ||
                    !string.Equals(address, settings.Recipients.Owner, StringComparison.OrdinalIgnoreCase))
                    return StatusCode(409, new { message = "SMTP management must use your registered, verified owner email address." });
            }
            try { return await action(settings); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException)
            {
                return StatusCode(503, new { message = "The protected email configuration could not be saved. The active relay was preserved." });
            }
        });

    [HttpGet("directory/{view}")]
    public Task<IActionResult> Directory(string view, string? search, int page, string? sort, string? status,
        bool? verified, DateTime? after, bool? assigned, CancellationToken ct) => Run(async platform =>
        {
            if (search?.Length > 100 || view is not ("users" or "pending" or "companies" or "sessions" or "audit" or "admins") ||
                (status is not null && !Enum.GetNames<CentralAccountStatus>().Contains(status)))
                return BadRequest(new { message = "Invalid directory filter." });
            if (view == "admins" && !(await HttpContext.RequestServices.GetRequiredService<IAuthorizationService>()
                .AuthorizeAsync(HttpContext.User, null, CentralPlatformSecurity.Owner)).Succeeded)
                return Forbid(CentralPlatformSecurity.IdentityType);
            return Ok(await platform.DirectoryAsync(view, search, page, sort,
                view == "pending" ? "PendingApproval" : status, verified, after, assigned, ct));
        });

    [HttpGet("users/{userId:long}")]
    public Task<IActionResult> UserDetails(long userId, CancellationToken ct) => Run(async platform =>
        userId > 0 && await platform.UserAsync((ulong)userId, ct) is { } item ? Ok(item) : NotFound());

    [HttpPost("users/{userId:long}/change")]
    public Task<IActionResult> Change(long userId, PlatformChange request, CancellationToken ct) => Run(async platform =>
    {
        if (userId <= 0) return BadRequest();
        if (request.Action is "grant-admin" or "remove-admin" or "reset-mfa")
        {
            var authorization = HttpContext.RequestServices.GetRequiredService<IAuthorizationService>();
            if (!(await authorization.AuthorizeAsync(HttpContext.User, null, CentralPlatformSecurity.Owner)).Succeeded)
                return Forbid(CentralPlatformSecurity.IdentityType);
        }
        var changed = await platform.ChangeAsync(Request.Cookies[CookieName]!, (ulong)userId, request, ct);
        if (!changed.Success) return Conflict(new { message = "This action is not permitted for that account or its current state." });
        if (changed.Email is { } email)
        {
            var recovery = HttpContext.RequestServices.GetRequiredService<ICentralSessions>();
            await recovery.RecoverAsync(email, ct);
        }
        return Ok(new { message = "Action recorded." });
    });

    [HttpPost("logout")]
    public Task<IActionResult> Logout(CancellationToken ct) => Run(async platform =>
    {
        await platform.LogoutAsync(Request.Cookies[CookieName]!, ct);
        Response.Cookies.Delete(CookieName, Cookie());
        return NoContent();
    });

    [HttpPost("change-password")]
    [EnableRateLimiting(CentralRegistrationSetup.VerificationLimit)]
    public Task<IActionResult> ChangePassword(CentralPasswordChangeRequest request, CancellationToken ct) => Run(async platform =>
    {
        if (!await platform.ChangePasswordAsync(Request.Cookies[CookieName]!, request, ct))
            return BadRequest(new { message = "Check the current password, confirmation and password length. A recent authenticator sign-in is required." });
        Response.Cookies.Delete(CookieName, Cookie());
        return Ok(new { message = "Password changed. Sign in again with your authenticator." });
    });

    private Task<IActionResult> Authenticate(PlatformCredentials request, string operation, CancellationToken ct) =>
        Run(async platform =>
        {
            var result = await platform.AuthenticateAsync(request, operation, ct);
            if (result.Credential is { } cookie)
            {
                Response.Cookies.Append(CookieName, cookie, Cookie(result.ExpiresAt));
                return Ok(new { status = result.Status });
            }
            if (result.Status is "EnrollmentRequired" or "MfaRequired" or "ConfirmEnrollment" or "Enrolled")
                return Ok(new { status = result.Status, secret = result.Secret, recovery = result.Recovery });
            if (result.Status == "EmailCodeRequired")
                return Ok(new
                {
                    status = result.Status,
                    attempt = result.Attempt,
                    destination = result.Destination,
                    expiresIn = result.CodeExpiresIn,
                    resendAfter = result.ResendAfter,
                    delivery = result.Delivery
                });
            if (result.Status == "EmailDeliveryFailed")
                return StatusCode(503, new
                {
                    status = result.Status,
                    retryAfter = result.ResendAfter,
                    message = "The administrator code could not be delivered. Check the active mail transport and try again."
                });
            if (result.Status == "EmailSendLimited")
            {
                Response.Headers["Retry-After"] = result.ResendAfter.ToString(System.Globalization.CultureInfo.InvariantCulture);
                return StatusCode(429, new
                {
                    status = result.Status,
                    retryAfter = result.ResendAfter,
                    message = $"You can request another code in {result.ResendAfter} seconds."
                });
            }
            var message = result.Status switch
            {
                "EmailAttemptExpired" => "This sign-in attempt has expired. Start again.",
                "EmailCodeExpired" => "This code has expired. Request a new code or start again.",
                "MfaLocked" => "Verification is temporarily locked. Try again in 15 minutes.",
                _ => "Administrator sign-in or verification was not accepted."
            };
            return Unauthorized(new { status = result.Status, message });
        });

    private async Task<IActionResult> Run(Func<PlatformAdministration, Task<IActionResult>> action)
    {
        if (!Request.IsHttps || HttpMethods.IsPost(Request.Method) &&
            !HttpContext.RequestServices.GetRequiredService<CentralOriginRules>().Allows(Request))
            return StatusCode(403, new { message = "Unapproved administration request." });
        var platform = HttpContext.RequestServices.GetService<PlatformAdministration>();
        if (platform is null)
            return StatusCode(503, new { message = "Platform administration is unavailable. Ask the administrator to check the Works Admin startup diagnostics." });
        try { return await action(platform); }
        catch (Exception error) when (error is MySqlException or CryptographicException)
        {
            return StatusCode(503, new { message = "Platform administration is temporarily unavailable." });
        }
    }

    private static CookieOptions Cookie(DateTime? expiry = null) => new()
    {
        Path = "/api/central-admin",
        Secure = true,
        HttpOnly = true,
        SameSite = SameSiteMode.Strict,
        Expires = expiry is null ? null : new DateTimeOffset(expiry.Value, TimeSpan.Zero)
    };
}
