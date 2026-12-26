using Microsoft.AspNetCore.DataProtection;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using MySqlConnector;

namespace LegendSystems.API.Authentication;

internal static class CentralLocalDevelopment
{
    private const string WebOrigin = "https://localhost:7155";
    private const string ApiOrigin = "https://localhost:7361";

    [SupportedOSPlatform("windows")]
    public static async Task<bool> TryAddAsync(WebApplicationBuilder builder)
    {
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LegendSystems", "CentralAuth-Testing");
        var otpKey = Path.Combine(directory, "otp.dpapi");
        if (!File.Exists(otpKey))
        {
            Console.WriteLine("LegendSystems/CentralAuth-Testing/otp.dpapi missing or inaccessible. Run Setup-LegendSystemsDevelopment.ps1 -RepairLocalAuth as the API user. Using standard central authentication.");
            return false;
        }

        var stage = "ConnectionStrings:DefaultConnection";
        try
        {
            var connection = CentralAuthStore.ReadInstallationConnection(builder.Configuration);

            stage = "otp.dpapi (current Windows user, Base64, 32 bytes)";
            var key = Convert.FromBase64String(ReadProtected(otpKey));
            if (key.Length != 32) throw new InvalidOperationException("The local verification key is invalid.");

            var store = CentralAuthStore.FromConfiguration(builder.Configuration);
            (string Owner, string? User)? liveRecipients = null;
            Action? registerProvisioning = null;

            await using (var db = store.CreateConnection())
            {
                stage = "opening backoffice_auth";
                await db.OpenAsync();
                await using var command = db.CreateCommand();
                command.CommandText = "SELECT setting_value FROM tblsystemsettings WHERE setting_key='schema_version'";
                stage = "tblsystemsettings.schema_version (expected 3-13)";
                var version = await command.ExecuteScalarAsync() as string;
                if (version is not ("3" or "4" or "5" or "6" or "7" or "8" or "9" or "10" or "11" or "12" or "13"))
                    throw new InvalidOperationException("Apply the approved central migrations before starting the central pilot.");
                command.CommandText = "SELECT setting_value FROM tblsystemsettings WHERE setting_key='local_testing_fixture'";
                stage = "tblsystemsettings.local_testing_fixture (expected 1)";
                if (await command.ExecuteScalarAsync() is not "1")
                    throw new InvalidOperationException("The approved local fixture marker is missing.");
                if (version is "6" or "7" or "8" or "9" or "10" or "11" or "12" or "13")
                {
                    var registry = new CompanyRegistry(store,
                        new CompanyConnectionProbe(connection, acceptExistingAccount: true, usesPrimaryAccount: true), TimeProvider.System);
                    builder.Services.AddSingleton(registry);
                    builder.Services.AddSingleton(provider => new CentralCompanyAssignments(store, registry, builder.Configuration,
                        provider.GetRequiredService<ILogger<CentralCompanyAssignments>>()));
                    if (version is "8" or "9" or "10" or "11" or "12" or "13")
                        builder.Services.AddSingleton(provider => new OperationalCompanySessions(store, registry,
                            builder.Configuration, TimeProvider.System, "",
                            logger: provider.GetRequiredService<ILogger<OperationalCompanySessions>>()));
                    if (version != "6")
                        registerProvisioning = () =>
                        {
                            builder.Services.AddSingleton(provider => new CentralCompanyProvisioning(store, registry, connection,
                                provider.GetRequiredService<ILogger<CentralCompanyProvisioning>>(), builder.Configuration,
                                provider.GetRequiredService<IDataProtectionProvider>()));
                            builder.Services.AddHostedService(provider => provider.GetRequiredService<CentralCompanyProvisioning>());
                        };
                }
                if (version is "4" or "5" or "6" or "7" or "8" or "9" or "10" or "11" or "12" or "13")
                {
                    var platformKeyFile = Path.Combine(directory, "platform-mfa.dpapi");
                    if (File.Exists(platformKeyFile))
                    {
                        stage = "platform-mfa.dpapi";
                        var platformKey = Convert.FromBase64String(ReadProtected(platformKeyFile));
                        if (platformKey.Length == 32)
                        {
                            registerProvisioning?.Invoke();

                            if (version is "5" or "6" or "7" or "8" or "9" or "10" or "11" or "12" or "13")
                            {
                                command.CommandText = """
                                    SELECT setting_value FROM tblsystemsettings WHERE setting_key='local_owner_smtp_configuration'
                                    """;
                                stage = "tblsystemsettings.local_owner_smtp_configuration";
                                var selection = await command.ExecuteScalarAsync() as string;
                                liveRecipients = AddApprovedEmailTest(builder, directory, selection);
                            }
                            builder.Services.AddSingleton(provider =>
                            {
                                var mailbox = new LocalMailbox(directory, provider.GetRequiredService<ILogger<LocalMailbox>>());
                                IPlatformCodeDelivery delivery = liveRecipients is { } recipients
                                    ? new SelectedLiveDelivery(recipients, provider.GetRequiredService<CentralOtpMailQueue>(), mailbox)
                                    : LiveEmailRequested ? new UnavailablePlatformDelivery() : mailbox;
                                return new PlatformAdministration(store, new CentralPasswordHasher(), new PlatformTotp(platformKey),
                                    TimeProvider.System, mailbox, version is "5" or "6" or "7" or "8" or "9" or "10" or "11" or "12" or "13" ? new PlatformEmailOtp(key, delivery, ConfigurableTesting: true) : null);
                            });
                        }
                    }
                }
            }

            builder.Services.AddSingleton(new CompanyLicensingStore(store, TimeProvider.System));
            var origins = builder.Configuration.GetSection("CentralSessions:AllowedOrigins").Get<string[]>() ?? [];
            builder.Configuration.AddInMemoryCollection(origins
                .Concat([WebOrigin, ApiOrigin])
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Select((origin, index) => new KeyValuePair<string, string?>($"CentralSessions:AllowedOrigins:{index}", origin)));
            builder.Services.AddSingleton(provider => new LocalMailbox(directory, provider.GetRequiredService<ILogger<LocalMailbox>>()));
            if (liveRecipients is { } recipients)
                builder.Services.AddSingleton(provider => new SelectedLiveDelivery(recipients,
                    provider.GetRequiredService<CentralOtpMailQueue>(), provider.GetRequiredService<LocalMailbox>()));
            builder.Services.AddSingleton(new PlatformOtpConfiguration(store));
            builder.Services.AddSingleton<ICentralRegistration>(provider => new CentralRegistration(store,
                new CentralPasswordHasher(), key, TimeProvider.System,
                (IOtpDelivery?)provider.GetService<SelectedLiveDelivery>() ?? provider.GetRequiredService<LocalMailbox>()));
            builder.Services.AddSingleton<ICentralSessions>(provider => new CentralSessions(store,
                new CentralPasswordHasher(), TimeProvider.System, TimeSpan.FromDays(7),
                (IRecoveryDelivery?)provider.GetService<SelectedLiveDelivery>() ?? provider.GetRequiredService<LocalMailbox>()));
            if (!builder.Services.Any(item => item.ServiceType == typeof(OperationalCompanySessions)))
                Console.Error.WriteLine("Local central identity is enabled, but company sessions are unavailable. Check DefaultConnection, the central schema version and platform configuration.");
            return true;
        }
        catch (Exception error) when (error is MySqlException or IOException or UnauthorizedAccessException or
            CryptographicException or FormatException or ArgumentException or InvalidOperationException or JsonException)
        {
            var detail = error switch
            {
                MySqlException mysql => $"MySQL {mysql.Number}. {InstallationDiagnostics.Explain(mysql.Number)}",
                CentralAuthSetupException setup => setup.Message,
                _ => error.GetType().Name
            };
            Console.Error.WriteLine($"Local central authentication failed at {stage}: {detail}. Trying configured services.");
            return false;
        }
    }

