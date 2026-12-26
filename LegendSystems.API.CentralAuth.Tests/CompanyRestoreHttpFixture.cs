using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using LegendSystems.API.Authentication;
using LegendSystems.API.Controllers;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using MySqlConnector;

internal static class CompanyRestoreHttpFixture
{
    internal static async Task RunAsync(CentralAuthStore store, MySqlConnection central,
        MySqlConnectionStringBuilder settings, AssignmentCompany company, byte[] key, byte[] archive,
        string checkpointDirectory, Action<bool, string> check)
    {
        await store.BootstrapOwnerAsync("Restore", "Owner", "restore-owner@example.test",
            new CentralPasswordHasher().Hash("Restore-fixture-owner-password-1"));
        var platformToken = CentralTokenBoundary.Create(PlatformAdministration.PlatformToken);
        await using (var setup = central.CreateCommand())
        {
            setup.CommandText = """
                INSERT INTO tblcompanies(id,company_code,company_name,database_server,database_port,database_name,status)
                VALUES(@company,'RESTORE','Restore fixture',@host,@port,@database,'Active');
                INSERT INTO tblplatformmfa(user_id,enabled_at)
                SELECT id,UTC_TIMESTAMP(6) FROM tblusers WHERE email='restore-owner@example.test';
                INSERT INTO tblusersessions(user_id,created_at,expires_at,access_digest,access_expires_at,platform_mfa_at)
                SELECT id,UTC_TIMESTAMP(6),UTC_TIMESTAMP(6)+INTERVAL 15 MINUTE,@digest,
                    UTC_TIMESTAMP(6)+INTERVAL 15 MINUTE,UTC_TIMESTAMP(6)
                FROM tblusers WHERE email='restore-owner@example.test';
                """;
            setup.Parameters.AddWithValue("@company", company.Id);
            setup.Parameters.AddWithValue("@host", company.Server);
            setup.Parameters.AddWithValue("@port", company.Port);
            setup.Parameters.AddWithValue("@database", company.Database);
            setup.Parameters.AddWithValue("@digest", CentralTokenBoundary.Digest(platformToken));
            await setup.ExecuteNonQueryAsync();
        }

        using var rsa = RSA.Create(2048);
        var certRequest = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddIpAddress(IPAddress.Loopback);
        certRequest.CertificateExtensions.Add(names.Build());
        certRequest.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new("1.3.6.1.5.5.7.3.1") }, critical: false));
        using var generated = certRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddHours(1));
        var envelope = generated.Export(X509ContentType.Pkcs12);
        using var cert = X509CertificateLoader.LoadPkcs12(envelope, null);
        CryptographicOperations.ZeroMemory(envelope);
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.Logging.AddSimpleConsole();
        builder.Logging.SetMinimumLevel(LogLevel.Error);
        builder.Configuration["ConnectionStrings:DefaultConnection"] = settings.ConnectionString;
        builder.Configuration["CompanyBackup:RestoreSigningKey"] = Convert.ToBase64String(key);
        builder.Configuration["CompanyBackup:CheckpointDirectory"] = checkpointDirectory;
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0, endpoint => endpoint.UseHttps(cert)));
        builder.Services.AddSingleton(store);
        builder.Services.AddSingleton(new CompanyRegistry(store,
            new CompanyConnectionProbe(settings, acceptExistingAccount: true, usesPrimaryAccount: true), TimeProvider.System));
        builder.Services.AddSingleton(new PlatformAdministration(store, new CentralPasswordHasher(),
            new PlatformTotp(RandomNumberGenerator.GetBytes(32)), TimeProvider.System, new FixtureMail()));
        builder.Services.AddSingleton(new CentralOriginRules(new(StringComparer.Ordinal) { "https://restore.example.test" }));
        builder.Services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, PlatformCookieHandler>(
            CentralPlatformSecurity.IdentityType, _ => { });
        builder.Services.AddAuthorization(CentralPlatformSecurity.AddPolicies);
        builder.Services.AddRateLimiter(options => options.AddPolicy(CentralRegistrationSetup.VerificationLimit,
            _ => System.Threading.RateLimiting.RateLimitPartition.GetNoLimiter("restore-fixture")));
        builder.Services.AddCors(options => options.AddPolicy(CentralSessionsSetup.CorsPolicy, policy =>
            policy.WithOrigins("https://restore.example.test").AllowAnyHeader().AllowAnyMethod().AllowCredentials()));
        builder.Services.AddControllers().AddApplicationPart(typeof(CentralAdminController).Assembly);
        await using var app = builder.Build();
        app.UseRouting();
        app.UseCors();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseRateLimiter();
        app.MapControllers();
        await app.StartAsync();

        using var client = new HttpClient(new HttpClientHandler
        {
            UseCookies = false,
            UseProxy = false,
            ServerCertificateCustomValidationCallback = (_, remote, _, _) => remote?.GetCertHashString() == cert.GetCertHashString()
        }) { BaseAddress = new Uri(app.Urls.Single()), Timeout = TimeSpan.FromSeconds(40) };

        async Task PostRestore(HttpStatusCode expected, string confirmation, bool authenticated = true)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/central-admin/companies/{company.Id}/restore");
            request.Headers.Add("Origin", "https://restore.example.test");
            request.Headers.Add("X-BackOffice-Central", "1");
            request.Headers.Add("X-BackOffice-Restore-Confirm", confirmation);
            if (authenticated) request.Headers.Add("Cookie", $"{PlatformCookieHandler.CookieName}={platformToken}");
            request.Content = new ByteArrayContent(archive);
            request.Content.Headers.ContentType = new("application/octet-stream");
            using var response = await client.SendAsync(request);
            check(response.StatusCode == expected,
                $"HTTPS restore returns {(int)expected}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        }

        await PostRestore(HttpStatusCode.Unauthorized, $"RESTORE {company.Database}", authenticated: false);
        await PostRestore(HttpStatusCode.BadRequest, "RESTORE primary_fixture_b");
        await using (var age = new MySqlCommand("""
            UPDATE tblusersessions SET created_at=UTC_TIMESTAMP(6)-INTERVAL 11 MINUTE,
                platform_mfa_at=UTC_TIMESTAMP(6)-INTERVAL 11 MINUTE WHERE access_digest=@digest
            """, central))
        {
            age.Parameters.AddWithValue("@digest", CentralTokenBoundary.Digest(platformToken));
            await age.ExecuteNonQueryAsync();
            await PostRestore(HttpStatusCode.Forbidden, $"RESTORE {company.Database}");
            age.CommandText = "UPDATE tblusersessions SET created_at=UTC_TIMESTAMP(6), platform_mfa_at=UTC_TIMESTAMP(6) WHERE access_digest=@digest";
            await age.ExecuteNonQueryAsync();
        }

        await using (var definer = new MySqlCommand("CREATE SQL SECURITY DEFINER VIEW primary_fixture_a.blocked_restore_view AS SELECT 1 AS marker", central))
        {
            await definer.ExecuteNonQueryAsync();
            await PostRestore(HttpStatusCode.BadRequest, $"RESTORE {company.Database}");
            definer.CommandText = "DROP VIEW primary_fixture_a.blocked_restore_view";
            await definer.ExecuteNonQueryAsync();
        }
        await using (var relationship = new MySqlCommand("""
            ALTER TABLE primary_fixture_a.tblcustomers ADD PRIMARY KEY(id);
            CREATE TABLE primary_fixture_b.restore_reference(id INT PRIMARY KEY,
                CONSTRAINT fk_restore_cross_company FOREIGN KEY(id)
                REFERENCES primary_fixture_a.tblcustomers(id) ON DELETE CASCADE);
            INSERT INTO primary_fixture_b.restore_reference VALUES(1);
            """, central))
        {
            await relationship.ExecuteNonQueryAsync();
            await PostRestore(HttpStatusCode.BadRequest, $"RESTORE {company.Database}");
            relationship.CommandText = "SELECT COUNT(*) FROM primary_fixture_b.restore_reference";
            check(Convert.ToInt32(await relationship.ExecuteScalarAsync()) == 1,
                "The inbound cross-company foreign-key row was not cascaded");
            relationship.CommandText = """
                DROP TABLE primary_fixture_b.restore_reference;
                ALTER TABLE primary_fixture_a.tblcustomers DROP PRIMARY KEY;
                """;
            await relationship.ExecuteNonQueryAsync();
        }

        using (var export = new HttpRequestMessage(HttpMethod.Post,
            $"/api/central-admin/companies/{company.Id}/restore-archive"))
        {
            export.Headers.Add("Origin", "https://restore.example.test");
            export.Headers.Add("X-BackOffice-Central", "1");
            export.Headers.Add("Cookie", $"{PlatformCookieHandler.CookieName}={platformToken}");
            using var response = await client.SendAsync(export);
            check(response.IsSuccessStatusCode, "A recent platform owner can export a signed archive over HTTPS");
            archive = await response.Content.ReadAsByteArrayAsync();
        }

        await PostRestore(HttpStatusCode.OK, $"RESTORE {company.Database}");
        using var status = new HttpRequestMessage(HttpMethod.Get, $"/api/central-admin/companies/{company.Id}/restore-status");
        status.Headers.Add("Cookie", $"{PlatformCookieHandler.CookieName}={platformToken}");
        using var statusResponse = await client.SendAsync(status);
        var body = await statusResponse.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        check(statusResponse.IsSuccessStatusCode && body.GetProperty("stage").GetString() == "Completed",
            "HTTPS platform restore reports its completed status");
        await using var audit = new MySqlCommand("""
            SELECT COUNT(*) FROM tblauthenticationaudit
            WHERE event_type IN ('CompanyRestore','CompanyRestoreArchive') AND outcome='Completed' AND reason=@reason
            """, central);
        audit.Parameters.AddWithValue("@reason", $"Company:{company.Id}");
        check(Convert.ToInt32(await audit.ExecuteScalarAsync()) == 2,
            "Central audit records successful archive export and restore");
    }
}
