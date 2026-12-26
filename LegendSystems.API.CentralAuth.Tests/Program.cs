using System.Security.Claims;
using Microsoft.AspNetCore.DataProtection;
using System.Security.Cryptography;
using LegendSystems.API.Authentication;
using LegendSystems.API.Controllers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;

static void Check(bool passed, string name)
{
    if (!passed) throw new InvalidOperationException($"Failed: {name}");
    Console.WriteLine($"Passed: {name}");
}

if (args.Contains("--cors-checks-only", StringComparer.Ordinal))
{
    CorsConnectivityChecks.Run(Check);
    return;
}

if (args.Contains("--smtp-management-only", StringComparer.Ordinal))
{
    await SmtpManagementChecks.RunAsync(Check);
    return;
}

if (args.Contains("--report-checks-only", StringComparer.Ordinal))
{
    await ReportViewerChecks.RunAsync(Check);
    return;
}

CorsConnectivityChecks.Run(Check);

if (args.Contains("--configured-account-only", StringComparer.Ordinal))
{
    var raw = Environment.GetEnvironmentVariable("BACKOFFICE_CENTRAL_AUTH_TEST_CONNECTION")
        ?? throw new InvalidOperationException("Start the isolated MySQL fixture first.");
    var expected = new MySqlConnectionStringBuilder(raw);
    if (expected.Server != "127.0.0.1" || expected.Port == 3306 || expected.Database != "unused_default")
        throw new InvalidOperationException("The configured account check requires its disposable loopback fixture.");
    var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["CentralDatabase:UseDefaultConnection"] = "false",
        ["ConnectionStrings:DefaultConnection"] = raw,
        ["Jwt:Key"] = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)),
        ["Jwt:Issuer"] = "RegistryFixture",
        ["Jwt:Audience"] = "RegistryERP",
    }).Build();
    await LegendSystems.API.Database.CentralAuthMigrationService.RunAsync(configuration, useLocalCredentials: false);
    await LegendSystems.API.Database.CentralAuthMigrationService.VerifyAsync(configuration);
    var rootFixtureStore = CentralAuthStore.FromConfiguration(configuration);
    var otpDefaults = PlatformOtpOptions.Default;
    var productionOtp = new PlatformOtpConfiguration(rootFixtureStore, production: true);
    Check(await productionOtp.ReadAsync(default) == otpDefaults, "Production OTP uses existing defaults without an override");
    var selectedOtp = otpDefaults with { ExpiryMinutes = 4, CooldownSeconds = 90, SendsPerHour = 3 };
    Check(selectedOtp.IsValidProduction &&
        !(selectedOtp with { EnforceCooldown = false }).IsValidProduction &&
        !(selectedOtp with { LimitHourlySends = false }).IsValidProduction &&
        !(selectedOtp with { VerificationAttempts = 6 }).IsValidProduction &&
        !(selectedOtp with { ExpiryMinutes = 6 }).IsValidProduction,
        "Production OTP rejects weakened rate limits and expiry");
    Check(await new PlatformOtpConfiguration(rootFixtureStore).ReadAsync(default) == otpDefaults,
        "Development OTP reads only its own setting");
    await using var connection = rootFixtureStore.CreateConnection();
    await connection.OpenAsync();
    await using var account = new MySqlCommand("SELECT COUNT(*) FROM mysql.user WHERE User NOT IN ('mysql.infoschema','mysql.session','mysql.sys')", connection);
    Check(Convert.ToInt32(await account.ExecuteScalarAsync()) == 1, "The configured account is the only non-system MySQL account");
    const string listAccounts = "SELECT GROUP_CONCAT(CONCAT(User,'@',Host) ORDER BY User,Host SEPARATOR ', ') FROM mysql.user";
    account.CommandText = listAccounts;
    var accountsBefore = (string?)await account.ExecuteScalarAsync();
    Check(expected.UserID is "root" or "installation_fixture" &&
        accountsBefore == string.Join(", ", new[]
        {
            "mysql.infoschema@localhost", "mysql.session@localhost", "mysql.sys@localhost", expected.UserID + "@localhost"
        }.Order(StringComparer.Ordinal)),
        "Disposable MySQL accounts before provisioning: " + accountsBefore);
    account.CommandText = "SELECT DATABASE()";
    Check((string?)await account.ExecuteScalarAsync() == CentralAuthStore.DatabaseName, "Central identity selects the fixed central schema");
    account.CommandText = "SELECT setting_value FROM tblsystemsettings WHERE setting_key='schema_version'";
    Check((string?)await account.ExecuteScalarAsync() == "13", "Central migrations use the same configured account");
    foreach (var fixtureSchema in new[] { "primary_fixture_a", "primary_fixture_b", "primary_fixture_c", "primary_fixture_d", "primary_unregistered" })
    {
        account.CommandText = $"CREATE DATABASE {fixtureSchema}";
        await account.ExecuteNonQueryAsync();
        foreach (var table in new[]
        {
            "tblusers(idx INT,username VARCHAR(16),password VARCHAR(16),blocked INT, group_id INT, admin INT, explorer INT)",
            "tblusergroups(code VARCHAR(16), name VARCHAR(16), ERPReports INT)",
            "tbluserstores(username VARCHAR(16), store VARCHAR(16))",
            "tblparameters(id INT,companyname VARCHAR(16),store INT)",
            "tblcustomers(id INT,code VARCHAR(16),description VARCHAR(16))",
            "tblsuppliers(id INT,code VARCHAR(16),description VARCHAR(16))"
        })
        {
            account.CommandText = $"CREATE TABLE {fixtureSchema}.{table}";
            await account.ExecuteNonQueryAsync();
        }
    }

    if (args.Contains("--backup-check-only", StringComparer.Ordinal))
    {
        var executable = Environment.GetEnvironmentVariable("BACKOFFICE_TEST_MYSQL_DUMP")
            ?? throw new InvalidOperationException("The disposable fixture requires mysqldump.");
        var database = "primary_fixture_a";
        account.CommandText = """
            INSERT INTO primary_fixture_a.tblcustomers VALUES (1, 'BACKUP-001', 'backup-marker');
            INSERT INTO primary_fixture_b.tblcustomers VALUES (2, 'BACKUP-002', 'other-marker');
            CREATE SQL SECURITY INVOKER VIEW primary_fixture_a.backup_fixture_view AS SELECT Code FROM primary_fixture_a.tblcustomers;
            """;
        await account.ExecuteNonQueryAsync();
        var dump = await LegendSystems.API.Services.CompanyBackupExport.CreateAsync(executable, expected, database, 4 * 1024 * 1024, default);
        string sql;
        await using (var archive = dump.Archive)
        {
            Check(Convert.ToHexString(await SHA256.HashDataAsync(archive)) == dump.Sha256, "Backup checksum matches the downloaded archive");
            archive.Position = 0;
            await using var gzip = new System.IO.Compression.GZipStream(archive, System.IO.Compression.CompressionMode.Decompress);
            using var reader = new StreamReader(gzip);
            sql = await reader.ReadToEndAsync();
            Check(sql.Contains("backup-marker", StringComparison.Ordinal) &&
                sql.Contains("backup_fixture_view", StringComparison.Ordinal) &&
                !sql.Contains("other-marker", StringComparison.Ordinal) &&
                !sql.Contains(expected.Password, StringComparison.Ordinal),
                "Full backup contains selected schema data and a view without another company's data or the connection password");
        }
        account.CommandText = "UPDATE primary_fixture_a.tblcustomers SET description='changed' WHERE ID=1";
        await account.ExecuteNonQueryAsync();
        var restore = new System.Diagnostics.ProcessStartInfo(Path.Combine(Path.GetDirectoryName(executable)!, "mysql.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardError = true
        };
        foreach (var argument in new[] { "--no-defaults", "--protocol=TCP", "--host=127.0.0.1", $"--port={expected.Port}",
            $"--user={expected.UserID}", "--binary-mode", "--local-infile=0", "--database=primary_fixture_a" })
            restore.ArgumentList.Add(argument);
        restore.Environment["MYSQL_PWD"] = expected.Password;
        restore.Environment["MYSQL_TEST_LOGIN_FILE"] = Path.Combine(Path.GetTempPath(), "bo-fixture-" + Guid.NewGuid().ToString("N"));
        using (var client = System.Diagnostics.Process.Start(restore)!)
        {
            var drain = client.StandardError.BaseStream.CopyToAsync(Stream.Null);
            await client.StandardInput.WriteAsync(sql);
            client.StandardInput.Close();
            await client.WaitForExitAsync();
            await drain;
            Check(client.ExitCode == 0, "The native MySQL client reloads the backup into its original disposable schema");
        }
        account.CommandText = "SELECT description FROM primary_fixture_a.tblcustomers WHERE ID=1";
        Check((string?)await account.ExecuteScalarAsync() == "backup-marker", "Reload recovers the selected company data");
        account.CommandText = "SELECT description FROM primary_fixture_b.tblcustomers WHERE ID=2";
        Check((string?)await account.ExecuteScalarAsync() == "other-marker", "Reload leaves the second disposable company unchanged");

        foreach (var attempt in new[] { (Database: "backoffice_auth", Limit: 1024L), (Database: database, Limit: 1L) })
        {
            try
            {
                var rejected = await LegendSystems.API.Services.CompanyBackupExport.CreateAsync(executable, expected, attempt.Database, attempt.Limit, default);
                await rejected.Archive.DisposeAsync();
                throw new Exception("Unsafe backup input was accepted.");
            }
            catch (LegendSystems.API.Services.CompanyBackupException)
            {
                Check(true, $"Backup rejects a reserved target or an export beyond the byte limit ({attempt.Database})");
            }
        }
        var target = new AssignmentCompany(810, "Restore fixture A", "Active", expected.Server, (int)expected.Port, database, null, null);
        var otherTarget = target with { Id = 811, Database = "primary_fixture_b" };
        var restoreSigningKey = RandomNumberGenerator.GetBytes(32);
        var snapshots = Directory.CreateTempSubdirectory("bo-restore-fixture-");
        try
        {
            var signed = await LegendSystems.API.Services.CompanyRestore.ExportAsync(expected, target, restoreSigningKey, default);
            var corrupted = signed.ToArray();
            corrupted[^1] ^= 1;
            foreach (var attempt in new[] { (Archive: corrupted, Target: target), (Archive: signed, Target: otherTarget), (Archive: new byte[80], Target: target) })
            {
                try
                {
                    await LegendSystems.API.Services.CompanyRestore.RestoreAsync(expected, attempt.Target, restoreSigningKey, attempt.Archive, snapshots.FullName, default);
                    throw new Exception("Invalid restore archive was accepted.");
                }
                catch (LegendSystems.API.Services.CompanyRestoreException)
                {
                    Check(true, "Restore rejects corruption, unsigned data or a different company before writing");
                }
            }
            Check(!snapshots.GetFiles().Any(), "Rejected restores create no checkpoint or cutover");

            account.CommandText = "UPDATE primary_fixture_a.tblcustomers SET description='before-restore' WHERE id=1";
            await account.ExecuteNonQueryAsync();
            try
            {
                await LegendSystems.API.Services.CompanyRestore.RestoreAsync(expected, target, restoreSigningKey, signed, snapshots.FullName, default, async (stage, _) =>
                {
                    if (stage == "Applying")
                    {
                        await using var competitor = new MySqlConnection(new MySqlConnectionStringBuilder(raw)
                        { Database = database, Pooling = false }.ConnectionString);
                        await competitor.OpenAsync();
                        await using var competingWrite = new MySqlCommand("SET SESSION lock_wait_timeout=1", competitor);
                        await competingWrite.ExecuteNonQueryAsync();
                        competingWrite.CommandText = "UPDATE tblcustomers SET description='unexpected' WHERE id=1";
                        try
                        {
                            await competingWrite.ExecuteNonQueryAsync();
                            throw new Exception("A concurrent company write entered the cutover.");
                        }
                        catch (MySqlException ex) when (ex.Number == 1205)
                        { Check(true, "MySQL table locks block destination writes on a second connection"); }

                        account.CommandText = "UPDATE primary_fixture_b.tblcustomers SET description='other-marker' WHERE id=2";
                        await account.ExecuteNonQueryAsync();
                    }
                    if (stage == "Committing") throw new OperationCanceledException("Simulated restore interruption before commit");
                });
                throw new Exception("The simulated restore interruption did not roll back.");
            }
            catch (OperationCanceledException)
            {
                account.CommandText = "SELECT description FROM primary_fixture_a.tblcustomers WHERE id=1";
                Check((string?)await account.ExecuteScalarAsync() == "before-restore",
                    "An interruption after applying changes rolls back the destination transaction");
            }
            var checkpoint = await LegendSystems.API.Services.CompanyRestore.RestoreAsync(expected, target, restoreSigningKey,
                signed, snapshots.FullName, default);
            Check(File.Exists(Path.Combine(snapshots.FullName, checkpoint)), "Successful restore retains a signed pre-cutover checkpoint");
            account.CommandText = "SELECT description FROM primary_fixture_a.tblcustomers WHERE id=1";
            Check((string?)await account.ExecuteScalarAsync() == "backup-marker", "Application restore recovers the intended company");
            account.CommandText = "SELECT description FROM primary_fixture_b.tblcustomers WHERE id=2";
            Check((string?)await account.ExecuteScalarAsync() == "other-marker", "Application restore leaves the second company unchanged");
            await LegendSystems.API.Services.CompanyRestore.RestoreAsync(expected, target, restoreSigningKey,
                await File.ReadAllBytesAsync(Path.Combine(snapshots.FullName, checkpoint)), snapshots.FullName, default);
            account.CommandText = "SELECT description FROM primary_fixture_a.tblcustomers WHERE id=1";
            Check((string?)await account.ExecuteScalarAsync() == "before-restore", "The recovery checkpoint can roll back a committed restore");
            await CompanyRestoreHttpFixture.RunAsync(rootFixtureStore, connection, expected, target, restoreSigningKey,
                signed, snapshots.FullName, Check);
        }
        finally
        {
            foreach (var file in snapshots.GetFiles("company-*.bor")) file.Delete();
            snapshots.Delete();
            CryptographicOperations.ZeroMemory(restoreSigningKey);
        }
        return;
    }

    var fixtureHasher = new CentralPasswordHasher();
    account.CommandText = """
        INSERT INTO tblusers(id,first_name,last_name,email,normalized_email,password_hash,email_verified,account_status,approved_at)
        VALUES(801,'Registry','Fixture','registry@example.test','REGISTRY@EXAMPLE.TEST',@fixtureHash,1,'Active',UTC_TIMESTAMP(6))
        """;
    account.Parameters.AddWithValue("@fixtureHash", fixtureHasher.Hash("Registry-Fixture-Password-123"));
    await account.ExecuteNonQueryAsync();
    var fixtureCompanies = new[] { "primary_fixture_a", "primary_fixture_b", "primary_fixture_c", "primary_fixture_d" };
    for (var index = 0; index < fixtureCompanies.Length; index++)
    {
        var schemaName = fixtureCompanies[index];
        var fixtureId = index + 810;
        account.CommandText = $"INSERT INTO tblcompanies(id,company_code,company_name,database_server,database_port,database_name,status) VALUES({fixtureId},'FIX{fixtureId}','Fixture {fixtureId}','127.0.0.1',{expected.Port},'{schemaName}','Active')";
        if (index != 2) await account.ExecuteNonQueryAsync();
        account.CommandText = $"""
            INSERT INTO {schemaName}.tblusers VALUES (7,'fixture','',0,1,0,0);
            INSERT INTO {schemaName}.tblusergroups VALUES ('1','Fixture',1);
            INSERT INTO {schemaName}.tbluserstores VALUES ('fixture','001');
            """;
        await account.ExecuteNonQueryAsync();
        if (index < 2)
        {
            account.CommandText = $"INSERT INTO tblusercompanies(user_id,company_id,local_user_id,local_username) VALUES(801,{fixtureId},7,'fixture')";
            await account.ExecuteNonQueryAsync();
        }
    }
    var probe = new CompanyConnectionProbe(expected,
        acceptExistingAccount: true, usesPrimaryAccount: true);
    var rootRegistry = new CompanyRegistry(rootFixtureStore, probe, TimeProvider.System);
    var configuredFixtureAssignment = new AssignmentCompany(810, "Fixture", "Active", expected.Server, (int)expected.Port,
        "primary_fixture_a", "retired_user", "local-company-fixture");
    for (var index = 0; index < 2; index++)
    {
        var name = fixtureCompanies[index];
        await using var approved = await rootRegistry.OpenOperationalAsync(configuredFixtureAssignment with { Id = (ulong)(810 + index), Database = name }, default);
        Check(approved?.Database == name, $"Primary company account selects {name}");
        await using var configuredFixtureIdentity = new MySqlCommand("SELECT CURRENT_USER()", approved);
        Check(((string?)await configuredFixtureIdentity.ExecuteScalarAsync())?.StartsWith(expected.UserID + "@", StringComparison.Ordinal) == true,
            "Company operational connection uses the configured account");
    }
    await using (var localAlias = await rootRegistry.OpenOperationalAsync(configuredFixtureAssignment with { Server = "localhost" }, default))
        Check(localAlias?.Database == "primary_fixture_a", "Localhost and IPv4 loopback resolve the same approved company endpoint");
    Check(await rootRegistry.OpenOperationalAsync(configuredFixtureAssignment with { Database = "mysql" }, default) is null &&
        await rootRegistry.OpenOperationalAsync(configuredFixtureAssignment with { Database = "backoffice_auth" }, default) is null &&
        await rootRegistry.OpenOperationalAsync(configuredFixtureAssignment with { Database = "primary_unregistered" }, default) is null &&
        await rootRegistry.OpenOperationalAsync(configuredFixtureAssignment with { Port = 3306 }, default) is null,
        "The primary account rejects system, central, unapproved company schemas and other endpoints");

    var registryLogin = new CentralSessions(rootFixtureStore, fixtureHasher, TimeProvider.System, TimeSpan.FromDays(7), delivery: null);
    var registryTokens = (await registryLogin.LoginAsync(new("registry@example.test", "Registry-Fixture-Password-123"), default)).Tokens!;
    var registrySessions = new OperationalCompanySessions(rootFixtureStore, rootRegistry, configuration, TimeProvider.System, "unused_default");
    async Task<long[]> ListedCompanies() => System.Text.Json.JsonSerializer.SerializeToElement(
        await registrySessions.ListAsync(registryTokens.Access, default)).GetProperty("companies").EnumerateArray()
        .Select(item => item.GetProperty("id").GetInt64()).ToArray();
    Check((await ListedCompanies()).SequenceEqual(new long[] { 810, 811 }), "The initial list has only active assignments");
    account.CommandText = $"""
        INSERT INTO tblcompanies(id,company_code,company_name,database_server,database_port,database_name,status)
        VALUES(812,'FIX812','Fixture 812','127.0.0.1',{expected.Port},'primary_fixture_c','Active');
        INSERT INTO tblusercompanies(user_id,company_id,local_user_id,local_username) VALUES(801,812,7,'fixture');
        """;
    await account.ExecuteNonQueryAsync();
    Check((await ListedCompanies()).SequenceEqual(new long[] { 810, 811, 812 }) &&
        await registrySessions.IssueAsync(registryTokens.Access, 813, default) is null,
        "Three approved companies appear dynamically while an unassigned company cannot be opened");

    var newCompanyToken = System.Text.Json.JsonSerializer.SerializeToElement(
        await registrySessions.IssueAsync(registryTokens.Access, 812, default)).GetProperty("token").GetString();
    var newCompanyPrincipal = new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler().ValidateToken(newCompanyToken,
        new Microsoft.IdentityModel.Tokens.TokenValidationParameters
        {
            ValidIssuer = "RegistryFixture", ValidAudience = "RegistryERP.company", ValidateIssuerSigningKey = true,
            IssuerSigningKey = new Microsoft.IdentityModel.Tokens.SymmetricSecurityKey(System.Text.Encoding.UTF8.GetBytes(configuration["Jwt:Key"]!))
        }, out _);
    Check(await registrySessions.ValidateAsync(newCompanyPrincipal, "primary_fixture_c", default) is { } selectedScope &&
        selectedScope.Stores.SequenceEqual(["001"]) &&
        await registrySessions.ValidateAsync(newCompanyPrincipal, "primary_fixture_a", default) is null &&
        await registrySessions.ValidateAsync(newCompanyPrincipal, "primary_unregistered", default) is null,
        "A signed company session opens its selected company and assigned stores only");
    using var registryServices = new ServiceCollection().AddSingleton(rootRegistry).BuildServiceProvider();
    if (args.Contains("--receipt-check-only", StringComparer.Ordinal))
    {
        await using var receiptDb = await rootRegistry.OpenOperationalAsync(configuredFixtureAssignment, default)
            ?? throw new InvalidOperationException("The assigned receipt fixture is unavailable.");
        foreach (string tableName in new[] { "tblmultistore", "tblsalesheader" })
        {
            var schemaSql = NewCompanyController.GetInitialSchemaScripts()
                .Single(sql => sql.StartsWith($"CREATE TABLE `{tableName}`", StringComparison.Ordinal));
            await using var schema = new MySqlCommand(schemaSql, receiptDb);
            await schema.ExecuteNonQueryAsync();
        }
        await using var seed = new MySqlCommand("""
            ALTER TABLE tblusergroups ADD COLUMN ERPPOS INT NOT NULL DEFAULT 1;
            INSERT INTO tblmultistore(code,description,proforma,code_5) VALUES('001','Assigned store','RC',0);
            """, receiptDb);
        await seed.ExecuteNonQueryAsync();
        var auditMigration = new LegendSystems.API.Database.Migrations.V085_CreateSystemAuditTrail();
        await auditMigration.UpAsync(receiptDb);
        await auditMigration.UpAsync(receiptDb);
        var receiptToken = System.Text.Json.JsonSerializer.SerializeToElement(
            await registrySessions.IssueAsync(registryTokens.Access, 810, default)).GetProperty("token").GetString();
        var receiptJwt = new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler().ReadJwtToken(receiptToken);
        var receiptPrincipal = new ClaimsPrincipal(new ClaimsIdentity(receiptJwt.Claims, "Fixture"));
        var receiptScope = await registrySessions.ValidateAsync(receiptPrincipal, "primary_fixture_a", default)
            ?? throw new InvalidOperationException("Receipt requires a validated company session.");
        var receiptContext = new DefaultHttpContext { User = receiptPrincipal, RequestServices = registryServices };
        receiptContext.Items[OperationalCompanySessions.ScopeItem] = receiptScope;
        var receipts = new LegendSystems.API.Controllers.AccountPaymentController(
            Microsoft.Extensions.Logging.Abstractions.NullLogger<LegendSystems.API.Controllers.AccountPaymentController>.Instance)
        {
            ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext { HttpContext = receiptContext }
        };
        var payment = new LegendSystems.API.Controllers.CreateReceiptHeaderRequest
        {
            DocumentNumber = "RC00001", StoreCode = "002", CustomerCode = "TEST", TotalAmount = 42.50m, Cash = 42.50m
        };
        Check(await receipts.CreateReceiptHeader(payment, default) is Microsoft.AspNetCore.Mvc.ObjectResult { StatusCode: 403 },
            "POS receipt denies an unassigned store before writing");
        payment.StoreCode = "001";
        Check(await receipts.CreateReceiptHeader(payment, default) is Microsoft.AspNetCore.Mvc.OkObjectResult,
            "POS receipt transaction commits with the installation account");
        Check(await receipts.CreateReceiptHeader(payment, default) is Microsoft.AspNetCore.Mvc.ConflictObjectResult,
            "POS receipt rejects a repeated document number");
        seed.CommandText = """
            SELECT COUNT(*) FROM tblsalesheader
            WHERE doc_number='RC00001' AND doc_type=6 AND total_incl=42.50 AND store='001' AND user_id='fixture'
            """;
        Check(Convert.ToInt32(await seed.ExecuteScalarAsync()) == 1, "Exactly one receipt header persisted with the mapped ERP actor");
        seed.CommandText = "SELECT code_5 FROM tblmultistore WHERE code='001'";
        Check(Convert.ToInt32(await seed.ExecuteScalarAsync()) == 1, "The receipt counter incremented exactly once");
        seed.CommandText = """
            SELECT COUNT(*) FROM tblsystemaudit WHERE module='Finance' AND entity_type='Receipt'
                AND reference_code='RC00001' AND store='001' AND status='Success' AND old_values IS NULL AND new_values IS NULL
            """;
        Check(Convert.ToInt32(await seed.ExecuteScalarAsync()) == 1,
            "The receipt audit committed once and contains no payment values");

        await using (var transaction = await receiptDb.BeginTransactionAsync())
        {
            await LegendSystems.API.Services.AuditTrailService.RecordProductAsync(receiptDb, transaction, receiptScope,
                "001", "AUDIT-FIXTURE", receiptContext.TraceIdentifier, null,
                new() { ["description_1"] = "Fixture", ["cost_price"] = "12", ["password"] = "synthetic" }, default);
            await using var check = new MySqlCommand("""
                SELECT JSON_LENGTH(new_values) FROM tblsystemaudit WHERE reference_code='AUDIT-FIXTURE'
                """, receiptDb, transaction);
            Check(Convert.ToInt32(await check.ExecuteScalarAsync()) == 1, "Audit snapshots discard unapproved fields");
            await transaction.RollbackAsync();
        }
        seed.CommandText = "SELECT COUNT(*) FROM tblsystemaudit WHERE reference_code='AUDIT-FIXTURE'";
        Check(Convert.ToInt32(await seed.ExecuteScalarAsync()) == 0, "Rolled-back audit rows remain invisible");

        var auditController = new LegendSystems.API.Controllers.AuditTrailController { ControllerContext = receipts.ControllerContext };
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        Check(await auditController.List(today, today, null, null, null, null, null, null, null) is Microsoft.AspNetCore.Mvc.ForbidResult,
            "Viewing company audit records requires its own group permission");
        var auditPermissions = new Dictionary<string, int>(receiptScope.Permissions, StringComparer.OrdinalIgnoreCase)
        {
            ["ERPViewAuditTrail"] = 1
        };
        receiptContext.Items[OperationalCompanySessions.ScopeItem] = receiptScope with { Permissions = auditPermissions };
        Check(await auditController.Export("xlsx", today, today, null, null, null, null, null, null, null) is Microsoft.AspNetCore.Mvc.ForbidResult,
            "An audit viewer cannot export without export permission");
        seed.CommandText = """
            INSERT INTO tblsystemaudit(occurred_utc,actor_id,username,store,category,module,action,entity_type,reference_code,
                description,source,correlation_id,status,changed_fields)
            SELECT @auditDate,1,'fixture',IF(i=52,'002','001'),'Data Changes','Fixture','Created','Test',
                CONCAT('PAGING-',i),'Fixture event','ERP','pagination','Success',JSON_ARRAY()
            FROM JSON_TABLE(CONCAT('[',REPEAT('0,',51),'0]'),'$[*]' COLUMNS(i FOR ORDINALITY)) AS seed_rows
            """;
        seed.Parameters.AddWithValue("@auditDate", today.ToDateTime(new TimeOnly(12, 0)));
        Check(await seed.ExecuteNonQueryAsync() == 52, "Seeded two pages and an unassigned-store event");
        seed.Parameters.RemoveAt("@auditDate");
        var firstAuditPage = await auditController.List(today, today, "fixture", null, "Fixture", "Created", null, null,
            "PAGING-", page: 1) as Microsoft.AspNetCore.Mvc.OkObjectResult;
        var secondAuditPage = await auditController.List(today, today, "fixture", null, "Fixture", "Created", null, null,
            "PAGING-", page: 2) as Microsoft.AspNetCore.Mvc.OkObjectResult;
        var pageOne = System.Text.Json.JsonSerializer.SerializeToElement(firstAuditPage?.Value);
        var pageTwo = System.Text.Json.JsonSerializer.SerializeToElement(secondAuditPage?.Value);
        Check(pageOne.GetProperty("Total").GetInt64() == 51 && pageOne.GetProperty("Data").GetArrayLength() == 50 &&
            pageTwo.GetProperty("Data").GetArrayLength() == 1, "Audit filtering and pagination exclude the unassigned store");
        auditPermissions["ERPExportAuditTrail"] = 1;

        var productTables = new[] { "tblinventory", "tblmultistoretrn", "tblgroups" };
        foreach (string statement in NewCompanyController.GetInitialSchemaScripts().Where(sql =>
            productTables.Any(table => sql.StartsWith($"CREATE TABLE `{table}` ", StringComparison.Ordinal) ||
                sql.StartsWith($"ALTER TABLE `{table}`", StringComparison.Ordinal))))
        {
            seed.CommandText = statement;
            await seed.ExecuteNonQueryAsync();
        }
        await new LegendSystems.API.Database.Migrations.V061_AddCategoryFourToInventory().UpAsync(receiptDb);
        seed.CommandText = """
            ALTER TABLE tblinventory
                ADD COLUMN unit_weight DECIMAL(18,2), ADD COLUMN unit_length DECIMAL(18,2),
                ADD COLUMN unit_width DECIMAL(18,2), ADD COLUMN unit_height DECIMAL(18,2),
                ADD COLUMN cbm_per_unit DECIMAL(18,2), ADD COLUMN min_order_qty DECIMAL(18,2),
                ADD COLUMN full_container_qty DECIMAL(18,2);
            INSERT INTO tblgroups(store,code,description) VALUES('001','TEST','Product audit fixture');
            CREATE TABLE tblinventorycategory (code VARCHAR(4) PRIMARY KEY);
            CREATE TABLE tblinventorycategorysub (code VARCHAR(4) PRIMARY KEY);
            CREATE TABLE tblinventorycatsublast (code VARCHAR(4) PRIMARY KEY);
            CREATE TABLE tblinventorycatsub4th (code VARCHAR(4) PRIMARY KEY);
            INSERT INTO tblinventorycategory VALUES('A01');
            INSERT INTO tblinventorycategorysub VALUES('B01');
            INSERT INTO tblinventorycatsublast VALUES('C01');
            INSERT INTO tblinventorycatsub4th VALUES('D01');
            INSERT INTO tblinventory(item_code,category_main,category_sub,category_last,cate_Four,blocked)
            VALUES ('COMPLETE','A01','B01','C01','D01',0),
                   ('MISSING',NULL,'B01',NULL,'D01',0),
                   ('HISTORICAL','OLD','OLD','OLD','001',0)
            """;
        await seed.ExecuteNonQueryAsync();
        auditPermissions["ERPEditSellingPrice"] = 1;
        auditPermissions["ERPHideCostPrice"] = 0;
        receiptContext.Items[OperationalCompanySessions.ScopeItem] = receiptScope with
        {
            Permissions = auditPermissions, ErpAdministrator = true
        };
        using var productLogs = Microsoft.Extensions.Logging.LoggerFactory.Create(builder =>
            Microsoft.Extensions.Logging.ConsoleLoggerExtensions.AddSimpleConsole(builder));
        var products = new ProductsController(new Microsoft.Extensions.Logging.Logger<ProductsController>(productLogs)) { ControllerContext = receipts.ControllerContext };
        foreach (var (item, expectedCategories) in new[]
        {
            ("COMPLETE", "A01/B01/C01/D01"),
            ("MISSING", "(null)/B01/(null)/D01"),
            ("HISTORICAL", "OLD/OLD/OLD/001")
        })
        {
            var update = new SaveProductRequest { ItemCode = item, Description1 = "Fixture", StoreCode = "001", GroupNum = "TEST", Blocked = 1 };
            var saved = await products.SaveProduct(update, default);
            Check(saved is Microsoft.AspNetCore.Mvc.OkObjectResult, $"Blocked status saves for {item}: {System.Text.Json.JsonSerializer.Serialize((saved as Microsoft.AspNetCore.Mvc.ObjectResult)?.Value)}");
            seed.CommandText = """
                SELECT CONCAT_WS('/',COALESCE(category_main,'(null)'),COALESCE(category_sub,'(null)'),
                    COALESCE(category_last,'(null)'),COALESCE(cate_Four,'(null)'))
                FROM tblinventory WHERE item_code=@fixtureItem AND blocked=1
                """;
            seed.Parameters.Clear();
            seed.Parameters.AddWithValue("@fixtureItem", item);
            Check((string?)await seed.ExecuteScalarAsync() == expectedCategories, $"The category assignments remain intact for {item}");
        }
        var changeCategory = new SaveProductRequest
        {
            ItemCode = "HISTORICAL", Description1 = "Fixture", StoreCode = "001", GroupNum = "TEST", Blocked = 0,
            CategoryFour = "BAD"
        };
        Check(await products.SaveProduct(changeCategory, default) is Microsoft.AspNetCore.Mvc.BadRequestObjectResult,
            "An explicit unavailable category is rejected");
        seed.CommandText = """
            SELECT COUNT(*) FROM tblsystemaudit
            WHERE reference_code='HISTORICAL' AND status='Success' AND JSON_CONTAINS(changed_fields,'"blocked"')
            """;
        Check(Convert.ToInt32(await seed.ExecuteScalarAsync()) == 1, "The failed update adds no successful audit event");
        seed.CommandText = "SELECT blocked FROM tblinventory WHERE item_code='HISTORICAL'";
        Check(Convert.ToInt32(await seed.ExecuteScalarAsync()) == 1, "The failed update does not change blocked status");
        changeCategory.CategoryFour = "D01";
        Check(await products.SaveProduct(changeCategory, default) is Microsoft.AspNetCore.Mvc.OkObjectResult,
            "An explicit available fourth category saves");
        seed.CommandText = """
            SELECT COUNT(*) FROM tblsystemaudit WHERE reference_code='HISTORICAL'
              AND JSON_CONTAINS(changed_fields,'"cate_Four"') AND JSON_UNQUOTE(JSON_EXTRACT(new_values,'$.cate_Four'))='D01'
            """;
        Check(Convert.ToInt32(await seed.ExecuteScalarAsync()) == 1, "The fourth-category edit is recorded in the audit trail");
        Check(await auditController.Export("pdf", today, today, null, "002", null, null, null, null, null) is Microsoft.AspNetCore.Mvc.ForbidResult,
            "Audit export rejects an unassigned store");
        foreach (string format in new[] { "pdf", "xlsx" })
        {
            var file = await auditController.Export(format, today, today, null, "001", "Finance", null, null, null, null)
                as Microsoft.AspNetCore.Mvc.FileContentResult;
            byte[] expectedMagic = format == "pdf" ? "%PDF"u8.ToArray() : "PK"u8.ToArray();
            Check(file is not null && file.FileContents.AsSpan().StartsWith(expectedMagic),
                $"Audit export produces a valid {format} file signature for an authorised store");
        }
        var diagnostics = Microsoft.AspNetCore.Builder.WebApplication.CreateBuilder(
            new Microsoft.AspNetCore.Builder.WebApplicationOptions { EnvironmentName = "Production" });
        diagnostics.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = raw,
            ["CentralSessions:Enabled"] = "true",
            ["CentralSessions:AllowedOrigins:0"] = PlatformProductionSetup.PortalOrigin,
            ["PlatformAdministration:Enabled"] = "true",
            ["PlatformAdministration:TotpKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
            ["PlatformAdministration:Smtp:Host"] = "smtp.example.test",
            ["PlatformAdministration:Smtp:Port"] = "587",
            ["PlatformAdministration:Smtp:From"] = "fixture@example.test",
            ["PlatformAdministration:Smtp:Username"] = "fixture",
            ["PlatformAdministration:Smtp:Password"] = ""
        });
        var failures = new List<string>();
        Check(PlatformProductionSetup.Evaluate(diagnostics, (field, passed, _) => { if (!passed) failures.Add(field); }) is null &&
            failures.SequenceEqual(["PlatformAdministration:Smtp:Password"]),
            "Works Admin identifies the effective missing SMTP setting and rejects registration");
        Check(!PlatformProductionSetup.Configure(diagnostics),
            "Production startup uses the same Works Admin prerequisites");

        diagnostics.Configuration["PlatformAdministration:Smtp:Password"] =
            Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        diagnostics.Services.AddSingleton(rootFixtureStore);
        Check(PlatformProductionSetup.Configure(diagnostics), "Valid production configuration registers Works Admin");
        using (var diagnosticServices = diagnostics.Services.BuildServiceProvider())
            Check(diagnosticServices.GetService<PlatformAdministration>() is not null, "Works Admin DI resolves the production service");

        const string worksOwnerEmail = "works-admin-owner@example.test";
        var worksOwnerPassword = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        await rootFixtureStore.BootstrapOwnerAsync("Fixture", "Owner", worksOwnerEmail,
            new CentralPasswordHasher().Hash(worksOwnerPassword));
        Check(await PlatformAdminDiagnostics.RunAsync(diagnostics) == 0,
            "Read-only Works Admin diagnostics pass for the disposable central schema and existing owner");

        var scriptPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
            "../../../../tools/mysql/Authorize-WorksAdminEmailOtp.sql"));
        var operatorOptions = new MySqlConnectionStringBuilder(raw)
        {
            Database = CentralAuthStore.DatabaseName, AllowUserVariables = true
        };
        await using var operatorConnection = new MySqlConnection(operatorOptions.ConnectionString);
        await operatorConnection.OpenAsync();
        await using var ownerIdQuery = new MySqlCommand("SELECT id FROM tblusers WHERE email=@email", operatorConnection);
        ownerIdQuery.Parameters.AddWithValue("@email", worksOwnerEmail);
        var worksOwnerId = Convert.ToUInt64(await ownerIdQuery.ExecuteScalarAsync());
        await productionOtp.SaveAsync(selectedOtp, worksOwnerId, default);
        Check(await productionOtp.ReadAsync(default) == selectedOtp &&
            await new PlatformOtpConfiguration(rootFixtureStore).ReadAsync(default) == otpDefaults,
            "Owner policy changes persist in the production setting only");
        await using (var auditPolicy = new MySqlCommand("""
            SELECT COUNT(*) FROM tblauthenticationaudit
            WHERE actor_user_id=@actor AND event_type='PlatformOtpSettingsChanged' AND outcome='Success'
            """, operatorConnection))
        {
            auditPolicy.Parameters.AddWithValue("@actor", worksOwnerId);
            Check(Convert.ToInt32(await auditPolicy.ExecuteScalarAsync()) == 1, "Production OTP policy changes create an audit event");
        }
        await using (var pending = new MySqlCommand("""
            INSERT INTO tblplatformmfa(user_id,enrollment_digest,enrollment_until,enrollment_sent)
            VALUES (@id,UNHEX(REPEAT('AA',32)),UTC_TIMESTAMP(6)+INTERVAL 1 MINUTE,UTC_TIMESTAMP(6))
            """, operatorConnection))
        {
            pending.Parameters.AddWithValue("@id", worksOwnerId);
            await pending.ExecuteNonQueryAsync();
        }
        var script = (await File.ReadAllTextAsync(scriptPath)).Replace("SET @owner_id = 5;",
            FormattableString.Invariant($"SET @owner_id = {worksOwnerId};"));
        await using (var authorizeEmail = new MySqlCommand(script, operatorConnection))
            await authorizeEmail.ExecuteNonQueryAsync();
        await using (var verifyFactor = new MySqlCommand("""
            SELECT COUNT(*) FROM tblplatformemailmfa e JOIN tblplatformmfa m ON m.user_id=e.user_id
            WHERE e.user_id=@id AND e.authorized_at IS NOT NULL AND m.enrollment_digest IS NULL
                AND m.enrollment_until IS NULL AND m.encrypted_secret IS NULL AND m.enabled_at IS NULL
            """, operatorConnection))
        {
            verifyFactor.Parameters.AddWithValue("@id", worksOwnerId);
            Check(Convert.ToInt32(await verifyFactor.ExecuteScalarAsync()) == 1,
                "The operator script authorizes only the existing owner and clears pending authenticator enrollment");
        }

        diagnostics.Configuration["PlatformAdministration:EmailOtp:Enabled"] = "true";
        var emailPolicyFailures = new List<string>();
        Check(PlatformProductionSetup.Evaluate(diagnostics, (field, passed, _) =>
            { if (!passed) emailPolicyFailures.Add(field); }) is null &&
            emailPolicyFailures.SequenceEqual(["PlatformAdministration:EmailOtp:Key"]),
            "Works Admin refuses to enable email OTP without its separate key");
        diagnostics.Configuration["PlatformAdministration:EmailOtp:Key"] =
            Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        // A closed loopback port exercises the failure path without sending mail.
        diagnostics.Configuration["PlatformAdministration:Smtp:Host"] = "127.0.0.1";
        diagnostics.Configuration["PlatformAdministration:Smtp:Port"] = "1";
        diagnostics.Configuration["PlatformAdministration:Smtp:TimeoutSeconds"] = "1";
        Check(PlatformProductionSetup.Configure(diagnostics), "Production registers the opt-in email factor");
        using var emailServices = diagnostics.Services.BuildServiceProvider();
        var productionPlatform = emailServices.GetRequiredService<PlatformAdministration>();
        var failedDelivery = await productionPlatform.AuthenticateAsync(new(worksOwnerEmail, worksOwnerPassword, null), "login", default);
        Check(failedDelivery.Status == "EmailDeliveryFailed" && failedDelivery.Credential is null,
            "Production selects the authorized email factor and denies a session on SMTP failure");
        return;
    }

    var processing = new LegendSystems.API.Services.DataProcessingCentreService(configuration,
        Microsoft.Extensions.Logging.Abstractions.NullLogger<LegendSystems.API.Services.DataProcessingCentreService>.Instance, registryServices);
    await using (var workerDb = await processing.CreateCompanyConnectionAsync(new()
    {
        Host = expected.Server, Port = expected.Port, DatabaseName = "primary_fixture_a", Username = "unused"
    }))
    {
        await workerDb.OpenAsync();
        await using var workerAccount = new MySqlCommand("SELECT CURRENT_USER()", workerDb);
        Check(((string?)await workerAccount.ExecuteScalarAsync())?.StartsWith(expected.UserID + "@", StringComparison.Ordinal) == true,
            "Background processing connects with the configured account");
    }

    foreach (var target in new[]
    {
        new LegendSystems.API.Models.DataProcessing.ProcessingCompany { Host = expected.Server, Port = expected.Port, DatabaseName = "primary_unregistered" },
        new LegendSystems.API.Models.DataProcessing.ProcessingCompany { Host = expected.Server, Port = 3306, DatabaseName = "primary_fixture_a" }
    })
    {
        try
        {
            await using var rejected = await processing.CreateCompanyConnectionAsync(target);
            throw new Exception("The processing worker accepted an unauthorized target.");
        }
        catch (InvalidOperationException error) when (error.Message.Contains("not an active registered company", StringComparison.Ordinal))
        {
            Check(true, "Background company connection rejects an unregistered schema or mismatched endpoint");
        }
    }

    var productionProvisioning = Microsoft.AspNetCore.Builder.WebApplication.CreateBuilder(
        new Microsoft.AspNetCore.Builder.WebApplicationOptions { EnvironmentName = "Production" });
    productionProvisioning.Configuration.AddConfiguration(configuration);
    productionProvisioning.Configuration["Security:CryptoKey"] = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
    productionProvisioning.Services.AddSingleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider());
    productionProvisioning.Services.AddSingleton(rootFixtureStore);
    productionProvisioning.Services.AddSingleton(rootRegistry);
    ProductionCompanyProvisioning.Add(productionProvisioning, worksAdminEnabled: true);
    Check(!productionProvisioning.Services.Any(service => service.ServiceType == typeof(CentralCompanyProvisioning)),
        "Production company provisioning is off until explicitly enabled");
    productionProvisioning.Configuration[ProductionCompanyProvisioning.EnabledKey] = "true";
    ProductionCompanyProvisioning.Add(productionProvisioning, worksAdminEnabled: false);
    Check(!productionProvisioning.Services.Any(service => service.ServiceType == typeof(CentralCompanyProvisioning)),
        "Company provisioning requires Works Admin in Production");
    ProductionCompanyProvisioning.Add(productionProvisioning, worksAdminEnabled: true);
    using var productionServices = productionProvisioning.Services.BuildServiceProvider();
    var provisioner = productionServices.GetRequiredService<CentralCompanyProvisioning>();
    Check(await provisioner.CheckAsync("primary_fixture_new", default) == "Available" &&
        await provisioner.CheckAsync("primary_fixture_second", default) == "Available" &&
        await provisioner.CheckAsync("primary_fixture_a", default) == "DatabaseExists" &&
        await provisioner.CheckAsync("dataprocessingcentre", default) == "InvalidDatabaseName",
        "Configured-account provisioning preflight accepts new company names and rejects existing or reserved schemas");

    var newTarget = new CompanyRegistryInput("PROV1", "Provisioning fixture", null, null, null, null, null, null,
        expected.Server, (int)expected.Port, "primary_fixture_new", null, null);
    var setup = new CompanyProvisionRequest(newTarget, "ZA", "ZAR", new DateOnly(2026, 1, 1),
        12, 1, "registry@example.test", null);
    var fixtureAdminPassword = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
    var fixtureAdmin = new InitialErpAdministrator("admin", fixtureAdminPassword, fixtureAdminPassword);
    Check((await provisioner.EnqueueAsync(801, setup, default)).Status == "InvalidAdministrator" &&
        (await provisioner.EnqueueAsync(801, setup with { Administrator = fixtureAdmin with { ConfirmPassword = "mismatch" } }, default)).Status == "InvalidAdministrator",
        "Provisioning requires a confirmed administrator password");
    setup = setup with { Administrator = fixtureAdmin };
    Check((await provisioner.EnqueueAsync(801, setup with { Company = newTarget with { Port = 3306 } }, default)).Job is null &&
        (await provisioner.EnqueueAsync(801, setup with { ProvisioningUsername = "unexpected" }, default)).Job is null,
        "Provisioning rejects endpoint overrides and separate credentials");

    var provisionJobs = new Dictionary<string, Guid>(StringComparer.Ordinal);
    for (var i = 1; i <= 3; i++)
    {
        var target = newTarget with { Code = $"PROV{i}", Name = $"Provisioning fixture {i}", Database = $"primary_fixture_worker_{i}" };
        var (jobStatus, job) = await provisioner.EnqueueAsync(801, setup with { Company = target }, default);
        Check(jobStatus == "Queued" && job.HasValue, $"Provisioning queues company {i} without separate credentials");
        provisionJobs.Add(target.Database!, job!.Value);
    }
    account.CommandText = """
        SELECT COUNT(*) FROM tblcompanyprovisioning
        WHERE status='Pending' AND LEFT(endpoint_key, CHAR_LENGTH(@endpoint))=@endpoint
        """;
    account.Parameters.AddWithValue("@endpoint", $"{expected.Server}:{expected.Port}/");
    Check(Convert.ToInt32(await account.ExecuteScalarAsync()) == 3, "All queued jobs belong to the configured endpoint");
    account.CommandText = "SELECT COUNT(*) FROM tblcompanyprovisioning WHERE status='Pending' AND LOCATE(@secret,request_json)>0";
    account.Parameters.AddWithValue("@secret", fixtureAdminPassword);
    Check(Convert.ToInt32(await account.ExecuteScalarAsync()) == 0, "Queued jobs contain no plaintext administrator password");
    account.Parameters.RemoveAt("@secret");
    var expiredTarget = newTarget with { Database = "primary_fixture_retry" };
    var (_, expiredJob) = await provisioner.EnqueueAsync(801, setup with { Company = expiredTarget }, default);
    Check(expiredJob is not null, "A job is available to test unusable protected credentials");
    account.CommandText = """
        UPDATE tblcompanyprovisioning SET request_json=JSON_SET(request_json,'$.ProtectedPassword','invalid')
        WHERE public_id=@expired
        """;
    account.Parameters.AddWithValue("@expired", expiredJob!.Value.ToString("D"));
    await account.ExecuteNonQueryAsync();
    account.Parameters.RemoveAt("@expired");
    await provisioner.StartAsync(default);
    try
    {
        using var jobDeadline = new CancellationTokenSource(TimeSpan.FromMinutes(12));
        var sawSchemaProgress = false;
        foreach (var (database, job) in provisionJobs)
        {
            while (true)
            {
                var result = System.Text.Json.JsonSerializer.SerializeToElement(await provisioner.GetAsync(job, jobDeadline.Token));
                var status = result.GetProperty("status").GetString();
                if (result.GetProperty("schemaStatementsProcessed").ValueKind == System.Text.Json.JsonValueKind.Number)
                {
                    var processed = result.GetProperty("schemaStatementsProcessed").GetInt32();
                    var total = result.GetProperty("schemaStatementsTotal").GetInt32();
                    var percent = result.GetProperty("percent").GetInt32();
                    if (processed < 0 || processed > total || percent is < 20 or > 39)
                        throw new InvalidOperationException("The provisioning worker reported invalid schema progress.");
                    sawSchemaProgress |= processed > 0;
                }
                if (status is "Failed" or "Succeeded")
                {
                    Check(status == "Succeeded", $"Provisioning creates, migrates and registers {database}: {result.GetRawText()}");
                    var provisionedCompanyId = result.GetProperty("companyId").GetUInt64();
                    account.CommandText = """
                        SELECT COUNT(*) FROM tblcompanies
                        WHERE id=@newCompanyId AND database_name=@newDatabase AND status='Suspended'
                        """;
                    account.Parameters.AddWithValue("@newCompanyId", provisionedCompanyId);
                    account.Parameters.AddWithValue("@newDatabase", database);
                    Check(Convert.ToInt32(await account.ExecuteScalarAsync(jobDeadline.Token)) == 1 &&
                        await rootRegistry.FindActiveTargetAsync(expected.Server, (int)expected.Port, database, jobDeadline.Token) is null,
                        $"{database} stays inactive until explicitly approved");
                    account.Parameters.RemoveAt("@newCompanyId");
                    account.Parameters.RemoveAt("@newDatabase");

                    await using var migratedDb = new MySqlConnection(new MySqlConnectionStringBuilder(raw) { Database = database }.ConnectionString);
                    await migratedDb.OpenAsync(jobDeadline.Token);
                    await using var migration = new MySqlCommand("SELECT COUNT(*) FROM tblschema_migrations WHERE version='084'", migratedDb);
                    Check(Convert.ToInt32(await migration.ExecuteScalarAsync(jobDeadline.Token)) == 1,
                        $"V084 was applied to {database}");
                    await CompanyDefaultDataChecks.VerifyFreshAsync(migratedDb, "admin", Check, jobDeadline.Token);
                    await using var administratorCheck = new MySqlCommand("""
                        SELECT u.password, g.ERPUserGroups, g.ERPReports, g.POSCashSales, g.ERPHideCostPrice
                        FROM tblusers u JOIN tblusergroups g ON g.code=u.group_id
                        JOIN backoffice_auth.tblusercompanies a ON a.local_user_id=u.idx AND a.local_username=u.username
                        WHERE u.code='001' AND u.username='admin' AND u.admin=1 AND u.blocked=0 AND
                              g.name='ADMINISTRATOR' AND a.user_id=801 AND a.company_id=@company AND a.is_active
                        """, migratedDb);
                    administratorCheck.Parameters.AddWithValue("@company", provisionedCompanyId);
                    await using (var administratorRow = await administratorCheck.ExecuteReaderAsync(jobDeadline.Token))
                    {
                        var verifier = new LegendSystems.API.Services.LegacyPasswordDecryptor(productionProvisioning.Configuration,
                            Microsoft.Extensions.Logging.Abstractions.NullLogger<LegendSystems.API.Services.LegacyPasswordDecryptor>.Instance);
                        Check(await administratorRow.ReadAsync(jobDeadline.Token) &&
                            verifier.Verify(administratorRow.GetString(0), fixtureAdminPassword) &&
                            !verifier.Verify(administratorRow.GetString(0), expected.Password) &&
                            administratorRow.GetInt32(1) == 1 && administratorRow.GetInt32(2) == 1 &&
                            administratorRow.GetInt32(3) == 1 && administratorRow.GetInt32(4) == 0 &&
                            !await administratorRow.ReadAsync(jobDeadline.Token),
                            $"The configured password, administrator permissions and central mapping are valid for {database}");
                    }

                    var differentPassword = new InitialErpAdministrator("admin", "different-test-password", "different-test-password");
                    Check(await provisioner.RepairAdministratorAsync(801, provisionedCompanyId, differentPassword, jobDeadline.Token) ==
                        "AdministratorUnchanged", "Repair leaves an existing administrator and its password alone");
                    if (database.EndsWith("_1", StringComparison.Ordinal))
                    {
                        // Re-create the shape of a company provisioned before initialization was implemented.
                        await using var removeFixtureInitializer = new MySqlCommand("""
                            DELETE FROM backoffice_auth.tblusercompanies WHERE company_id=@company AND user_id=801;
                            DELETE FROM tblusers WHERE username='admin';
                            DELETE FROM tblusergroups WHERE code=1 AND name='ADMINISTRATOR';
                            """, migratedDb);
                        removeFixtureInitializer.Parameters.AddWithValue("@company", provisionedCompanyId);
                        await removeFixtureInitializer.ExecuteNonQueryAsync(jobDeadline.Token);
                        Check(await provisioner.RepairAdministratorAsync(801, provisionedCompanyId, fixtureAdmin, jobDeadline.Token) ==
                            "AdministratorRepaired" &&
                            await provisioner.RepairAdministratorAsync(801, provisionedCompanyId, differentPassword, jobDeadline.Token) ==
                            "AdministratorUnchanged", "Repair initializes an older company once and is idempotent");
                        await CompanyDefaultDataChecks.RepairAsync(rootFixtureStore, rootRegistry, productionProvisioning.Configuration,
                            migratedDb, provisionedCompanyId, Check, jobDeadline.Token);
                        Check(await rootRegistry.SetActiveAsync(801, provisionedCompanyId, true, jobDeadline.Token) == "Saved",
                            "The initialized company can be activated through the registry");
                        var erpSession = await registrySessions.IssueAsync(registryTokens.Access, provisionedCompanyId, jobDeadline.Token);
                        Check(erpSession is not null, "The linked central administrator can open the newly provisioned ERP company");
                        using var posServices = new ServiceCollection().AddSingleton(rootRegistry).AddSingleton(registrySessions)
                            .AddSingleton(new CompanyLicensingStore(rootFixtureStore, TimeProvider.System)).BuildServiceProvider();
                        var pos = new LegendSystemsAPI.Controllers.POS.POSAuthController(productionProvisioning.Configuration,
                            new LegendSystems.API.Services.LegacyPasswordDecryptor(productionProvisioning.Configuration,
                                Microsoft.Extensions.Logging.Abstractions.NullLogger<LegendSystems.API.Services.LegacyPasswordDecryptor>.Instance),
                            Microsoft.Extensions.Logging.Abstractions.NullLogger<LegendSystemsAPI.Controllers.POS.POSAuthController>.Instance)
                        {
                            ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext
                                { HttpContext = new DefaultHttpContext { RequestServices = posServices } }
                        };
                        var posLogin = new LegendSystemsAPI.Controllers.POS.POSAuthController.PasswordOnlyLoginRequest
                            { Password = fixtureAdminPassword, StoreNumber = "002", TillNumber = "01" };
                        Check(await pos.Login(database, posLogin) is Microsoft.AspNetCore.Mvc.ObjectResult { StatusCode: 403 },
                            "The initialized POS administrator remains restricted to assigned stores");
                        posLogin.StoreNumber = "001";
                        Check(await pos.Login(database, posLogin) is Microsoft.AspNetCore.Mvc.OkObjectResult,
                            "The newly provisioned local administrator can sign in to POS with its assigned store and till");
                        await CompanyDefaultDataChecks.CashSaleAndReportsAsync(registrySessions, rootRegistry, migratedDb,
                            (int)expected.Port, expected.Server, Check, jobDeadline.Token);
                    }
                    break;
                }
                if (provisioner.ExecuteTask is { IsCompleted: true } execution)
                {
                    await execution;
                    throw new InvalidOperationException("The provisioning worker stopped before processing its queue.");
                }
                await Task.Delay(250, jobDeadline.Token);
            }
        }
        account.CommandText = "SELECT COUNT(*) FROM mysql.user WHERE User NOT IN ('mysql.infoschema','mysql.session','mysql.sys')";
        Check(Convert.ToInt32(await account.ExecuteScalarAsync()) == 1, "Provisioning creates no additional MySQL account");
        Check(sawSchemaProgress, "The hosted worker reports progress from executed schema steps");
        System.Text.Json.JsonElement expiredStatus;
        do
        {
            expiredStatus = System.Text.Json.JsonSerializer.SerializeToElement(
                await provisioner.GetAsync(expiredJob.Value, jobDeadline.Token));
            if (expiredStatus.GetProperty("status").GetString() is "Failed" or "Succeeded") break;
            await Task.Delay(100, jobDeadline.Token);
        } while (true);
        Check(expiredStatus.GetProperty("failure").GetString() == "AdministratorCredentialsExpired" &&
            await provisioner.CheckAsync(expiredTarget.Database, default) == "Available",
            "Unusable protected credentials fail before creating a database");
        account.CommandText = "SELECT COUNT(*) FROM tblcompanyprovisioning WHERE public_id=@expired AND endpoint_key IS NULL AND request_json IS NULL";
        account.Parameters.AddWithValue("@expired", expiredJob.Value.ToString("D"));
        Check(Convert.ToInt32(await account.ExecuteScalarAsync()) == 1, "A failed preflight releases only its unused reservation and clears the protected payload");
        account.Parameters.RemoveAt("@expired");
        account.CommandText = listAccounts;
        var accountsAfter = (string?)await account.ExecuteScalarAsync();
        Check(accountsAfter == accountsBefore, "Disposable MySQL accounts after provisioning: " + accountsAfter);
    }
    finally
    {
        using var stopDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await provisioner.StopAsync(stopDeadline.Token);
    }

    await using (var turnoverDb = await rootRegistry.OpenOperationalAsync(configuredFixtureAssignment, default)
        ?? throw new InvalidOperationException("Fixture company is unavailable."))
    {
        await using var turnover = turnoverDb.CreateCommand();
        turnover.CommandText = """
            ALTER TABLE tblcustomers ADD Store VARCHAR(16), ADD Category VARCHAR(16);
            CREATE TABLE tblmultistore (Code VARCHAR(16), alias VARCHAR(16), description VARCHAR(16), CurrencySymbol VARCHAR(16));
            CREATE TABLE tblreportcustomercategory (code VARCHAR(16));
            CREATE TABLE tblsalesheader (
                ID INT, store VARCHAR(16), customer VARCHAR(16), sale_date DATETIME, doc_type INT,
                total_incl DECIMAL(12,2), total_tax DECIMAL(12,2), discount DECIMAL(12,2),
                account DECIMAL(12,2), cash DECIMAL(12,2), change_amnt DECIMAL(12,2),
                cheque DECIMAL(12,2), credit_card DECIMAL(12,2), debit_card DECIMAL(12,2),
                eft DECIMAL(12,2), voucher DECIMAL(12,2));
            """;
        await turnover.ExecuteNonQueryAsync();
        await new LegendSystems.API.Database.Migrations.V084_CreateTurnoverComparisonView().UpAsync(turnoverDb);
        var turnoverToken = System.Text.Json.JsonSerializer.SerializeToElement(
            await registrySessions.IssueAsync(registryTokens.Access, 810, default)).GetProperty("token").GetString();
        var turnoverPrincipal = new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler().ReadJwtToken(turnoverToken);
        var turnoverUser = new ClaimsPrincipal(new ClaimsIdentity(turnoverPrincipal.Claims, "Fixture"));
        var turnoverScope = await registrySessions.ValidateAsync(turnoverUser, "primary_fixture_a", default)
            ?? throw new InvalidOperationException("Turnover company session could not be validated.");
        var turnoverContext = new DefaultHttpContext { User = turnoverUser, RequestServices = registryServices };
        turnoverContext.Items[OperationalCompanySessions.ScopeItem] = turnoverScope;
        var preparation = new TurnoverComparisonPreparationController(
            Microsoft.Extensions.Logging.Abstractions.NullLogger<TurnoverComparisonPreparationController>.Instance)
        {
            ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext { HttpContext = turnoverContext }
        };
        var criteria = new TurnoverComparisonPreparationController.PrepareRequest("001", "001", "2026-01-01", "2026-12-31");
        Check(await preparation.Prepare(criteria with { StoreTo = "002" }) is Microsoft.AspNetCore.Mvc.ObjectResult { StatusCode: 403 },
            "Turnover preparation rejects an unassigned store");
        Check(await preparation.Prepare(criteria) is Microsoft.AspNetCore.Mvc.OkObjectResult,
            "Turnover preparation succeeds with an existing view");
        turnover.CommandText = "CREATE OR REPLACE VIEW view_turnover_monthly_new AS SELECT 1 AS stale";
        await turnover.ExecuteNonQueryAsync();
        Check(await preparation.Prepare(criteria) is Microsoft.AspNetCore.Mvc.OkObjectResult,
            "Repeated turnover preparation replaces a stale view");
        turnover.CommandText = "DROP VIEW view_turnover_monthly_new";
        await turnover.ExecuteNonQueryAsync();
        Check(await preparation.Prepare(criteria) is Microsoft.AspNetCore.Mvc.OkObjectResult,
            "Turnover preparation recreates a missing view");
        turnover.CommandText = "SELECT COUNT(*) FROM view_turnover_monthly_new";
        Check(Convert.ToInt32(await turnover.ExecuteScalarAsync()) == 0, "The installed turnover view is queryable");
        turnover.CommandText = """
            SELECT COUNT(*) FROM information_schema.VIEWS
            WHERE TABLE_NAME='view_turnover_monthly_new'
              AND (TABLE_SCHEMA='primary_fixture_b' OR SECURITY_TYPE<>'INVOKER')
            """;
        Check(Convert.ToInt32(await turnover.ExecuteScalarAsync()) == 0,
            "The turnover view uses invoker security and is absent from the other fixture schema");
    }

    var auditPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
        "../../../../tools/mysql/Audit-LegacyBackOfficeAccounts.sql"));
    var auditOptions = new MySqlConnectionStringBuilder(raw) { Database = CentralAuthStore.DatabaseName, AllowUserVariables = true };
    await using var auditConnection = new MySqlConnection(auditOptions.ConnectionString);
    await auditConnection.OpenAsync();
    await using (var audit = new MySqlCommand(await File.ReadAllTextAsync(auditPath), auditConnection))
    {
        await using var reader = await audit.ExecuteReaderAsync();
        var hasLegacyDependency = false;
        do { hasLegacyDependency |= await reader.ReadAsync(); }
        while (await reader.NextResultAsync());
        Check(!hasLegacyDependency, "The DBA audit reports no legacy account, definer, session or retirement candidate in the single-account fixture");
    }

    // The disposable server runner removes its entire data directory after the checks.
    return;
}

