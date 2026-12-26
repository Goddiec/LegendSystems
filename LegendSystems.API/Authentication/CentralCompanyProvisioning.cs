using System.Collections.Concurrent;
using System.Net.Mail;
using System.Text.Json;
using System.Text.RegularExpressions;
using LegendSystems.API.Database;
using MySqlConnector;
using Microsoft.AspNetCore.DataProtection;

namespace LegendSystems.API.Authentication;


internal sealed record ProvisioningCredentials(string ProvisioningConnection, string OperationalConnection)
{
    public override string ToString() => nameof(ProvisioningCredentials);
}

internal sealed partial class CentralCompanyProvisioning : BackgroundService
{
    private const string WorkerLock = "backoffice.central.company-provisioning.v7";
    internal const string CredentialReference = "approved-local-provisioning";
    private readonly CentralAuthStore store;
    private readonly CompanyRegistry registry;
    private readonly CompanyProvisioningSchema schema = new();
    private readonly ConcurrentDictionary<Guid, (string Operation, int Processed, int Total)> schemaProgress = new();
    private MySqlConnectionStringBuilder provision;
    private MySqlConnectionStringBuilder operational;
    private readonly ILogger<CentralCompanyProvisioning> log;
    private readonly bool dynamic;
    private readonly bool configuredAccount;
    private static readonly string[] Operations =
        ["Create fresh database", "Build ERP schema", "Apply versioned ERP migrations", "Set company, accounting and opening defaults",
            "Initialize ERP administrator, verify access and register inactive"];

    internal CentralCompanyProvisioning(CentralAuthStore store, CompanyRegistry registry, ProvisioningCredentials credentials,
        ILogger<CentralCompanyProvisioning> log, uint approvedPort = 3306, bool dynamic = false)
    {
        this.dynamic = dynamic;
        this.store = store;
        this.registry = registry;
        this.log = log;
        provision = Configure(credentials.ProvisioningConnection, approvedPort);
        operational = Configure(credentials.OperationalConnection, approvedPort);
        if (provision.Database != operational.Database || provision.UserID == operational.UserID)
            throw new InvalidOperationException("Provisioning and operational credentials must be separate and target the same schema.");
    }

    internal CentralCompanyProvisioning(CentralAuthStore store, CompanyRegistry registry,
        MySqlConnectionStringBuilder approved, ILogger<CentralCompanyProvisioning> log,
        IConfiguration installationConfiguration, IDataProtectionProvider jobProtection)
    {
        if (!registry.UsesPrimaryAccount ||
            (approved.Server is not ("127.0.0.1" or "::1" or "localhost") && approved.SslMode != MySqlSslMode.VerifyFull))
            throw new InvalidOperationException("Provisioning requires the installation MySQL connection and verified TLS on remote servers.");
        this.store = store;
        this.registry = registry;
        this.log = log;
        configuredAccount = true;
        this.installationConfiguration = installationConfiguration;
        this.jobProtection = jobProtection;
        provision = new MySqlConnectionStringBuilder(approved.ConnectionString)
        {
            Database = "", AllowUserVariables = true, AllowLoadLocalInfile = false,
            DefaultCommandTimeout = 120
        };
        operational = new MySqlConnectionStringBuilder(provision.ConnectionString);
    }

    internal object Options => new { server = dynamic ? "" : provision.Server, port = provision.Port, database = dynamic ? "" : provision.Database, credentialReference = CredentialReference, username = dynamic || configuredAccount ? "" : operational.UserID, dynamic, configuredAccount };

    internal static MySqlConnectionStringBuilder Configure(string value, uint approvedPort = 3306)
    {
        var builder = new MySqlConnectionStringBuilder(value);
        if (builder.Server != "127.0.0.1" || builder.Port != approvedPort || !Regex.IsMatch(builder.Database, @"\Abo_test_[a-z0-9_]{1,48}\z") ||
            !Regex.IsMatch(builder.UserID, @"\Abo_[a-z0-9_]{1,28}\z") || string.IsNullOrEmpty(builder.Password))
            throw new InvalidOperationException("The protected provisioning credential is outside the approved local scope.");
        builder.AllowLoadLocalInfile = false;
        builder.ConnectionTimeout = 5;
        builder.DefaultCommandTimeout = 45;
        builder.Pooling = false;
        builder.AllowUserVariables = true;
        return builder;
    }

