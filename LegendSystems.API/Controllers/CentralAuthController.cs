using LegendSystems.API.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using MySqlConnector;

namespace LegendSystems.API.Controllers;

[ApiController]
[Consumes("application/json")]
[RequestSizeLimit(4096)]
[Route("api/central-auth")]
public sealed partial class CentralAuthController(
    IEnumerable<ICentralRegistration> registrations, IEnumerable<ICentralSessions> sessions) : ControllerBase
{
    private const string AcceptedMessage = "If this address can receive a verification code, one will be sent. Check your inbox or try again later.";
    private readonly ICentralRegistration? _registration = registrations.SingleOrDefault();
    private readonly ICentralSessions? _sessions = sessions.SingleOrDefault();

    private string UnavailableMessage(string fallback) =>
        HttpContext.RequestServices.GetRequiredService<IWebHostEnvironment>().IsDevelopment() &&
        HttpContext.RequestServices.GetRequiredService<IConfiguration>().GetValue<bool>("CentralAuth:UseLocalCredentials")
            ? "Local central authentication is unavailable. Verify the approved backoffice_auth migrations and private local credentials, then restart the API."
            : fallback;

    [HttpPost("register")]
    [EnableRateLimiting(CentralRegistrationSetup.RegistrationLimit)]
    public Task<IActionResult> Register(CentralRegistrationRequest request, CancellationToken ct) =>
        Execute(async service =>
        {
            await service.RegisterAsync(request, ct);
            return Accepted(new { message = AcceptedMessage });
        });

    [HttpPost("resend-otp")]
    [EnableRateLimiting(CentralRegistrationSetup.RegistrationOtpLimit)]
    public Task<IActionResult> Resend(CentralEmailRequest request, CancellationToken ct) =>
        Execute(async service =>
        {
            await service.ResendAsync(request.Email, ct);
            return Accepted(new { message = AcceptedMessage });
        });

    [HttpPost("verify-email")]
    [EnableRateLimiting(CentralRegistrationSetup.RegistrationOtpLimit)]
    public Task<IActionResult> Verify(CentralVerifyRequest request, CancellationToken ct) =>
        Execute(async service => await service.VerifyAsync(request.Email, request.Code, ct)
            ? Ok(new { message = "Email verified. Management approval is required before you can sign in." })
            : BadRequest(new { message = "The code is invalid, expired, or has reached its attempt limit." }));

    private async Task<IActionResult> Execute(Func<ICentralRegistration, Task<IActionResult>> operation)
    {
        if (_registration is null)
            return StatusCode(503, new { message = UnavailableMessage("Web account registration is currently unavailable.") });
        try { return await operation(_registration); }
        catch (RegistrationValidationException error) { return BadRequest(new { message = error.Message }); }
        catch (Exception error) when (error is MySqlException or InvalidOperationException)
        {
            return StatusCode(503, new { message = UnavailableMessage("Web account registration is currently unavailable.") });
        }
    }
}
