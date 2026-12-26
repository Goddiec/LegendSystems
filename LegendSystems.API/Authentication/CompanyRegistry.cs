using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using MySqlConnector;

namespace LegendSystems.API.Authentication;

public sealed record CompanyRegistryInput(string? Code, string? Name, string? TradingName, string? RegistrationNumber,
    string? TaxNumber, string? ContactEmail, string? ContactTelephone, string? PhysicalAddress, string? Server,
    int Port, string? Database, string? Username, string? Password)
{
    public override string ToString() => nameof(CompanyRegistryInput);
}

public sealed record CompanyProvisionRequest(CompanyRegistryInput Company, string Country, string Currency,
    DateOnly FinancialStart, int PeriodCount, int CurrentPeriod, string? AdministratorEmail, string? Logo, string? ProvisioningUsername = null, string? ProvisioningPassword = null,
    InitialErpAdministrator? Administrator = null)
{
    public override string ToString() => nameof(CompanyProvisionRequest);
}

internal sealed class CompanyRegistry(CentralAuthStore store, CompanyConnectionProbe probe, TimeProvider clock, CompanyConnectionProbe? provisioned = null)
{
    private const int PageSize = 20;
    internal const string CredentialReference = "local-approved-company";
    internal const string ProvisionedCredential = "local-provisioned-company";

    private CompanyConnectionProbe GetProbe(CompanyRegistryInput candidate) =>
        provisioned?.Targets(candidate.Database) == true ? provisioned : probe;

    private string Reference(CompanyRegistryInput candidate) =>
        provisioned?.Targets(candidate.Database) == true ? ProvisionedCredential : CredentialReference;

    private CompanyConnectionProbe? Resolve(CompanyRegistryInput target, string? reference)
    {
        if (probe.UsesPrimaryAccount) return probe;
        if (reference == Reference(target)) return GetProbe(target);
        if (provisioned?.Targets(target.Database) == true) return null;
        return CompanyDatabaseCredentials.Load(target, reference);
    }

    private CompanyConnectionProbe? CandidateProbe(CompanyRegistryInput target, CompanyItem? existing)
    {
        if (probe.UsesPrimaryAccount) return probe;
        if (provisioned?.Targets(target.Database) == true) return GetProbe(target);
        if (!MySqlEndpoint.SameHost(target.Server, probe.Server) || target.Port != probe.Port) return null;
        if (string.IsNullOrEmpty(target.Password))
        {
            if (existing is not null && existing.Server == target.Server && existing.Port == target.Port &&
                existing.Database == target.Database && existing.Username == target.Username)
                return Resolve(target, existing.Reference);
            return GetProbe(target);
        }
        return CompanyDatabaseCredentials.CreateProbe(target);
    }

    internal async Task<long?> CountStoresAsync(ulong id, CancellationToken ct)
    {
        var company = await GetAsync(id, ct);
        if (company is null) return null;
        var target = company.Connection();
        await using var db = await (Resolve(target, company.Reference)?.OpenOperationalAsync(target, ct, false)
            ?? Task.FromResult<MySqlConnection?>(null));
        if (db is null) return null;
        await using var count = new MySqlCommand("SELECT COUNT(*) FROM tblmultistore", db);
        return Convert.ToInt64(await count.ExecuteScalarAsync(ct));
    }

    internal bool UsesPrimaryAccount => probe.UsesPrimaryAccount;

    internal bool AllowsConfiguredTarget(string? server, int port, string? database) =>
        UsesPrimaryAccount && probe.AllowsEndpoint(server, port, database);

    internal Task<string> TestConfiguredTargetAsync(CompanyRegistryInput target, CancellationToken ct) =>
        UsesPrimaryAccount ? probe.TestAsync(target, ct) : Task.FromResult("UnapprovedEndpoint");

