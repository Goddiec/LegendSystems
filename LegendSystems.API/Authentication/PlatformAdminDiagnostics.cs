using System.Reflection;
using System.Security.Cryptography;
using LegendSystems.API.Database;
using MySqlConnector;

namespace LegendSystems.API.Authentication;

internal static class PlatformAdminDiagnostics
{
    internal const string Argument = "--check-platform-admin-config";
    internal static string BuildVersion => typeof(PlatformAdminDiagnostics).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";

    internal static async Task<int> RunAsync(WebApplicationBuilder builder)
    {
        var configuration = builder.Configuration;
        Console.WriteLine($"API build: {BuildVersion}");
        Console.WriteLine($"Assembly: {typeof(PlatformAdminDiagnostics).Assembly.Location}");
        Console.WriteLine($"Content root: {builder.Environment.ContentRootPath}");
        Console.WriteLine("These are this process's effective settings. A shell does not inherit IIS-only overrides.");
        var settings = PlatformProductionSetup.Evaluate(builder, (name, passed, hint) =>
        {
            var source = InstallationDiagnostics.Source(configuration, name);
            Console.WriteLine($"{(passed ? "PASS" : "FAIL")} {name} [{source}]. {hint}");
        });
        if (settings is { } effective)
        {
            CryptographicOperations.ZeroMemory(effective.Key);
            if (effective.EmailOtpKey is { } emailKey) CryptographicOperations.ZeroMemory(emailKey);
        }
        Status(settings.HasValue, "Production platform registration prerequisites");
        Console.WriteLine("Installation SMTP remains available without DPAPI. The optional Windows SMTP editor uses DPAPI. The owner bootstrap remains separate.");
        Console.WriteLine("Installation SMTP configuration was validated without authenticating to the relay or sending an email.");
        const string smtpManagement = "PlatformAdministration:SmtpManagement:";
        if (bool.TryParse(configuration[smtpManagement + "Enabled"], out var smtpEditing) && smtpEditing)
        {
            var directory = configuration[smtpManagement + "Directory"];
            var ready = OperatingSystem.IsWindows() && !string.IsNullOrWhiteSpace(directory) &&
                Path.IsPathFullyQualified(directory) && Directory.Exists(directory) &&
                System.Net.Mail.MailAddress.TryCreate(configuration[smtpManagement + "OwnerEmail"], out _);
            Status(ready, "SMTP editor settings. Check Windows, the existing absolute protected directory and registered owner email.");
            Console.WriteLine("SMTP editor checks do not prove IIS profile access, DPAPI recovery or relay delivery.");
        }
        else Console.WriteLine("DISABLED SMTP editor. Installation SMTP settings remain active.");

        bool connected = false, tablesPresent = false, ownerReady = false, checksums = false;
        bool licenceReadable = false, packagesReadable = false, modulesReadable = false, queueReadable = false;
        var licensingEnabled = CompanyLicensingPolicy.Enabled(configuration);
        var provisioningEnabled = ProductionCompanyProvisioning.Enabled(configuration);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = timeout.Token;
        try
        {
            await using var connection = CentralAuthStore.FromConfiguration(configuration).CreateConnection();
            await connection.OpenAsync(ct);
            connected = true;
            async Task<bool> ReadableAsync(string sql)
            {
                try
                {
                    await using var probe = new MySqlCommand(sql, connection);
                    await probe.ExecuteScalarAsync(ct);
                    return true;
                }
                catch (MySqlException) { return false; }
            }
            if (licensingEnabled)
            {
                licenceReadable = await ReadableAsync("SELECT 1 FROM tblcompanylicences LIMIT 1");
                packagesReadable = await ReadableAsync("SELECT 1 FROM tblsubscriptionpackages LIMIT 1");
                modulesReadable = await ReadableAsync("SELECT 1 FROM tblmodules LIMIT 1");
            }
            if (provisioningEnabled)
                queueReadable = await ReadableAsync("SELECT 1 FROM tblcompanyprovisioning LIMIT 1");
            await using var tables = new MySqlCommand("""
                SELECT COUNT(*) FROM information_schema.tables WHERE table_schema=DATABASE()
                AND table_name IN ('tblplatformmfa','tblplatformrecovery','tblplatformemailmfa',
                    'tblroles','tbluserroles','tblusersessions','tblusers','tblsystemsettings',
                    'tblauthenticationaudit','tblcentral_schema_migrations')
                """, connection);
            tablesPresent = Convert.ToInt32(await tables.ExecuteScalarAsync(ct)) == 10;
            if (tablesPresent)
            {
                await using var owner = new MySqlCommand("""
                    SELECT EXISTS(
                        SELECT 1 FROM tblusers u JOIN tbluserroles ur ON ur.user_id=u.id
                        JOIN tblroles r ON r.id=ur.role_id AND r.name='PlatformOwner'
                        LEFT JOIN tblplatformmfa m ON m.user_id=u.id
                        WHERE u.account_status='Active' AND u.email_verified AND u.approved_at<=UTC_TIMESTAMP(6)
                        AND (u.locked_until IS NULL OR u.locked_until<=UTC_TIMESTAMP(6))
                        AND (m.locked_until IS NULL OR m.locked_until<=UTC_TIMESTAMP(6)))
                    """, connection);
                ownerReady = Convert.ToInt32(await owner.ExecuteScalarAsync(ct)) == 1;
            }
        }
        catch (MySqlException error) { Console.WriteLine($"FAIL MySQL probe returned error {error.Number}."); }
        catch (CentralAuthSetupException error) { Console.WriteLine($"FAIL {error.Message}"); }
        catch (OperationCanceledException) { Console.WriteLine("FAIL MySQL probe timed out."); }

        if (connected && tablesPresent)
        {
            try
            {
                await CentralAuthMigrationService.VerifyAsync(configuration);
                checksums = true;
            }
            catch (MySqlException error) { Console.WriteLine($"FAIL Checksum probe returned MySQL error {error.Number}."); }
            catch (InvalidOperationException error) { Console.WriteLine($"FAIL {error.Message}"); }
            catch (OperationCanceledException) { Console.WriteLine("FAIL Checksum probe timed out."); }
        }

        Status(connected, "MySQL authentication and connection to backoffice_auth with the configured TLS policy");
        Status(tablesPresent, "Required central and platform tables");
        Status(ownerReady, "An active, verified, approved and unlocked platform owner");
        Status(checksums, "Central schema V013 and V009–V013 migration checksums");
        Feature(licensingEnabled, licenceReadable, "Company licensing",
            "CompanyLicensing:Enabled", "verify SELECT access and central V010.");
        Feature(licensingEnabled, packagesReadable, "Subscription management",
            "CompanyLicensing:Enabled", "verify SELECT access and central V011.");
        Feature(licensingEnabled, modulesReadable, "Module management",
            "CompanyLicensing:Enabled", "verify SELECT access and central V012.");
        Feature(provisioningEnabled, settings.HasValue && queueReadable && checksums,
            "Configured-account provisioning queue", ProductionCompanyProvisioning.EnabledKey,
            "verify Production Works Admin registration, central migration checksums and queue SELECT access.");
        Console.WriteLine(provisioningEnabled
            ? "FAIL Company creation readiness is unverified by a read-only check. Validate required schema DDL grants on a disposable target before enabling creation."
            : "DISABLED Company creation. Enable CompanyProvisioning:Enabled only after verifying scoped grants.");
        return settings.HasValue && connected && tablesPresent && ownerReady && checksums &&
            (!licensingEnabled || licenceReadable && packagesReadable && modulesReadable) &&
            (!provisioningEnabled || queueReadable) ? 0 : 1;
    }

    private static void Feature(bool enabled, bool passed, string feature, string key, string hint) =>
        Console.WriteLine(!enabled ? $"DISABLED {feature}. Set {key} only after reviewing deployment requirements."
            : passed ? $"PASS {feature} read access." : $"FAIL {feature}: {hint}");

    private static void Status(bool passed, string check) =>
        Console.WriteLine($"{(passed ? "PASS" : "FAIL")} {check}.");
}