// Exercise the real SMTP transport against a loopback server that rejects submission.
var smtpListener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
smtpListener.Start();
try
{
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
    var rejection = Task.Run(async () =>
    {
        using var client = await smtpListener.AcceptTcpClientAsync(deadline.Token);
        await using var stream = client.GetStream();
        await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes("421 Local fixture rejects mail\r\n"), deadline.Token);
    });
    var smtpPort = ((System.Net.IPEndPoint)smtpListener.LocalEndpoint).Port;
    var localSmtp = CentralSmtpSettings.Create("127.0.0.1", smtpPort.ToString(), "sender@example.test", null,
        "fixture", "disposable", "3", "true")!;
    var deliveryHistory = new List<(string Purpose, string Result)>();
    using var liveTransport = new CentralOtpMailQueue(() => localSmtp,
        Microsoft.Extensions.Logging.Abstractions.NullLogger<CentralOtpMailQueue>.Instance,
        "owner@example.test", recordDelivery: (purpose, result) => deliveryHistory.Add((purpose, result)));
    Check(await liveTransport.DeliverPlatformCodeAsync("owner@example.test", "000000", DateTime.UtcNow.AddMinutes(1), deadline.Token)
        == PlatformCodeDelivery.Failed, "SMTP rejection is returned as delivery failure");
    await rejection;
    Check(await liveTransport.DeliverPlatformCodeAsync("other@example.test", "000000", DateTime.UtcNow.AddMinutes(1), deadline.Token)
        == PlatformCodeDelivery.Failed && deliveryHistory.SequenceEqual([
            ("PlatformSignIn", "Failed"), ("PlatformSignIn", "Recipient not approved")]),
        "SMTP history records both rejection and recipient-policy failure without message content");
}
finally { smtpListener.Stop(); }