    internal async Task<bool> IsActiveTargetAsync(AssignmentCompany company, CancellationToken ct)
    {
        var current = await GetAsync(company.Id, ct);
        return current is { Status: "Active" } && company.Database == current.Database &&
            company.Port == current.Port && MySqlEndpoint.SameHost(company.Server, current.Server) &&
            probe.AllowsEndpoint(current.Server, current.Port, current.Database);
    }

    internal async Task<AssignmentCompany?> FindActiveTargetAsync(string server, int port, string database, CancellationToken ct)
    {
        if (!probe.AllowsEndpoint(server, port, database)) return null;
        await using var db = await OpenAsync(ct);
        await using var command = Command(db, null, $"""
            SELECT {Columns} FROM tblcompanies
            WHERE database_name=@database AND database_port=@port AND status='Active'
            """, ("database", database), ("port", port));
        await using var reader = await command.ExecuteReaderAsync(ct);
        AssignmentCompany? result = null;
        while (await reader.ReadAsync(ct))
        {
            var item = Read(reader);
            if (item.Database != database || !MySqlEndpoint.SameHost(item.Server, server)) continue;
            if (result is not null) return null;
            result = new AssignmentCompany(item.Id, item.Name, item.Status, item.Server, item.Port,
                item.Database, item.Username, item.Reference);
        }
        return result;
    }

    internal async Task<MySqlConnection?> OpenOperationalAsync(AssignmentCompany company, CancellationToken ct, bool forEntityFramework = false)
    {
        if (UsesPrimaryAccount && !await IsActiveTargetAsync(company, ct)) return null;
        var target = new CompanyRegistryInput(null, null, null, null, null, null, null, null,
            company.Server, company.Port, company.Database, company.Username, null);
        var selected = Resolve(target, company.Reference);
        return selected is null ? null : await selected.OpenOperationalAsync(target, ct, forEntityFramework);
    }

    internal async Task<IReadOnlyList<AssignmentErpUser>?> ReadAssignmentUsersAsync(
        string server, int port, string database, string? username, string? reference,
        ulong? id, string search, int page, CancellationToken ct, string? exactUsername = null)
    {
        var target = new CompanyRegistryInput(null, null, null, null, null, null, null, null,
            server, port, database, username, null);
        var selected = Resolve(target, reference);
        return selected is null ? null : await selected.ReadAssignmentUsersAsync(target, id, search, page, ct, exactUsername);
    }

    private const string Columns = """
        id,company_code,company_name,trading_name,registration_number,tax_number,contact_email,contact_telephone,
        physical_address,database_server,database_port,database_name,database_username,status,connection_status,
        last_connection_success_at,created_at,created_by,modified_at,modified_by,(credential_reference IS NOT NULL),credential_reference
        """;

    internal async Task<object> ListAsync(string? search, string? status, int page, CancellationToken ct)
    {
        await using var db = await OpenAsync(ct);
        await using var totals = Command(db, null, """
            SELECT COUNT(*),COUNT(CASE WHEN status='Active' THEN 1 END),COUNT(CASE WHEN status<>'Active' THEN 1 END)
            FROM tblcompanies
            """);
        long total, active, inactive;
        await using (var row = await totals.ExecuteReaderAsync(ct))
        {
            await row.ReadAsync(ct);
            total = row.GetInt64(0); active = row.GetInt64(1); inactive = row.GetInt64(2);
        }

        await using var query = Command(db, null, $"""
            SELECT {Columns} FROM tblcompanies
            WHERE (@search='' OR LOCATE(@search,company_name)>0 OR LOCATE(@search,COALESCE(company_code,''))>0)
              AND (@status='' OR (@status='Active' AND status='Active') OR (@status='Inactive' AND status<>'Active'))
            ORDER BY company_name,id LIMIT {PageSize + 1} OFFSET @offset
            """, ("search", search?.Trim() ?? ""), ("status", status ?? ""), ("offset", (page - 1) * PageSize));
        await using var reader = await query.ExecuteReaderAsync(ct);
        var rows = new List<CompanyItem>();
        while (await reader.ReadAsync(ct)) rows.Add(Read(reader));
        return new { total, active, inactive, connectionDefaults = probe.Defaults, rows = rows.Take(PageSize), hasMore = rows.Count > PageSize };
    }

