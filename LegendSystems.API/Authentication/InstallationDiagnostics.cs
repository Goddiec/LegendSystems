using System.Text;
using MySqlConnector;

namespace LegendSystems.API.Authentication;

internal static class InstallationDiagnostics
{
    internal const string CheckArgument = "--check-production-config";
    private const string ConnectionKey = "ConnectionStrings:DefaultConnection";

    internal static string ConnectionSource(IConfiguration configuration) => Source(configuration, ConnectionKey);

    internal static string Source(IConfiguration configuration, string key)
    {
        var provider = (configuration as IConfigurationRoot)?.Providers.Reverse()
            .FirstOrDefault(candidate => candidate.TryGet(key, out _));
        return provider is FileConfigurationProvider file
            ? Path.GetFileName(file.Source.Path) ?? provider.GetType().Name
            : provider?.GetType().Name ?? "Not configured";
    }

    internal static void LogDatabaseFailure(ILogger logger, IConfiguration configuration, MySqlException error)
    {
        try
        {
            var target = CentralAuthStore.ReadInstallationConnection(configuration);
            logger.LogError(
                "Central MySQL connection failed. Source {Source}; server {Server}; port {Port}; schema {Schema}; account {Account}; TLS {Tls}; MySQL number {Number}; diagnostic {Diagnostic}.",
                ConnectionSource(configuration), target.Server, target.Port, CentralAuthStore.DatabaseName,
                target.UserID, target.SslMode, error.Number, Explain(error.Number));
        }
        catch (CentralAuthSetupException)
        {
            logger.LogError("Central MySQL connection configuration is invalid. Source {Source}; MySQL number {Number}.",
                ConnectionSource(configuration), error.Number);
        }
    }

    internal static async Task<int> CheckProductionAsync(WebApplicationBuilder builder)
    {
        var config = builder.Configuration;
        if (!builder.Environment.IsProduction())
            return Fail("Select the Production environment before running this check.");

        static bool Provided(string? value) =>
            !string.IsNullOrWhiteSpace(value) && !value.Contains("REPLACE_", StringComparison.Ordinal);

        var key = config["Jwt:Key"];
        var crypto = config["Security:CryptoKey"];
        if (!Provided(key) || Encoding.UTF8.GetByteCount(key!) < 32 ||
            !Provided(crypto) || Encoding.UTF8.GetByteCount(crypto!) is not (16 or 24 or 32) ||
            !Provided(config["Jwt:Issuer"]) || !Provided(config["Jwt:Audience"]))
            return Fail("Configure Jwt:Key, Jwt:Issuer, Jwt:Audience and a valid Security:CryptoKey.");

        if (!config.GetValue<bool>("CentralSessions:Enabled") ||
            config.GetValue<bool>("CentralAuth:UseLocalCredentials") ||
            config.GetValue<bool>("Migrations:AutoApply"))
            return Fail("Enable central sessions, disable local credentials and keep automatic company migrations disabled.");

        static string[] Origins(IConfiguration config, string section) => config.GetSection(section).GetChildren()
            .Select(item => item.Value?.Trim())
            .Where(value => value is not null && Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
                uri.Scheme == Uri.UriSchemeHttps && string.IsNullOrEmpty(uri.UserInfo) &&
                string.Equals(value, uri.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase))
            .OfType<string>().ToArray();

        var central = Origins(config, "CentralSessions:AllowedOrigins");
        var cors = Origins(config, "Cors:AllowedOrigins");
        if (central.Length == 0 || central.Except(cors, StringComparer.OrdinalIgnoreCase).Any())
            return Fail("Supply matching HTTPS frontend origins for CentralSessions and Cors.");

        try
        {
            var target = CentralAuthStore.ReadInstallationConnection(config);
            if (!Provided(target.Password) || !Provided(target.UserID) || !Provided(target.Server))
                return Fail("Set the real installation account and endpoint in DefaultConnection.");
            Console.WriteLine($"DefaultConnection provider: {ConnectionSource(config)}. Server: {target.Server}:{target.Port}. Schema: {CentralAuthStore.DatabaseName}. Account: {target.UserID}. TLS: {target.SslMode}. Central sessions: enabled.");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await using var connection = CentralAuthStore.FromConfiguration(config).CreateConnection();
            await connection.OpenAsync(timeout.Token);
            await using var command = new MySqlCommand("SELECT 1 FROM tblusers LIMIT 1", connection);
            await command.ExecuteScalarAsync(timeout.Token);
            Console.WriteLine("MySQL authentication succeeded and the central user table is readable.");
            return 0;
        }
        catch (MySqlException error) { return Fail($"MySQL number {error.Number}. {Explain(error.Number)}"); }
        catch (CentralAuthSetupException error) { return Fail(error.Message); }
        catch (OperationCanceledException) { return Fail("The MySQL readiness check timed out."); }
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine(message);
        return 1;
    }

    private static string Explain(int number) => number switch
    {
        1045 => "MySQL rejected the account. Verify the effective password and the MySQL user/host match for this IIS server.",
        1044 or 1142 => "MySQL denied access to the required schema or table.",
        1049 or 1146 => "The expected central schema or table is missing.",
        _ => "Check MySQL endpoint availability, certificate trust and server logs."
    };
}
