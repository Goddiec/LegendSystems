using LegendSystems.API.Authentication;
using LegendSystems.API.Controllers;
using LegendSystems.API.Controllers.POS;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;

internal static class CompanyDefaultDataChecks
{
    internal static async Task VerifyFreshAsync(MySqlConnection db, string administrator, Action<bool, string> check, CancellationToken ct)
    {
        await using var command = new MySqlCommand("""
            SELECT (SELECT COUNT(*) FROM tblmultistore WHERE code='001')=1
               AND (SELECT COUNT(*) FROM tblstores WHERE store_code='001' AND api_key_hash IS NULL)=1
               AND (SELECT COUNT(*) FROM tblcustomers WHERE Code='CASH' AND Store='001' AND CashAccount=1)=1
               AND (SELECT COUNT(*) FROM tblledger WHERE Store='000')=87
               AND (SELECT COUNT(*) FROM tblledger WHERE Store='001')=87
               AND (SELECT COUNT(*) FROM tblentrytype)=24
               AND (SELECT COUNT(*) FROM tblpricelist)=10
               AND (SELECT COUNT(*) FROM tblgroups WHERE store='001' AND grn_control='9100000')=2
               AND (SELECT COUNT(*) FROM tbltillsettings WHERE till_id=1 AND GloCellURL='')=1
               AND (SELECT COUNT(*) FROM tbluserstores WHERE username=@user AND store='001')=1
               AND (SELECT COUNT(*) FROM tblsalesheader)=0
            """, db);
        command.Parameters.AddWithValue("@user", administrator);
        check(Convert.ToInt32(await command.ExecuteScalarAsync(ct)) == 1,
            "New company has the approved chart, store, cash customer, POS settings and administrator assignment");
    }