    internal async Task<CompanyItem?> GetAsync(ulong id, CancellationToken ct)
    {
        await using var db = await OpenAsync(ct);
        return await FindAsync(db, null, id, false, ct);
    }

    internal async Task<string> TestAsync(ulong actor, ulong? id, CompanyRegistryInput? input, CancellationToken ct)
    {
        await using var db = await OpenAsync(ct);

        var item = id is { } companyId ? await FindAsync(db, null, companyId, false, ct) : null;
        if (id is not null && item is null) return "NotFound";
        var candidate = input is not null ? Normalize(input) : item?.Connection();
        if (candidate is null) return "Invalid";
        var selected = CandidateProbe(candidate, item);
        var result = selected is null ? "InvalidCredentials" : await selected.TestAsync(candidate, ct);
        if (result == "Connected" && input is not null)
        {
            var duplicate = await IsDuplicate(db, null, candidate, id, ct);
            if (duplicate != "None") result = duplicate;
        }
        await using var tx = await db.BeginTransactionAsync(ct);
        if (item is not null && input is null)
        {
            await Execute(db, tx, """
                UPDATE tblcompanies SET connection_status=@status,
                    last_connection_success_at=IF(@status='Connected',@now,last_connection_success_at)
                WHERE id=@id AND database_server=@server AND database_port=@port AND database_name=@database
                    AND database_username=@username AND credential_reference=@ref
                """, ct, ("status", result == "Connected" ? "Connected" : "Failed"), ("now", Now),
                ("id", item.Id), ("server", item.Server), ("port", item.Port), ("database", item.Database),
                ("username", item.Username), ("ref", item.Reference));
        }
        await Audit(db, tx, actor, "CompanyConnectionTest", result, ct);
        await tx.CommitAsync(ct);
        return result;
    }

    internal async Task<string> SaveAsync(ulong actor, ulong? id, CompanyRegistryInput input, CancellationToken ct)
    {
        var data = Normalize(input);
        if (data is null) return "Invalid";
        await using var db = await OpenAsync(ct);
        var existing = id is { } companyId ? await FindAsync(db, null, companyId, false, ct) : null;
        if (id.HasValue && existing is null) return "NotFound";
        if (provisioned?.Targets(data.Database) == true && existing?.Database != data.Database)
            return "UnapprovedEndpoint";
        var result = await IsDuplicate(db, null, data, id, ct);
        var selected = CandidateProbe(data, existing);
        if (result == "None") result = selected is null ? "InvalidCredentials" : await selected.TestAsync(data, ct);
        var reference = Reference(data);
        if (result == "Connected" && !probe.UsesPrimaryAccount && provisioned?.Targets(data.Database) != true)
        {
            if (!string.IsNullOrEmpty(data.Password)) reference = CompanyDatabaseCredentials.Save(data);
            else if (existing is not null && existing.Server == data.Server && existing.Port == data.Port &&
                existing.Database == data.Database && existing.Username == data.Username) reference = existing.Reference ?? reference;
        }

        await using var tx = await db.BeginTransactionAsync(ct);
        var action = id.HasValue ? "CompanyUpdated" : "CompanyRegistered";
        if (result == "Connected")
        {
            var sql = id.HasValue ? """
                UPDATE tblcompanies SET company_code=@code,company_name=@name,trading_name=@trading,registration_number=@registration,
                    tax_number=@tax,contact_email=@email,contact_telephone=@telephone,physical_address=@address,database_server=@server,
                    database_port=@port,database_name=@database,database_username=@username,credential_reference=@ref,
                    connection_status='Connected',last_connection_success_at=@now,modified_at=@now,modified_by=@actor WHERE id=@id
                """ : """
                INSERT INTO tblcompanies(company_code,company_name,trading_name,registration_number,tax_number,contact_email,
                    contact_telephone,physical_address,database_server,database_port,database_name,database_username,credential_reference,
                    status,connection_status,last_connection_success_at,created_at,created_by)
                VALUES(@code,@name,@trading,@registration,@tax,@email,@telephone,@address,@server,@port,@database,@username,@ref,
                    'Suspended','Connected',@now,@now,@actor)
                """;
            try
            {
                await Execute(db, tx, sql, ct, ("id", id), ("code", data.Code), ("name", data.Name), ("trading", data.TradingName),
                    ("registration", data.RegistrationNumber), ("tax", data.TaxNumber), ("email", data.ContactEmail),
                    ("telephone", data.ContactTelephone), ("address", data.PhysicalAddress), ("server", data.Server),
                    ("port", data.Port), ("database", data.Database), ("username", data.Username),
                    ("ref", reference), ("now", Now), ("actor", actor));
                result = "Saved";
            }
            catch (MySqlException e) when (e.Number == 1062)
            {
                result = "DuplicateCompany";
            }
        }
        await Audit(db, tx, actor, action, result, ct);
        await tx.CommitAsync(ct);
        return result;
    }

