using LegendSystems.API.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

internal static class CompanyLicenceChecks
{
    internal static async Task RunAsync()
    {
        var jan31 = new DateTime(2024, 1, 31, 0, 0, 0, DateTimeKind.Utc);
        var leap = jan31.AddMonths(1);
        Check(CompanyLicence.CalculateExpiry("Monthly", jan31, null, null) == leap && leap.Day == 29, "monthly month-end");
        Check(CompanyLicence.CalculateExpiry("Annual", leap, null, null) == leap.AddYears(1) &&
              leap.AddYears(1).Day == 28, "annual leap-year handling");
        foreach (var days in new[] { 7, 14, 30 })
            Check(CompanyLicence.CalculateExpiry("Trial", jan31, days, null) == jan31.AddDays(days), $"trial {days} days");
        Check(CompanyLicence.CalculateExpiry("Quarterly", jan31, null, null) == jan31.AddMonths(3) &&
              CompanyLicence.CalculateExpiry("Half-yearly", jan31, null, null) == jan31.AddMonths(6), "quarterly and half-yearly");
        Check(CompanyLicence.CalculateExpiry("Lifetime", jan31, null, null) is null, "lifetime expiry");
        var expiryWithOffset = new DateTimeOffset(2024, 3, 1, 12, 0, 0, TimeSpan.FromHours(2));
        Check(CompanyLicence.CalculateExpiry("Custom", jan31, null, expiryWithOffset) == expiryWithOffset.UtcDateTime, "custom dates stored UTC");
        Reject(() => CompanyLicence.CalculateExpiry("Custom", jan31, null, new DateTimeOffset(jan31)), "reject equal custom expiry");
        Reject(() => CompanyLicence.CalculateExpiry("Trial", jan31, 15, null), "reject unsupported trial");
        var licence = new CompanyLicence(1, "fixture", "Monthly", jan31, leap, 3, 5, 2, false, null, "", 1, ["inventory"]);
        Check(licence.Status(jan31.AddTicks(-1)) == "Pending activation", "pending activation");
        Check(licence.Status(jan31) == "Active", "active start");
        Check(licence.Status(leap.AddDays(-7)) == "Expiring soon", "expiry reminder status");
        Check(licence.Status(leap) == "Grace period" && licence.CanWrite(leap), "grace begins at expiry");
        Check(licence.Status(leap.AddDays(3)) == "Expired" && !licence.CanWrite(leap.AddDays(3)), "grace end blocks writes");
        Check(licence.RenewalStart(jan31, null) == leap, "active renewal extends from expiry");
        Check(licence.RenewalStart(leap, null) == leap, "expired renewal starts now");
        Check(licence.RenewalStart(leap, expiryWithOffset) == expiryWithOffset.UtcDateTime, "expired renewal override");
        Reject(() => licence.RenewalStart(jan31, new DateTimeOffset(jan31)), "reject active renewal override");
        Check((licence with { Suspended = true }).Status(jan31) == "Suspended", "suspension wins over dates");
        Check((licence with { ExpiresAt = leap.AddMonths(1) }).CanWrite(leap.AddDays(3)), "renewal restores write access");
        Check(CompanyLicensingPolicy.Allows(licence, jan31, "Products", "List", "GET", "/api/products") &&
              !CompanyLicensingPolicy.Allows(licence, jan31, "Journals", "Post", "POST", "/api/journals"), "module enforcement");
        Check(CompanyLicensingPolicy.Allows(licence, leap.AddDays(3), "FinancialStatements", "GetReport", "GET", "/api/financialstatements/report") &&
              CompanyLicensingPolicy.Allows(null, leap.AddDays(3), "DataTransfer", "Export", "GET", "/api/data-transfer/export/inventory") &&
              !CompanyLicensingPolicy.Allows(null, leap.AddDays(3), "SalesDocuments", "Save", "POST", "/api/sales-documents/save") &&
              !CompanyLicensingPolicy.Allows(licence, leap.AddDays(3), "Products", "List", "GET", "/api/products") &&
              !CompanyLicensingPolicy.Allows(licence, leap.AddDays(3), "Products", "Mutate", "GET", "/api/products/mutate") &&
              !CompanyLicensingPolicy.Allows(licence, leap.AddDays(3), "Products", "Save", "POST", "/api/products"),
            "expired access uses explicit read allowlist");
        Check(!CompanyLicensingPolicy.Allows(licence with { Suspended = true }, jan31, "CompanySession", "Context", "GET", "/api/company-session/context"),
            "suspended company cannot access workspace");

        var reminder = licence with { StartsAt = jan31.AddMonths(-1), GraceDays = 2 };
        foreach (var (offset, expected) in new (double Days, string? Warning)[]
        {
            (-15, null), (-14, null), (-13, "expiring"), (-7, "renewal"), (-3, "urgent"),
            (-0.5, "today"), (0, "grace"), (2, "expired")
        })
            Check(LicenceNotice.Warning(reminder, reminder.ExpiresAt!.Value.AddDays(offset), 14) == expected, $"warning boundary {offset}");
        Check(LicenceNotice.Warning(null, jan31, 14) == "unlicensed" &&
            LicenceNotice.Warning(reminder with { Suspended = true }, jan31, 14) == "suspended",
            "unlicensed and suspended notices");

        var preferences = new LicensingPreferences(14, "billing@example.test", "Fixture payment instructions");
        var ordinary = System.Text.Json.JsonSerializer.SerializeToElement(LicenceNotice.View(reminder, jan31, preferences, true, false));
        var administrator = System.Text.Json.JsonSerializer.SerializeToElement(LicenceNotice.View(reminder, jan31, preferences, true, true));
        Check(ordinary.GetProperty("billing").ValueKind == System.Text.Json.JsonValueKind.Null &&
            administrator.GetProperty("billing").GetProperty("PaymentInstructions").GetString() == preferences.PaymentInstructions,
            "billing instructions are restricted to ERP administrators");

        foreach (var enforced in new[] { false, true })
        {
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["CompanyLicensing:Enforce"] = enforced.ToString()
            }).Build();
            using var services = new ServiceCollection().AddSingleton<IConfiguration>(config).BuildServiceProvider();
            var http = new DefaultHttpContext { RequestServices = services };
            http.Response.Body = new MemoryStream();
            http.Request.Path = "/api/products";
            var proceeded = false;
            await CompanyLicensingPolicy.RequireScopedSessionAsync(http, _ => { proceeded = true; return Task.CompletedTask; });
            Check(proceeded == !enforced && http.Response.StatusCode == (enforced ? 403 : 200), "rollout and unscoped access");
            http.Request.Path = "/api/central-auth/logout";
            proceeded = false;
            await CompanyLicensingPolicy.RequireScopedSessionAsync(http, _ => { proceeded = true; return Task.CompletedTask; });
            Check(proceeded, "central sign-out remains available");
        }

        using var migration = typeof(CompanyLicence).Assembly.GetManifestResourceStream("BackOffice.AuthMigrations.V010__company_licensing.sql");
        using var reader = new StreamReader(migration ?? throw new InvalidOperationException("V010 missing."));
        var sql = await reader.ReadToEndAsync();
        Check(sql.Split("CREATE TABLE IF NOT EXISTS", StringSplitOptions.None).Length == 7 &&
            sql.Contains("UNIQUE KEY uq_licence_renewal(company_id,operation_id)", StringComparison.Ordinal), "repeatable V010 DDL and renewal idempotency key");
    }

    private static void Reject(Action action, string scenario)
    {
        try { action(); }
        catch (ArgumentException) { Check(true, scenario); return; }
        Check(false, scenario);
    }

    private static void Check(bool condition, string scenario)
    {
        if (!condition) throw new InvalidOperationException("Failed licensing check: " + scenario);
        Console.WriteLine("Passed licensing check: " + scenario);
    }
}