const string password = "1234"; // Deliberate disposable fixture for the central password policy.
var hasher = new CentralPasswordHasher();
var hash = CentralOwnerCommand.CreatePasswordHash(password, password);
Check(hash != password && hash != hasher.Hash(password) &&
    hasher.Verify(hash, password) == PasswordVerificationResult.Success &&
    hasher.Verify(hash, password + "!") == PasswordVerificationResult.Failed, "salted password hash and verification");
Check(CentralPasswordHasher.IsSupported(" ") && CentralPasswordHasher.IsSupported(new string('a', 128)) &&
    !CentralPasswordHasher.IsSupported("") && !CentralPasswordHasher.IsSupported(new string('a', 129)),
    "central policy permits nonempty passwords through 128 characters");
var whitespaceHash = hasher.Hash(" 7 ");
Check(hasher.Verify(whitespaceHash, " 7 ") == PasswordVerificationResult.Success &&
    hasher.Verify(whitespaceHash, "7") == PasswordVerificationResult.Failed, "password whitespace is preserved exactly");
try
{
    _ = CentralOwnerCommand.CreatePasswordHash(password, "123");
    throw new Exception("Mismatched owner confirmation was accepted.");
}
catch (CentralAuthSetupException error)
{
    Check(error.Message == "Passwords do not match.", "owner confirmation returns its specific validation error");
}

var now = DateTime.UtcNow;
var active = new CentralAccount(1, true, CentralAccountStatus.Active, now, null);
Check(active.CanAuthenticate(now) &&
    !((active with { EmailVerified = false }).CanAuthenticate(now)) &&
    !((active with { ApprovedAt = null }).CanAuthenticate(now)) &&
    !((active with { LockedUntil = now.AddMinutes(1) }).CanAuthenticate(now)) &&
    (active with { LockedUntil = now.AddMinutes(-1) }).CanAuthenticate(now) &&
    Enum.GetValues<CentralAccountStatus>().Where(status => status != CentralAccountStatus.Active)
        .All(status => !(active with { Status = status }).CanAuthenticate(now)),
    "account status, verification, approval and lockout");

var assignment = new CentralCompanyAssignment(1, 3, 92, true, true);
Check(assignment.Allows(active, 3, now) && assignment.LocalUserId == 92 &&
    !assignment.Allows(active, 4, now) && !assignment.Allows(active with { Id = 2 }, 3, now) &&
    !(assignment with { CompanyIsActive = false }).Allows(active, 3, now) &&
    !(assignment with { IsActive = false }).Allows(active, 3, now), "company scope and preserved local user ID");

using var services = new ServiceCollection()
    .AddLogging().AddAuthorizationCore(CentralPlatformSecurity.AddPolicies).BuildServiceProvider();