    internal async Task<string> SetActiveAsync(ulong actor, ulong id, bool active, CancellationToken ct)
    {
        await using var db = await OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var item = await FindAsync(db, tx, id, true, ct);
        if (item is null) return "NotFound";
        var selected = Resolve(item.Connection(), item.Reference);
        var result = !active ? "Connected" : selected is null ? "InvalidCredentials" : await selected.TestAsync(item.Connection(), ct);
        if (result == "Connected")
        {
            await Execute(db, tx, """
                UPDATE tblcompanies SET status=@status,modified_at=@now,modified_by=@actor,
                    connection_status=IF(@active,'Connected',connection_status),
                    last_connection_success_at=IF(@active,@now,last_connection_success_at)
                WHERE id=@id
                """, ct, ("status", active ? "Active" : "Suspended"), ("active", active), ("now", Now), ("actor", actor), ("id", id));
            result = "Saved";
        }
        await Audit(db, tx, actor, active ? "CompanyActivated" : "CompanyDeactivated", result, ct);
        await tx.CommitAsync(ct);
        return result;
    }

    internal async Task<ulong> RegisterProvisionedAsync(MySqlConnection db, MySqlTransaction tx, ulong actor,
        CompanyProvisionRequest request, string reference, CancellationToken ct)
    {
        var data = request.Company;
        await using var command = Command(db, tx, """
            INSERT INTO tblcompanies(company_code,company_name,trading_name,registration_number,tax_number,contact_email,
                contact_telephone,physical_address,database_server,database_port,database_name,database_username,credential_reference,
                status,connection_status,last_connection_success_at,created_at,created_by,country_code,currency_code)
            VALUES(@code,@name,@trading,@registration,@tax,@email,@telephone,@address,@server,@port,@database,@username,@reference,
                'Suspended','Connected',@now,@now,@actor,@country,@currency)
            """, ("code", data.Code), ("name", data.Name), ("trading", data.TradingName), ("registration", data.RegistrationNumber),
            ("tax", data.TaxNumber), ("email", data.ContactEmail), ("telephone", data.ContactTelephone), ("address", data.PhysicalAddress),
            ("server", data.Server), ("port", data.Port), ("database", data.Database), ("username", data.Username),
            ("reference", reference), ("now", Now), ("actor", actor), ("country", request.Country), ("currency", request.Currency));
        await command.ExecuteNonQueryAsync(ct);
        return (ulong)command.LastInsertedId;
    }

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    private async Task<MySqlConnection> OpenAsync(CancellationToken ct)
    {
        var db = store.CreateConnection();
        try { await db.OpenAsync(ct); return db; }
        catch { await db.DisposeAsync(); throw; }
    }