    private static bool ValidName(string? name) => name is not null && Regex.IsMatch(name, @"\A[A-Za-z0-9_]{1,64}\z") && name.ToLowerInvariant() is not ("mysql" or "sys" or "information_schema" or "performance_schema" or "backoffice_auth");

    private static MySqlConnectionStringBuilder Build(CompanyRegistryInput target, string? user, string? password)
    {
        if (!ValidName(target.Database) || target.Port is < 1 or > 65535 ||
            Uri.CheckHostName(target.Server ?? "") == UriHostNameType.Unknown ||
            string.Equals(user, "root", StringComparison.OrdinalIgnoreCase) || !Regex.IsMatch(user ?? "", @"\A[A-Za-z0-9_]{1,32}\z") || string.IsNullOrEmpty(password))
            throw new InvalidOperationException("Invalid database connection details.");
        return new MySqlConnectionStringBuilder
        {
            Server = target.Server!,
            Port = (uint)target.Port,
            Database = target.Database!,
            UserID = user!,
            Password = password,
            Pooling = false,
            AllowLoadLocalInfile = false,
            AllowUserVariables = true,
            ConnectionTimeout = 5,
            DefaultCommandTimeout = 45,
            SslMode = target.Server is "localhost" or "127.0.0.1" or "::1" ? MySqlSslMode.Preferred : MySqlSslMode.VerifyFull
        };
    }
    internal async Task<string> CheckAsync(string? name, CancellationToken ct, CompanyRegistryInput? target = null, string? provisionUser = null, string? provisionPassword = null)
    {
        if (!ValidName(name)) return "InvalidDatabaseName";
        if (configuredAccount && !registry.AllowsConfiguredTarget(provision.Server, (int)provision.Port, name))
            return "InvalidDatabaseName";
        if (dynamic && target is null) return "MissingConnectionDetails";
        if (dynamic && !string.Equals(name, target!.Database, StringComparison.Ordinal)) return "DatabaseNameMismatch";
        if (dynamic && (string.IsNullOrWhiteSpace(target!.Username) || string.IsNullOrEmpty(target.Password))) return "MissingCredentials";
        try
        {
            var p = dynamic ? Build(target!, target!.Username, target.Password) : provision;
            var o = dynamic ? Build(target!, target!.Username, target.Password) : operational;
            if (!configuredAccount && !string.Equals(name, p.Database, StringComparison.Ordinal)) return dynamic ? "DatabaseNameMismatch" : "UnapprovedDatabase";
            if (!configuredAccount && !dynamic && string.Equals(p.UserID, o.UserID, StringComparison.OrdinalIgnoreCase)) return "SeparateAccountsRequired";
            await using var db = await OpenScopedAsync(p, "ALL PRIVILEGES", ct, configuredAccount);
            if (!configuredAccount && !dynamic) { await using var runtime = await OpenScopedAsync(o, "SELECT, INSERT, UPDATE, DELETE", ct); }
            await using var query = new MySqlCommand("SELECT COUNT(*) FROM information_schema.SCHEMATA WHERE SCHEMA_NAME=@name", db);
            query.Parameters.AddWithValue("@name", name);
            return Convert.ToInt32(await query.ExecuteScalarAsync(ct)) == 0 ? "Available" : "DatabaseExists";
        }
        catch (MySqlException) { return "ProvisioningConnectionFailed"; }
        catch (InvalidOperationException) { return "ProvisioningGrantsRejected"; }
    }