var authorization = services.GetRequiredService<IAuthorizationService>();
async Task<bool> Authorize(string identity, string role, string policy, bool mfa = true)
{
    var claims = new List<Claim> { new(ClaimTypes.Role, role) };
    if (mfa) claims.Add(new Claim("amr", "mfa"));
    var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, identity));
    return (await authorization.AuthorizeAsync(principal, null, policy)).Succeeded;
}

const string owner = CentralPlatformSecurity.Owner;
const string admin = CentralPlatformSecurity.Admin;
const string central = CentralPlatformSecurity.IdentityType;
Check(!await Authorize("Bearer", owner, owner) &&
    !await Authorize(central, owner, owner, mfa: false) &&
    !await Authorize(central, "CompanyAdmin", admin) &&
    await Authorize(central, owner, owner) && await Authorize(central, owner, admin) &&
    await Authorize(central, admin, admin) && !await Authorize(central, admin, owner),
    "platform policy requires separate central identity, role and MFA");

var identity = CentralTokenBoundary.Create(CentralTokenBoundary.Identity);
var refresh = CentralTokenBoundary.Create(CentralTokenBoundary.Refresh);
Check(CentralTokenBoundary.Is(identity, CentralTokenBoundary.Identity) &&
    !CentralTokenBoundary.Is(identity, CentralTokenBoundary.Refresh) &&
    !CentralTokenBoundary.Is(refresh, CentralTokenBoundary.Identity) &&
    CentralTokenBoundary.AllowsCompany(active, assignment, 3, 92, "fixture_company", "fixture_company", now) &&
    !CentralTokenBoundary.AllowsCompany(active, assignment, 3, 92, "fixture_company", "different_company", now) &&
    !CentralTokenBoundary.AllowsCompany(active, assignment, 3, 93, "fixture_company", "fixture_company", now) &&
    !CentralTokenBoundary.AllowsCompany(active, assignment, 4, 92, "fixture_company", "fixture_company", now),
    "credential purposes, assignment, local user ID and company header binding");
foreach (var token in new[] { identity, refresh, CentralTokenBoundary.Create(CentralTokenBoundary.FutureCompany) })
{
    var context = new DefaultHttpContext { RequestServices = services };
    context.Request.Path = "/api/parameters";
    context.Request.Headers.Authorization = "Bearer " + token;
    await CentralTokenBoundary.RestrictOperationalUse(context, _ => throw new Exception("Operational action was reached."));
    Check(context.Response.StatusCode == 403, "central credential rejected at operational boundary");
}
var legacy = new DefaultHttpContext { RequestServices = services };
legacy.Request.Path = "/api/auth/login";
await CentralTokenBoundary.RestrictOperationalUse(legacy, _ => Task.CompletedTask);
Check(legacy.Response.StatusCode == 200, "legacy POS route passes the boundary without central database access");
var csrf = new DefaultHttpContext();
var origins = new CentralOriginRules(new(StringComparer.OrdinalIgnoreCase) { "https://erp.example.test" });
csrf.Request.Headers.Origin = "https://erp.example.test";
Check(!origins.Allows(csrf.Request), "cookie mutation requires the central request header");
csrf.Request.Headers["X-BackOffice-Central"] = "1";
Check(origins.Allows(csrf.Request), "cookie mutation permits the exact trusted Web origin");
csrf.Request.Headers.Origin = "https://other.example.test";
Check(!origins.Allows(csrf.Request), "cookie mutation rejects an untrusted Web origin");
var testSeed = System.Text.Encoding.ASCII.GetBytes("12345678901234567890");
var totp = new PlatformTotp(RandomNumberGenerator.GetBytes(32));
var envelope = totp.Protect(10, testSeed);
var wrongOwnerRejected = false;
try { _ = totp.Unprotect(11, envelope); }
catch (CryptographicException) { wrongOwnerRejected = true; }
Check(PlatformTotp.Code(testSeed, 1) == "287082" &&
    PlatformTotp.Match(testSeed, "287082", DateTimeOffset.FromUnixTimeSeconds(59), 0) == 1 &&
    PlatformTotp.Match(testSeed, "287082", DateTimeOffset.FromUnixTimeSeconds(59), 1) is null &&
    wrongOwnerRejected && totp.Unprotect(10, envelope).SequenceEqual(testSeed),
    "RFC TOTP vector, replay rejection, encrypted seed and user binding");

var licenceReference = Guid.NewGuid();
Check(CompanyLicensingStore.ReadReference(licenceReference) == licenceReference.ToString("D") &&
    CompanyLicensingStore.ReadReference(licenceReference.ToString("D")) == licenceReference.ToString("D"),
    "licence references accept both MySQL CHAR(36) reader representations");
var nullLogger = Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
var licenceRead = await CompanyLicensingPolicy.ReadForAccessAsync(
    () => throw new InvalidCastException("fixture"), nullLogger, "Fixture", 1, false);
Check(!licenceRead.Available && licenceRead.Licence is null, "licence conversion failure is isolated to the licence read");
var missingLicence = await CompanyLicensingPolicy.ReadForAccessAsync(
    () => Task.FromResult<CompanyLicence?>(null), nullLogger, "Fixture", 1, true);
Check(missingLicence.Available && missingLicence.Licence is null, "a missing licence is distinct from a failed read");
foreach (var enforce in new[] { false, true })
{
    using var licensingServices = new ServiceCollection().AddLogging()
        .AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["CompanyLicensing:Enabled"] = "true", ["CompanyLicensing:Enforce"] = enforce.ToString()
        }).Build())
        .AddSingleton(new CompanyLicensingStore(new CentralAuthStore(() => null), TimeProvider.System))
        .BuildServiceProvider();
    var licenceRequest = new DefaultHttpContext { RequestServices = licensingServices };
    licenceRequest.Response.Body = new MemoryStream();
    var scope = new CompanyScope(new AssignmentCompany(1, "Fixture", "Active", "localhost", 3306,
        "fixture", null, null), 1, 1, 1, "Fixture", "Fixture", new Dictionary<string, int>(), [], 1, false, false);
    Check(await CompanyLicensingPolicy.CheckAsync(licenceRequest, scope) == !enforce &&
        licenceRequest.Response.StatusCode == (enforce ? 503 : 200),
        $"workspace licence storage outage with enforcement {enforce}");
}

if (!args.Contains("--disposable-mysql", StringComparer.Ordinal))
{
    Console.WriteLine("MySQL integration checks require the disposable database runner.");
    return;
}

var migrationFixture = Environment.GetEnvironmentVariable("BACKOFFICE_CENTRAL_AUTH_MIGRATION_TEST_CONNECTION")
    ?? throw new InvalidOperationException("Use the disposable database runner to execute central migrations.");
var migrationOptions = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
{
    ["ConnectionStrings:DefaultConnection"] = migrationFixture
}).Build();
await LegendSystems.API.Database.CentralAuthMigrationService.RunAsync(migrationOptions, useLocalCredentials: false);
await LegendSystems.API.Database.CentralAuthMigrationService.RunAsync(migrationOptions, useLocalCredentials: false);
var store = new CentralAuthStore(() => Environment.GetEnvironmentVariable("BACKOFFICE_CENTRAL_AUTH_TEST_CONNECTION"));
var bootstrapStore = new CentralAuthStore(() => Environment.GetEnvironmentVariable("BACKOFFICE_CENTRAL_AUTH_OWNER_TEST_CONNECTION"));
async Task<bool> ProvisionAsync(string name)
{
    try
    {
        await bootstrapStore.BootstrapOwnerAsync("Fixture", "Owner", name + "@example.test", hash);
        return true;
    }
    catch (InvalidOperationException error) when (error.Message.StartsWith("Owner bootstrap is unavailable."))
    {
        return false;
    }
}

var results = await Task.WhenAll(ProvisionAsync("first"), ProvisionAsync("second"));
Check(results.Count(success => success) == 1 && !await ProvisionAsync("third"), "least-privilege owner bootstrap accepts 1234 once");
await using var db = store.CreateConnection(bootstrap: true);
await db.OpenAsync();
async Task<object?> Query(string sql)
{
    await using var command = new MySqlCommand(sql, db);
    return await command.ExecuteScalarAsync();
}
async Task<bool> Reject(string sql, params int[] errorNumbers)
{
    try { await Query(sql); return false; }
    catch (MySqlException error) when (errorNumbers.Contains(error.Number)) { return true; }
}

Check(Convert.ToInt32(await Query("SELECT COUNT(*) FROM tblcentral_schema_migrations WHERE version IN (9,10,11,12,13)")) == 5 &&
    Convert.ToString(await Query("SELECT setting_value FROM tblsystemsettings WHERE setting_key='schema_version'")) == "13",
    "central migrations V009 through V013 are recorded once and repeat safely");
const string canonicalV012 = "FF76BCD2B51076C0BE2490AD8748D155FE22A70FED4899FA86F9B7A7B881E8F2";
const string historicalV012 = "ED529804A8472E8EB7ACF133EE5E83015EF8A3EFEA5CC72315C8E642EB264938";
Check(Convert.ToString(await Query("SELECT checksum FROM tblcentral_schema_migrations WHERE version=12")) == canonicalV012,
    "a new installation records the canonical V012 digest");
// This schema belongs to the disposable runner. Simulate history created by the old Windows build.
await Query($"UPDATE tblcentral_schema_migrations SET checksum='{historicalV012}' WHERE version=12");
var appliedAt = await Query("SELECT applied_at FROM tblcentral_schema_migrations WHERE version=12");
await LegendSystems.API.Database.CentralAuthMigrationService.RunAsync(migrationOptions, useLocalCredentials: false);
Check(Convert.ToString(await Query("SELECT checksum FROM tblcentral_schema_migrations WHERE version=12")) == historicalV012 &&
    Equals(await Query("SELECT applied_at FROM tblcentral_schema_migrations WHERE version=12"), appliedAt),
    "an already applied V012 with its CRLF digest retains checksum and applied timestamp");
var unknownV012 = new string('0', 64);
await Query($"UPDATE tblcentral_schema_migrations SET checksum='{unknownV012}' WHERE version=12");
try
{
    await LegendSystems.API.Database.CentralAuthMigrationService.RunAsync(migrationOptions, useLocalCredentials: false);
    throw new Exception("An unrecognized V012 digest was accepted.");
}
catch (InvalidOperationException error) when (error.Message == "Central V012 migration checksum mismatch.")
{
    Check(Convert.ToString(await Query("SELECT checksum FROM tblcentral_schema_migrations WHERE version=12")) == unknownV012,
        "unknown V012 history still blocks startup and is preserved");
}
finally
{
    await Query($"UPDATE tblcentral_schema_migrations SET checksum='{historicalV012}' WHERE version=12");
}
if (args.Contains("--migration-checks-only", StringComparer.Ordinal)) return;

Check(Convert.ToInt32(await Query("SELECT COUNT(*) FROM tbluserroles")) == 1 &&
    Convert.ToInt32(await Query("SELECT COUNT(*) FROM tblusers WHERE mfa_required = TRUE")) == 1 &&
    Convert.ToInt32(await Query("SELECT COUNT(*) FROM tblusercompanies")) == 0 &&
    Convert.ToInt32(await Query("SELECT COUNT(*) FROM tblauthenticationaudit")) == 1,
    "owner role, MFA flag and audit without company access");
Check(await Reject("""
    INSERT INTO tblusers (first_name,last_name,email,normalized_email,password_hash,account_status)
    VALUES ('Fixture','Invalid','invalid@example.test','INVALID@EXAMPLE.TEST','fixture','Active')
    """, 3819), "database rejects an unverified active account");
Check(await Reject("""
    INSERT INTO tblusers (first_name,last_name,email,normalized_email,password_hash)
    SELECT first_name,last_name,email,normalized_email,password_hash FROM tblusers LIMIT 1
    """, 1062), "database enforces unique normalized email");
await Query("INSERT INTO tblcompanies (company_name,database_name) VALUES ('Fixture','fixture_company')");
Check(await Reject("INSERT INTO tblcompanies (company_name,database_name) VALUES ('Duplicate','FIXTURE_COMPANY')", 1062) &&
    await Reject("INSERT INTO tblcompanies (company_name,database_name) VALUES ('Invalid','backoffice_auth')", 3819),
    "company database names are unique and exclude the central schema");
Check(await Reject("""
    INSERT INTO tblusercompanies (user_id,company_id,local_user_id)
    SELECT 99999,id,5 FROM tblcompanies WHERE database_name = 'fixture_company'
    """, 1216, 1452), "company assignments reject unknown users");
Check(await Reject("""
    INSERT INTO tblusercompanies (user_id,company_id,local_user_id)
    SELECT u.id,c.id,0 FROM tblusers u CROSS JOIN tblcompanies c
    WHERE c.database_name = 'fixture_company'
    """, 3819), "company assignments reject invalid legacy IDs");
await Query("""
    INSERT INTO tblusercompanies (user_id,company_id,local_user_id)
    SELECT u.id,c.id,92 FROM tblusers u CROSS JOIN tblcompanies c
    WHERE c.database_name = 'fixture_company'
    """);
Check(Convert.ToInt32(await Query("SELECT local_user_id FROM tblusercompanies")) == 92,
    "a valid database assignment preserves the exact legacy ID");

var clock = new FixtureClock();
var mail = new FixtureMail();
var registration = new CentralRegistration(store, hasher, RandomNumberGenerator.GetBytes(32), clock, mail);
var request = new CentralRegistrationRequest("Fixture", "Applicant", "applicant@example.test",
    "+27 00 000 0000", password, password);
async Task<bool> InvalidRegistration(CentralRegistrationRequest candidate)
{
    try { await registration.RegisterAsync(candidate, default); return false; }
    catch (RegistrationValidationException) { return true; }
}
Check(await InvalidRegistration(request with { ConfirmPassword = "mismatch" }) &&
    await InvalidRegistration(request with { PhoneNumber = "invalid-number" }), "registration validates confirmation and phone");
await Task.WhenAll(registration.RegisterAsync(request, default),
    registration.RegisterAsync(request with { Email = " APPLICANT@example.test " }, default));
Check(mail.Messages.Count == 1 &&
    Convert.ToInt32(await Query("SELECT COUNT(*) FROM tblusers WHERE normalized_email = 'APPLICANT@EXAMPLE.TEST'")) == 1,
    "registration creates one account and one email under concurrent duplicate submissions");
var storedHash = (string)(await Query("SELECT password_hash FROM tblusers WHERE normalized_email = 'APPLICANT@EXAMPLE.TEST'"))!;
Check(storedHash != password && hasher.Verify(storedHash, password) == PasswordVerificationResult.Success &&
    (string?)await Query("SELECT account_status FROM tblusers WHERE normalized_email = 'APPLICANT@EXAMPLE.TEST'") == "PendingVerification",
    "registration stores a password hash and starts pending verification");
Check(mail.Messages[0].Length == 6 && mail.Messages[0].All(char.IsAsciiDigit) &&
    Convert.ToInt32(await Query("""
        SELECT COUNT(*) FROM tblemailverification WHERE LENGTH(code_digest) = 32
        AND TIMESTAMPDIFF(SECOND, created_at, expires_at) = 600
        """)) == 1, "six-digit verification codes are represented by 32-byte digests with a ten-minute expiry");

var firstCode = mail.Messages[0];
var incorrect = firstCode == "000000" ? "000001" : "000000";
var incorrectAttempts = await Task.WhenAll(Enumerable.Range(0, 5)
    .Select(_ => registration.VerifyAsync(request.Email, incorrect, default)));
Check(incorrectAttempts.All(result => !result) && !await registration.VerifyAsync(request.Email, firstCode, default) &&
    Convert.ToInt32(await Query("SELECT MAX(attempts) FROM tblemailverification")) == 5,
    "five concurrent incorrect attempts exhaust the challenge");
await registration.ResendAsync(request.Email, default);
Check(mail.Messages.Count == 1, "resend cooldown applies even after attempt exhaustion");
clock.Advance(TimeSpan.FromSeconds(60));
await Task.WhenAll(registration.ResendAsync(request.Email, default), registration.ResendAsync(request.Email, default));
Check(mail.Messages.Count == 2 && !await registration.VerifyAsync(request.Email, firstCode, default),
    "concurrent resends issue one new code and invalidate the old code");
var expired = mail.Messages[^1];
clock.Advance(TimeSpan.FromMinutes(10));
Check(!await registration.VerifyAsync(request.Email, expired, default), "an OTP expires at exactly ten minutes");

for (var i = 0; i < 5; i++)
{
    await registration.ResendAsync(request.Email, default);
    clock.Advance(TimeSpan.FromSeconds(60));
}
Check(mail.Messages.Count == 6, "at most five resends are permitted in a rolling hour");
var current = mail.Messages[^1];
var verifications = await Task.WhenAll(registration.VerifyAsync(request.Email, current, default),
    registration.VerifyAsync(request.Email, current, default));
Check(verifications.Count(result => result) == 1 && !await registration.VerifyAsync(request.Email, current, default) &&
    Convert.ToInt32(await Query("""
        SELECT COUNT(*) FROM tblusers WHERE normalized_email = 'APPLICANT@EXAMPLE.TEST'
          AND email_verified AND account_status = 'PendingApproval' AND approved_at IS NULL
        """)) == 1 &&
    Convert.ToInt32(await Query("""
        SELECT COUNT(*) FROM tblusercompanies a JOIN tblusers u ON a.user_id = u.id
        WHERE u.normalized_email = 'APPLICANT@EXAMPLE.TEST'
        """)) == 0, "verification is single-use and grants pending approval without company access");

var sessions = new CentralSessions(store, hasher, clock, TimeSpan.FromDays(7), mail);
var login = new CentralLoginRequest(request.Email, password);
Check((await sessions.LoginAsync(login, default)).Status == "PendingApproval" &&
    (await sessions.LoginAsync(login with { Password = "wrong-password" }, default)).Status == "InvalidCredentials" &&
    (await sessions.LoginAsync(login with { Email = "unknown@example.test" }, default)).Status == "InvalidCredentials",
    "central login hides account existence on bad credentials and denies pending approval");
await registration.RegisterAsync(request with { Email = "unverified@example.test" }, default);
Check((await sessions.LoginAsync(login with { Email = "unverified@example.test" }, default)).Status == "VerificationRequired",
    "central login denies an unverified account");
await Query("UPDATE tblusers SET account_status='Active',approved_at=UTC_TIMESTAMP(6) WHERE normalized_email='APPLICANT@EXAMPLE.TEST'");
var ownerMail = (string)(await Query("""
    SELECT email FROM tblusers WHERE mfa_required LIMIT 1
    """))!;
var offlineLogin = new CentralSessions(store, hasher, clock, TimeSpan.FromDays(7), delivery: null);
Check((await offlineLogin.LoginAsync(login with { Email = ownerMail }, default)).Status == "Success",
    "platform owner can sign into ordinary Web without OTP or a mail service");
for (var i = 0; i < 5; i++)
    Check((await sessions.LoginAsync(login with { Password = "wrong-password" }, default)).Status == "InvalidCredentials",
        "invalid login remains generic");
Check((await sessions.LoginAsync(login, default)).Status == "Locked", "failure limit causes temporary account lockout");
clock.Advance(TimeSpan.FromMinutes(16));
var firstSession = (await sessions.LoginAsync(login, default)).Tokens!;
Check((await sessions.ProfileAsync(firstSession.Access, default)) is { HasCompany: false } &&
    (firstSession.AccessExpiry - clock.GetUtcNow().UtcDateTime - TimeSpan.FromMinutes(15)).Duration() < TimeSpan.FromMicroseconds(1) &&
    (firstSession.RefreshExpiry - clock.GetUtcNow().UtcDateTime - TimeSpan.FromDays(7)).Duration() < TimeSpan.FromMicroseconds(1) &&
    await sessions.ProfileAsync(firstSession.Refresh, default) is null, "central login creates a scoped identity session");
clock.Advance(TimeSpan.FromMinutes(15));
Check(await sessions.ProfileAsync(firstSession.Access, default) is null, "access expires after fifteen minutes");
var rotated = (await sessions.RefreshAsync(firstSession.Refresh, default))!;
Check(rotated.Refresh != firstSession.Refresh && rotated.RefreshExpiry == firstSession.RefreshExpiry &&
    await sessions.ProfileAsync(rotated.Access, default) is not null, "refresh rotates both tokens without extending the session");
Check(await sessions.RefreshAsync(firstSession.Refresh, default) is null &&
    await sessions.RefreshAsync(rotated.Refresh, default) is null &&
    await sessions.ProfileAsync(rotated.Access, default) is null, "replayed refresh credential revokes its session");
var logout = (await sessions.LoginAsync(login, default)).Tokens!;
await sessions.LogoutAsync(logout.Refresh, default);
Check(await sessions.ProfileAsync(logout.Access, default) is null &&
    await sessions.RefreshAsync(logout.Refresh, default) is null, "logout revokes access and refresh");
var suspended = (await sessions.LoginAsync(login, default)).Tokens!;
await Query("UPDATE tblusers SET account_status='Suspended' WHERE normalized_email='APPLICANT@EXAMPLE.TEST'");
Check((await sessions.LoginAsync(login, default)).Status == "Blocked" &&
    await sessions.ProfileAsync(suspended.Access, default) is null, "suspended login and access are blocked");
await Query("UPDATE tblusers SET account_status='Active' WHERE normalized_email='APPLICANT@EXAMPLE.TEST'");
Check(await sessions.RefreshAsync(suspended.Refresh, default) is null, "reinstatement does not resurrect revoked sessions");
await Query("UPDATE tblusers SET account_status='Disabled' WHERE normalized_email='APPLICANT@EXAMPLE.TEST'");
Check((await sessions.LoginAsync(login, default)).Status == "Blocked", "disabled account cannot sign in");
await Query("UPDATE tblusers SET account_status='Active' WHERE normalized_email='APPLICANT@EXAMPLE.TEST'");
var beforeReset = (await sessions.LoginAsync(login, default)).Tokens!;
await sessions.RecoverAsync("unknown@example.test", default);
await sessions.RecoverAsync(login.Email, default);
await sessions.RecoverAsync(login.Email, default);
Check(mail.RecoveryCodes.Count == 1, "password recovery is generic, uses fake mail, and has a cooldown");
var newPassword = "7";
var reset = new CentralResetRequest(login.Email, mail.RecoveryCodes[^1], newPassword, newPassword);
var wrongCode = CentralTokenBoundary.Create("bop_");
for (var i = 0; i < 5; i++)
    if (await sessions.ResetAsync(reset with { Code = wrongCode }, default)) throw new Exception("Wrong recovery code was accepted.");