    internal static async Task CashSaleAndReportsAsync(OperationalCompanySessions sessions, CompanyRegistry registry,
        MySqlConnection company, int port, string host, Action<bool, string> check, CancellationToken ct)
    {
        var target = await registry.FindActiveTargetAsync(host, port, company.Database, ct)
            ?? throw new InvalidOperationException("The provisioned company is unavailable.");
        await using var local = new MySqlCommand("SELECT idx FROM tblusers WHERE username='admin'", company);
        var localId = Convert.ToUInt64(await local.ExecuteScalarAsync(ct));
        var scope = await sessions.ValidatePosAsync(target, "admin", localId, "001", ct)
            ?? throw new InvalidOperationException("The provisioned POS administrator has no assigned store.");
        using var services = new ServiceCollection().AddSingleton(registry).BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = services };
        context.Items[OperationalCompanySessions.ScopeItem] = scope;
        var controllerContext = new ControllerContext { HttpContext = context };
        var sales = new POSSalesDocumentsController(NullLogger<POSSalesDocumentsController>.Instance) { ControllerContext = controllerContext };
        var date = new DateTime(2026, 1, 15);
        var posted = await sales.Save(new LegendSystems.API.Controllers.POS.SaveSalesDocumentRequest
        {
            DocType = 1, FinaliseDocument = true, StoreCode = "001", CustomerCode = "CASH",
            SaleDate = date, Period = "01", TillNumber = "01", PaymentType = "CASH",
            Lines = [new() { ItemCode = "1000000", LineType = "G", Description = "Fixture cash sale",
                Quantity = 1, ExclPrice = 10, TaxPercent = 15, TaxCode = "001" }]
        }, ct);
        check(posted is OkObjectResult,
            $"A cash sale saves against the seeded customer and ledger: {System.Text.Json.JsonSerializer.Serialize((posted as ObjectResult)?.Value)}");
        await using var postedRow = new MySqlCommand("""
            SELECT COUNT(*) FROM tblsalesheader WHERE customer='CASH' AND store='001' AND doc_type=1 AND total_incl=11.50
            """, company);
        check(Convert.ToInt32(await postedRow.ExecuteScalarAsync(ct)) == 1,
            "The cash sale commits at the seeded store with the expected total");
        var reports = new FinancialStatementsController(NullLogger<FinancialStatementsController>.Instance) { ControllerContext = controllerContext };
        check(await reports.GetReport(date.AddDays(-14), date.AddDays(16), "001", ct) is OkObjectResult,
            "Financial statements open against the seeded chart and configured periods");
        var dashboard = new DashboardController(NullLogger<DashboardController>.Instance) { ControllerContext = controllerContext };
        check(await dashboard.GetSalesPerformance(date, date, "001", ct) is OkObjectResult,
            "Business Intelligence sales dashboard opens with the seeded company, store and sale");
    }

    internal static async Task RepairAsync(CentralAuthStore store, CompanyRegistry registry, IConfiguration configuration,
        MySqlConnection company, ulong id, Action<bool, string> check, CancellationToken ct)
    {
        var checkpoint = Directory.CreateTempSubdirectory("iqora-defaults-check-");
        try
        {
            await using var older = new MySqlCommand("""
                DELETE FROM tblcustomers WHERE Code='CASH' AND Store='001';
                DELETE FROM tblstores WHERE store_code='001';
                DELETE FROM tbluserstores WHERE username='admin' AND store='001';
                DELETE FROM tblledger WHERE Number='1000000' AND Store='000';
                UPDATE tblmultistore SET description='Preserve Store' WHERE code='001';
                UPDATE tblledger SET Description='Preserve Ledger' WHERE Number='1000000' AND Store='001';
                """, company);
            await older.ExecuteNonQueryAsync(ct);
            var config = new ConfigurationBuilder().AddConfiguration(configuration).AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["CompanyBackup:MySqlDumpPath"] = Environment.GetEnvironmentVariable("BACKOFFICE_TEST_MYSQL_DUMP"),
                ["CompanyBackup:CheckpointDirectory"] = checkpoint.FullName
            }).Build();
            var origin = "https://defaults.example.test";
            using var services = new ServiceCollection()
                .AddSingleton(store).AddSingleton(registry).AddSingleton<IConfiguration>(config)
                .AddSingleton<ILogger<CentralAdminController>>(NullLogger<CentralAdminController>.Instance)
                .AddSingleton(new PlatformAdministration(store, new CentralPasswordHasher(),
                    new PlatformTotp(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)),
                    TimeProvider.System, null!))
                .AddSingleton(new CentralOriginRules(new(StringComparer.Ordinal) { origin }))
                .BuildServiceProvider();
            var context = new DefaultHttpContext { RequestServices = services };
            context.Request.Scheme = "https";
            context.Request.Headers.Origin = origin;
            context.Request.Headers["X-BackOffice-Central"] = "1";
            var actor = new PlatformActor(801, 1, "Fixture Owner", true, DateTime.UtcNow, DateTime.UtcNow.AddSeconds(-1), false);
            context.Items[PlatformCookieHandler.ActorItem] = actor;
            var controller = new CentralAdminController { ControllerContext = new ControllerContext { HttpContext = context } };

            var preview = await controller.PreviewCompanyDefaults((long)id, ct) as OkObjectResult;
            var json = System.Text.Json.JsonSerializer.SerializeToElement(preview?.Value);
            check(json.GetProperty("missing").GetProperty("tblcustomers").GetInt32() == 1 &&
                json.GetProperty("missing").GetProperty("tbluserstores").GetInt32() == 1 &&
                json.GetProperty("missing").GetProperty("tblledger").GetInt32() == 1 &&
                checkpoint.GetFiles().Length == 0, "Repair preview reports only missing keys and performs no backup or write");

            context.Request.Method = "POST";
            context.Items[PlatformCookieHandler.ActorItem] = actor with
                { MfaAt = actor.MfaAt.AddMinutes(-20), SignedInAt = actor.SignedInAt.AddMinutes(-20) };
            check(await controller.ApplyCompanyDefaults((long)id, new($"REPAIR {company.Database}"), ct)
                is ObjectResult { StatusCode: 403 }, "Default repair requires recent MFA");
            context.Items[PlatformCookieHandler.ActorItem] = actor;
            check(await controller.ApplyCompanyDefaults((long)id, new("REPAIR other_company"), ct) is BadRequestObjectResult,
                "Default repair rejects confirmation for another company");
            const string dumpPath = "CompanyBackup:MySqlDumpPath";
            var configuredDump = config[dumpPath];
            config[dumpPath] = Path.Combine(checkpoint.FullName, "mysqldump.exe");
            var noBackup = await controller.ApplyCompanyDefaults((long)id, new($"REPAIR {company.Database}"), ct);
            await using var noWrites = new MySqlCommand("SELECT COUNT(*) FROM tblcustomers WHERE Code='CASH' AND Store='001'", company);
            check(noBackup is ObjectResult { StatusCode: 503 } && Convert.ToInt32(await noWrites.ExecuteScalarAsync(ct)) == 0,
                "A failed backup leaves missing defaults unchanged");
            config[dumpPath] = configuredDump;
            var applied = await controller.ApplyCompanyDefaults((long)id, new($"REPAIR {company.Database}"), ct);
            check(applied is OkObjectResult, $"Default repair completes after retaining its backup: {System.Text.Json.JsonSerializer.Serialize((applied as ObjectResult)?.Value)}");
            check(checkpoint.GetFiles("*.sql.gz").Length == 1, "Default repair retained one MySQL backup");
            await VerifyFreshAsync(company, "admin", check, ct);
            await using var existing = new MySqlCommand("""
                SELECT (SELECT COUNT(*) FROM tblmultistore WHERE code='001' AND description='Preserve Store')=1
                   AND (SELECT COUNT(*) FROM tblledger WHERE Number='1000000' AND Store='001' AND Description='Preserve Ledger')=1
                """, company);
            check(Convert.ToInt32(await existing.ExecuteScalarAsync(ct)) == 1,
                "Default repair preserved existing store and ledger data");
            check(await controller.ApplyCompanyDefaults((long)id, new($"REPAIR {company.Database}"), ct) is OkObjectResult &&
                checkpoint.GetFiles("*.sql.gz").Length == 1, "Repeating default repair makes no changes");
        }
        finally
        {
            foreach (var file in checkpoint.GetFiles()) file.Delete();
            checkpoint.Delete();
        }
    }
}
