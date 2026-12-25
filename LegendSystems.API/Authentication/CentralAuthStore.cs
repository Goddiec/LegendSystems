using MySqlConnector;

namespace LegendSystems.API.Authentication;

internal sealed class CentralAuthSetupException(string message) : InvalidOperationException(message);

internal sealed class CentralAuthStore(Func<string?> readConnection, bool useConfiguredAccount = false)
{
    internal const string DatabaseName = "backoffice_auth";

    internal static bool UsesDefaultConnection(IConfiguration configuration) =>
        !string.IsNullOrWhiteSpace(configuration.GetConnectionString("DefaultConnection"));

    internal static CentralAuthStore FromConfiguration(IConfiguration configuration) =>
        new(() => new MySqlConnectionStringBuilder(ReadInstallationConnection(configuration).ConnectionString)
        {
            Database = DatabaseName
        }.ConnectionString, useConfiguredAccount: true);

    internal static MySqlConnectionStringBuilder ReadInstallationConnection(IConfiguration configuration)
    {
        var raw = configuration.GetConnectionString("DefaultConnection");
        if (string.IsNullOrWhiteSpace(raw))
            throw new CentralAuthSetupException("ConnectionStrings:DefaultConnection is required.");

        MySqlConnectionStringBuilder options;
        try { options = new MySqlConnectionStringBuilder(raw); }
        catch (ArgumentException) { throw new CentralAuthSetupException("DefaultConnection is invalid."); }

        options.Server = MySqlEndpoint.CanonicalHost(options.Server) ?? "";
        if (Uri.CheckHostName(options.Server) == UriHostNameType.Unknown ||
            options.Port is 0 or > 65535 || string.IsNullOrWhiteSpace(options.UserID))
            throw new CentralAuthSetupException("DefaultConnection requires one MySQL server, port and account.");
        if (options.Server is not ("127.0.0.1" or "::1") && options.SslMode != MySqlSslMode.VerifyFull)
            throw new CentralAuthSetupException("Remote DefaultConnection requires SslMode=VerifyFull.");

        options.ConnectionProtocol = MySqlConnectionProtocol.Sockets;
        options.AllowLoadLocalInfile = false;
        return options;
    }

    public MySqlConnection CreateConnection(bool bootstrap = false)
    {
        var connection = readConnection();
        if (string.IsNullOrWhiteSpace(connection))
            throw new CentralAuthSetupException("The central database connection has not been configured.");

        MySqlConnectionStringBuilder settings;
        try
        {
            settings = new MySqlConnectionStringBuilder(connection);
        }
        catch (ArgumentException)
        {
            throw new CentralAuthSetupException("The central database connection settings are invalid.");
        }

        if (settings.Database != DatabaseName || string.IsNullOrWhiteSpace(settings.UserID) ||
            (!useConfiguredAccount && (settings.UserID.Equals("root", StringComparison.OrdinalIgnoreCase) ||
                string.IsNullOrEmpty(settings.Password))))
            throw new CentralAuthSetupException("CentralAuthConnection requires a dedicated credential and the backoffice_auth schema.");

        bool loopback = settings.Server is "localhost" or "127.0.0.1" or "::1";
        if ((bootstrap && !loopback) || (!loopback && settings.SslMode != MySqlSslMode.VerifyFull))
            throw new CentralAuthSetupException("Bootstrap requires loopback. Remote central authentication requires verified TLS.");

        if (settings.Server == "localhost")
            settings.Server = "127.0.0.1";
        settings.ConnectionProtocol = MySqlConnectionProtocol.Sockets;
        settings.AllowLoadLocalInfile = false;
        return new MySqlConnection(settings.ConnectionString);
    }

    public async Task BootstrapOwnerAsync(string firstName, string lastName, string email, string passwordHash,
        CancellationToken cancellationToken = default)
    {
        if (!System.Net.Mail.MailAddress.TryCreate(email, out var parsed) ||
            parsed.Address != email || email.Length > 254 || firstName.Length is < 1 or > 100 ||
            lastName.Length is < 1 or > 100)
            throw new CentralAuthSetupException("Supply a valid email address and first and last names.");

        var normalized = email.Normalize().ToUpperInvariant();
        if (normalized.Length > 254)
            throw new CentralAuthSetupException("The normalized email address is too long.");

        await using var connection = CreateConnection(bootstrap: true);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        await using var state = new MySqlCommand("""
            SELECT setting_value FROM tblsystemsettings
            WHERE setting_key = 'platform_owner_provisioned' FOR UPDATE
            """, connection, transaction);
        var bootstrap = await state.ExecuteScalarAsync(cancellationToken);
        if (bootstrap is not "0")
            throw new CentralAuthSetupException(bootstrap is "1"
                ? "Owner bootstrap is unavailable. The one-time owner setup has already been completed."
                : "Owner bootstrap is unavailable. The bootstrap marker is missing or invalid. Verify the approved central migrations.");

        await using var role = new MySqlCommand("""
            SELECT id FROM tblroles WHERE name = 'PlatformOwner'
            """, connection, transaction);
        var roleId = await role.ExecuteScalarAsync(cancellationToken)
            ?? throw new CentralAuthSetupException("The PlatformOwner role is missing. Verify the approved central migrations.");

        await using var existing = new MySqlCommand("""
            SELECT 1 FROM tbluserroles WHERE role_id = @role LIMIT 1
            """, connection, transaction);
        existing.Parameters.AddWithValue("@role", roleId);
        if (await existing.ExecuteScalarAsync(cancellationToken) is not null)
            throw new CentralAuthSetupException("A platform owner already exists. Bootstrap never replaces an existing owner.");

        await using var insert = new MySqlCommand("""
            INSERT INTO tblusers
                (first_name, last_name, email, normalized_email, password_hash, email_verified,
                 account_status, approved_at, mfa_required)
            VALUES (@first, @last, @email, @normalized, @hash, TRUE, 'Active', UTC_TIMESTAMP(6), TRUE)
            """, connection, transaction);
        insert.Parameters.AddWithValue("@first", firstName);
        insert.Parameters.AddWithValue("@last", lastName);
        insert.Parameters.AddWithValue("@email", email);
        insert.Parameters.AddWithValue("@normalized", normalized);
        insert.Parameters.AddWithValue("@hash", passwordHash);
        await insert.ExecuteNonQueryAsync(cancellationToken);

        await using var assign = new MySqlCommand("""
            INSERT INTO tbluserroles (user_id, role_id) VALUES (@user, @role)
            """, connection, transaction);
        assign.Parameters.AddWithValue("@user", insert.LastInsertedId);
        assign.Parameters.AddWithValue("@role", roleId);
        await assign.ExecuteNonQueryAsync(cancellationToken);

        await using var audit = new MySqlCommand("""
            INSERT INTO tblauthenticationaudit (subject_user_id, event_type)
            VALUES (@user, 'PlatformOwnerBootstrapped')
            """, connection, transaction);
        audit.Parameters.AddWithValue("@user", insert.LastInsertedId);
        await audit.ExecuteNonQueryAsync(cancellationToken);

        await using var consumed = new MySqlCommand("""
            UPDATE tblsystemsettings SET setting_value = '1'
            WHERE setting_key = 'platform_owner_provisioned'
            """, connection, transaction);
        await consumed.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }
}