Check(!await sessions.ResetAsync(reset, default), "password recovery attempts are bounded");
clock.Advance(TimeSpan.FromMinutes(1));
await sessions.RecoverAsync(login.Email, default);
var expiringCode = mail.RecoveryCodes[^1];
clock.Advance(TimeSpan.FromMinutes(15));
Check(!await sessions.ResetAsync(reset with { Code = expiringCode }, default), "recovery code expires after fifteen minutes");
await sessions.RecoverAsync(login.Email, default);
reset = reset with { Code = mail.RecoveryCodes[^1] };
Check(await sessions.ResetAsync(reset, default) && !await sessions.ResetAsync(reset, default) &&
    await sessions.RefreshAsync(beforeReset.Refresh, default) is null &&
    (await sessions.LoginAsync(login, default)).Status == "InvalidCredentials" &&
    (await sessions.LoginAsync(login with { Password = newPassword }, default)).Tokens is not null,
    "reset is single-use, revokes sessions and replaces only the central password");
var passwordChangeSession = (await sessions.LoginAsync(login with { Password = newPassword }, default)).Tokens!;
const string changedPassword = " 0 ";
var change = new CentralPasswordChangeRequest(newPassword, changedPassword, changedPassword);
Check(!await sessions.ChangePasswordAsync(passwordChangeSession.Access, change with { ConfirmPassword = "0" }, default) &&
    await sessions.ChangePasswordAsync(passwordChangeSession.Access, change, default) &&
    await sessions.RefreshAsync(passwordChangeSession.Refresh, default) is null &&
    (await sessions.LoginAsync(login with { Password = "0" }, default)).Status == "InvalidCredentials" &&
    (await sessions.LoginAsync(login with { Password = changedPassword }, default)).Tokens is not null,
    "authenticated password change keeps surrounding whitespace and revokes sessions");
newPassword = changedPassword;

static byte[] DecodeSeed(string encoded)
{
    const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
    var bytes = new List<byte>();
    int buffer = 0, bits = 0;
    foreach (var c in encoded)
    {
        buffer = (buffer << 5) | alphabet.IndexOf(c);
        bits += 5;
        if (bits >= 8)
        {
            bits -= 8;
            bytes.Add((byte)(buffer >> bits));
        }
    }
    return bytes.ToArray();
}

var platform = new PlatformAdministration(store, hasher, totp, clock, mail,
    new PlatformEmailOtp(RandomNumberGenerator.GetBytes(32), mail, true));
var ownerInput = new PlatformCredentials(ownerMail, password, null);
var ordinaryInput = new PlatformCredentials(login.Email, newPassword, null);
Check((await platform.AuthenticateAsync(ordinaryInput, "login", default)).Status == "InvalidCredentials" &&
    await platform.ActorAsync(identity, default) is null, "ordinary central user and token cannot obtain platform access");
async Task<(string Token, string Recovery, byte[] Seed)> EnrollPlatform(PlatformCredentials input)
{
    var start = await platform.AuthenticateAsync(input, "login", default);
    Check(start.Status == "EnrollmentRequired" && start.Credential is null, "password alone cannot create a platform session");
    var proof = mail.EnrollmentCodes[^1];
    var enrollment = await platform.AuthenticateAsync(input with { Code = proof }, "enroll", default);
    Check(enrollment.Secret is not null && (await platform.AuthenticateAsync(input with { Code = proof }, "enroll", default)).Secret is null,
        "MFA enrollment requires and consumes the out-of-band proof");
    var seed = DecodeSeed(enrollment.Secret!);
    var confirmed = await platform.AuthenticateAsync(input with
    {
        Code = PlatformTotp.Code(seed, clock.GetUtcNow().ToUnixTimeSeconds() / 30)
    }, "confirm", default);
    Check(confirmed.Recovery is { Length: 8 } && confirmed.Credential is null, "MFA confirmation returns single-use recovery codes once");
    clock.Advance(TimeSpan.FromSeconds(30));
    var auth = await platform.AuthenticateAsync(input with
    {
        Code = PlatformTotp.Code(seed, clock.GetUtcNow().ToUnixTimeSeconds() / 30)
    }, "login", default);
    Check(auth.Credential is not null, "platform login requires a fresh authenticator code");
    return (auth.Credential!, confirmed.Recovery![0], seed);
}
var ownerSession = await EnrollPlatform(ownerInput);
var ownerActor = (await platform.ActorAsync(ownerSession.Token, default))!;
Check(ownerActor.Owner && !(await platform.ChangeAsync(ownerSession.Token, ownerActor.UserId,
    new("suspend", "SecurityReview", null), default)).Success, "last platform owner is protected");
var dashboard = System.Text.Json.JsonSerializer.Serialize(await platform.DashboardAsync(default));
Check(dashboard.Contains("verified") && !dashboard.Contains("password_hash"), "dashboard returns database counts without credentials");

var ordinarySession = (await sessions.LoginAsync(login with { Password = newPassword }, default)).Tokens!;
var ordinaryId = Convert.ToUInt64(await Query("SELECT id FROM tblusers WHERE normalized_email='APPLICANT@EXAMPLE.TEST'"));
Check((await platform.ChangeAsync(ownerSession.Token, ordinaryId, new("grant-admin", null, null), default)).Success &&
    await sessions.ProfileAsync(ordinarySession.Access, default) is null, "owner grants admin with recent MFA and revokes old sessions");
var adminSession = await EnrollPlatform(ordinaryInput);
var adminActor = (await platform.ActorAsync(adminSession.Token, default))!;
Check(!adminActor.Owner && !(await platform.ChangeAsync(adminSession.Token, ownerActor.UserId,
    new("suspend", "SecurityReview", null), default)).Success, "admin cannot manage owner accounts");
Check((await platform.AuthenticateAsync(ordinaryInput with
{
    Code = PlatformTotp.Code(adminSession.Seed, clock.GetUtcNow().ToUnixTimeSeconds() / 30)
}, "login", default)).Credential is null, "platform login rejects a reused TOTP code");

var pendingEmail = "pending-platform-fixture@example.test";
await registration.RegisterAsync(request with { Email = pendingEmail }, default);
var pendingId = Convert.ToUInt64(await Query("SELECT id FROM tblusers WHERE normalized_email='PENDING-PLATFORM-FIXTURE@EXAMPLE.TEST'"));
Check(!(await platform.ChangeAsync(adminSession.Token, pendingId, new("approve", null, null), default)).Success,
    "administrators cannot approve an unverified user");
Check(!(await platform.ChangeAsync(adminSession.Token, pendingId, new("grant-admin", null, null), default)).Success,
    "platform admins cannot grant platform roles");
Check(await registration.VerifyAsync(pendingEmail, mail.Messages[^1], default) &&
    (await platform.ChangeAsync(adminSession.Token, pendingId, new("approve", null, null), default)).Success,
    "admin can approve a verified pending account");
var fixtureUser = new CentralLoginRequest(pendingEmail, password);
var fixtureSession = (await sessions.LoginAsync(fixtureUser, default)).Tokens!;
Check((await platform.ChangeAsync(adminSession.Token, pendingId, new("suspend", "UserRequest", null), default)).Success &&
    await sessions.ProfileAsync(fixtureSession.Access, default) is null &&
    (await platform.ChangeAsync(adminSession.Token, pendingId, new("reactivate", null, null), default)).Success,
    "admin can suspend and reactivate a user and suspension invalidates its session");
fixtureSession = (await sessions.LoginAsync(fixtureUser, default)).Tokens!;
Check((await platform.ChangeAsync(adminSession.Token, pendingId, new("revoke", null, null), default)).Success &&
    await sessions.ProfileAsync(fixtureSession.Access, default) is null, "admin can revoke central user sessions");
await registration.RegisterAsync(request with { Email = "rejected-fixture@example.test" }, default);
var rejectedId = Convert.ToUInt64(await Query("SELECT id FROM tblusers WHERE normalized_email='REJECTED-FIXTURE@EXAMPLE.TEST'"));
Check((await platform.ChangeAsync(adminSession.Token, rejectedId, new("reject", "NotEligible", null), default)).Success,
    "pending rejection requires a recorded reason");
var backup = await platform.AuthenticateAsync(ordinaryInput with { Code = adminSession.Recovery }, "login", default);
Check(backup.Credential is not null &&
    (await platform.AuthenticateAsync(ordinaryInput with { Code = adminSession.Recovery }, "login", default)).Credential is null,
    "recovery codes are single-use");
var platformPasswordChange = new CentralPasswordChangeRequest(newPassword, "9", "9");
Check(!await platform.ChangePasswordAsync(backup.Credential!, platformPasswordChange, default) &&
    await platform.ChangePasswordAsync(adminSession.Token, platformPasswordChange, default) &&
    await platform.ActorAsync(adminSession.Token, default) is null, "administrator password change accepts one character and requires recent authenticator MFA");
clock.Advance(TimeSpan.FromSeconds(30));
var adminAfterChange = await platform.AuthenticateAsync(ordinaryInput with
{
    Password = "9", Code = PlatformTotp.Code(adminSession.Seed, clock.GetUtcNow().ToUnixTimeSeconds() / 30)
}, "login", default);
Check(adminAfterChange.Credential is not null, "administrator can sign in with a short changed password and MFA");
Check((await platform.ChangeAsync(ownerSession.Token, ordinaryId, new("remove-admin", null, null), default)).Success &&
    await platform.ActorAsync(adminSession.Token, default) is null &&
    await platform.ActorAsync(adminAfterChange.Credential, default) is null &&
    await platform.ActorAsync(backup.Credential, default) is null &&
    Convert.ToInt32(await Query("SELECT COUNT(*) FROM tblauthenticationaudit WHERE event_type='Platform:approve' AND actor_user_id IS NOT NULL")) == 1,
    "owner removes admin, sessions are revoked, and actor audit is recorded");
await platform.LogoutAsync(ownerSession.Token, default);
Check(await platform.ActorAsync(ownerSession.Token, default) is null, "platform logout revokes its credential");

var ownerId = ownerActor.UserId;
await Query($"INSERT INTO tblplatformemailmfa (user_id,authorized_at) VALUES ({ownerId},UTC_TIMESTAMP(6))");
Check((await platform.AuthenticateAsync(ownerInput, "login", default)).Status == "MfaRequired" &&
    mail.PlatformCodes.Count == 0, "TOTP policy cannot fall back to email even with an email authorization record");
await Query($"DELETE FROM tblplatformemailmfa WHERE user_id={ownerId}");
await Query($"INSERT INTO tbluserroles (user_id,role_id) SELECT {pendingId},id FROM tblroles WHERE name='PlatformAdmin'");
await Query($"INSERT INTO tblplatformemailmfa (user_id,authorized_at) VALUES ({pendingId},UTC_TIMESTAMP(6))");
var emailInput = new PlatformCredentials(pendingEmail, password, null);
var emailStart = await platform.AuthenticateAsync(emailInput, "login", default);
Check(emailStart is { Status: "EmailCodeRequired", Credential: null, CodeExpiresIn: 300 } &&
    emailStart.Destination == "p***@example.test" && mail.PlatformCodes.Count == 1,
    "authorized existing administrator receives a five-minute email challenge without a privileged session");
var initialCode = mail.PlatformCodes[^1];
var verifyEmail = emailInput with { Attempt = emailStart.Attempt, Code = initialCode };
Check((await platform.AuthenticateAsync(verifyEmail with { Attempt = CentralTokenBoundary.Create("bal_") },
    "verify-code", default)).Status == "EmailAttemptExpired", "OTP cannot be used on another login attempt");
Check((await platform.AuthenticateAsync(verifyEmail, "resend-code", default)) is { Status: "EmailSendLimited", ResendAfter: > 0 },
    "email resend enforces a 60-second cooldown");
clock.Advance(TimeSpan.FromSeconds(60));
await platform.AuthenticateAsync(verifyEmail, "resend-code", default);
Check(mail.PlatformCodes[^1] != initialCode &&
    (await platform.AuthenticateAsync(verifyEmail, "verify-code", default)).Status == "InvalidFactor",
    "resend replaces the previous code");
var verifyLatest = verifyEmail with { Code = mail.PlatformCodes[^1] };
var emailSession = await platform.AuthenticateAsync(verifyLatest, "verify-code", default);
Check(emailSession.Credential is not null && await platform.ActorAsync(emailSession.Credential, default) is not null &&
    (await platform.AuthenticateAsync(verifyLatest, "verify-code", default)).Credential is null,
    "email OTP issues a privileged session only on first successful verification");
for (var send = 3; send <= 5; send++)
{
    clock.Advance(TimeSpan.FromSeconds(60));
    emailStart = await platform.AuthenticateAsync(emailInput, "login", default);
    Check(emailStart.Status == "EmailCodeRequired", "send within the rolling limit accepted");
}
clock.Advance(TimeSpan.FromMinutes(5));
Check((await platform.AuthenticateAsync(emailInput with { Attempt = emailStart.Attempt, Code = mail.PlatformCodes[^1] },
    "verify-code", default)).Status == "EmailCodeExpired" &&
    (await platform.AuthenticateAsync(emailInput, "login", default)) is { Status: "EmailSendLimited", ResendAfter: > 0 },
    "code expires at five minutes and an account cannot send a sixth code in an hour");
clock.Advance(TimeSpan.FromHours(1));
emailStart = await platform.AuthenticateAsync(emailInput, "login", default);
var wrong = mail.PlatformCodes[^1] == "000000" ? "999999" : "000000";
for (var failure = 1; failure <= 5; failure++)
    Check((await platform.AuthenticateAsync(emailInput with { Attempt = emailStart.Attempt, Code = wrong },
        "verify-code", default)).Status == (failure == 5 ? "MfaLocked" : "InvalidFactor"), "email OTP verification attempts are limited");
Check((await platform.AuthenticateAsync(emailInput with { Attempt = emailStart.Attempt, Code = mail.PlatformCodes[^1] },
    "verify-code", default)).Credential is null, "even the correct OTP cannot pass the verification lock");

clock.Advance(TimeSpan.FromHours(1));
var adminWeb = await offlineLogin.LoginAsync(new(emailInput.Email, emailInput.Password), default);
Check(adminWeb is { Status:"Success", Tokens:not null } &&
    await platform.ActorAsync(adminWeb.Tokens.Access, default) is null,
    "platform administrator uses password-only Web sign-in without granting portal access");
var otpSettings = new PlatformOtpConfiguration(store);
await otpSettings.SaveAsync(new(2,60,5,3,false,false), ownerId, default);
var latest = await platform.AuthenticateAsync(emailInput, "login", default);
Check(latest is { Status:"EmailCodeRequired", CodeExpiresIn:120, ResendAfter:0, Credential:null },
    "Testing settings control administrator code expiry and resend timing");
for (var i = 0; i < 6; i++)
    latest = await platform.AuthenticateAsync(emailInput with { Attempt = latest.Attempt }, "resend-code", default);
Check(latest.Status == "EmailCodeRequired", "Testing sends can exceed five without a cooldown");
mail.FailPlatformDelivery = true;
var failedResend = await platform.AuthenticateAsync(emailInput with { Attempt = latest.Attempt }, "resend-code", default);
Check(failedResend is { Status:"EmailDeliveryFailed", Credential:null, Delivery:null } &&
    (await platform.AuthenticateAsync(emailInput with { Attempt=latest.Attempt, Code=mail.RejectedPlatformCode },
        "verify-code", default)).Status == "EmailCodeExpired",
    "a rejected delivery issues no success response or valid OTP");
mail.FailPlatformDelivery = false;
latest = await platform.AuthenticateAsync(emailInput with { Attempt = latest.Attempt }, "resend-code", default);
Check(latest is { Status:"EmailCodeRequired", Delivery:"LocalMailbox" },
    "resend recovers and identifies the local mailbox transport");
clock.Advance(TimeSpan.FromMinutes(2));
Check((await platform.AuthenticateAsync(emailInput with { Attempt=latest.Attempt, Code=mail.PlatformCodes[^1] },
    "verify-code", default)).Status == "EmailCodeExpired", "configured OTP still expires");
for (var failure = 1; failure <= 3; failure++)
{
    var replacementCode = await platform.AuthenticateAsync(emailInput, "login", default);
    var incorrectPlatformCode = mail.PlatformCodes[^1] == "000000" ? "999999" : "000000";
    var rejected = await platform.AuthenticateAsync(emailInput with { Attempt=replacementCode.Attempt, Code=incorrectPlatformCode },
        "verify-code", default);
    Check(rejected.Status == (failure == 3 ? "MfaLocked" : "InvalidFactor"),
        "configured OTP failures persist across newly issued codes");
}
 
var companyConnection = new MySqlConnectionStringBuilder(Environment.GetEnvironmentVariable("BACKOFFICE_COMPANY_TEST_CONNECTION")
    ?? throw new InvalidOperationException("The disposable ERP fixture connection is missing."));
var companyProbe = new CompanyConnectionProbe(companyConnection);
var registry = new CompanyRegistry(store, companyProbe, clock);
var companyDraft = new CompanyRegistryInput("FIX-01", "Fixture ERP", "Fixture Trading", "REG123", "VAT123",
    "company@example.test", "0123456789", "Fixture address", "127.0.0.1", (int)companyConnection.Port,
    companyConnection.Database, companyConnection.UserID, null);
Check(await registry.TestAsync(ownerId, null, companyDraft, default) == "Connected",
    "read-only checks accept the approved ERP schema and restricted credential");
Check(await companyProbe.TestAsync(companyDraft with { Server = "192.0.2.1" }, default) == "UnapprovedEndpoint" &&
    await companyProbe.TestAsync(companyDraft with { Database = "backoffice_auth" }, default) == "UnapprovedEndpoint" &&
    await companyProbe.TestAsync(companyDraft with { Password = "wrong-fixture-password" }, default) == "InvalidCredentials",
    "unapproved target, system schema and invalid credentials are rejected");
foreach (var (schema, expected) in new[] { ("missing_fixture", "MissingDatabase"), ("incompatible_fixture", "IncompatibleSchema") })
{
    var connection = new MySqlConnectionStringBuilder(companyConnection.ConnectionString) { Database = schema, UserID = schema };
    Check(await new CompanyConnectionProbe(connection).TestAsync(companyDraft with { Database = schema, Username = schema }, default) == expected,
        "database probe reports " + expected);
}
Check(await registry.SaveAsync(ownerId, null, companyDraft, default) == "Saved", "registers existing company");
var companyId = Convert.ToUInt64(await Query("SELECT id FROM tblcompanies WHERE company_code='FIX-01'"));
Check(await registry.SaveAsync(ownerId, null, companyDraft, default) == "DuplicateCode" &&
    await registry.SaveAsync(ownerId, null, companyDraft with { Code = "FIX-02" }, default) == "DuplicateDatabase",
    "duplicate company code and database are both rejected");
var initialCompany = (await registry.GetAsync(companyId, default))!;
Check(initialCompany.Status == "Inactive" && initialCompany.HasCredential &&
    Convert.ToInt32(await Query($"SELECT COUNT(*) FROM tblusercompanies WHERE company_id={companyId}")) == 0,
    "registration starts inactive and grants no operational company access");
Check(await registry.SaveAsync(ownerId, companyId, companyDraft with { Name = "Broken", Password = "wrong" }, default) == "InvalidCredentials" &&
    await registry.GetAsync(companyId, default) == initialCompany,
    "invalid connection changes preserve the complete saved registry record");
Check(await registry.SaveAsync(ownerId, companyId, companyDraft with { Name = "Renamed Fixture" }, default) == "Saved" &&
    (await registry.GetAsync(companyId, default)) is { Name: "Renamed Fixture", HasCredential: true },
    "edits preserve the credential when the password is blank");
Check(await registry.SetActiveAsync(ownerId, companyId, true, default) == "Saved" &&
    (await registry.GetAsync(companyId, default))?.Status == "Active" &&
    await registry.SetActiveAsync(ownerId, companyId, false, default) == "Saved" &&
    (await registry.GetAsync(companyId, default))?.Status == "Inactive",
    "company activation probes the database and deactivation preserves it");
Check(Convert.ToInt32(await Query("SELECT COUNT(*) FROM tblauthenticationaudit WHERE event_type IN ('CompanyRegistered','CompanyUpdated','CompanyActivated','CompanyDeactivated','CompanyConnectionTest')")) == 8,
    "registry actions and failures are recorded in central audit");

await Query("""
    INSERT INTO tblusers(first_name,last_name,email,normalized_email,password_hash,email_verified,approved_at,account_status)
    VALUES('Map','One','map-one@example.test','MAP-ONE@EXAMPLE.TEST','fixture',TRUE,UTC_TIMESTAMP(6),'Active'),
          ('Map','Two','map-two@example.test','MAP-TWO@EXAMPLE.TEST','fixture',TRUE,UTC_TIMESTAMP(6),'Active')
    """);
var mapOne = Convert.ToUInt64(await Query("SELECT id FROM tblusers WHERE normalized_email='MAP-ONE@EXAMPLE.TEST'"));
var mapTwo = Convert.ToUInt64(await Query("SELECT id FROM tblusers WHERE normalized_email='MAP-TWO@EXAMPLE.TEST'"));
var secondProbe = new CompanyConnectionProbe(new MySqlConnectionStringBuilder(companyConnection.ConnectionString)
    { Database = "mapping_second", UserID = "mapping_second" });
var multiRegistry = new CompanyRegistry(store, companyProbe, clock, secondProbe);
var assignmentService = new CentralCompanyAssignments(store, multiRegistry);
await Query($"""
    INSERT INTO tblcompanies(company_code,company_name,database_server,database_port,database_name,database_username,credential_reference,status)
    VALUES('MAP-02','Second mapping fixture','127.0.0.1',{companyConnection.Port},'mapping_second','mapping_second','local-provisioned-company','Active')
    """);
var secondCompanyId = Convert.ToUInt64(await Query("SELECT id FROM tblcompanies WHERE company_code='MAP-02'"));
Check(await assignmentService.UsersAsync(adminActor, mapOne, companyId, "", 1, default) is null &&
    await assignmentService.ChangeAsync(adminActor, mapOne, companyId, new(91, true), default) == "Inactive",
    "inactive companies reject ERP lookup and assignment activation");
await registry.SetActiveAsync(ownerId, companyId, true, default);
Check(await assignmentService.UsersAsync(adminActor, ownerId, companyId, "", 1, default) is null &&
    await assignmentService.ChangeAsync(adminActor, ownerId, companyId, new(91, true), default) == "Denied",
    "platform administrators cannot map platform owners");