    private static bool LiveEmailRequested =>
        Environment.GetEnvironmentVariable("BACKOFFICE_CENTRAL_LIVE_EMAIL_TEST") == "1";

    private sealed class UnavailablePlatformDelivery : IPlatformCodeDelivery
    {
        public Task<PlatformCodeDelivery> DeliverPlatformCodeAsync(
            string address, string code, DateTime expiresAt, CancellationToken ct) =>
            Task.FromResult(PlatformCodeDelivery.Failed);
    }

    [SupportedOSPlatform("windows")]
    private static (string Owner, string? User)? AddApprovedEmailTest(WebApplicationBuilder builder, string directory,
        string? selection)
    {
        if (!LiveEmailRequested)
        {
            Console.WriteLine("Central administrator OTP transport: encrypted local mailbox.");
            return null;
        }
        try { return LoadApprovedEmail(builder, directory, selection); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            CryptographicException or FormatException or ArgumentException or InvalidOperationException or JsonException)
        {
            Console.Error.WriteLine("The saved live email configuration could not be loaded. Administrator email OTP is unavailable.");
            return null;
        }
    }

    [SupportedOSPlatform("windows")]
    private static (string Owner, string? User) LoadApprovedEmail(WebApplicationBuilder builder, string directory, string? selection)
    {
        string? selectedFile = null;
        if (selection is not null)
        {
            if (!Guid.TryParseExact(selection, "N", out var id))
                throw new InvalidOperationException("The selected local SMTP configuration is invalid.");
            selectedFile = $"smtp-owner-{id:N}.dpapi";
        }
        else if (!File.Exists(Path.Combine(directory, "smtp-testing.dpapi")))
            throw new InvalidOperationException("Approved live email configuration is missing.");
        var managed = new CentralEmailManagement(directory, selectedFile);
        var recipients = managed.Recipients;
        builder.Services.AddSingleton(managed);
        builder.Services.AddSingleton(provider => new CentralOtpMailQueue(managed.Transport,
            provider.GetRequiredService<ILogger<CentralOtpMailQueue>>(), recipients.Owner, recipients.User, managed.Record));
        builder.Services.AddHostedService(provider => provider.GetRequiredService<CentralOtpMailQueue>());
        Console.WriteLine("Central administrator OTP transport: approved live SMTP configuration loaded.");
        return recipients;
    }