    private static async Task<CompanyItem?> FindAsync(MySqlConnection db, MySqlTransaction? tx, ulong id, bool lockRow, CancellationToken ct)
    {
        var clause = lockRow ? " FOR UPDATE" : "";
        await using var command = Command(db, tx, $"SELECT {Columns} FROM tblcompanies WHERE id=@id{clause}", ("id", id));
        await using var row = await command.ExecuteReaderAsync(ct);
        return await row.ReadAsync(ct) ? Read(row) : null;
    }

    private static CompanyItem Read(MySqlDataReader r)
    {
        string? Text(int i) => r.IsDBNull(i) ? null : r.GetString(i);
        DateTime? Date(int i) => r.IsDBNull(i) ? null : r.GetDateTime(i);
        ulong? User(int i) => r.IsDBNull(i) ? null : r.GetUInt64(i);
        return new(r.GetUInt64(0), Text(1), r.GetString(2), Text(3), Text(4), Text(5), Text(6), Text(7), Text(8),
            r.GetString(9), r.GetUInt16(10), r.GetString(11), Text(12), r.GetString(13) == "Active" ? "Active" : "Inactive",
            r.GetString(14), Date(15), r.GetDateTime(16), User(17), Date(18), User(19), r.GetBoolean(20))
        { Reference = Text(21) };
    }

    private static async Task<string> IsDuplicate(MySqlConnection db, MySqlTransaction? tx, CompanyRegistryInput input,
        ulong? id, CancellationToken ct)
    {
        await using var query = Command(db, tx, """
            SELECT CASE WHEN EXISTS(SELECT 1 FROM tblcompanies WHERE id<>@id AND company_code=@code)
                THEN 'DuplicateCode' WHEN EXISTS(SELECT 1 FROM tblcompanies WHERE id<>@id AND database_name=@database
                    AND ((database_server=@server AND database_port=@port) OR database_server=''))
                THEN 'DuplicateDatabase' ELSE 'None' END
            """, ("id", id ?? 0), ("code", input.Code?.Trim().ToUpperInvariant()), ("server", input.Server?.Trim()),
            ("port", input.Port), ("database", input.Database?.Trim()));
        return (string)(await query.ExecuteScalarAsync(ct))!;
    }

    internal static CompanyRegistryInput? Normalize(CompanyRegistryInput input)
    {
        string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        var code = Clean(input.Code)?.ToUpperInvariant();
        var name = Clean(input.Name);
        var email = Clean(input.ContactEmail);
        if (code is null || !Regex.IsMatch(code, @"\A[A-Z0-9][A-Z0-9_-]{0,63}\z") || name is null || name.Length > 200 ||
            input.TradingName?.Length > 200 || input.RegistrationNumber?.Length > 64 || input.TaxNumber?.Length > 64 ||
            input.ContactTelephone?.Length > 40 || input.PhysicalAddress?.Length > 500 ||
            (email is not null && (email.Length > 254 || !MailAddress.TryCreate(email, out var address) || address.Address != email)))
            return null;
        return input with
        {
            Code = code,
            Name = name,
            TradingName = Clean(input.TradingName),
            RegistrationNumber = Clean(input.RegistrationNumber),
            TaxNumber = Clean(input.TaxNumber),
            ContactEmail = email,
            ContactTelephone = Clean(input.ContactTelephone),
            PhysicalAddress = Clean(input.PhysicalAddress),
            Server = Clean(input.Server),
            Database = Clean(input.Database),
            Username = Clean(input.Username)
        };
    }

    private static MySqlCommand Command(MySqlConnection db, MySqlTransaction? tx, string sql,
        params (string Name, object? Value)[] values)
    {
        var command = new MySqlCommand(sql, db, tx);
        foreach (var (name, value) in values) command.Parameters.AddWithValue("@" + name, value);
        return command;
    }

