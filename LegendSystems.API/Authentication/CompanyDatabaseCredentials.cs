using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using MySqlConnector;

namespace LegendSystems.API.Authentication;

// Local development: credentials are bound to the exact approved endpoint and Windows user.
internal static class CompanyDatabaseCredentials
{
    private const string Prefix = "local-company-";
    private static string DirectoryPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "LegendSystems", "CentralAuth-Testing", "company-credentials");
    private sealed record Secret(string Server, int Port, string Database, string Username, string Password);

    private sealed record MigrationSecret(ulong CompanyId, string Server, int Port, string Database, string Username, string Password);

    internal static MySqlConnectionStringBuilder ResolveMigrationConnection(AssignmentCompany company)
    {
        if (!OperatingSystem.IsWindows())
            throw new CompanyMigrationCredentialException("Protected company migration credentials require Windows.");

        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LegendSystems", "CompanyMigrationCredentials", FormattableString.Invariant($"{company.Id}.dpapi"));
        byte[] bytes;
        try
        {
            bytes = ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException)
        {
            throw new CompanyMigrationCredentialException("Protected company migration credential is missing or unreadable.");
        }

        try
        {
            return ReadMigrationCredential(company, bytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    internal static MySqlConnectionStringBuilder ReadMigrationCredential(AssignmentCompany company, ReadOnlySpan<byte> bytes)
    {
        MigrationSecret? secret;
        try
        {
            secret = JsonSerializer.Deserialize<MigrationSecret>(bytes);
        }
        catch (JsonException)
        {
            throw new CompanyMigrationCredentialException("Protected company migration credential is malformed.");
        }

        if (secret is null || company.Id == 0 || secret.CompanyId != company.Id || string.IsNullOrWhiteSpace(company.Username) ||
            !string.Equals(secret.Server, company.Server, StringComparison.OrdinalIgnoreCase) ||
            secret.Port != company.Port || secret.Database != company.Database ||
            Uri.CheckHostName(company.Server) == UriHostNameType.Unknown || company.Port is < 1 or > 65535 ||
            !Regex.IsMatch(secret.Username ?? "", @"\A[A-Za-z0-9_]{1,32}\z") ||
            secret.Username.Equals(company.Username, StringComparison.OrdinalIgnoreCase) ||
            secret.Username.Equals("root", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrEmpty(secret.Password))
            throw new CompanyMigrationCredentialException("Protected migration credential must match the assigned endpoint and use a separate account.");

        return new MySqlConnectionStringBuilder
        {
            Server = company.Server,
            Port = (uint)company.Port,
            Database = company.Database,
            UserID = secret.Username,
            Password = secret.Password,
            AllowLoadLocalInfile = false,
            SslMode = company.Server is "localhost" or "127.0.0.1" or "::1" ? MySqlSslMode.Preferred : MySqlSslMode.VerifyFull,
            ConnectionProtocol = MySqlConnectionProtocol.Sockets
        };
    }

    internal static async Task ConfigureMigrationAsync(AssignmentCompany company, string username, string password, bool save, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) throw new CompanyMigrationCredentialException("Windows is required.");
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new MigrationSecret(company.Id, company.Server, company.Port, company.Database, username, password));
        try
        {
            var options = ReadMigrationCredential(company, bytes);
            options.ConnectionTimeout = 5;
            options.DefaultCommandTimeout = 5;
            await using var db = new MySqlConnection(options.ConnectionString);
            await db.OpenAsync(ct);
            await using var command = new MySqlCommand("SELECT 1", db);
            await command.ExecuteScalarAsync(ct);
            if (!save) return;
            var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LegendSystems", "CompanyMigrationCredentials");
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, FormattableString.Invariant($"{company.Id}.dpapi"));
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(temporary, ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser));
                File.Move(temporary, path, true);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    internal static CompanyConnectionProbe? CreateProbe(CompanyRegistryInput target)
    {
        if (Uri.CheckHostName(target.Server ?? "") == UriHostNameType.Unknown || target.Port is < 1 or > 65535 ||
            string.IsNullOrWhiteSpace(target.Username) || target.Username.Length > 32 || target.Username.Any(char.IsControl) ||
            !Regex.IsMatch(target.Database ?? "", @"\A[A-Za-z0-9_]{1,64}\z") ||
            string.IsNullOrEmpty(target.Password)) return null;
        return new CompanyConnectionProbe(new MySqlConnectionStringBuilder
        {
            Server = target.Server,
            Port = (uint)target.Port,
            Database = target.Database!,
            UserID = target.Username!,
            Password = target.Password,
            AllowLoadLocalInfile = false,
            SslMode = target.Server is "localhost" or "127.0.0.1" or "::1" ? MySqlSslMode.Preferred : MySqlSslMode.VerifyFull,
            ConnectionProtocol = MySqlConnectionProtocol.Sockets
        }, allowSchemaOwner: true, acceptExistingAccount: true);
    }

    internal static string Save(CompanyRegistryInput target)
    {
        var reference = Prefix + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(DirectoryPath);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new Secret(target.Server!, target.Port,
            target.Database!, target.Username!, target.Password!));
        try
        {
            var encrypted = ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser);
            using var stream = new FileStream(Path.Combine(DirectoryPath, reference + ".dpapi"), FileMode.CreateNew);
            stream.Write(encrypted);
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
        return reference;
    }

    internal static CompanyConnectionProbe? Load(CompanyRegistryInput target, string? reference)
    {
        if (!Regex.IsMatch(reference ?? "", @"\Alocal-company-[a-f0-9]{32}\z")) return null;
        try
        {
            var bytes = ProtectedData.Unprotect(File.ReadAllBytes(Path.Combine(DirectoryPath, reference + ".dpapi")),
                null, DataProtectionScope.CurrentUser);
            try
            {
                var secret = JsonSerializer.Deserialize<Secret>(bytes);
                if (secret is null || secret.Server != target.Server || secret.Port != target.Port ||
                    secret.Database != target.Database || secret.Username != target.Username) return null;
                return CreateProbe(target with { Password = secret.Password });
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException or JsonException)
        { return null; }
    }
}

internal sealed class CompanyMigrationCredentialException(string message) : InvalidOperationException(message);