var usersJson = System.Text.Json.JsonSerializer.Serialize(await assignmentService.UsersAsync(adminActor, mapOne, companyId, "fixture", 1, default));
Check(usersJson.Contains("Fixture permission group") && !usersJson.Contains("password", StringComparison.OrdinalIgnoreCase) &&
    await assignmentService.ChangeAsync(adminActor, mapOne, companyId, new(92, true), default) == "ErpUnavailable",
    "ERP lookup reports the existing role and blocked ERP users cannot be mapped");
Check(await assignmentService.ChangeAsync(adminActor, mapOne, companyId, new(91, true), default) == "Saved" &&
    await assignmentService.ChangeAsync(adminActor, mapOne, companyId, new(91, true), default) == "Unchanged" &&
    await assignmentService.ChangeAsync(ownerActor, mapTwo, companyId, new(91, true), default) == "Duplicate",
    "assignment is idempotent and an ERP identity cannot map to two central users in the same company");
Check(await assignmentService.ChangeAsync(adminActor, mapOne, companyId, new(93, true), default) == "Saved" &&
    await assignmentService.ChangeAsync(adminActor, mapOne, companyId, new(null, false), default) == "Saved" &&
    await assignmentService.ChangeAsync(adminActor, mapOne, companyId, new(93, true), default) == "Saved",
    "assignments can be remapped, deactivated and reactivated");
Check(await assignmentService.ChangeAsync(adminActor, mapOne, secondCompanyId, new(93, true), default) == "Saved" &&
    Convert.ToInt32(await Query($"SELECT COUNT(*) FROM tblusercompanies WHERE user_id={mapOne} AND is_active")) == 2,
    "one central user can map to the same numeric ERP ID in two independently scoped companies");
await Query($"UPDATE tblusers SET account_status='Suspended' WHERE id={mapOne}");
Check(await assignmentService.UsersAsync(adminActor, mapOne, companyId, "", 1, default) is null &&
    await assignmentService.ChangeAsync(adminActor, mapOne, companyId, new(91, true), default) == "Inactive" &&
    System.Text.Json.JsonSerializer.Serialize(await assignmentService.ListAsync(adminActor, mapOne, default)).Contains("Central account inactive"),
    "suspended central users cannot receive active mappings and details show their effective status");
Check(Convert.ToInt32(await Query($"SELECT COUNT(*) FROM tblauthenticationaudit WHERE subject_user_id={mapOne} AND event_type LIKE 'CompanyAssignment%'")) == 5,
    "assignment changes are recorded in central audit");

await Query($"UPDATE tblusers SET account_status='Active',password_hash='{hasher.Hash(password)}' WHERE id={mapOne}");
var centralForCompany = new CentralSessions(store, hasher, TimeProvider.System, TimeSpan.FromDays(7), mail);
var parentTokens = (await centralForCompany.LoginAsync(new("map-one@example.test", password), default)).Tokens!;
var signingKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
var config = new Microsoft.Extensions.Configuration.ConfigurationBuilder().AddInMemoryCollection(
    new Dictionary<string,string?> { ["Jwt:Key"]=signingKey, ["Jwt:Issuer"]="Fixture", ["Jwt:Audience"]="FixtureERP" }).Build();
var scoped = new OperationalCompanySessions(store, registry, config, TimeProvider.System, companyConnection.Database);
string? issuedFixtureToken = null;
async Task<ClaimsPrincipal> IssueCompany()
{
    var result = await scoped.IssueAsync(parentTokens.Access, companyId, default);
    Check(result is not null, "assigned central user can exchange a Web session without an ERP password");
    var json = System.Text.Json.JsonSerializer.SerializeToElement(result);
    issuedFixtureToken = json.GetProperty("token").GetString();
    return new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler().ValidateToken(issuedFixtureToken,
        new Microsoft.IdentityModel.Tokens.TokenValidationParameters
        {
            ValidIssuer = "Fixture", ValidAudience = "FixtureERP.company",
            IssuerSigningKey = new Microsoft.IdentityModel.Tokens.SymmetricSecurityKey(System.Text.Encoding.UTF8.GetBytes(signingKey)),
            ValidateIssuerSigningKey = true
        }, out _);
}
var companyPrincipal = await IssueCompany();
var scopedContext = await scoped.ValidateAsync(companyPrincipal, companyConnection.Database, default);
{
    var intelligenceScope = scopedContext ?? throw new InvalidOperationException("Intelligence fixture company scope is unavailable.");
    using var intelligenceCache = new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions());
    var intelligence = new LegendSystems.API.Services.IntelligenceQuery(config, intelligenceCache,
        Microsoft.Extensions.Logging.Abstractions.NullLogger<LegendSystems.API.Services.IntelligenceQuery>.Instance, registry);
    config["Intelligence:Enabled"] = "true";
    using var intelligenceServices = new ServiceCollection().AddLogging().AddSingleton<IConfiguration>(config)
        .AddSingleton<Microsoft.Extensions.Caching.Memory.IMemoryCache>(intelligenceCache)
        .AddSingleton(intelligence).AddSingleton(registry).BuildServiceProvider();
    var intelligenceContext = new DefaultHttpContext { User = companyPrincipal, RequestServices = intelligenceServices };
    var intelligenceController = new IntelligenceController
    {
        ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext { HttpContext = intelligenceContext }
    };
    Check(await intelligenceController.Ask(new("Sales today"), default) is Microsoft.AspNetCore.Mvc.ForbidResult,
        "Intelligence requires validated company scope");
    intelligenceContext.Items[OperationalCompanySessions.ScopeItem] = intelligenceScope with
        { Permissions = new Dictionary<string, int> { ["ERPFinancialDash"] = 1, ["ERPHideCostPrice"] = 1 } };
    Check(await intelligenceController.HistoryContext(default) is Microsoft.AspNetCore.Mvc.OkObjectResult,
        "Intelligence history requires the current validated financial scope");
    var allowedHistory = System.Text.Json.JsonSerializer.Serialize(
        ((Microsoft.AspNetCore.Mvc.OkObjectResult)await intelligenceController.HistoryContext(default)).Value);
    intelligenceContext.Items[OperationalCompanySessions.ScopeItem] = intelligenceScope with
        { Permissions = new Dictionary<string, int> { ["ERPFinancialDash"] = 1, ["ERPHideCostPrice"] = 1, ["ERPEditItem"] = 1 } };
    Check(System.Text.Json.JsonSerializer.Serialize(
        ((Microsoft.AspNetCore.Mvc.OkObjectResult)await intelligenceController.HistoryContext(default)).Value) != allowedHistory,
        "Intelligence history fingerprint changes on ERP permission changes");
    await using (var reportDb = await intelligence.OpenTargetAsync(intelligenceScope, default))
    await using (var reportTx = await reportDb.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, isReadOnly: true))
    await using (var deniedWrite = new MySqlCommand("UPDATE tblsalesheader SET total_incl=total_incl WHERE 1=0", reportDb, reportTx))
    {
        try
        {
            await deniedWrite.ExecuteNonQueryAsync();
            throw new InvalidOperationException("The report transaction permitted a database write.");
        }
        catch (MySqlException ex) when (ex.Number == 1792)
        {
            Check(true, "MySQL rejects mutations through the existing operational account in read-only report transactions");
        }
    }
    Check(await intelligenceController.Ask(new("Gross profit last month"), default) is
        Microsoft.AspNetCore.Mvc.ObjectResult { StatusCode: 403 },
        "Intelligence denies gross profit when the ERP group hides cost");
    var intelligencePlan = new LegendSystems.API.Services.IntelligencePlan("sales", "total",
        new DateOnly(2026, 1, 1), new DateOnly(2026, 2, 1));
    var priorTestScope = intelligenceContext.Items[OperationalCompanySessions.ScopeItem];
    var catalogue = new LegendSystems.API.Controllers.IntelligenceCatalogueController
    {
        ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext { HttpContext = intelligenceContext }
    };
    intelligenceContext.Items[OperationalCompanySessions.ScopeItem] = intelligenceScope with { ErpAdministrator = false };
    Check(await catalogue.Catalogue(1, "tblsalesheader", default) is Microsoft.AspNetCore.Mvc.ForbidResult,
        "Intelligence catalogue denies non-administrators");
    intelligenceContext.Items[OperationalCompanySessions.ScopeItem] = intelligenceScope with { ErpAdministrator = true };
    var metadata = await catalogue.Catalogue(1, "tblsalesheader", default);
    Check(metadata is Microsoft.AspNetCore.Mvc.OkObjectResult schema &&
        System.Text.Json.JsonSerializer.Serialize(schema.Value).Contains("total_incl"),
        "Intelligence discovers actual scoped schema columns and index metadata");
    intelligenceContext.Items[OperationalCompanySessions.ScopeItem] = priorTestScope;
    var fiscalService = new LegendSystems.API.Services.FinancialPeriodService(registry);
    var fiscalRequest = LegendSystems.API.Services.FinancialPeriodService.Interpret(
        "Show sales for period 1 this financial year with the same period last year")!;
    var fiscal = await fiscalService.ResolveAsync(intelligenceScope, fiscalRequest, new(2026, 2, 2), default);
    var fiscalResult = await intelligence.ExecuteAsync(intelligenceScope, intelligencePlan with
    {
        From = fiscal.Current.From, Until = fiscal.Current.Until, Fiscal = fiscal.Current, FiscalComparison = fiscal.Previous, Compare = true
    }, default);
    Check(fiscalResult is { Total: 100m, Previous: 80m, PreviousFrom.Day: 3, PreviousUntil.Day: 3 },
        "Intelligence compares independently configured fiscal boundaries with their inclusive end dates");
    var daily = await intelligence.ExecuteAsync(intelligenceScope,
        intelligencePlan with { Group = "day", Until = new DateOnly(2026, 1, 4) }, default);
    Check(daily.Total == 100m && daily.Rows.Select(row => row.Value).SequenceEqual([100m, 0m, 0m]),
        "Intelligence daily sales reconciles fixture totals and includes dates without sales");
    var sold = await intelligence.ExecuteAsync(intelligenceScope with
        { Permissions = new Dictionary<string, int> { ["ERPFinancialDash"] = 1, ["ERPEditItem"] = 1 } },
        intelligencePlan with { Metric = "units", Group = "sold-items" }, default);
    Check(sold is { MatchCount: 1, TotalUnits: 1m, TotalNetSales: 100m,
        Rows: [{ Label: "TEST-001", Description: "Visible fixture", Value: 1m, NetSales: 100m }] },
        "Intelligence item-level report reconciles full totals without multiplying description matches");
    var actual = await intelligence.ExecuteAsync(intelligenceScope, intelligencePlan, default);
    Check(actual.Total == 100m && actual.Stores.SequenceEqual(["001"]),
        "Intelligence matches dashboard fixture sales and excludes the other store");
    var productsPlan = intelligencePlan with { Metric = "units", Group = "product" };
    var productPermissions = new Dictionary<string, int> { ["ERPFinancialDash"] = 1, ["ERPEditItem"] = 1 };
    var companySettings = $"Intelligence:Companies:{intelligenceScope.Company.Id}";
    config[$"{companySettings}:Locale"] = "en-ZA";
    config[$"{companySettings}:Currency"] = "ZAR";
    var products = await intelligence.ExecuteAsync(intelligenceScope with { Permissions = productPermissions }, productsPlan, default);
    Check(products.IncludesNetSales && products.Locale == "en-ZA" && products.Currency == "ZAR" &&
        products.Rows is [{ Label: "TEST-001", Description: "Visible fixture", Value: 1m, NetSales: 100m }],
        "Intelligence product descriptions do not duplicate sales and financial results exclude the other store");
    productPermissions.Remove("ERPFinancialDash");
    var units = await intelligence.ExecuteAsync(intelligenceScope with { Permissions = productPermissions }, productsPlan, default);
    Check(!units.IncludesNetSales && units.Rows is [{ NetSales: null, Value: 1m }],
        "Intelligence product sales amounts are withheld without financial permission");
    var stockPlan = LegendSystems.API.Services.IntelligenceQuestions.Interpret("show negative stock", new DateOnly(2026, 1, 1), null)!;
    var stockResult = await intelligence.ExecuteAsync(intelligenceScope, stockPlan, default);
    Check(stockResult is { MatchCount: 1, Rows: [{ Label: "TEST-001", Value: -4m, Description: "Visible fixture" }] },
        "Intelligence filters negative stock after assigned-store aggregation without duplicating inventory items");
    var customerPlan = LegendSystems.API.Services.IntelligenceQuestions.Interpret(
        "List all customer that bought last month", new DateOnly(2026, 2, 1), null)!;
    var buyers = await intelligence.ExecuteAsync(intelligenceScope with
        { Permissions = new Dictionary<string, int> { ["ERPFinancialDash"] = 1 } }, customerPlan, default);
    Check(buyers is { MatchCount: 1, Rows: [{ Label: "CUSTOMER-FIXTURE", Value: 1m, NetSales: 100m, LastPurchase: "2026-01-01" }] },
        "Intelligence buyer results exclude other stores and do not duplicate invoices across master rows");
    Check(await intelligenceController.Ask(new("List me all the users in the system."), default) is
        Microsoft.AspNetCore.Mvc.ObjectResult { StatusCode: 403 }, "Intelligence denies user directory without ERPUserAccount");
    intelligenceContext.Items[OperationalCompanySessions.ScopeItem] = intelligenceScope with
        { Permissions = new Dictionary<string, int> { ["ERPFinancialDash"] = 1, ["ERPUserAccount"] = 1 } };
    var directory = await LegendSystems.API.Services.IntelligenceUserDirectory.SearchAsync(intelligenceContext,
        new DateOnly(2026, 1, 1), new("blocked", null), 1, default);
    Check(directory.Rows.Any(row => row.Label == "fixture-blocked" && row.AccountStatus == "Blocked") &&
        directory.Rows.All(row => row.AccountStatus == "Blocked"), "Intelligence lists blocked ERP users through the approved company service");
    intelligenceContext.Items[OperationalCompanySessions.ScopeItem] = intelligenceScope with
        { Permissions = new Dictionary<string, int> { ["ERPFinancialDash"] = 1 } };
    Check(await intelligenceController.Ask(new("List all users"), default) is Microsoft.AspNetCore.Mvc.ObjectResult { StatusCode: 403 },
        "Intelligence revalidates user-directory permission after revocation");
    var bothStores = intelligenceScope with { Stores = ["001", "002"] };
    var documentDate = new DateOnly(2026, 2, 1);
    var documentPlan = LegendSystems.API.Services.IntelligenceQuestions.Interpret("Only tax invoices last month for store 001", documentDate, null)!;
    var invoices = await intelligence.ExecuteAsync(bothStores, documentPlan, default);
    Check(invoices is { MatchCount: 1, Rows: [{ Label: "INV-1", StoreCode: "001", Description: "Fixture buyer" }] },
        "Intelligence tax invoice scope excludes pending documents and other stores");
    var creditPlan = LegendSystems.API.Services.IntelligenceQuestions.Interpret("List credit notes last month in store 002", documentDate, null)!;
    var credits = await intelligence.ExecuteAsync(bothStores with
        { Permissions = new Dictionary<string, int> { ["ERPFinancialDash"] = 1 } }, creditPlan, default);
    Check(credits is { MatchCount: 1, Rows: [{ Label: "RETURN-2", StoreCode: "002", NetSales: -100m }] },
        "Intelligence credit notes retain the ERP sign and exclude invoices");
    var supplierPlan = LegendSystems.API.Services.IntelligenceQuestions.Interpret("List of my suppliers for store 002", documentDate, null)!;
    var suppliers = await intelligence.ExecuteAsync(bothStores, supplierPlan, default);
    Check(suppliers is { MatchCount: 1, Rows: [{ Label: "SUP-002", Description: "Restricted supplier", NetSales: null }] },
        "Intelligence supplier master lists the selected store without financial fields");
    Check(await intelligenceController.Ask(new("List customers for store 002"), default) is
        Microsoft.AspNetCore.Mvc.ObjectResult { StatusCode: 403 }, "Intelligence denies an unassigned requested store");
    var ledgerPlan = LegendSystems.API.Services.IntelligenceQuestions.Interpret(
        "Give me all the ledger accounts and there balances for store 002.", documentDate, null)!;
    var accounts = await intelligence.ExecuteAsync(bothStores, ledgerPlan, default);
    Check(accounts is { MatchCount: 1, Rows: [{ Label: "1002000", Value: 800m, StoreCode: "002", StoreName: "Restricted" }] },
        "Intelligence ledger balances reuse the ERP periods and the scoped store alias");
    Check(await intelligenceController.Ask(new("Show ledger accounts for store 001"), default) is
        Microsoft.AspNetCore.Mvc.ObjectResult { StatusCode: 403 }, "Intelligence denies ledger balances without ERPEditGL");
    Check(await intelligenceController.Ask(new("List tax invoices last month in store 001"), default) is
        Microsoft.AspNetCore.Mvc.ObjectResult { StatusCode: 403 }, "Intelligence denies tax invoice listing without ERPTaxinvoice");
    var compared = await intelligence.ExecuteAsync(intelligenceScope, intelligencePlan with
        { Compare = true, CalendarMonths = 1 }, default);
    Check(compared is { Total: 100m, Previous: 0m, ChangePercent: null, PreviousFrom.Month: 12, PreviousUntil.Month: 1 },
        "Intelligence comparison returns the equivalent prior period and no percentage against zero");
    var valuation = await intelligence.ExecuteAsync(intelligenceScope, intelligencePlan with { Metric = "stock-value", Group = "valuation" }, default);
    Check(valuation.Total == 30m, "Intelligence stock valuation is scoped to the authorized store in the ERP view");
    try
    {
        await using var denied = await intelligence.OpenTargetAsync(intelligenceScope with
            { Company = intelligenceScope.Company with { Database = "mapping_second" } }, default);
        throw new Exception("Intelligence accepted an unregistered company target.");
    }
    catch (InvalidOperationException)
    {
        Check(true, "Intelligence refuses a target outside the registered company connection");
    }
}
Check(scopedContext is { ErpUser:93, Username:"fixture-new", Group:"Fixture permission group" } &&
    scopedContext.Permissions["viewSales"] == 1 && scopedContext.Stores.SequenceEqual(["001"]),
    "scoped JWT uses mapped ERP identity, current permissions and assigned stores");
