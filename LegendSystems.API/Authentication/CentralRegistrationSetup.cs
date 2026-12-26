using System.Net;
using System.Net.Mail;
using System.Threading.Channels;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace LegendSystems.API.Authentication;

internal static class CentralRegistrationSetup
{
    internal const string RegistrationLimit = "CentralRegistration";
    internal const string VerificationLimit = "CentralVerification";
    internal const string PlatformFactorLimit = "CentralPlatformFactor";
    internal const string RecoveryLimit = "CentralRecovery";
    internal const string RegistrationOtpLimit = "CentralRegistrationOtp";
    internal const string PasswordSignInLimit = "CentralPasswordSignIn";

    public static void Add(WebApplicationBuilder builder, bool useLocalCredentials)
    {
        builder.Services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            AddLimit(options, RegistrationLimit, 8, TimeSpan.FromMinutes(15));
            AddLimit(options, VerificationLimit, 30, TimeSpan.FromMinutes(5));
            AddLimit(options, PlatformFactorLimit, 30, TimeSpan.FromMinutes(5));
            AddLimit(options, RecoveryLimit, 20, TimeSpan.FromMinutes(5));
            AddLimit(options, RegistrationOtpLimit, 20, TimeSpan.FromMinutes(5));
            AddLimit(options, PasswordSignInLimit, 30, TimeSpan.FromMinutes(5));
        });

        var settings = builder.Configuration.GetSection("CentralRegistration");
        if (useLocalCredentials || !Enabled(settings["Enabled"]) || !Enabled(settings["LiveDeliveryApproved"]))
            return;

        var smtp = settings.GetSection("Smtp");
        var delivery = CentralSmtpSettings.Create(smtp["Host"], smtp["Port"], smtp["From"],
            smtp["DisplayName"], smtp["Username"], smtp["Password"], smtp["TimeoutSeconds"], smtp["Tls"]);
        if (delivery is null) return;

        var buffer = new byte[64];
        if (!Convert.TryFromBase64String(settings["OtpKey"] ?? "", buffer, out int length) || length < 32)
            return;
        var key = buffer[..length];
        System.Security.Cryptography.CryptographicOperations.ZeroMemory(buffer);
        builder.Services.AddSingleton(provider =>
            new CentralOtpMailQueue(() => delivery, provider.GetRequiredService<ILogger<CentralOtpMailQueue>>()));
        builder.Services.AddHostedService(provider => provider.GetRequiredService<CentralOtpMailQueue>());
        builder.Services.AddSingleton<ICentralRegistration>(provider => new CentralRegistration(
            provider.GetRequiredService<CentralAuthStore>(), new CentralPasswordHasher(), key, TimeProvider.System,
            provider.GetRequiredService<CentralOtpMailQueue>()));
    }

    private static bool Enabled(string? value) => bool.TryParse(value, out var result) && result;

    private static void AddLimit(RateLimiterOptions options, string name, int permits, TimeSpan window) =>
        options.AddPolicy(name, context =>
        {
            var address = context.Connection.RemoteIpAddress;
            if (address?.IsIPv4MappedToIPv6 == true) address = address.MapToIPv4();
            return RateLimitPartition.GetFixedWindowLimiter(address?.ToString() ?? "unknown", _ => new()
            {
                PermitLimit = permits,
                Window = window,
                QueueLimit = 0
            });
        });
}

internal sealed class CentralSmtpSettings(string host, int port, MailAddress from, NetworkCredential credentials,
    TimeSpan timeout)
{
    internal static CentralSmtpSettings? Create(string? host, string? portValue, string? fromAddress,
        string? displayName, string? username, string? password, string? timeoutValue, string? tlsValue,
        Action<string, bool, string>? report = null)
    {
        bool valid = true;
        void Check(string name, bool passed, string hint)
        {
            valid &= passed;
            report?.Invoke(name, passed, hint);
        }

        Check("Host", !string.IsNullOrWhiteSpace(host), "SMTP host is required.");
        Check("Port", int.TryParse(portValue, out var port) && port is >= 1 and <= 65535, "Expected port 1–65535.");
        Check("From", MailAddress.TryCreate(fromAddress, displayName, out var from), "Expected a valid approved sender.");
        Check("Username", !string.IsNullOrWhiteSpace(username), "SMTP username is required.");
        Check("Password", !string.IsNullOrEmpty(password), "SMTP password is required.");
        Check("Tls", tlsValue is null || string.Equals(tlsValue, "true", StringComparison.OrdinalIgnoreCase),
            "STARTTLS is required. Use true or the secure default.");
        Check("TimeoutSeconds", int.TryParse(timeoutValue ?? "20", out var seconds) && seconds is >= 1 and <= 60,
            "Expected 1–60 seconds or the default of 20.");
        return valid ? new(host!, port, from!, new NetworkCredential(username, password), TimeSpan.FromSeconds(seconds)) : null;
    }


    internal async Task SendAsync(string address, string subject, string body, CancellationToken ct)
    {
        using var message = new MailMessage(from, new MailAddress(address)) { Subject = subject, Body = body };
        using var client = new SmtpClient(host, port)
        {
            UseDefaultCredentials = false,
            Credentials = credentials,
            EnableSsl = true
        };
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(timeout);
        await client.SendMailAsync(message, deadline.Token);
    }
}

