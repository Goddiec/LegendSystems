using System.Security.Claims;
using LegendSystems.API.Authentication;
using LegendSystems.API.Database;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;

if (args.Contains("--installation-tls-only", StringComparer.Ordinal))
{
    var raw = Environment.GetEnvironmentVariable("BACKOFFICE_TEST_TLS_CONNECTION")
        ?? throw new InvalidOperationException("Start the disposable TLS MySQL fixture before running this check.");
    var fixture = new MySqlConnector.MySqlConnectionStringBuilder(raw);
    if (fixture.Server != "localhost." || fixture.Port == 3306 ||
        fixture.SslMode != MySqlConnector.MySqlSslMode.VerifyFull || string.IsNullOrWhiteSpace(fixture.SslCa))
        throw new InvalidOperationException("This check requires a disposable TLS endpoint with certificate verification.");

    var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["ConnectionStrings:DefaultConnection"] = raw
    }).Build();
    var store = CentralAuthStore.FromConfiguration(configuration);
    await using (var connection = store.CreateConnection())
    {
        await connection.OpenAsync();
        await using var command = new MySqlConnector.MySqlCommand("SHOW SESSION STATUS LIKE 'Ssl_cipher'", connection);
        await using var reader = await command.ExecuteReaderAsync();
        if (!await reader.ReadAsync() || string.IsNullOrWhiteSpace(reader.GetString(1)))
            throw new InvalidOperationException("The installation connection did not negotiate TLS.");
    }
    Console.WriteLine("Passed: the installation account connected with VerifyFull and negotiated TLS.");

    fixture.Server = "127.0.0.1";
    configuration["ConnectionStrings:DefaultConnection"] = fixture.ConnectionString;
    await using var mismatched = store.CreateConnection();
    try { await mismatched.OpenAsync(); }
    catch (MySqlConnector.MySqlException)
    {
        Console.WriteLine("Passed: VerifyFull denies the same server when its endpoint does not match the certificate.");
        return;
    }
    throw new InvalidOperationException("VerifyFull accepted an endpoint absent from the certificate.");
}

MigrationChecksumChecks.Run();
IntelligenceChecks.Run();
await IntelligenceProviderChecks.RunAsync();
PersonalizationChecks.Run();
ProcurementCostChecks.Run();
await CompanyLicenceChecks.RunAsync();

var installationConfig = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
{
    ["ConnectionStrings:DefaultConnection"] =
        "Server=mysql.example.test;Port=4406;User ID=installation_test;SslMode=VerifyFull;AllowLoadLocalInfile=True",
    ["ConnectionStrings:CentralAuthConnection"] = "Server=untrusted.invalid;User ID=old_test",
    ["CentralDatabase:UseDefaultConnection"] = "false"
}).Build();
using (var centralConnection = CentralAuthStore.FromConfiguration(installationConfig).CreateConnection())
{
    var central = new MySqlConnector.MySqlConnectionStringBuilder(centralConnection.ConnectionString);
    if (central.Server != "mysql.example.test" || central.Port != 4406 || central.UserID != "installation_test" ||
        central.Database != "backoffice_auth" || central.SslMode != MySqlConnector.MySqlSslMode.VerifyFull ||
        central.AllowLoadLocalInfile)
        throw new InvalidOperationException("Central startup must use the validated installation connection.");
}
installationConfig["ConnectionStrings:DefaultConnection"] =
    "Server=mysql.example.test;Port=4406;User ID=installation_test;SslMode=Required";
try
{
    using var rejected = CentralAuthStore.FromConfiguration(installationConfig).CreateConnection();
    throw new InvalidOperationException("Remote installation connection accepted TLS without hostname verification.");
}
catch (CentralAuthSetupException)
{
    Console.WriteLine("Passed: DefaultConnection takes precedence and remote MySQL requires verified TLS.");
}

var assignedCompany = new AssignmentCompany(1, "Backup", "active", "company.invalid", 3306,
    "backup", "erp", null);
var validatedScope = new CompanyScope(assignedCompany, 1, 1, 1, "operator", "ERP",
    new Dictionary<string, int>(), [], 1, false, false);

// The configured endpoint does not match the validated assignment.
// Migrations must stop before a connection can be opened.
var serviceConfig = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
{
    ["ConnectionStrings:DefaultConnection"] = "Server=other.invalid;Database=untrusted"
}).Build();
using var services = new ServiceCollection().AddLogging()
    .AddSingleton<IConfiguration>(serviceConfig)
    .AddScoped<DatabaseMigrationService>().BuildServiceProvider();