    internal async Task<(string Status, Guid? Job)> EnqueueAsync(ulong actor, CompanyProvisionRequest input, CancellationToken ct)
    {
        if (input.Company is null || (!dynamic && (input.Company.Password is not null || input.Company.Server != provision.Server ||
            input.Company.Port != provision.Port || (configuredAccount ? !string.IsNullOrEmpty(input.Company.Username) : input.Company.Username != operational.UserID))) ||
            (configuredAccount && (input.ProvisioningUsername is not null || input.ProvisioningPassword is not null)) ||
            CompanyRegistry.Normalize(input.Company) is not { } company ||
            !Regex.IsMatch(input.Country ?? "", @"\A[A-Z]{2}\z") || !Regex.IsMatch(input.Currency ?? "", @"\A[A-Z]{3}\z") ||
            input.FinancialStart.Year is < 2000 or > 2098 || input.FinancialStart.Day != 1 ||
            input.PeriodCount is < 1 or > 13 || input.CurrentPeriod < 1 || input.CurrentPeriod > input.PeriodCount ||
            !MailAddress.TryCreate(input.AdministratorEmail, out var mail) || mail.Address != input.AdministratorEmail ||
            !ValidLogo(input.Logo))
            return ("Invalid", null);

        if (configuredAccount && input.Administrator is not { IsValid: true }) return ("InvalidAdministrator", null);
        if (configuredAccount)
        {
            try { _ = AdministratorPasswordKey(); }
            catch (ProvisionFailure e) { return (e.Message, null); }
        }

        var availability = await CheckAsync(company.Database, ct, company, input.ProvisioningUsername, input.ProvisioningPassword);
        if (availability != "Available") return (availability, null);
        await using var db = store.CreateConnection();
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await using var check = Command(db, tx, """
            SELECT id FROM tblusers WHERE normalized_email=@email AND email_verified AND account_status='Active'
              AND NOT EXISTS(SELECT 1 FROM tblcompanies WHERE company_code=@code OR database_name=@db)
            """, ("email", mail.Address.Normalize().ToUpperInvariant()), ("code", company.Code), ("db", company.Database));
        var administrator = await check.ExecuteScalarAsync(ct);
        if (administrator is null or DBNull) return ("RegistryConflictOrAdministratorUnavailable", null);
        var job = Guid.NewGuid();
        var queued = input with { Company = company with { Password = null, Username = configuredAccount ? null : company.Username },
            ProvisioningUsername = null, ProvisioningPassword = null, Administrator = null };
        string requestJson;
        try
        {
            requestJson = configuredAccount
                ? JsonSerializer.Serialize(new ProtectedProvisioningJob(queued with
                    { Administrator = new InitialErpAdministrator(input.Administrator!.Login, null, null) },
                    JobPasswordProtector(job).Protect(input.Administrator!.Password!, TimeSpan.FromHours(1))))
                : JsonSerializer.Serialize(queued);
        }
        catch (Exception e) when (e is System.Security.Cryptography.CryptographicException or IOException or UnauthorizedAccessException)
        { return ("AdministratorProtectionUnavailable", null); }
        if (dynamic)
        {
            var p = Build(company, company.Username, company.Password);
            var o = Build(company, company.Username, company.Password);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(new ProvisioningCredentials(p.ConnectionString, o.ConnectionString));
            try { Directory.CreateDirectory(JobDirectory); File.WriteAllBytes(JobPath(job), System.Security.Cryptography.ProtectedData.Protect(bytes, null, System.Security.Cryptography.DataProtectionScope.CurrentUser)); }
            finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(bytes); }
        }
        try
        {
            await Execute(db, tx, """
                INSERT INTO tblcompanyprovisioning(public_id,endpoint_key,request_json,requested_by,administrator_user_id)
                VALUES(@job,@target,@request,@actor,@administrator)
                """, ct, ("job", job.ToString("D")), ("target", $"{company.Server}:{company.Port}/{company.Database}"),
                ("request", requestJson), ("actor", actor), ("administrator", administrator));
            await Audit(db, tx, actor, "CompanyProvisioningQueued", "Success", null, ct);
            await tx.CommitAsync(ct);
            return ("Queued", job);
        }
        catch (MySqlException error) when (error.Number == 1062) { return ("DuplicateJob", null); }
    }

    internal async Task<object?> GetAsync(Guid job, CancellationToken ct)
    {
        await using var db = store.CreateConnection();
        await db.OpenAsync(ct);
        await using var query = Command(db, null, """
            SELECT status,stage,failure_code,company_id FROM tblcompanyprovisioning WHERE public_id=@job
            """, ("job", job.ToString("D")));
        await using var row = await query.ExecuteReaderAsync(ct);
        if (!await row.ReadAsync(ct)) return null;
        var stage = (int)row.GetByte(1);
        var state = row.GetString(0);
        var processed = schemaProgress.GetValueOrDefault(job);
        var building = state == "Running" && stage == 1 && processed.Total > 0;
        return new
        {
            status = state,
            percent = stage * 100 / Operations.Length + (building ? 19 * processed.Processed / processed.Total : 0),
            schemaStatementsProcessed = building ? (int?)processed.Processed : null,
            schemaStatementsTotal = building ? (int?)processed.Total : null,
            completed = Operations.Take(stage),
            currentOperation = building ? processed.Operation : state == "Running" && stage < Operations.Length ? Operations[stage] : null,
            failedOperation = state == "Failed" && stage < Operations.Length ? Operations[stage] : null,
            failure = row.IsDBNull(2) ? null : row.GetString(2),
            companyId = row.IsDBNull(3) ? (ulong?)null : row.GetUInt64(3)
        };
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var control = store.CreateConnection();
                await control.OpenAsync(stoppingToken);
                await using var acquire = Command(control, null, "SELECT GET_LOCK(@name,0)", ("name", WorkerLock));
                await using var release = Command(control, null, "SELECT RELEASE_LOCK(@name)", ("name", WorkerLock));
                if (Convert.ToInt32(await acquire.ExecuteScalarAsync(stoppingToken)) == 1)
                {
                    try
                    {
                        await RecoverInterruptedAsync(control, stoppingToken);
                        while (!stoppingToken.IsCancellationRequested && await NextAsync(control, stoppingToken)) { }
                    }
                    finally { await release.ExecuteScalarAsync(CancellationToken.None); }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception e) when (e is MySqlException or InvalidOperationException)
            {
                log.LogWarning("The local company provisioning worker could not advance its queue ({ErrorType}, MySQL {MySqlError}).",
                    e.GetType().Name, (e as MySqlException)?.Number);
            }
            try { await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }

    private static async Task RecoverInterruptedAsync(MySqlConnection control, CancellationToken ct)
    {
        await using var tx = await control.BeginTransactionAsync(ct);
        await Execute(control, tx, """
            INSERT INTO tblauthenticationaudit(actor_user_id,event_type,outcome,reason)
            SELECT requested_by,'CompanyProvisioningFailed','Denied','Interrupted'
            FROM tblcompanyprovisioning WHERE status='Running' AND public_id IS NOT NULL
            """, ct);
        await Execute(control, tx, """
            UPDATE tblcompanyprovisioning SET status='Failed',failure_code='Interrupted',request_json=NULL,
                finished_at=UTC_TIMESTAMP(6) WHERE status='Running' AND public_id IS NOT NULL
            """, ct);
        await tx.CommitAsync(ct);
    }

    private async Task<bool> NextAsync(MySqlConnection db, CancellationToken ct)
    {
        ulong id, actor, administrator;
        string json;
        Guid job;
        await using (var command = Command(db, null, """
            SELECT id,requested_by,request_json,public_id,administrator_user_id FROM tblcompanyprovisioning
            WHERE status='Pending' AND public_id IS NOT NULL AND
              (@dynamic OR endpoint_key=@endpoint OR (@configured AND LEFT(endpoint_key,CHAR_LENGTH(@prefix))=@prefix))
            ORDER BY id LIMIT 1
            """, ("endpoint", $"{provision.Server}:{provision.Port}/{provision.Database}"), ("dynamic", dynamic),
            ("configured", configuredAccount), ("prefix", $"{provision.Server}:{provision.Port}/")))
        await using (var row = await command.ExecuteReaderAsync(ct))
        {
            if (!await row.ReadAsync(ct)) return false;
            id = row.GetUInt64(0); actor = row.GetUInt64(1); json = row.GetString(2); job = row.GetGuid(3);
            administrator = row.IsDBNull(4) ? 0 : row.GetUInt64(4);
        }

        await Execute(db, null, "UPDATE tblcompanyprovisioning SET status='Running',started_at=UTC_TIMESTAMP(6) WHERE id=@id",
            ct, ("id", id));
        var stage = 0;
        try
        {
            var secured = configuredAccount ? JsonSerializer.Deserialize<ProtectedProvisioningJob>(json) : null;
            var input = configuredAccount
                ? secured?.Request ?? throw new ProvisionFailure("AdministratorCredentialsRequired")
                : JsonSerializer.Deserialize<CompanyProvisionRequest>(json) ?? throw new InvalidOperationException();
            string? localPassword = null;
            if (configuredAccount)
            {
                if (secured?.ProtectedPassword is not { Length: > 0 } || input.Administrator is null || administrator == 0)
                    throw new ProvisionFailure("AdministratorCredentialsRequired");
                try { localPassword = JobPasswordProtector(job).Unprotect(secured.ProtectedPassword); }
                catch (Exception e) when (e is System.Security.Cryptography.CryptographicException or FormatException)
                { throw new ProvisionFailure("AdministratorCredentialsExpired"); }
                if (!(input.Administrator with { Password = localPassword, ConfirmPassword = localPassword }).IsValid)
                    throw new ProvisionFailure("InvalidAdministrator");
                _ = AdministratorPasswordKey();
            }
            if (dynamic)
            {
                var bytes = System.Security.Cryptography.ProtectedData.Unprotect(File.ReadAllBytes(JobPath(job)), null, System.Security.Cryptography.DataProtectionScope.CurrentUser);
                try { var credentials = JsonSerializer.Deserialize<ProvisioningCredentials>(bytes) ?? throw new InvalidOperationException(); provision = new(credentials.ProvisioningConnection); operational = new(credentials.OperationalConnection); }
                finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(bytes); }
            }
            if (!ValidName(input.Company.Database) || (configuredAccount
                    ? input.Company.Username is not null || input.Company.Password is not null ||
                      !registry.AllowsConfiguredTarget(input.Company.Server, input.Company.Port, input.Company.Database)
                    : input.Company.Database != provision.Database))
                throw new InvalidOperationException("Job target no longer matches the approved database.");

            var companyConnection = new MySqlConnectionStringBuilder(provision.ConnectionString)
            {
                Database = input.Company.Database!
            };
            var check = await CheckAsync(input.Company.Database, ct,
                dynamic ? input.Company with { Password = operational.Password } : null,
                dynamic ? provision.UserID : null, dynamic ? provision.Password : null);
            if (check != "Available") throw new ProvisionFailure(check);
            await using (var root = await OpenProvisionerAsync(ct))
                await CompanyProvisioningSchema.Execute(root,
                    $"CREATE DATABASE `{companyConnection.Database}` CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci", ct);
            await Advance(1);
            await using var company = new MySqlConnection(companyConnection.ConnectionString);
            await company.OpenAsync(ct);
            await schema.BuildAsync(company, (operation, processed, total) =>
                schemaProgress[job] = (operation, processed, total), ct);
            await Advance(2);
            await CompanyProvisioningSchema.ApplyMigrationsAsync(company);
            await Advance(3);
            await SetupAsync(company, input, ct);
            await Advance(4);
            var connected = configuredAccount
                ? await registry.TestConfiguredTargetAsync(input.Company, ct)
                : await new CompanyConnectionProbe(operational, allowSchemaOwner: dynamic).TestAsync(input.Company, ct);
            if (connected != "Connected") throw new ProvisionFailure(connected);
            await using var tx = await db.BeginTransactionAsync(ct);
            var companyId = await registry.RegisterProvisionedAsync(db, tx, actor, input,
                dynamic ? CompanyDatabaseCredentials.Save(input.Company with { Password = operational.Password }) :
                configuredAccount ? CompanyRegistry.CredentialReference : CompanyRegistry.ProvisionedCredential, ct);
            if (configuredAccount)
            {
                await using var owner = Command(db, tx, """
                    SELECT id FROM tblusers WHERE id=@id AND email_verified AND account_status='Active'
                      AND normalized_email=@email FOR UPDATE
                    """, ("id", administrator), ("email", input.AdministratorEmail!.Normalize().ToUpperInvariant()));
                if (await owner.ExecuteScalarAsync(ct) is null)
                    throw new ProvisionFailure("RegistryConflictOrAdministratorUnavailable");
                await InitializeAdministratorAsync(db, tx, companyId, companyConnection.Database, administrator,
                    input.Administrator!.Login, localPassword!, ct);
                await CompanyDefaultDataSeeder.AssignAdministratorStoreAsync(db, tx, companyConnection.Database,
                    input.Administrator.Login, ct);
                await Audit(db, tx, actor, "CompanyAdministratorInitialized", "Success",
                    FormattableString.Invariant($"c:{companyId}"), ct);
            }
            await Execute(db, tx, """
                UPDATE tblcompanyprovisioning SET status='Succeeded',stage=5,finished_at=UTC_TIMESTAMP(6),
                    company_id=@company,request_json=NULL WHERE id=@id
                """, ct, ("company", companyId), ("id", id));
            await Audit(db, tx, actor, "CompanyProvisioningSucceeded", "Success", null, ct);
            await tx.CommitAsync(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is MySqlException or InvalidOperationException or JsonException or FormatException or IOException or System.Security.Cryptography.CryptographicException)
        {
            var reason = error is ProvisionFailure or CompanySchemaException ? error.Message :
                error is CompanyDefaultDataException ? "DefaultDataVerificationFailed" :
                error is MySqlException sql ? $"Stage{stage + 1}MySql{sql.Number}" : $"Stage{stage + 1}Failed";
            // These errors are raised before any schema operation. Preserve the job history and release
            // only its target reservation so it can be resubmitted with a fresh protected password.
            var releaseTarget = stage == 0 && reason is ("AdministratorCredentialsRequired" or "AdministratorCredentialsExpired");
            await using var tx = await db.BeginTransactionAsync(ct);
            await Execute(db, tx, """
                UPDATE tblcompanyprovisioning SET status='Failed',failure_code=@reason,finished_at=UTC_TIMESTAMP(6),
                    request_json=NULL,endpoint_key=IF(@release,NULL,endpoint_key) WHERE id=@id
                """, ct, ("reason", reason), ("release", releaseTarget), ("id", id));
            await Audit(db, tx, actor, "CompanyProvisioningFailed", "Denied", reason, ct);
            await tx.CommitAsync(ct);
        }
        finally { schemaProgress.TryRemove(job, out _); }
        if (dynamic) File.Delete(JobPath(job));
        return true;

        async Task Advance(int value)
        {
            stage = value;
            await Execute(db, null, "UPDATE tblcompanyprovisioning SET stage=@stage WHERE id=@id", ct, ("stage", value), ("id", id));
        }
    }

    private static string JobDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LegendSystems", "CompanyProvisioningJobs");
    private static string JobPath(Guid job) => Path.Combine(JobDirectory, job.ToString("N") + ".dpapi");

    private Task<MySqlConnection> OpenProvisionerAsync(CancellationToken ct) =>
        OpenScopedAsync(provision, "ALL PRIVILEGES", ct, configuredAccount);

    private static async Task<MySqlConnection> OpenScopedAsync(MySqlConnectionStringBuilder target, string required, CancellationToken ct, bool configuredAccount = false)
    {
        var settings = new MySqlConnectionStringBuilder(target.ConnectionString) { Database = "" };
        var db = new MySqlConnection(settings.ConnectionString);
        try
        {
            await db.OpenAsync(ct);
            if (configuredAccount) return db;
            await using var grants = new MySqlCommand("SHOW GRANTS", db);
            await using var reader = await grants.ExecuteReaderAsync(ct);
            var actual = new HashSet<string>(StringComparer.Ordinal);
            while (await reader.ReadAsync(ct)) actual.Add(reader.GetString(0));
            var usage = actual.SingleOrDefault(x => x.StartsWith($"GRANT USAGE ON *.* TO `{settings.UserID}`@`", StringComparison.Ordinal));
            if (usage is null) throw new InvalidOperationException("Missing scoped account.");
            var account = usage["GRANT USAGE ON *.* TO ".Length..];
            // MySQL database-level grants may contain wildcards. Require escaped underscores.
            var scope = target.Database.Replace("_", "\\_");
            if (!actual.SetEquals([$"GRANT USAGE ON *.* TO {account}", $"GRANT {required} ON `{scope}`.* TO {account}"]))
                throw new InvalidOperationException("The account grants do not match the approved schema scope.");
            return db;
        }
        catch { await db.DisposeAsync(); throw; }
    }

    private static async Task SetupAsync(MySqlConnection db, CompanyProvisionRequest request, CancellationToken ct)
    {
        await using var tx = await db.BeginTransactionAsync(ct);
        await Execute(db, tx, """
            INSERT INTO tblparameters(CompanyName,Address1,Info1,Info2,com_logo)
            VALUES(@name,@address,@country,@currency,@logo)
            """, ct, ("name", request.Company.Name), ("address", request.Company.PhysicalAddress?[..Math.Min(
                request.Company.PhysicalAddress.Length, 45)]), ("country", request.Country), ("currency", request.Currency),
            ("logo", request.Logo is null ? null : Convert.FromBase64String(request.Logo)));
        await CompanyAccounting.ConfigureAsync(db, tx, request.FinancialStart.ToDateTime(TimeOnly.MinValue), request.PeriodCount,
            request.CurrentPeriod, includeLegacyAdjustmentPeriod: false, ct);
        await CompanyDefaultDataSeeder.SeedAsync(db, tx, db.Database, request.Country, request.Currency, null, apply: true, ct);
        await using var ready = Command(db, tx, """
            SELECT (SELECT COUNT(*) FROM tblusers)=0
                AND (SELECT COUNT(*) FROM tblcustomers)=1
                AND (SELECT COUNT(*) FROM tblmultistore)=1 AND (SELECT COUNT(*) FROM tblstores)=1
                AND (SELECT COUNT(*) FROM tblsuppliers)=0 AND (SELECT COUNT(*) FROM tblsalesheader)=0
                AND (SELECT COUNT(*) FROM tblsaleslines)=0 AND (SELECT COUNT(*) FROM tblbo_hr_employees)=0
                AND (SELECT COUNT(*) FROM tblbo_payroll_runs)=0 AND (SELECT COUNT(*) FROM tbltwilioparameters)=0
                AND (SELECT COUNT(*) FROM tblledgerparameters WHERE CurrentPeriod=@period)=1
                AND EXISTS(SELECT 1 FROM information_schema.VIEWS WHERE TABLE_SCHEMA=DATABASE()
                    AND TABLE_NAME='view_customer_accounts')
                AND EXISTS(SELECT 1 FROM information_schema.TRIGGERS WHERE TRIGGER_SCHEMA=DATABASE()
                    AND TRIGGER_NAME='tblsalesheader_AFTER_INSERT')
                AND EXISTS(SELECT 1 FROM information_schema.STATISTICS WHERE TABLE_SCHEMA=DATABASE()
                    AND TABLE_NAME='tblusers' AND INDEX_NAME='PRIMARY')
            """, ("period", request.CurrentPeriod));
        if (Convert.ToInt32(await ready.ExecuteScalarAsync(ct)) != 1)
            throw new InvalidOperationException("New company defaults, empty transaction tables or accounting checks failed.");
        await tx.CommitAsync(ct);
    }

    private static bool ValidLogo(string? data)
    {
        if (data is null) return true;
        if (data.Length > 64_000) return false;
        try
        {
            var bytes = Convert.FromBase64String(data);
            return bytes.AsSpan().StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ||
                bytes.AsSpan().StartsWith(new byte[] { 255, 216, 255 });
        }
        catch (FormatException) { return false; }
    }

    private static MySqlCommand Command(MySqlConnection db, MySqlTransaction? tx, string sql,
        params (string Name, object? Value)[] values)
    {
        var command = new MySqlCommand(sql, db, tx);
        foreach (var (name, value) in values) command.Parameters.AddWithValue("@" + name, value);
        return command;
    }

    private static async Task Execute(MySqlConnection db, MySqlTransaction? tx, string sql, CancellationToken ct,
        params (string Name, object? Value)[] values)
    {
        await using var command = Command(db, tx, sql, values);
        await command.ExecuteNonQueryAsync(ct);
    }

    private static Task Audit(MySqlConnection db, MySqlTransaction tx, ulong actor, string action, string result,
        string? reason, CancellationToken ct) =>
        Execute(db, tx, "INSERT INTO tblauthenticationaudit(actor_user_id,event_type,outcome,reason) VALUES(@actor,@action,@result,@reason)",
            ct, ("actor", actor), ("action", action), ("result", result), ("reason", reason));

    private sealed class ProvisionFailure(string reason) : InvalidOperationException(reason);
}