internal class CentralOtpMailQueue(Func<CentralSmtpSettings> smtp, ILogger<CentralOtpMailQueue> logger,
    string? approvedRecipient = null, string? approvedUserRecipient = null,
    Action<string, string>? recordDelivery = null)
    : BackgroundService, IOtpDelivery, IRecoveryDelivery, IPlatformCodeDelivery, IPlatformEnrollmentDelivery
{
    private enum Purpose { VerifyAddress, RecoverPassword, PlatformSignIn, PlatformEnrollment }

    private sealed class MailItem(string address, string code, DateTime expiresAt, Purpose purpose)
    {
        public string Address { get; } = address;
        public string Code { get; } = code;
        public DateTime ExpiresAt { get; } = expiresAt;
        public Purpose Kind { get; } = purpose;
    }
    private readonly Channel<MailItem> _queue = Channel.CreateBounded<MailItem>(new BoundedChannelOptions(128)
    {
        SingleReader = true
    });

    public void Queue(string address, string code, DateTime expiresAt) =>
        Enqueue(new MailItem(address, code, expiresAt, Purpose.VerifyAddress));

    public void QueueRecovery(string address, string code, DateTime expiresAt) =>
        Enqueue(new MailItem(address, code, expiresAt, Purpose.RecoverPassword));

    public void QueueEnrollment(string address, string credential, DateTime expiresAt) =>
        Enqueue(new MailItem(address, credential, expiresAt, Purpose.PlatformEnrollment));

    public async Task<PlatformCodeDelivery> DeliverPlatformCodeAsync(
        string address, string code, DateTime expiresAt, CancellationToken ct)
    {
        if (approvedRecipient is not null && !string.Equals(address, approvedRecipient, StringComparison.OrdinalIgnoreCase))
        {
            recordDelivery?.Invoke(nameof(Purpose.PlatformSignIn), "Recipient not approved");
            return PlatformCodeDelivery.Failed;
        }
        var sent = await SendAsync(new MailItem(address, code, expiresAt, Purpose.PlatformSignIn), ct);
        return sent ? PlatformCodeDelivery.SmtpAccepted : PlatformCodeDelivery.Failed;
    }

    private void Enqueue(MailItem message)
    {
        if (approvedRecipient is not null && message.Address != approvedRecipient &&
            message.Address != approvedUserRecipient)
            return;
        if (!_queue.Writer.TryWrite(message))
            logger.LogWarning("The central verification mail queue is full.");
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var message in _queue.Reader.ReadAllAsync(stoppingToken))
            await SendAsync(message, stoppingToken);
    }

    private async Task<bool> SendAsync(MailItem message, CancellationToken ct)
    {
        if (message.ExpiresAt <= DateTime.UtcNow)
        {
            recordDelivery?.Invoke(message.Kind.ToString(), "Expired before submission");
            return false;
        }
        try
        {
            var (subject, body) = message.Kind switch
            {
                Purpose.PlatformEnrollment => ("Enroll your Legend Systems Works Admin authenticator", $"""
                    Your one-time Works Admin enrollment code is {message.Code}.
                    Open https://localhost:7155 and continue your authenticator setup before {message.ExpiresAt:HH:mm} UTC.
                    If you did not request this, do not share the code.
                    """),
                Purpose.PlatformSignIn => ($"Verify your {ProductBrand.Erp} administrator sign-in", $"""
                    Your {ProductBrand.Erp} administrator code is {message.Code}.
                    Use it before the expiry shown on the sign-in page. If you did not request it, ignore this message.
                    Never share your verification code.
                    """),
                Purpose.RecoverPassword => ($"Reset your {ProductBrand.Erp} password", $"""
                    {ProductBrand.Erp}

                    Your password recovery code is:
                    {message.Code}

                    Enter it on the {ProductBrand.Erp} reset page within 15 minutes.
                    If you did not request this, you can ignore this email. Never share this code.
                    """),
                _ => ($"Verify your {ProductBrand.Erp} email", $"""
                    {ProductBrand.Erp}

                    Your email verification code is {message.Code}.
                    It is valid for 10 minutes from the time it was requested.

                    Enter the code on the {ProductBrand.Erp} verification page. Never share this code.
                    If you did not request a BackOffice account, you can ignore this email.
                    """)
            };
            await smtp().SendAsync(message.Address, subject, body, ct);
            logger.LogInformation("Central email accepted by SMTP ({Purpose}).", message.Kind);
            recordDelivery?.Invoke(message.Kind.ToString(), "Accepted");
            return true;
        }
        catch (Exception error) when (error is SmtpException or FormatException or InvalidOperationException or
            IOException or System.Net.Sockets.SocketException or OperationCanceledException)
        {
            logger.LogWarning("Central email submission failed ({Purpose}, {Failure}, SMTP status {Status}).",
                message.Kind, error.GetType().Name, (error as SmtpException)?.StatusCode);
            recordDelivery?.Invoke(message.Kind.ToString(), "Failed");
            return false;
        }
    }
}