await VerifyAsync("Development without an explicit opt-in", "Development", null, true, validatedScope, true);
await VerifyAsync("Development with migrations disabled", "Development", "false", true, validatedScope, true);
await VerifyAsync("Production ignores opt-in", "Production", "true", true, validatedScope, true);
await VerifyAsync("Development rejects unvalidated header as a migration target", "Development", "true", true, null, true);
await VerifyAsync("Anonymous request", "Development", "true", false, validatedScope, true);
await VerifyAsync("Mismatched migration endpoint leaves the workspace available", "Development", "true", true, validatedScope, true, true);

var discovered = DatabaseMigrationService.DiscoveredMigrations.Value;
var versions = discovered.Select(migration => int.Parse(migration.Version)).ToArray();
if (!versions.SequenceEqual(versions.Distinct().Order()) ||
    discovered.Single(migration => migration.Version == "072") is not
        LegendSystems.API.Database.Migrations.V072_AddUserRegionalSettings)
    throw new InvalidOperationException("Expected unique numeric migration order including V072.");
Console.WriteLine("Passed: ordered migration discovery includes V072.");

foreach (var company in new[] { assignedCompany, assignedCompany with { Id = 2, Server = "second.invalid", Port = 3307, Database = "second_backup" } })
{
    var payload = new { CompanyId = company.Id, company.Server, company.Port, company.Database, Username = "fixture_migrator", Password = "fixture" };
    var connection = CompanyDatabaseCredentials.ReadMigrationCredential(company, System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(payload));
    if (connection.Database != company.Database || connection.Server != company.Server ||
        connection.Port != company.Port || connection.UserID != payload.Username ||
        connection.SslMode != MySqlConnector.MySqlSslMode.VerifyFull)
        throw new InvalidOperationException("Expected dedicated credential scoped to the centrally assigned endpoint.");
    foreach (var invalid in new[] { company with { Id = 999 }, company with { Server = "elsewhere.invalid" },
        company with { Port = 1 }, company with { Database = "different" }, company with { Username = payload.Username } })
    {
        try
        {
            CompanyDatabaseCredentials.ReadMigrationCredential(invalid, System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(payload));
            throw new InvalidOperationException("Expected mismatched migration binding to be rejected.");
        }
        catch (CompanyMigrationCredentialException) { }
    }
}
Console.WriteLine("Passed: distinct company endpoints and credential binding.");

async Task VerifyAsync(string scenario, string environment, string? setting, bool authenticated,
    CompanyScope? validated, bool expectNext, bool expectWarning = false)
{
    var settings = new ConfigurationBuilder().AddInMemoryCollection(
        new Dictionary<string, string?> { ["Migrations:AutoApply"] = setting }).Build();
    var nextCalled = false;
    var logger = new TestLogger();
    var middleware = new CompanyMigrationMiddleware(
        _ => { nextCalled = true; return Task.CompletedTask; },
        settings, new TestEnvironment { EnvironmentName = environment },
        logger);

    using var scope = services.CreateScope();
    using var body = new MemoryStream();
    var request = new DefaultHttpContext
    {
        RequestServices = scope.ServiceProvider,
        User = new ClaimsPrincipal(new ClaimsIdentity(authenticated ? "test" : null))
    };
    request.Items[OperationalCompanySessions.ScopeItem] = validated;
    request.Request.Headers["X-Company"] = "untrusted";
    request.Response.Body = body;

    await middleware.InvokeAsync(request);

    if (nextCalled != expectNext || request.Response.StatusCode != StatusCodes.Status200OK ||
        logger.Warned != expectWarning)
        throw new InvalidOperationException($"Failed: {scenario}");
    Console.WriteLine($"Passed: {scenario}");
}

sealed class TestEnvironment : IWebHostEnvironment
{
    public string EnvironmentName { get; set; } = "";
    public string ApplicationName { get; set; } = "";
    public string WebRootPath { get; set; } = "";
    public string ContentRootPath { get; set; } = "";
    public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
    public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
}


sealed class TestLogger : Microsoft.Extensions.Logging.ILogger<CompanyMigrationMiddleware>
{
    public bool Warned { get; private set; }
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel level) => true;
    public void Log<TState>(Microsoft.Extensions.Logging.LogLevel level, Microsoft.Extensions.Logging.EventId id,
        TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        Warned |= level == Microsoft.Extensions.Logging.LogLevel.Warning;
    }
}