    private sealed class SelectedLiveDelivery((string Owner, string? User) recipients, CentralOtpMailQueue live,
        LocalMailbox local) : IPlatformCodeDelivery, IOtpDelivery, IRecoveryDelivery
    {
        public Task<PlatformCodeDelivery> DeliverPlatformCodeAsync(
            string address, string code, DateTime expiresAt, CancellationToken ct) =>
            live.DeliverPlatformCodeAsync(address, code, expiresAt, ct);
        public void Queue(string address, string code, DateTime expiresAt) =>
            (AllowsUserMail(address) ? (IOtpDelivery)live : local).Queue(address, code, expiresAt);
        public void QueueRecovery(string address, string code, DateTime expiresAt) =>
            (AllowsUserMail(address) ? (IRecoveryDelivery)live : local).QueueRecovery(address, code, expiresAt);
        private bool AllowsUserMail(string address) => address == recipients.Owner || address == recipients.User;
    }

    [SupportedOSPlatform("windows")]
    private static string ReadProtected(string path) => Unprotect(File.ReadAllText(path).Trim());

    [SupportedOSPlatform("windows")]
    private static string Unprotect(string value)
    {
        var bytes = ProtectedData.Unprotect(Convert.FromHexString(value), null,
            DataProtectionScope.CurrentUser);
        try { return Encoding.Unicode.GetString(bytes); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    [SupportedOSPlatform("windows")]
    private sealed class LocalMailbox(string directory, ILogger<LocalMailbox> logger) : IOtpDelivery, IRecoveryDelivery, IPlatformEnrollmentDelivery, IPlatformCodeDelivery
    {
        public void Queue(string address, string code, DateTime expiresAt) => Deliver("Verification", address, code, expiresAt);
        public void QueueRecovery(string address, string code, DateTime expiresAt) => Deliver("Recovery", address, code, expiresAt);
        public void QueueEnrollment(string address, string code, DateTime expiresAt) =>
            Deliver("PlatformEnrollment", address, code, expiresAt);

        public Task<PlatformCodeDelivery> DeliverPlatformCodeAsync(
            string address, string code, DateTime expiresAt, CancellationToken ct) =>
            Task.FromResult(Deliver("PlatformCode", address, code, expiresAt)
                ? PlatformCodeDelivery.LocalMailbox : PlatformCodeDelivery.Failed);

        private bool Deliver(string kind, string address, string code, DateTime expiresAt)
        {
            byte[] data = JsonSerializer.SerializeToUtf8Bytes(new { kind, address, code, expiresAt });
            try
            {
                var mailbox = Path.Combine(directory, "Mailbox");
                Directory.CreateDirectory(mailbox);
                foreach (var message in Directory.EnumerateFiles(mailbox, "*.dpapi"))
                    if (File.GetLastWriteTimeUtc(message) < DateTime.UtcNow.AddHours(-1)) File.Delete(message);
                var encrypted = ProtectedData.Protect(data, null, DataProtectionScope.CurrentUser);
                File.WriteAllBytes(Path.Combine(mailbox, Guid.NewGuid().ToString("N") + ".dpapi"), encrypted);
                return true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException)
            {
                logger.LogWarning("The encrypted local central mailbox could not save a message.");
                return false;
            }
            finally { CryptographicOperations.ZeroMemory(data); }
        }
    }
}
