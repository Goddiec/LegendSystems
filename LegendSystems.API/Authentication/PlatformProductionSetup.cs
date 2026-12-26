namespace LegendSystems.API.Authentication;

internal static class PlatformProductionSetup
{
    internal const string PortalOrigin = "https://localhost:7155";

    internal static bool Configure(WebApplicationBuilder builder)
    {
        if (!builder.Environment.IsProduction()) return false;
        Console.WriteLine($"Works Admin startup, API build {PlatformAdminDiagnostics.BuildVersion}.");
        var settings = Evaluate(builder, (name, passed, hint) =>
        {
            if (!passed)
                Console.Error.WriteLine($"Works Admin FAIL {name} [{InstallationDiagnostics.Source(builder.Configuration, name)}]. {hint}");
        });
        if (settings is not { } production) return false;

        builder.Services.AddSingleton(provider => new PlatformOtpConfiguration(provider.GetRequiredService<CentralAuthStore>(), production: true));
        var managed = ConfigureManagedSmtp(builder.Configuration);
        if (managed is not null) builder.Services.AddSingleton(managed);
        builder.Services.AddSingleton<PlatformEnrollmentQueue>(provider =>
            new PlatformEnrollmentQueue(() => GetTransport(managed, production.Smtp),
                provider.GetRequiredService<ILogger<CentralOtpMailQueue>>()));
        builder.Services.AddHostedService(provider => provider.GetRequiredService<PlatformEnrollmentQueue>());
        builder.Services.AddSingleton(provider => new PlatformAdministration(provider.GetRequiredService<CentralAuthStore>(),
            new CentralPasswordHasher(), new PlatformTotp(production.Key), TimeProvider.System,
            provider.GetRequiredService<PlatformEnrollmentQueue>(),
            production.EmailOtpKey is { } emailKey
                ? new PlatformEmailOtp(emailKey, provider.GetRequiredService<PlatformEnrollmentQueue>(), ConfigurableProduction: true)
                : null));
        Console.WriteLine("Works Admin production registration PASS.");
        return true;
    }

    private static CentralSmtpSettings GetTransport(CentralEmailManagement? managed, CentralSmtpSettings installed) =>
        OperatingSystem.IsWindows() && managed is not null ? managed.Transport() : installed;

    private static CentralEmailManagement? ConfigureManagedSmtp(IConfiguration configuration)
    {
        const string root = "PlatformAdministration:SmtpManagement:";
        if (!bool.TryParse(configuration[root + "Enabled"], out var enabled) || !enabled) return null;
        var directory = configuration[root + "Directory"];
        var recipient = configuration[root + "OwnerEmail"];
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(directory) ||
            !Path.IsPathFullyQualified(directory) || !Directory.Exists(directory) ||
            !System.Net.Mail.MailAddress.TryCreate(recipient, out var address) || address.Address != recipient)
        {
            Console.Error.WriteLine("Works Admin SMTP editing disabled. Check Windows, the protected existing directory and owner email. Using installation SMTP.");
            return null;
        }

        var smtp = configuration.GetSection("PlatformAdministration:Smtp");
        var fallback = new CentralEmailManagement.Configuration(smtp["Host"]!, smtp["Port"]!, smtp["From"]!,
            smtp["DisplayName"], smtp["Username"]!, smtp["Password"]!, smtp["TimeoutSeconds"] ?? "20",
            "true", recipient!, null);
        try { return new CentralEmailManagement(directory, "smtp-platform-production.dpapi", fallback); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            System.Security.Cryptography.CryptographicException or System.Text.Json.JsonException or
            InvalidOperationException or FormatException)
        {
            Console.Error.WriteLine("Works Admin SMTP editing disabled. Protected settings could not be loaded. Using installation SMTP.");
            return null;
        }
    }

    internal static (byte[] Key, CentralSmtpSettings Smtp, byte[]? EmailOtpKey)? Evaluate(
        WebApplicationBuilder builder, Action<string, bool, string> report)
    {
        const string prefix = "PlatformAdministration:";
        var config = builder.Configuration;
        bool valid = true;
        void Check(string name, bool passed, string hint)
        {
            valid &= passed;
            report(name, passed, hint);
        }

        Check("Environment", builder.Environment.IsProduction(), "Expected Production.");
        Check(prefix + "Enabled", bool.TryParse(config[prefix + "Enabled"], out var enabled) && enabled, "Expected true.");
        Check("ConnectionStrings:DefaultConnection", CentralAuthStore.UsesDefaultConnection(config),
            "Configure the installation connection.");
        Check("CentralSessions:Enabled", bool.TryParse(config["CentralSessions:Enabled"], out var sessions) && sessions,
            "Expected true.");
        var origin = config.GetSection("CentralSessions:AllowedOrigins").GetChildren()
            .FirstOrDefault(item => string.Equals(item.Value?.Trim(), PortalOrigin, StringComparison.OrdinalIgnoreCase));
        Check(origin?.Path ?? "CentralSessions:AllowedOrigins", origin is not null,
            "Include the exact HTTPS Works Admin origin in the central session allowlist.");

        byte[]? key = null;
        try { key = Convert.FromBase64String(config[prefix + "TotpKey"] ?? ""); }
        catch (FormatException) { }
        Check(prefix + "TotpKey", key?.Length == 32, "Expected base64 encoding of 32 bytes.");

        var emailEnabledSetting = config[prefix + "EmailOtp:Enabled"];
        bool emailEnabled = false;
        Check(prefix + "EmailOtp:Enabled", emailEnabledSetting is null || bool.TryParse(emailEnabledSetting, out emailEnabled),
            "Set true to enable email OTP for individually authorized platform accounts or false to retain authenticator-only sign-in.");
        byte[]? emailKey = null;
        if (emailEnabled)
        {
            try { emailKey = Convert.FromBase64String(config[prefix + "EmailOtp:Key"] ?? ""); }
            catch (FormatException) { }
            Check(prefix + "EmailOtp:Key", emailKey?.Length == 32 &&
                (key is null || !System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(key, emailKey)),
                "Use a persistent base64 key of 32 bytes, distinct from the authenticator key.");
        }

        var smtp = config.GetSection(prefix + "Smtp");
        var delivery = CentralSmtpSettings.Create(smtp["Host"], smtp["Port"], smtp["From"],
            smtp["DisplayName"], smtp["Username"], smtp["Password"], smtp["TimeoutSeconds"], smtp["Tls"],
            (field, passed, hint) => Check(prefix + "Smtp:" + field, passed, hint));
        if (valid && key is not null && delivery is not null) return (key, delivery, emailKey);
        if (key is not null) System.Security.Cryptography.CryptographicOperations.ZeroMemory(key);
        if (emailKey is not null) System.Security.Cryptography.CryptographicOperations.ZeroMemory(emailKey);
        return null;
    }


    internal static bool Allows(HttpRequest request) =>
        request.IsHttps && request.Headers.Origin.Count == 1 &&
        string.Equals(request.Headers.Origin.ToString(), PortalOrigin, StringComparison.OrdinalIgnoreCase) &&
        request.Headers["X-BackOffice-Central"].Count == 1 &&
        request.Headers["X-BackOffice-Central"].ToString() == "1";
}

internal sealed class PlatformEnrollmentQueue(Func<CentralSmtpSettings> settings, ILogger<CentralOtpMailQueue> logger)
    : CentralOtpMailQueue(settings, logger);