    private static async Task Execute(MySqlConnection db, MySqlTransaction tx, string sql, CancellationToken ct,
        params (string Name, object? Value)[] values)
    {
        await using var command = Command(db, tx, sql, values);
        await command.ExecuteNonQueryAsync(ct);
    }

    private static Task Audit(MySqlConnection db, MySqlTransaction tx, ulong actor, string action, string result, CancellationToken ct) =>
        Execute(db, tx, """
            INSERT INTO tblauthenticationaudit(actor_user_id,event_type,outcome,reason) VALUES(@actor,@action,@outcome,@reason)
            """, ct, ("actor", actor), ("action", action), ("outcome", result is "Saved" or "Connected" ? "Success" : "Denied"),
            ("reason", result));
}

internal sealed record CompanyItem(ulong Id, string? Code, string Name, string? TradingName, string? RegistrationNumber, string? TaxNumber,
    string? ContactEmail, string? ContactTelephone, string? PhysicalAddress, string Server, int Port, string Database, string? Username,
    string Status, string ConnectionStatus, DateTime? LastConnectionSuccessAt, DateTime CreatedAt, ulong? CreatedBy,
    DateTime? ModifiedAt, ulong? ModifiedBy, bool HasCredential)
{
    internal string? Reference { get; init; }
    internal CompanyRegistryInput Connection() => new(Code, Name, null, null, null, null, null, null, Server, Port, Database, Username, null);
}