if (args.Contains("--supplier-db-report-check", StringComparer.Ordinal))
{
    using var reportServices = new ServiceCollection().AddLogging().AddSingleton(registry)
        .AddSingleton<IConfiguration>(new ConfigurationBuilder().Build()).BuildServiceProvider();
    var context = new DefaultHttpContext { RequestServices = reportServices };
    var scope = scopedContext! with
    {
        Permissions = new Dictionary<string, int>
        {
            ["ERPReports"] = 1, ["ERPReportsSuppliers"] = 1, ["ERPSupplierInvoice"] = 1, ["ERPHideCostPrice"] = 1
        }
    };
    await ReportViewerChecks.CheckSupplierDataAsync(context, scope, Check);
    return;
}
if (args.Contains("--intelligence-checks-only", StringComparer.Ordinal))
{
    var forecastDate = new DateOnly(2026, 2, 1);
    var forecastPlan = LegendSystems.API.Services.IntelligenceQuestions.Interpret("Forecast sales for the next 7 days", forecastDate, null);
    Check(forecastPlan is { Metric: "sales", Group: "forecast", ForecastDays: 7 } &&
        forecastPlan.From == forecastDate.AddDays(-84) && forecastPlan.Until == forecastDate,
        "Intelligence forecasts from 84 complete daily observations");
    decimal[] weeklySales = [100, 120, 140, 160, 180, 200, 80];
    var forecast = LegendSystems.API.Services.IntelligenceForecasting.Evaluate(
        Enumerable.Range(0, 84).Select(day => weeklySales[day % 7]).ToArray(), 7);
    Check(forecast.Method == "Weekly seasonal naive" && forecast.MeanAbsoluteError == 0 &&
        forecast.Values.SequenceEqual(weeklySales),
        "Sales forecasting selects and reproduces the observed weekly pattern");

    var personalizationScope = scopedContext! with { Permissions = new Dictionary<string, int>() };
    var controller = new LegendSystems.API.Controllers.PersonalizationController
    {
        ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext { HttpContext = new DefaultHttpContext() }
    };
    Check(await controller.Dashboard(default) is Microsoft.AspNetCore.Mvc.ForbidResult,
        "Personalization rejects requests without validated company scope");
    await using var celebrationDb = new MySqlConnection(companyConnection.ConnectionString);
    await celebrationDb.OpenAsync();
    var migrationSettings = new MySqlConnectionStringBuilder(companyConnection.ConnectionString) { UserID = "company_migration_fixture" };
    await using (var migrationDb = new MySqlConnection(migrationSettings.ConnectionString))
    {
        await migrationDb.OpenAsync();
        await using var partial = new MySqlCommand("ALTER TABLE tblusers ADD COLUMN date_of_birth DATE NULL, ADD COLUMN first_name VARCHAR(100) NULL", migrationDb);
        await partial.ExecuteNonQueryAsync();
        var migration = new LegendSystems.API.Database.Migrations.V081_AddPersonalization();
        await migration.UpAsync(migrationDb);
        await migration.UpAsync(migrationDb);
        var historyMigration = new LegendSystems.API.Database.Migrations.V083_CreateIntelligenceHistory();
        await historyMigration.UpAsync(migrationDb);
        await historyMigration.UpAsync(migrationDb);
    }
    var initial = await LegendSystems.API.Services.PersonalizationService.PreferencesAsync(celebrationDb, personalizationScope, default);
    Check(initial is { DateOfBirth: null, CelebrationsEnabled: true, ShareBirthday: false, ShareWorkAnniversary: false },
        "V081 resumes from existing columns, preserves the user and defaults birthdays to private");
    await using (var seed = new MySqlCommand("""
        UPDATE tblusers SET first_name='Fixture Name',date_of_birth='2000-12-14',employment_date='2021-12-14' WHERE idx=93;
        UPDATE tblusers SET first_name='Opted-in colleague',date_of_birth='1999-12-14',share_birthday=1 WHERE idx IN (91,92);
        INSERT INTO tbluserstores(username,store) VALUES ('fixture-erp','001'),('fixture-blocked','001');
        """, celebrationDb)) await seed.ExecuteNonQueryAsync();
    var fixedClock = new FixtureClock();
    fixedClock.Advance(new DateTimeOffset(2026, 12, 14, 5, 0, 0, TimeSpan.Zero) - fixedClock.GetUtcNow());
    var settings = $"Personalization:Companies:{personalizationScope.Company.Id}";
    config[$"{settings}:Country"] = "ZA";
    config[$"{settings}:TimeZone"] = "Africa/Johannesburg";
    config[$"{settings}:Events:0:Published"] = "true";
    config[$"{settings}:Events:0:Date"] = "2026-12-14";
    config[$"{settings}:Events:0:Title"] = "Restricted event";
    config[$"{settings}:Events:0:Store"] = "002";
    var service = new LegendSystems.API.Services.PersonalizationService(config, fixedClock);
    var welcome = await service.DashboardAsync(celebrationDb, personalizationScope, default);
    Check(welcome is { Birthday: true, AnniversaryYears: 5, Greeting: "Good morning, Fixture Name." } &&
        welcome.Events.Count(e => e.Type == "colleagueBirthday") == 1 &&
        !welcome.Events.Any(e => e.Title == "Restricted event") &&
        welcome.Events.Any(e => e.Title == "New Year's Day" && e.DaysRemaining == 18),
        "Personalization uses local identity without financial permissions and scopes shared birthdays and events");
    Check(await service.BirthdayPresentationAsync(celebrationDb, personalizationScope, false, default) &&
        !await service.BirthdayPresentationAsync(celebrationDb, personalizationScope, false, default),
        "Personalization claims a celebration only once per local day");
    await service.BirthdayPresentationAsync(celebrationDb, personalizationScope, true, default);
    await using var secondSession = new MySqlConnection(companyConnection.ConnectionString);
    await secondSession.OpenAsync();
    Check(!await service.BirthdayPresentationAsync(secondSession, personalizationScope, false, default),
        "Personalization dismissal persists across company database connections");
    await LegendSystems.API.Services.PersonalizationService.SaveAsync(celebrationDb, personalizationScope,
        new(null, null, false, false, false), default);
    Check(await LegendSystems.API.Services.PersonalizationService.PreferencesAsync(celebrationDb, personalizationScope, default) is
        { DateOfBirth: null, EmploymentDate: null, CelebrationsEnabled: false, ShareBirthday: false },
        "Personalization clears dates and persists explicit disabled preferences");
    var reportHistory = new LegendSystems.API.Services.IntelligenceHistory(registry, config);
    var historyId = Guid.NewGuid();
    var historyPlan = new LegendSystems.API.Services.IntelligencePlan("sales", "total", new(2026,1,1), new(2026,2,1));
    var historyResult = new LegendSystems.API.Services.IntelligenceResult("sales", "total", historyPlan.From, historyPlan.Until,
        100, null, null, "ZAR", "Fixture signed sales", ["001"], []);
    var historyTurn = new LegendSystems.API.Services.IntelligenceSavedTurn("January sales", historyPlan, historyResult);
    Check(await reportHistory.Append(personalizationScope, historyId, historyTurn, default) &&
        await reportHistory.Read(personalizationScope, historyId, default) is [{ Result.Total: 100m, Plan.Metric: "sales" }],
        "Intelligence restores original result and plan from MySQL");
    var historyDefinition = LegendSystems.API.Database.DatabaseMigrationService.DiscoveredMigrations.Value
        .Single(migration => migration.Version == "083");
    Check(historyDefinition is LegendSystems.API.Database.Migrations.V083_CreateIntelligenceHistory,
        "Company migration V083 is registered once and belongs to Intelligence history");
    await using (var replay = new MySqlConnection(migrationSettings.ConnectionString))
    {
        await replay.OpenAsync();
        await historyDefinition.UpAsync(replay);
    }
    var secondMigrationSettings = new MySqlConnectionStringBuilder(migrationSettings.ConnectionString)
    {
        Database = "mapping_second"
    };
    await using (var secondMigration = new MySqlConnection(secondMigrationSettings.ConnectionString))
    {
        await secondMigration.OpenAsync();
        await historyDefinition.UpAsync(secondMigration);
    }
    var otherCompanyScope = personalizationScope with
    {
        Company = new AssignmentCompany(secondCompanyId, "Second mapping fixture", "Active",
            companyConnection.Server, (int)companyConnection.Port, "mapping_second", "mapping_second", "local-provisioned-company")
    };
    var switchedHistory = new LegendSystems.API.Services.IntelligenceHistory(multiRegistry, config);
    Check(await switchedHistory.Read(otherCompanyScope, historyId, default) is null &&
        (await switchedHistory.List(otherCompanyScope, 1, "January", default)).Count == 0 &&
        await switchedHistory.Read(personalizationScope, historyId, default) is [{ Result.Total: 100m }],
        "Company switching isolates conversation history and replaying V083 preserves the stored snapshot");
    var freshHistory = new LegendSystems.API.Services.IntelligenceHistory(registry, config);
    Check((await freshHistory.List(personalizationScope,1,"January",default)).Count == 1 &&
        await freshHistory.Read(personalizationScope with { CentralUser = personalizationScope.CentralUser + 1 }, historyId, default) is null &&
        await freshHistory.Read(personalizationScope with { Stores = ["002"] }, historyId, default) is null,
        "Intelligence history is searchable across service instances and isolated by user and current store scope");
    Check(await freshHistory.Update(personalizationScope, historyId, "Renamed report", true, true, default) &&
        (await freshHistory.List(personalizationScope,1,"Renamed",default)) is [{ Pinned:true, Archived:true }],
        "Intelligence history persists rename, pin and archive");
    await freshHistory.Delete(personalizationScope, historyId, default);
    Check(await freshHistory.Read(personalizationScope, historyId, default) is null,
        "Intelligence history deletes only the saved conversation");
    await using (var seedPeriods = new MySqlCommand("""
        UPDATE tblledgerparameters
        SET StartYear = NULL, NumberPeriodsThis = NULL, NumberPeriodsLast = NULL, PeriodStart01This = '2026-07-04', PeriodEnd01This = '2026-07-31',
            CurrentPeriod = 13, PeriodStart13This = '2027-06-20', PeriodEnd13This = '2027-06-30',
            PeriodStart01Last = '2025-07-03', PeriodEnd01Last = '2025-08-02'
        WHERE ID = 1
        """, celebrationDb))
        await seedPeriods.ExecuteNonQueryAsync();
    using var periodServices = new ServiceCollection().AddSingleton(registry).BuildServiceProvider();
    var periodContext = new DefaultHttpContext { RequestServices = periodServices };
    periodContext.Items[OperationalCompanySessions.ScopeItem] = personalizationScope;
    var controllerPeriod = new LegendSystems.API.Controllers.PeriodController(
        Microsoft.Extensions.Logging.Abstractions.NullLogger<LegendSystems.API.Controllers.PeriodController>.Instance)
    {
        ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext { HttpContext = periodContext }
    };
    var currentPeriod = (Microsoft.AspNetCore.Mvc.OkObjectResult)await controllerPeriod.GetCurrentYearPeriods(default);
    var priorPeriod = (Microsoft.AspNetCore.Mvc.OkObjectResult)await controllerPeriod.GetLastYearPeriods(default);
    var currentJson = System.Text.Json.JsonSerializer.Serialize(currentPeriod.Value);
    var priorJson = System.Text.Json.JsonSerializer.Serialize(priorPeriod.Value);
    Check(currentJson.Contains("\"financialYear\":2026") && currentJson.Contains("2027-06-30") &&
        currentJson.Contains("\"IsConfiguredCurrent\":true") &&
        priorJson.Contains("\"financialYear\":2025") && priorJson.Contains("2025-07-03") && priorJson.Contains("2025-08-02"),
        "Report periods use configured date columns and period 13 when ledger year and counts are NULL");
    await using (var draftMigrationDb = new MySqlConnection(migrationSettings.ConnectionString))
    {
        await draftMigrationDb.OpenAsync();
        var draftMigration = new LegendSystems.API.Database.Migrations.V082_CreateProcurementDrafts();
        await draftMigration.UpAsync(draftMigrationDb);
        await draftMigration.UpAsync(draftMigrationDb);
    }
    using var draftServices = new ServiceCollection().AddSingleton(multiRegistry).BuildServiceProvider();
    var draftContext = new DefaultHttpContext { RequestServices = draftServices };
    var drafts = new LegendSystems.API.Controllers.ProcurementDraftsController(config)
    {
        ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext { HttpContext = draftContext }
    };
    var draftScope = personalizationScope with
    {
        Permissions = new Dictionary<string, int> { ["ERPPurchaseOrder"] = 1, ["ERPHideCostPrice"] = 0 }
    };
    draftContext.Items[OperationalCompanySessions.ScopeItem] = draftScope;
    var demandRequest = new LegendSystems.API.Services.ProcurementDemandRequest("001", "TEST-001", new(2026, 1, 1), 30, 5, 2, 30);
    var demandResponse = await drafts.Demand(demandRequest, default);
    Check(demandResponse is Microsoft.AspNetCore.Mvc.OkObjectResult
        { Value: LegendSystems.API.Services.ProcurementDemandResult { Available: 10, NetUnitsSold: 1, Status: "Excess" } } &&
        await drafts.Demand(demandRequest with { Store = "002" }, default) is Microsoft.AspNetCore.Mvc.ForbidResult,
        "Procurement demand uses the ERP stock view and assigned-store posted units");
    using var document = System.Text.Json.JsonDocument.Parse("""{"desc":"Synthetic procurement draft","items":[]}""");
    var draftId = Guid.NewGuid();
    var draftInput = new LegendSystems.API.Controllers.ProcurementDraftsController.SaveDraft("001", 0, document.RootElement);
    Check(await drafts.Save(draftId, draftInput with { Store = "002" }, default) is Microsoft.AspNetCore.Mvc.ForbidResult,
        "Procurement drafts reject an unassigned store");
    Check(await drafts.Save(draftId, draftInput, default) is Microsoft.AspNetCore.Mvc.OkObjectResult &&
        await drafts.Save(draftId, draftInput, default) is Microsoft.AspNetCore.Mvc.ConflictObjectResult,
        "Procurement creates a draft only once for an identifier");
    Check(await drafts.Save(draftId, draftInput with { Revision = 1 }, default) is Microsoft.AspNetCore.Mvc.OkObjectResult &&
        await drafts.Delete(draftId, 1, default) is Microsoft.AspNetCore.Mvc.ConflictObjectResult,
        "Procurement requires the current revision for edits and deletion");
    var own = (Microsoft.AspNetCore.Mvc.OkObjectResult)await drafts.List(1, default);
    Check(System.Text.Json.JsonSerializer.Serialize(own.Value).Contains(draftId.ToString()),
        "Procurement lists the saved draft for its owner");
    draftContext.Items[OperationalCompanySessions.ScopeItem] = draftScope with { ErpUser = 91 };
    var other = (Microsoft.AspNetCore.Mvc.OkObjectResult)await drafts.List(1, default);
    Check(!System.Text.Json.JsonSerializer.Serialize(other.Value).Contains(draftId.ToString()) &&
        await drafts.Delete(draftId, 2, default) is Microsoft.AspNetCore.Mvc.ConflictObjectResult,
        "Procurement keeps other users' draft data and writes isolated");
    draftContext.Items[OperationalCompanySessions.ScopeItem] = draftScope with { Stores = ["002"] };
    var otherStore = (Microsoft.AspNetCore.Mvc.OkObjectResult)await drafts.List(1, default);
    Check(!System.Text.Json.JsonSerializer.Serialize(otherStore.Value).Contains(draftId.ToString()),
        "Procurement list revalidates current store access");
    var otherMigration = new MySqlConnectionStringBuilder(migrationSettings.ConnectionString) { Database = "mapping_second" };
    await using (var otherDb = new MySqlConnection(otherMigration.ConnectionString))
    {
        await otherDb.OpenAsync();
        await new LegendSystems.API.Database.Migrations.V082_CreateProcurementDrafts().UpAsync(otherDb);
    }
    draftContext.Items[OperationalCompanySessions.ScopeItem] = draftScope with
    {
        Company = draftScope.Company with { Id = secondCompanyId, Database = "mapping_second", Username = "mapping_second", Reference = "local-provisioned-company" }
    };
    var otherCompany = (Microsoft.AspNetCore.Mvc.OkObjectResult)await drafts.List(1, default);
    Check(!System.Text.Json.JsonSerializer.Serialize(otherCompany.Value).Contains(draftId.ToString()),
        "Procurement isolates the same local actor and store across company databases");
    draftContext.Items[OperationalCompanySessions.ScopeItem] = draftScope;
    Check(await drafts.Delete(draftId, 2, default) is Microsoft.AspNetCore.Mvc.NoContentResult,
        "Procurement deletes the owner's current draft revision");
    return;
}

var signedIdentity = new ClaimsPrincipal(companyPrincipal.Identities.Append(new ClaimsIdentity([
    new Claim("username", "stale-name"), new Claim("admin", "1"), new Claim("groupId", "919")
])));
var compatibilityIdentity = CompanyRequestIdentity.WithErpAliases(signedIdentity, scopedContext!);
Check(compatibilityIdentity.FindFirst("username")?.Value == "fixture-new" &&
    compatibilityIdentity.FindFirst("groupId")?.Value == "1" &&
    compatibilityIdentity.FindFirst("admin")?.Value == "0" &&
    compatibilityIdentity.HasClaim(OperationalCompanySessions.PurposeClaim, OperationalCompanySessions.Purpose),
    "request-local aliases come from the verified ERP account and preserve the scoped purpose");
var legacyConnectionInvoked = false;
try
{
    await using var deniedConnection = await CompanyOperationalConnection.OpenAsync(
        new DefaultHttpContext { User = companyPrincipal },
        () => { legacyConnectionInvoked = true; return new MySqlConnection(); }, default);
    throw new Exception("A scoped connection was opened without a validated company.");
}
catch (InvalidOperationException)
{
    Check(!legacyConnectionInvoked, "unvalidated company credentials cannot fall back to the legacy connection");
}
Check(await scoped.ValidateAsync(companyPrincipal, "mapping_second", default) is null &&
    await scoped.IssueAsync(parentTokens.Access, secondCompanyId, default) is null &&
    await scoped.IssueAsync(ownerSession.Token, companyId, default) is null,
    "modified header, alternate database and platform session are rejected");
using var companyServices = new ServiceCollection().AddLogging().AddSingleton<IConfiguration>(config)
    .AddSingleton(scoped).AddSingleton(registry).BuildServiceProvider();
var efRequest = new DefaultHttpContext { User = companyPrincipal, RequestServices = companyServices };
efRequest.Items[OperationalCompanySessions.ScopeItem] = scopedContext;
var efContextAccessor = new HttpContextAccessor { HttpContext = efRequest };
try
{
    var factory = new LegendSystems.API.DataProcessing.TransactionProcessingDbContextFactory(
        new ConfigurationBuilder().Build(), efContextAccessor);
    await using var ef = await factory.CreateAsync(companyConnection.Database, default);
    var result = await ef.Database.SqlQueryRaw<string>("SELECT DATABASE() AS Value").SingleAsync();
    Check(result == companyConnection.Database, "the EF transaction factory uses the registry connection");
    try
    {
        await using var denied = await factory.CreateAsync("mapping_second", default);
        throw new Exception("A mismatched EF company was accepted.");
    }
    catch (InvalidOperationException)
    {
        Check(true, "the EF transaction factory rejects browser-selected alternate databases");
    }
}
finally { efContextAccessor.HttpContext = null; }
async Task<int> CompanyRoute(string path, string query = "", long? length = null)
{
    var test = new DefaultHttpContext { User = companyPrincipal, RequestServices = companyServices };
    test.Request.Scheme = "https";
    test.Request.Method = "GET";
    test.Request.Path = path;
    test.Request.QueryString = new QueryString(query);
    test.Request.ContentLength = length;
    test.Request.Headers["X-Company"] = companyConnection.Database;
    await CompanyScopeMiddleware.RestrictAsync(test, _ =>
    {
        Check(test.Items.ContainsKey(OperationalCompanySessions.ScopeItem), "approved request bound to validated company context");
        return Task.CompletedTask;
    });
    return test.Response.StatusCode;
}
Check(await CompanyRoute("/api/company-session/context") == 200 &&
    await CompanyRoute("/api/companydetail", "?storeCode=001") == 200 &&
    await CompanyRoute("/api/stores") == 200 &&
    await CompanyRoute("/api/stores", "?storeCode=002") == 403 &&
    await CompanyRoute("/api/customer-categories") == 200 &&
    await CompanyRoute("/api/supplier-categories") == 403 &&
    await CompanyRoute("/api/customer-categories", "?company=other") == 403 &&
    await CompanyRoute("/api/companydetail", "?storeCode=002") == 403 &&
    await CompanyRoute("/api/companydetail", "?storeCode=001&database=other") == 403 &&
    await CompanyRoute("/api/companydetail", "?storeCode=001", 2) == 403 &&
    await CompanyRoute("/api/products", "?store=001&search=TEST") == 200 &&
    await CompanyRoute("/api/products", "?store=002") == 403 &&
    await CompanyRoute("/api/products", "?store=001&store=002") == 403 &&
    await CompanyRoute("/api/products/TEST-001", "?store=001&database=other") == 403 &&
    await CompanyRoute("/api/groups", "?store=001") == 200 &&
    await CompanyRoute("/api/companyparameters/loadOld") == 403 &&
    await CompanyRoute("/api/central-admin/me") == 403,
    "company routes enforce assigned stores and reject URL/body overrides, unaudited routes and administration");
var storeRequest = new DefaultHttpContext { User = companyPrincipal, RequestServices = companyServices };
storeRequest.Request.Scheme = "https";
storeRequest.Request.Method = "GET";
storeRequest.Request.Path = "/api/stores";
storeRequest.Request.Headers["X-Company"] = companyConnection.Database;
await CompanyScopeMiddleware.RestrictAsync(storeRequest, async context =>
{
    // Empty legacy configuration ensures this exercises the approved registry connection.
    var controller = new LegendSystems.API.Controllers.StoresController(
        Microsoft.Extensions.Logging.Abstractions.NullLogger<LegendSystems.API.Controllers.StoresController>.Instance)
    {
        ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext { HttpContext = context }
    };
    var result = await controller.GetAll(default);
    var payload = (result as Microsoft.AspNetCore.Mvc.OkObjectResult)?.Value;
    var stores = payload?.GetType().GetProperty("data")?.GetValue(payload)
        as IEnumerable<LegendSystems.API.Controllers.StoreDto>;
    Check(stores is not null && stores.Select(s => s.Code).SequenceEqual(["001"]),
        "store lookup resolves the registered database and filters out unassigned stores");
});
static Microsoft.Extensions.Logging.Abstractions.NullLogger<T> NoLogger<T>() =>
    Microsoft.Extensions.Logging.Abstractions.NullLogger<T>.Instance;
async Task AssertOperationalRead(string path, string query, string expected, string? excluded,
    Func<Microsoft.AspNetCore.Mvc.ControllerContext, Task<Microsoft.AspNetCore.Mvc.IActionResult>> action,
    System.Reflection.MethodInfo? endpointAction = null)
{
    var request = new DefaultHttpContext { User = companyPrincipal, RequestServices = companyServices };
    request.Request.Scheme = "https";
    request.Request.Method = "GET";
    request.Request.Path = path;
    request.SetEndpoint(new RouteEndpoint(_ => Task.CompletedTask, RoutePatternFactory.Parse(path.TrimStart('/')),
        0, endpointAction is null ? EndpointMetadataCollection.Empty : new EndpointMetadataCollection(endpointAction.GetCustomAttributes(false)), path));
    request.Request.QueryString = new QueryString(query);
    request.Request.Headers["X-Company"] = companyConnection.Database;
    string? payload = null;
    await CompanyScopeMiddleware.RestrictAsync(request, async context =>
    {
        var result = await action(new Microsoft.AspNetCore.Mvc.ControllerContext { HttpContext = context });
        if (result is Microsoft.AspNetCore.Mvc.OkObjectResult ok)
            payload = System.Text.Json.JsonSerializer.Serialize(ok.Value);
    });
    Check(payload is not null && payload.Contains(expected) && (excluded is null || !payload.Contains(excluded)),
        $"scoped MySQL read: {path}");
}
await AssertOperationalRead("/api/products", "?store=001&search=TEST", "TEST-001", "TEST-002",
    c => new ProductsController(NoLogger<ProductsController>()) { ControllerContext = c }.GetProducts("001", "TEST"));
await AssertOperationalRead("/api/products/TEST-001", "?store=001", "TEST-001", "TEST-002",
    c => new ProductsController(NoLogger<ProductsController>()) { ControllerContext = c }.GetProduct("TEST-001", "001"));
await AssertOperationalRead("/api/products/price-list", "", "Price fixture", null,
    c => new ProductsController(NoLogger<ProductsController>()) { ControllerContext = c }.GetPriceLists());
await AssertOperationalRead("/api/productlinking/linkstore-list", "?itemCode=TEST-001", "Assigned", "Restricted",
    c => new ProductLinkingController(NoLogger<ProductLinkingController>()) { ControllerContext = c }.GetStoreLinks("TEST-001", default));
await AssertOperationalRead("/api/groups", "?store=001", "Allowed group", "Restricted group",
    c => new GroupsController(NoLogger<GroupsController>()) { ControllerContext = c }.GetByStore("001", default));
await AssertOperationalRead("/api/vat", "", "Tax fixture", null,
    c => new VatController(NoLogger<VatController>()) { ControllerContext = c }.GetAll(default));
CategoriesController Categories(Microsoft.AspNetCore.Mvc.ControllerContext c) =>
    new(NoLogger<CategoriesController>()) { ControllerContext = c };
await AssertOperationalRead("/api/categories/main", "", "Main fixture", null, c => Categories(c).GetMainCategories(default));
await AssertOperationalRead("/api/categories/sub", "", "Sub fixture", null, c => Categories(c).GetSubCategories(null, default));
await AssertOperationalRead("/api/categories/last", "", "Last fixture", null, c => Categories(c).GetLastCategories(null, default));
await AssertOperationalRead("/api/categories/fourth", "", "Fourth fixture", null, c => Categories(c).GetFourthCategories(default));
await AssertOperationalRead("/api/customer-details/list", "?storeCode=001", "Allowed customer", "Restricted customer",
    c => new CustomerDetailsController(NoLogger<CustomerDetailsController>()) { ControllerContext = c }.GetCustomers("001", null, default));
await AssertOperationalRead("/api/suppliers-details/list", "?storeCode=001", "Allowed supplier", "Restricted supplier",
    c => new SuppliersDetailsController(NoLogger<SuppliersDetailsController>()) { ControllerContext = c }.GetSuppliers("001", null, default));
await AssertOperationalRead("/api/ledger-details/list", "?storeCode=001", "Allowed ledger", "Restricted ledger",
    c => new LedgerDetailesController(NoLogger<LedgerDetailesController>()) { ControllerContext = c }.GetList("001"));
