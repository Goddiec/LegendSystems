using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Encodings.Web;
using LegendSystems.API.Authentication;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

internal static class CompanyHttpFixture
{
    internal static async Task RunAsync(OperationalCompanySessions sessions, CompanyRegistry registry,
        string signingKey, string token, string database, CompanyLicensingStore licensing, Func<bool, Task> setExpired)
    {
        using var key = RSA.Create(2048);
        var certificateRequest = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddIpAddress(IPAddress.Loopback);
        certificateRequest.CertificateExtensions.Add(names.Build());
        certificateRequest.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new("1.3.6.1.5.5.7.3.1") }, critical: false));
        using var generated = certificateRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddHours(1));
        var envelope = generated.Export(X509ContentType.Pkcs12);
        using var certificate = X509CertificateLoader.LoadPkcs12(envelope, null);
        CryptographicOperations.ZeroMemory(envelope);
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.Logging.AddSimpleConsole();
        builder.Logging.SetMinimumLevel(LogLevel.Error);
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0, endpoint => endpoint.UseHttps(certificate)));
        builder.Services.AddSingleton(sessions);
        builder.Services.AddSingleton(registry);
        builder.Services.AddSingleton(licensing);
        builder.Services.AddSingleton<LegendSystems.API.Services.CashbookPostingService>();
        builder.Services.AddSingleton(new TokenValidationParameters
        {
            ValidIssuer = "Fixture",
            ValidAudience = "FixtureERP.company",
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKey)),
            ValidateIssuerSigningKey = true,
            ClockSkew = TimeSpan.Zero
        });
        builder.Services.AddAuthentication("FixtureBearer").AddScheme<AuthenticationSchemeOptions, FixtureBearer>(
            "FixtureBearer", _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddControllers().AddApplicationPart(typeof(LegendSystems.API.Controllers.LedgerDetailesController).Assembly);
        await using var app = builder.Build();
        app.UseRouting();
        app.UseAuthentication();
        app.Use(CompanyScopeMiddleware.RestrictAsync);
        app.UseAuthorization();
        app.MapControllers();
        await app.StartAsync();

        using var client = new HttpClient(new HttpClientHandler
        {
            UseProxy = false,
            ServerCertificateCustomValidationCallback = (_, remote, _, _) =>
                remote?.GetCertHashString() == certificate.GetCertHashString()
        }) { BaseAddress = new Uri(app.Urls.Single()), Timeout = TimeSpan.FromSeconds(10) };

        const string customerList = "/api/customers?storeCode=001";
        await CheckAsync(HttpMethod.Get, customerList, HttpStatusCode.Unauthorized, withToken:false);
        await CheckAsync(HttpMethod.Get, customerList, HttpStatusCode.Forbidden, company:"another_schema");
        await CheckAsync(HttpMethod.Get, "/api/customers?storeCode=002", HttpStatusCode.Forbidden);
        await CheckAsync(HttpMethod.Get, customerList + "&pageSize=1&page=1", HttpStatusCode.OK,
            expectedText:"Allowed customer", forbiddenText:"Restricted customer");
        await CheckAsync(HttpMethod.Get, customerList + "&pageSize=1&page=2", HttpStatusCode.OK,
            expectedText:"\"page\":2", forbiddenText:"Allowed customer");
        await CheckAsync(HttpMethod.Get, customerList + "&search=LOOKUP-REP", HttpStatusCode.OK,
            expectedText:"\"totalRecords\":1", forbiddenText:"Restricted customer");
        await CheckAsync(HttpMethod.Get, customerList + "&search=Allowed%20customer", HttpStatusCode.OK,
            expectedText:"CUST-001");
        await CheckAsync(HttpMethod.Get, customerList + "&search=CUST-001", HttpStatusCode.OK,
            expectedText:"LOOKUP-REP");
        await CheckAsync(HttpMethod.Get, customerList + "&search=NoSuchCustomer", HttpStatusCode.OK,
            expectedText:"\"totalRecords\":0");
        Console.WriteLine("Passed: HTTPS customer lookup pagination and search respect company, assigned store and authentication.");
        await CheckAsync(HttpMethod.Get, "/api/ledger-details/details?id=1", HttpStatusCode.Unauthorized, withToken:false);
        await CheckAsync(HttpMethod.Get, "/api/ledger-details/details?id=1", HttpStatusCode.OK, expectedText:"Allowed ledger");
        await CheckAsync(HttpMethod.Get, "/api/ledger-details/details?id=2", HttpStatusCode.NotFound);
        await CheckAsync(HttpMethod.Get, "/api/ledger-details/details?number=1001000", HttpStatusCode.BadRequest);
        await CheckAsync(HttpMethod.Get, "/api/ledger-details/details?id=1", HttpStatusCode.Forbidden, company:"another_schema");

        var dashboard = new LegendSystems.API.Controllers.DashboardConfigurationRequest
        {
            DefaultPeriod = "current-month", DefaultStore = "002"
        };
        await CheckAsync(HttpMethod.Put, "/api/dashboard-management/configuration", HttpStatusCode.Forbidden, body:dashboard);
        dashboard.DefaultStore = "001";
        await CheckAsync(HttpMethod.Put, "/api/dashboard-management/configuration", HttpStatusCode.OK, body:dashboard);
        await CheckAsync(HttpMethod.Get, "/api/dashboard-management/configuration?scopeType=company", HttpStatusCode.OK,
            expectedText:"fixture-new");
        await CheckAsync(HttpMethod.Post, "/api/dashboard-management/configuration", HttpStatusCode.Forbidden, body:dashboard);
        await CheckAsync(HttpMethod.Put, "/api/dashboard-management/configuration?scopeType=company", HttpStatusCode.Forbidden, body:dashboard);
        await CheckAsync(HttpMethod.Get, "/api/cashbook/settings?store=002", HttpStatusCode.Forbidden);
        await CheckAsync(HttpMethod.Get, "/api/cashbook/settings?store=001&database=other", HttpStatusCode.Forbidden);
        await CheckAsync(HttpMethod.Get, "/api/dashboard/regional-performance?fromDate=2026-01-01&toDate=2026-01-31",
            HttpStatusCode.OK, expectedText:"Allowed region", forbiddenText:"Restricted region");
        await CheckAsync(HttpMethod.Get, "/api/lookups/descriptions", HttpStatusCode.OK, expectedText:"FIXTURE DESCRIPTION");
        await CheckAsync(HttpMethod.Get, "/api/lookups/descriptions?database=other", HttpStatusCode.Forbidden);
        await CheckAsync(HttpMethod.Get, "/api/product-categories/main", HttpStatusCode.OK, expectedText:"Main fixture");
        await CheckAsync(HttpMethod.Get, "/api/product-categories/sub?main=001", HttpStatusCode.OK);
        await CheckAsync(HttpMethod.Get, "/api/product-categories/last?main=001&sub=00101", HttpStatusCode.OK);
        await CheckAsync(HttpMethod.Get, "/api/product-categories/main", HttpStatusCode.Forbidden, company:"another_schema");
        await CheckAsync(HttpMethod.Post, "/api/product-categories/main", HttpStatusCode.OK,
            body:new { code = "CAT-TEST", description = "Created category" });
        await CheckAsync(HttpMethod.Put, "/api/product-categories/main/CAT-TEST", HttpStatusCode.OK,
            body:new { code = "CAT-TEST", description = "Updated category" });
        await CheckAsync(HttpMethod.Get, "/api/product-categories/main", HttpStatusCode.OK, expectedText:"Updated category");
        await CheckAsync(HttpMethod.Delete, "/api/product-categories/main/CAT-TEST", HttpStatusCode.OK);
        await CheckAsync(HttpMethod.Get, "/api/product-categories/main", HttpStatusCode.OK, forbiddenText:"Updated category");
        await CheckAsync(HttpMethod.Get, "/api/reports/catalog", HttpStatusCode.OK, expectedText:"data");
        await CheckAsync(HttpMethod.Get, "/api/reports/catalog?database=other", HttpStatusCode.Forbidden);
        await CheckAsync(HttpMethod.Get, "/api/dashboard/periods", HttpStatusCode.OK, expectedText:"Fixture January");
        const string dashboardDates = "?fromDate=2026-01-01&toDate=2026-01-31";
        const string dashboardPeriod = dashboardDates + "&fromPeriod=1&toPeriod=1";
        await CheckAsync(HttpMethod.Get, "/api/dashboard/sales-performance" + dashboardDates,
            HttpStatusCode.OK, expectedText:"Assigned", forbiddenText:"Restricted");
        await CheckAsync(HttpMethod.Get, "/api/dashboard/top-performing-stores" + dashboardPeriod,
            HttpStatusCode.OK, expectedText:"Assigned", forbiddenText:"Restricted");
        await CheckAsync(HttpMethod.Get, "/api/dashboard/kpis" + dashboardPeriod,
            HttpStatusCode.OK, expectedText:"\"totalSales\":100", forbiddenText:"\"totalSales\":900");
        await CheckAsync(HttpMethod.Get, "/api/dashboard/kpis" + dashboardPeriod + "&store=002", HttpStatusCode.Forbidden);
        await CheckAsync(HttpMethod.Get, "/api/cashbook/settings?store=001", HttpStatusCode.OK,
            expectedText:"Allowed ledger", forbiddenText:"Restricted");
        await CheckAsync(HttpMethod.Get, "/api/purchases/pending?docType=12",
            HttpStatusCode.OK, expectedText:"Allowed PO", forbiddenText:"Restricted PO");
        await CheckAsync(HttpMethod.Get, "/api/purchases/pending/PO-1?docType=12&storeCode=001",
            HttpStatusCode.OK, expectedText:"Allowed purchase line", forbiddenText:"Restricted purchase line");
        await CheckAsync(HttpMethod.Get, "/api/purchases/pending/PO-1?docType=12&storeCode=002", HttpStatusCode.Forbidden);
        await CheckAsync(HttpMethod.Get, "/api/purchases/pending?docType=10", HttpStatusCode.Forbidden);
        await CheckAsync(HttpMethod.Get, "/api/sales-documents/original-invoice/INV-1?storeCode=001",
            HttpStatusCode.OK, expectedText:"Allowed sales line", forbiddenText:"Restricted sales line");
        await CheckAsync(HttpMethod.Get, "/api/sales-documents/print/INV-1?docType=1&storeCode=001",
            HttpStatusCode.OK, expectedText:"Allowed sales line", forbiddenText:"Restricted sales line");
        await CheckAsync(HttpMethod.Get, "/api/sales-documents/print/INV-1?docType=3&storeCode=001", HttpStatusCode.Forbidden);
        Console.WriteLine("Passed: HTTPS purchase recall and sales document data require document-type and assigned-store permission");
        var cashbook = new
        {
            docNumber = "CASH-TEST", userID = "not-the-mapped-actor", cashbookAccount = "1001000", store = "001",
            batchType = "Payments", transactions = new[]
            {
                new { date = "2026-01-01", account = "1001000", reference = "CASH-01", description = "Scoped cashbook fixture", bankAmount = 10 }
            }
        };
        await CheckAsync(HttpMethod.Post, "/api/cashbook/transactions", HttpStatusCode.BadRequest,
            body:cashbook with { cashbookAccount = "1003000" });
        await CheckAsync(HttpMethod.Post, "/api/cashbook/transactions", HttpStatusCode.OK, body:cashbook);
        await CheckAsync(HttpMethod.Get, "/api/cashbook/transactions?userID=someone-else&cashbookAccount=1001000&store=001&batchType=Payments",
            HttpStatusCode.OK, expectedText:"Scoped cashbook fixture");
        await CheckAsync(HttpMethod.Post, "/api/cashbook/transactions", HttpStatusCode.Forbidden, body:cashbook with { store = "002" });

        var stock = new
        {
            store = "001", period = "01", isCurrent = false, periodEnd = "2026-01-31",
            row = new { itemCode = "TEST-001", description = "Scoped adjustment fixture", reference = "STOCK-01",
                contraAccount = "1003000", qtyIn = 2, unitCost = 4 }
        };
        await CheckAsync(HttpMethod.Post, "/api/journals/stock-adjustments/line", HttpStatusCode.Forbidden, body:stock with { store = "002" });
        await CheckAsync(HttpMethod.Post, "/api/journals/stock-adjustments/line", HttpStatusCode.OK, body:stock);
        await CheckAsync(HttpMethod.Get, "/api/journals/stock-adjustments/pending?store=001", HttpStatusCode.OK, expectedText:"Scoped adjustment fixture");
        await CheckAsync(HttpMethod.Post, "/api/journals/stock-adjustments/post", HttpStatusCode.Forbidden, body:new { store = "002" });
        await CheckAsync(HttpMethod.Get, "/api/journals/stock-adjustments/pending?store=001", HttpStatusCode.OK, expectedText:"Scoped adjustment fixture");
        Console.WriteLine("Passed: HTTPS dashboard isolation, cashbook drafts and pending stock adjustments with unassigned-store posting blocked");
        Console.WriteLine("Passed: HTTPS ledger ID-only reads and audited dashboard settings write with mapped permissions and store isolation");

        var year = DateTime.UtcNow.Year;
        var report = $"/api/financialstatements/report?fromDate={year}-01-01&toDate={year}-01-31";
        app.Configuration["CompanyLicensing:Enforce"] = "true";
        await CheckAsync(HttpMethod.Get, report, HttpStatusCode.OK, expectedText:"Allowed ledger", forbiddenText:"Restricted ledger");
        await CheckAsync(HttpMethod.Get, "/api/reports/catalog", HttpStatusCode.Forbidden);
        await setExpired(true);
        try
        {
            await CheckAsync(HttpMethod.Get, report, HttpStatusCode.OK, expectedText:"Allowed ledger", forbiddenText:"Restricted ledger");
            await CheckAsync(HttpMethod.Get, "/api/reports/catalog", HttpStatusCode.OK);
            await CheckAsync(HttpMethod.Post, "/api/cashbook/transactions", HttpStatusCode.Forbidden, body:cashbook);
            await CheckAsync(HttpMethod.Get, "/api/products?store=001", HttpStatusCode.Forbidden);
        }
        finally { await setExpired(false); }
        Console.WriteLine("Passed: HTTPS existing session respects package restrictions and transitions to historical-only access on expiry");

        async Task CheckAsync(HttpMethod method, string url, HttpStatusCode expected, bool withToken = true,
            string? company = null, object? body = null, string? expectedText = null, string? forbiddenText = null)
        {
            using var request = new HttpRequestMessage(method, url);
            if (withToken) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            request.Headers.Add("X-Company", company ?? database);
            if (body is not null) request.Content = JsonContent.Create(body);
            using var response = await client.SendAsync(request);
            var payload = await response.Content.ReadAsStringAsync();
            if (response.StatusCode != expected ||
                (expectedText is not null && !payload.Contains(expectedText)) ||
                (forbiddenText is not null && payload.Contains(forbiddenText)))
                throw new InvalidOperationException($"HTTPS fixture {method} {url} returned {(int)response.StatusCode}; expected {(int)expected}.");
        }
    }

    private sealed class FixtureBearer(IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger, UrlEncoder encoder, TokenValidationParameters validation)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!AuthenticationHeaderValue.TryParse(Request.Headers.Authorization, out var header) ||
                header is not { Scheme: "Bearer", Parameter: { } token })
                return Task.FromResult(AuthenticateResult.NoResult());
            try
            {
                var principal = new JwtSecurityTokenHandler().ValidateToken(token, validation, out _);
                return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name)));
            }
            catch (SecurityTokenException)
            {
                return Task.FromResult(AuthenticateResult.Fail("Invalid company token."));
            }
        }
    }
}