internal sealed class CompanyConnectionProbe(MySqlConnectionStringBuilder approved, IReadOnlyCollection<string>? additionalDatabases = null, bool allowSchemaOwner = false, bool acceptExistingAccount = false, bool usesPrimaryAccount = false)
{
    internal async Task<MySqlConnection?> OpenOperationalAsync(CompanyRegistryInput target, CancellationToken ct, bool forEntityFramework)
    {
        var result = await TestAsync(target, ct);
        if (result != "Connected")
        {
            System.Diagnostics.Trace.TraceWarning("Company database {0}: {1}", target.Database, result);
            return null;
        }
        var options = new MySqlConnectionStringBuilder(approved.ConnectionString)
        {
            Database = target.Database!,
            ConnectionTimeout = 4,
            DefaultCommandTimeout = 5,
            AllowLoadLocalInfile = false
        };
        if (forEntityFramework)
        {
            options.AllowUserVariables = true;
            options.UseAffectedRows = false;
        }
        var db = new MySqlConnection(options.ConnectionString);
        try { await db.OpenAsync(ct); return db; }
        catch { await db.DisposeAsync(); throw; }
    }
    internal async Task<IReadOnlyList<AssignmentErpUser>?> ReadAssignmentUsersAsync(
        CompanyRegistryInput target, ulong? id, string search, int page, CancellationToken ct, string? exactUsername = null)
    {
        var result = await TestAsync(target, ct);
        if (result != "Connected")
        {
            System.Diagnostics.Trace.TraceWarning("Company database {0}: {1}", target.Database, result);
            return null;
        }
        await using var db = new MySqlConnection(new MySqlConnectionStringBuilder(approved.ConnectionString)
        { Database = target.Database!, ConnectionTimeout = 4, DefaultCommandTimeout = 5, AllowLoadLocalInfile = false }.ConnectionString);
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, true, ct);
        await using var command = new MySqlCommand("""
            SELECT u.idx,TRIM(u.username),COALESCE(u.description,''),u.group_id,g.name,
                   (COALESCE(u.blocked,1)=0 AND g.name IS NOT NULL)
            FROM tblusers u INNER JOIN (
                SELECT CAST(code AS UNSIGNED) AS role_code,MAX(TRIM(name)) AS name
                FROM tblusergroups WHERE code REGEXP '^[0-9]+$'
                GROUP BY CAST(code AS UNSIGNED)
                HAVING COUNT(*)=1 AND NULLIF(TRIM(MAX(name)), '') IS NOT NULL
            ) g ON g.role_code=u.group_id
            WHERE u.idx>0 AND NULLIF(TRIM(u.username), '') IS NOT NULL
              AND u.blocked=0
              AND (@exactUsername IS NOT NULL OR @id IS NULL OR u.idx=@id)
              AND (@exactUsername IS NULL OR TRIM(u.username)=@exactUsername)
              AND NOT EXISTS (
                  SELECT 1 FROM tblusers other
                  WHERE other.idx<>u.idx AND TRIM(other.username)=TRIM(u.username)
              )
              AND (@search='' OR LOCATE(@search,u.username)>0 OR LOCATE(@search,u.description)>0)
            ORDER BY u.username,u.idx LIMIT 31 OFFSET @offset
            """, db, tx);
        command.Parameters.AddWithValue("@id", id);
        command.Parameters.AddWithValue("@exactUsername", exactUsername?.Trim());
        command.Parameters.AddWithValue("@search", search);
        command.Parameters.AddWithValue("@offset", (page - 1) * 30);
        var users = new List<AssignmentErpUser>();
        await using (var rows = await command.ExecuteReaderAsync(ct))
            while (await rows.ReadAsync(ct))
                users.Add(new(Convert.ToUInt64(rows.GetValue(0)), rows.GetString(1), rows.GetString(2),
                    rows.IsDBNull(3) ? null : Convert.ToString(rows.GetValue(3)), rows.IsDBNull(4) ? null : rows.GetString(4), rows.GetBoolean(5)));
        await tx.CommitAsync(ct);
        return users;
    }
    internal bool Targets(string? database) => database == approved.Database ||
        (database is not null && additionalDatabases?.Contains(database, StringComparer.Ordinal) == true);

    internal bool UsesPrimaryAccount => usesPrimaryAccount;
    internal string Server => approved.Server;
    internal uint Port => approved.Port;

    internal object Defaults => new
    {
        server = approved.Server,
        port = approved.Port,
        database = approved.Database,
        username = approved.UserID
    };

    internal bool AllowsEndpoint(string? server, int port, string? schema) =>
        schema is not null && Regex.IsMatch(schema, @"\A[A-Za-z0-9_]{1,64}\z") &&
        schema.ToLowerInvariant() is not ("mysql" or "information_schema" or "performance_schema" or "sys" or "backoffice_auth" or "dataprocessingcentre") &&
        MySqlEndpoint.SameHost(server, approved.Server) && port == approved.Port &&
        (usesPrimaryAccount || Targets(schema));

    internal async Task<string> TestAsync(CompanyRegistryInput candidate, CancellationToken ct)
    {
        if (!AllowsEndpoint(candidate.Server, candidate.Port, candidate.Database))
            return "UnapprovedEndpoint";
        var schema = candidate.Database!;
        if (!usesPrimaryAccount && (candidate.Username != approved.UserID || (!string.IsNullOrEmpty(candidate.Password) &&
            !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(candidate.Password), Encoding.UTF8.GetBytes(approved.Password)))))
            return "InvalidCredentials";

        var connection = new MySqlConnectionStringBuilder(approved.ConnectionString)
        {
            Database = schema,
            ConnectionTimeout = 4,
            DefaultCommandTimeout = 5,
            AllowLoadLocalInfile = false
        };
        try
        {
            await using var db = new MySqlConnection(connection.ConnectionString);
            await db.OpenAsync(ct);
            await using var command = db.CreateCommand();
            if (!acceptExistingAccount)
            {
                command.CommandText = "SHOW GRANTS";
                var grants = new HashSet<string>(StringComparer.Ordinal);
                await using (var row = await command.ExecuteReaderAsync(ct))
                    while (await row.ReadAsync(ct)) grants.Add(row.GetString(0));
                var usage = grants.SingleOrDefault(x => x.StartsWith($"GRANT USAGE ON *.* TO `{approved.UserID}`@`", StringComparison.Ordinal));
                if (usage is null) return "UnexpectedGrants";
                var principal = usage["GRANT USAGE ON *.* TO ".Length..];
                // Preserve strict isolation for the shared approved local account.
                // Individually stored company credentials may have grants on other named schemas.
                var allowedSchemas = new[] { approved.Database }.Concat(additionalDatabases ?? Array.Empty<string>());
                var allowedGrants = new HashSet<string>(StringComparer.Ordinal) { $"GRANT USAGE ON *.* TO {principal}" };
                string Grant(string name) => $"GRANT SELECT, INSERT, UPDATE, DELETE ON `{(additionalDatabases is null ? name.Replace("_", "\\_") : name)}`.* TO {principal}";
                foreach (var name in allowedSchemas) allowedGrants.Add(Grant(name));
                if (additionalDatabases is not null)
                {
                    if (!grants.IsSubsetOf(allowedGrants) || !grants.Contains(Grant(schema)))
                        return "UnexpectedGrants";
                }
                else
                {
                    var required = new HashSet<string>(new[] { "SELECT", "INSERT", "UPDATE", "DELETE" }, StringComparer.OrdinalIgnoreCase);
                    var effective = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var grant in grants)
                    {
                        if (grant == usage) continue;
                        var match = Regex.Match(grant, @"\AGRANT (?<priv>[A-Z ,]+) ON `(?<db>[A-Za-z0-9_\\]+)`\.\* TO (?<principal>.+)\z");
                        if (!match.Success || match.Groups["principal"].Value != principal)
                            return "UnexpectedGrants";
                        var name = match.Groups["db"].Value.Replace("\\_", "_");
                        if (!Regex.IsMatch(name, @"\A[A-Za-z0-9_]{1,64}\z") ||
                            name.ToLowerInvariant() is "mysql" or "information_schema" or "performance_schema" or "sys" or "backoffice_auth")
                            return "UnexpectedGrants";
                        if (!string.Equals(name, schema, StringComparison.Ordinal)) continue;
                        var privileges = match.Groups["priv"].Value.Split(',').Select(x => x.Trim());
                        foreach (var privilege in privileges)
                        {
                            if (privilege == "ALL PRIVILEGES" && allowSchemaOwner) effective.UnionWith(required);
                            else if (required.Contains(privilege)) effective.Add(privilege);
                            else if (!allowSchemaOwner) return "UnexpectedGrants";
                        }
                    }
                    if (!required.IsSubsetOf(effective)) return "UnexpectedGrants";
                }

            }

            command.CommandText = """
                SELECT COUNT(*) FROM information_schema.COLUMNS c
                JOIN information_schema.TABLES t ON t.TABLE_SCHEMA=c.TABLE_SCHEMA AND t.TABLE_NAME=c.TABLE_NAME
                WHERE c.TABLE_SCHEMA=DATABASE() AND t.TABLE_TYPE='BASE TABLE'
                AND ((LOWER(c.TABLE_NAME)='tblusers' AND LOWER(c.COLUMN_NAME) IN ('idx','username','password','blocked'))
                    OR (LOWER(c.TABLE_NAME)='tblparameters' AND LOWER(c.COLUMN_NAME) IN ('id','companyname','store'))
                    OR (LOWER(c.TABLE_NAME)='tblcustomers' AND LOWER(c.COLUMN_NAME) IN ('id','code','description'))
                    OR (LOWER(c.TABLE_NAME)='tblsuppliers' AND LOWER(c.COLUMN_NAME) IN ('id','code','description')))
                """;
            return Convert.ToInt32(await command.ExecuteScalarAsync(ct)) == 13 ? "Connected" : "IncompatibleSchema";
        }
        catch (MySqlException error)
        {
            return error.Number switch { 1049 => "MissingDatabase", 1044 or 1045 => "InvalidCredentials", _ => "Unavailable" };
        }
    }
}