await AssertOperationalRead("/api/ledger-details/details", "?id=1", "Allowed ledger", "Restricted ledger",
    c => new LedgerDetailesController(NoLogger<LedgerDetailesController>()) { ControllerContext = c }.GetDetails(id: 1));
GeneralLedgerController GeneralLedger(Microsoft.AspNetCore.Mvc.ControllerContext c) =>
    new(NoLogger<GeneralLedgerController>()) { ControllerContext = c };
await AssertOperationalRead("/api/generalledger/accounts", "", "Allowed ledger", "Restricted ledger", c => GeneralLedger(c).GetAccounts());
await AssertOperationalRead("/api/generalledger/activity", "?period=01", "Allowed activity", "Restricted activity", c => GeneralLedger(c).GetActivity("01"));
await AssertOperationalRead("/api/generalledger/trial-balance", "?period=01", "Allowed ledger", "Restricted ledger", c => GeneralLedger(c).GetTrialBalance("01"));
var fixtureYear = DateTime.Today.Year;
await AssertOperationalRead("/api/financialstatements/report", $"?fromDate={fixtureYear}-01-01&toDate={fixtureYear}-01-31",
    "Allowed ledger", "Restricted ledger",
    c => new FinancialStatementsController(NoLogger<FinancialStatementsController>()) { ControllerContext = c }
        .GetReport(new DateTime(fixtureYear, 1, 1), new DateTime(fixtureYear, 1, 31)));
await AssertOperationalRead("/api/customer-details/details", "?id=1", "Allowed customer", "Restricted customer",
    c => new CustomerDetailsController(NoLogger<CustomerDetailsController>()) { ControllerContext = c }
        .GetCustomerDetails(1, null, null, default));
await using (var fixtureErp = await registry.OpenOperationalAsync(scopedContext!.Company, default))
{
    await using var administrator = new MySqlCommand("UPDATE tblusers SET admin=1 WHERE idx=93", fixtureErp);
    await administrator.ExecuteNonQueryAsync();
    try
    {
        await AssertOperationalRead("/api/useraccounts/groups", "", "Fixture permission group", null,
            c => new UserAccountController(NoLogger<UserAccountController>()) { ControllerContext = c }.GetGroups(default),
            typeof(UserAccountController).GetMethod(nameof(UserAccountController.GetGroups)));
        await AssertOperationalRead("/api/useraccounts/first", "", "91", null,
            c => new UserAccountController(NoLogger<UserAccountController>()) { ControllerContext = c }.GetFirstUser(default),
            typeof(UserAccountController).GetMethod(nameof(UserAccountController.GetFirstUser)));
        await AssertOperationalRead("/api/usergroups/first", "", "Fixture permission group", null,
            c => new UserGroupController(NoLogger<UserGroupController>()) { ControllerContext = c }.GetFirstUserGroup(default),
            typeof(UserGroupController).GetMethod(nameof(UserGroupController.GetFirstUserGroup)));
    }
    finally
    {
        administrator.CommandText = "UPDATE tblusers SET admin=0 WHERE idx=93";
        await administrator.ExecuteNonQueryAsync();
    }
}
var idOnly = new DefaultHttpContext { User = companyPrincipal, RequestServices = companyServices };
idOnly.Request.Scheme = "https";
idOnly.Request.Method = "GET";
idOnly.Request.Path = "/api/customer-details/details";
idOnly.Request.QueryString = new QueryString("?id=2");
idOnly.Request.Headers["X-Company"] = companyConnection.Database;
await CompanyScopeMiddleware.RestrictAsync(idOnly, async context =>
{
    var controller = new CustomerDetailsController(NoLogger<CustomerDetailsController>())
    {
        ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext { HttpContext = context }
    };
    Check(await controller.GetCustomerDetails(2, null, null, default) is Microsoft.AspNetCore.Mvc.NotFoundObjectResult,
        "an ID-only customer request cannot disclose another store's customer");
});
Check(idOnly.Response.StatusCode == 200 &&
    await CompanyRoute("/api/customer-details/details", "?id=2") == 200 &&
    await CompanyRoute("/api/suppliers-details/details", "?id=2&storeCode=002") == 403 &&
    await CompanyRoute("/api/ledger-details/details", "?id=2") == 200 &&
    await CompanyRoute("/api/ledger-details/details", "?id=2&number=1001000") == 403 &&
    await CompanyRoute("/api/generalledger/activity", "?store=002") == 403,
    "account and ledger request filters cannot select an unassigned store");
await using (var erpRoles = new MySqlConnection(companyConnection.ConnectionString))
{
    await erpRoles.OpenAsync();
    await using var changePermission = new MySqlCommand("UPDATE tblusergroups SET ERPCustomerCategory=0", erpRoles);
    await changePermission.ExecuteNonQueryAsync();
    Check(await CompanyRoute("/api/customer-categories") == 403,
        "existing company JWT cannot read customer categories after its live ERP permission is removed");
    changePermission.CommandText = "UPDATE tblusergroups SET ERPCustomerCategory=1";
    await changePermission.ExecuteNonQueryAsync();
}
await scoped.RevokeAsync(parentTokens.Access, companyId, default);
Check(await scoped.ValidateAsync(companyPrincipal, companyConnection.Database, default) is null,
    "explicit company revocation stops use");
companyPrincipal = await IssueCompany();
await Query("UPDATE tblcompanysessions SET expires_at=UTC_TIMESTAMP(6) WHERE revoked_at IS NULL");
Check(await scoped.ValidateAsync(companyPrincipal, companyConnection.Database, default) is null, "expired company sessions are rejected");
companyPrincipal = await IssueCompany();
await assignmentService.ChangeAsync(ownerActor, mapOne, companyId, new(null, false), default);
Check(await scoped.ValidateAsync(companyPrincipal, companyConnection.Database, default) is null &&
    await scoped.IssueAsync(parentTokens.Access, companyId, default) is null, "deactivated assignment blocks existing and new sessions");
await assignmentService.ChangeAsync(ownerActor, mapOne, companyId, new(93, true), default);
companyPrincipal = await IssueCompany();
await registry.SetActiveAsync(ownerId, companyId, false, default);
Check(await scoped.ValidateAsync(companyPrincipal, companyConnection.Database, default) is null, "inactive company revokes operational scope");
await registry.SetActiveAsync(ownerId, companyId, true, default);
companyPrincipal = await IssueCompany();
await using (var erpFixture = new MySqlConnection(companyConnection.ConnectionString))
{
    await erpFixture.OpenAsync();
    await using var block = new MySqlCommand("UPDATE tblusers SET blocked=1 WHERE idx=93", erpFixture);
    await block.ExecuteNonQueryAsync();
    Check(await scoped.ValidateAsync(companyPrincipal, companyConnection.Database, default) is null &&
        await scoped.IssueAsync(parentTokens.Access, companyId, default) is null, "blocked ERP identity prevents access");
    block.CommandText = "UPDATE tblusers SET idx=94,blocked=0 WHERE idx=93";
    await block.ExecuteNonQueryAsync();
    Check(await scoped.ValidateAsync(companyPrincipal, companyConnection.Database, default) is null,
        "missing mapped ERP identity prevents access");
    block.CommandText = "UPDATE tblusers SET idx=93 WHERE idx=94";
    await block.ExecuteNonQueryAsync();
}
await Query($"UPDATE tblusers SET password_hash='{hasher.Hash(password)}' WHERE id={mapTwo}");
var unassigned = (await centralForCompany.LoginAsync(new("map-two@example.test", password), default)).Tokens!;
Check(await scoped.IssueAsync(unassigned.Access, companyId, default) is null, "a central identity without a company assignment is denied");
await Query($"UPDATE tblusers SET account_status='Suspended' WHERE id={mapOne}");
Check(await scoped.ValidateAsync(companyPrincipal, companyConnection.Database, default) is null, "suspended central user loses operational access");
await Query($"UPDATE tblusers SET account_status='Active' WHERE id={mapOne}");
parentTokens = (await centralForCompany.LoginAsync(new("map-one@example.test", password), default)).Tokens!;
companyPrincipal = await IssueCompany();
var licensingStore = new CompanyLicensingStore(store, TimeProvider.System);
var limits = new SubscriptionPackageInput("Fixture Inventory", "", 10, 100, "ZAR", 50, 10, 7, 1, true, ["inventory"], 0);
var inventoryPackage = (await SubscriptionPackages.SaveAsync(db, 0, mapOne, limits, default))!.Value;
var accountsPackage = (await SubscriptionPackages.SaveAsync(db, 0, mapOne,
    limits with { Name = "Fixture Accounts", Modules = ["accounting"], MaxUsers = 1 }, default))!.Value;
Check(await licensingStore.SaveAsync(companyId, mapOne,
    new("Lifetime", null, null, null, 0, 50, 10, ["manufacturing"], null, 0, inventoryPackage), default) == "Saved",
    "register a fixture licence with nullable expiry and payment dates");
config["CompanyLicensing:Enabled"] = "true";
using var licenceAdminServices = new ServiceCollection().AddLogging().AddSingleton<IConfiguration>(config)
    .AddSingleton(licensingStore).AddSingleton(platform).BuildServiceProvider();
var licenceAdminContext = new DefaultHttpContext { RequestServices = licenceAdminServices };
licenceAdminContext.Request.Scheme = "https";
licenceAdminContext.Request.Method = "GET";
var licenceAdmin = new CentralAdminController
{
    ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext { HttpContext = licenceAdminContext }
};
var licenceResponse = await licenceAdmin.Licences(null, null, 1, default);
Check(licenceResponse is Microsoft.AspNetCore.Mvc.OkObjectResult, "licence listing action returns HTTP 200 after registration");
var licenceList = System.Text.Json.JsonSerializer.SerializeToElement(((Microsoft.AspNetCore.Mvc.OkObjectResult)licenceResponse).Value);
var licenceRows = licenceList.GetProperty("companies").EnumerateArray().ToArray();
var licensedRow = licenceRows.Single(row => row.GetProperty("id").GetUInt64() == companyId);
var unlicensedRow = licenceRows.Single(row => row.GetProperty("id").GetUInt64() == secondCompanyId);
Check(licenceRows.Any(row => row.GetProperty("id").GetUInt64() != companyId &&
    row.GetProperty("id").GetUInt64() != secondCompanyId && row.GetProperty("status").GetString() == "Unlicensed"),
    "a third registered company remains unlicensed");
var savedLicence = await licensingStore.GetAsync(companyId, default);
Check(licensedRow.GetProperty("status").GetString() == "Active" &&
    licensedRow.GetProperty("reference").GetString() == savedLicence?.Reference &&
    savedLicence is { ExpiresAt: null, LastPaymentAt: null } && savedLicence.Modules.SequenceEqual(["inventory"]) &&
    unlicensedRow.GetProperty("status").GetString() == "Unlicensed" &&
    unlicensedRow.GetProperty("reference").ValueKind == System.Text.Json.JsonValueKind.Null,
    "licence list and detail read registered CHAR(36) references and unlicensed LEFT JOIN rows");
var companyFlow = new OperationalCompanySessions(store, multiRegistry, config, TimeProvider.System, companyConnection.Database, "mapping_second");
// V010 permits a wider unsigned range than the application's validated limits.
await Query($"UPDATE tblcompanylicences SET max_users=2147483648 WHERE company_id={companyId}");
try
{
    var fallback = System.Text.Json.JsonSerializer.SerializeToElement(await companyFlow.ListAsync(parentTokens.Access, default));
    Check(fallback.GetProperty("companies").EnumerateArray().Single(row => row.GetProperty("id").GetUInt64() == companyId)
            .GetProperty("licence").ValueKind == System.Text.Json.JsonValueKind.Null &&
        await companyFlow.IssueAsync(parentTokens.Access, companyId, default) is not null,
        "a MySQL row conversion error preserves the authorised assignment and session issuance in report-only mode");
    config["CompanyLicensing:Enforce"] = "true";
    var blocked = System.Text.Json.JsonSerializer.SerializeToElement(await companyFlow.ListAsync(parentTokens.Access, default));
    Check(!blocked.GetProperty("companies").EnumerateArray().Single(row => row.GetProperty("id").GetUInt64() == companyId)
            .GetProperty("licence").GetProperty("selectable").GetBoolean() &&
        await companyFlow.IssueAsync(parentTokens.Access, companyId, default) is null,
        "the same MySQL row conversion error blocks selection and session issuance under enforcement");
}
finally
{
    config["CompanyLicensing:Enforce"] = "false";
    await Query($"UPDATE tblcompanylicences SET max_users=50 WHERE company_id={companyId}");
}
var available = System.Text.Json.JsonSerializer.SerializeToElement(await companyFlow.ListAsync(parentTokens.Access, default));
Check(available.GetProperty("companies").EnumerateArray()
    .All(row => row.GetProperty("licence").GetProperty("selectable").GetBoolean()),
    "licensing without enforcement keeps both assigned companies selectable");
config["CompanyLicensing:Enforce"] = "true";
var enforcedList = System.Text.Json.JsonSerializer.SerializeToElement(await companyFlow.ListAsync(parentTokens.Access, default));
Check(enforcedList.GetProperty("companies").EnumerateArray().Single(row => row.GetProperty("id").GetUInt64() == secondCompanyId)
        .GetProperty("licence").GetProperty("selectable").GetBoolean() &&
    await companyFlow.IssueAsync(parentTokens.Access, secondCompanyId, default) is not null &&
    CompanyLicensingPolicy.Allows(null, DateTime.UtcNow, "ReportsCatalog", "GetCatalog", "GET", "/api/reports/catalog") &&
    !CompanyLicensingPolicy.Allows(null, DateTime.UtcNow, "Purchase", "Save", "POST", "/api/purchases"),
    "strict selection permits an unlicensed assigned workspace for historical operations only");
config["CompanyLicensing:Enforce"] = "false";
Check(available.GetProperty("companies").GetArrayLength() == 2 &&
    System.Text.Json.JsonSerializer.SerializeToElement(await companyFlow.ListAsync(unassigned.Access, default))
        .GetProperty("companies").GetArrayLength() == 0, "company selector lists only eligible assignments, including zero or multiple");
var priorId = Guid.Parse(companyPrincipal.FindFirst("jti")!.Value);
await Query($"UPDATE tblcompanies SET status='Suspended' WHERE id={secondCompanyId}");
Check(await companyFlow.IssueAsync(parentTokens.Access, secondCompanyId, default, priorId) is null &&
    await companyFlow.ValidateAsync(companyPrincipal, companyConnection.Database, default) is not null,
    "failed switch preserves the previous authorized workspace");
await Query($"UPDATE tblcompanies SET status='Active' WHERE id={secondCompanyId}");
var switched = System.Text.Json.JsonSerializer.SerializeToElement(
    await companyFlow.IssueAsync(parentTokens.Access, secondCompanyId, default, priorId));
var newPrincipal = new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler().ValidateToken(
    switched.GetProperty("token").GetString(), new Microsoft.IdentityModel.Tokens.TokenValidationParameters
    {
        ValidIssuer = "Fixture", ValidAudience = "FixtureERP.company",
        IssuerSigningKey = new Microsoft.IdentityModel.Tokens.SymmetricSecurityKey(System.Text.Encoding.UTF8.GetBytes(signingKey)),
        ValidateIssuerSigningKey = true
    }, out _);
Check(await companyFlow.ValidateAsync(companyPrincipal, companyConnection.Database, default) is null &&
    await companyFlow.ValidateAsync(newPrincipal, companyConnection.Database, default) is null &&
    await companyFlow.ValidateAsync(newPrincipal, "mapping_second", default) is { Group:"Second company permission group" } newScope &&
    newScope.Stores.SequenceEqual(["002"]) && newScope.Permissions["viewSales"] == 0,
    "successful switch revokes the previous token and loads only the new company permission group and stores");
Check(Convert.ToInt32(await Query($"SELECT COUNT(*) FROM tblauthenticationaudit WHERE actor_user_id={mapOne} AND event_type='CompanySwitched'")) == 1,
    "company switch is audited");
var rotatedCompanyIdentity = await centralForCompany.RefreshAsync(parentTokens.Refresh, default);
Check(rotatedCompanyIdentity is not null &&
    await companyFlow.IssueAsync(rotatedCompanyIdentity.Access, secondCompanyId, default,
        Guid.Parse(newPrincipal.FindFirst("jti")!.Value)) is not null,
    "identity and company session renewal still work for an unlicensed assignment in report-only mode");
Check(await licensingStore.SaveAsync(secondCompanyId, mapOne,
    new("Monthly", null, null, null, 0, 0, 0, null, null, 0, accountsPackage), default) == "Saved" &&
    await licensingStore.GetAsync(secondCompanyId, default) is { } accountsLicence &&
    CompanyLicensingPolicy.Allows(accountsLicence, DateTime.UtcNow, "GeneralLedger", "GetTrialBalance", "GET", "/api/generalledger/trial-balance") &&
    !CompanyLicensingPolicy.Allows(accountsLicence, DateTime.UtcNow, "Products", "List", "GET", "/api/products"),
    "second active company has a distinct package and denies inventory");
Check(await SubscriptionPackages.SaveAsync(db, inventoryPackage, mapOne,
    limits with { Monthly = 20, Modules = ["reporting"], Revision = 1 }, default) == inventoryPackage,
    "owner edits package allocations");
var propagated = (await licensingStore.GetAsync(companyId, default))!;
Check(propagated.Modules.SequenceEqual(["reporting"]) && propagated.Package?.Monthly == 10 &&
    !CompanyLicensingPolicy.Allows(propagated, DateTime.UtcNow, "Products", "List", "GET", "/api/products"),
    "module removal applies to fresh API decisions and existing agreed charges are preserved");
Check(await licensingStore.SaveAsync(companyId, mapOne,
    new("Lifetime", null, null, null, 0, 1, 1, null, null, propagated.Revision, accountsPackage), default) == "Saved" &&
    await licensingStore.GetAsync(companyId, default) is { MaxUsers: 1 } downgraded &&
    downgraded.Modules.SequenceEqual(["accounting"]),
    "changing package safely updates modules and limits");
await centralForCompany.LogoutAsync(rotatedCompanyIdentity!.Refresh, default);
Check(await companyFlow.ValidateAsync(newPrincipal, "mapping_second", default) is null, "Web logout revokes dependent company access");
// Use a fresh session for the broader ERP HTTP suite after verifying renewal and revocation.
parentTokens = (await centralForCompany.LoginAsync(new("map-one@example.test", password), default)).Tokens!;
await IssueCompany();
var auditMigrationSettings = new MySqlConnectionStringBuilder(companyConnection.ConnectionString)
{
    UserID = "company_migration_fixture"
};
await using (var auditMigrationConnection = new MySqlConnection(auditMigrationSettings.ConnectionString))
{
    await auditMigrationConnection.OpenAsync();
    await new LegendSystems.API.Database.Migrations.V085_CreateSystemAuditTrail().UpAsync(auditMigrationConnection);
}
await CompanyHttpFixture.RunAsync(scoped, registry, signingKey, issuedFixtureToken!, companyConnection.Database, licensingStore,
    async expired => await Query($"UPDATE tblcompanylicences SET expires_at={(expired ? "UTC_TIMESTAMP(6)-INTERVAL 7 DAY" : "NULL")} WHERE company_id={companyId}"));
await using (var dashboardAudit = new MySqlConnection(companyConnection.ConnectionString))
{
    await dashboardAudit.OpenAsync();
    await using var query = new MySqlCommand("""
        SELECT COUNT(*) FROM tbldashboardconfigurationaudit
        WHERE changed_by='fixture-new' AND action_name='SAVE'
          AND JSON_UNQUOTE(JSON_EXTRACT(configuration_json,'$.DefaultStore'))='001'
        """, dashboardAudit);
    Check(Convert.ToInt32(await query.ExecuteScalarAsync()) == 1,
        "dashboard settings persist exactly one audit row with the mapped ERP actor");
}
await using (var postingAudit = new MySqlConnection(companyConnection.ConnectionString))
{
    await postingAudit.OpenAsync();
    await using var query = new MySqlCommand("""
        SELECT
          (SELECT COUNT(*) FROM tbljournals WHERE Reference='CASH-01' AND Store='001' AND UserID='fixture-new')
          + (SELECT COUNT(*) FROM tbljournals WHERE Reference='STOCK-01' AND Store='001' AND UserID='fixture-new' AND Status=0)
          + (SELECT COUNT(*) FROM tblibt WHERE Ref='STOCK-01')
          + (SELECT COUNT(*) FROM tblmultistoretrn WHERE item_code='TEST-001' AND store_code='001' AND qty_adjust_this_01<>0)
          + (SELECT COUNT(*) FROM tblledgertrn WHERE Reference='STOCK-01');

        """, postingAudit);
    Check(Convert.ToInt32(await query.ExecuteScalarAsync()) == 2,
        "cashbook and pending stock drafts use the mapped actor and rejected posting leaves balances untouched");
}

sealed class FixtureClock : TimeProvider
{
    private DateTimeOffset _now = DateTimeOffset.UtcNow;
    public override DateTimeOffset GetUtcNow() => _now;
    public void Advance(TimeSpan duration) => _now += duration;
}

sealed class FixtureMail : IOtpDelivery, IRecoveryDelivery, IPlatformEnrollmentDelivery, IPlatformCodeDelivery
{
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> _codes = new();
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> _recoveryCodes = new();
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> _enrollmentCodes = new();
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> _platformCodes = new();
    public IReadOnlyList<string> PlatformCodes => _platformCodes.ToArray();
    public bool FailPlatformDelivery { get; set; }
    public string? RejectedPlatformCode { get; private set; }
    public Task<PlatformCodeDelivery> DeliverPlatformCodeAsync(string address, string code, DateTime expiresAt, CancellationToken ct)
    {
        if (FailPlatformDelivery)
        {
            RejectedPlatformCode = code;
            return Task.FromResult(PlatformCodeDelivery.Failed);
        }
        _platformCodes.Enqueue(code);
        return Task.FromResult(PlatformCodeDelivery.LocalMailbox);
    }
    public IReadOnlyList<string> Messages => _codes.ToArray();
    public IReadOnlyList<string> RecoveryCodes => _recoveryCodes.ToArray();
    public IReadOnlyList<string> EnrollmentCodes => _enrollmentCodes.ToArray();
    public void Queue(string address, string code, DateTime expiresAt) => _codes.Enqueue(code);
    public void QueueRecovery(string address, string code, DateTime expiresAt) => _recoveryCodes.Enqueue(code);
    public void QueueEnrollment(string address, string credential, DateTime expiresAt) => _enrollmentCodes.Enqueue(credential);
}
