
using DevExpress.AspNetCore;
using DevExpress.AspNetCore.Reporting;
using DevExpress.XtraReports.Services;
using DevExpress.XtraReports.Web.Extensions;

using LegendSystems.API.Reports;
using LegendSystems.API.Authentication;
using LegendSystems.API.Database;
using LegendSystems.API.Services;

using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.IdentityModel.Tokens;

using System.Text;

// ==========================================================
// 1. APPLICATION CONFIGURATION
// ==========================================================

if (args.Contains(CentralOwnerCommand.Argument, StringComparer.Ordinal))
{
    var ownerSetup = WebApplication.CreateBuilder(args.Where(arg => arg != CentralOwnerCommand.Argument).ToArray());
    Environment.ExitCode = await CentralOwnerCommand.RunAsync(ownerSetup.Configuration);
    return;
}

if (args.Contains(InstallationDiagnostics.CheckArgument, StringComparer.Ordinal))
{
    var check = WebApplication.CreateBuilder(args.Where(arg => arg != InstallationDiagnostics.CheckArgument).ToArray());
    Environment.ExitCode = await InstallationDiagnostics.CheckProductionAsync(check);
    return;
}

if (args.Contains(PlatformAdminDiagnostics.Argument, StringComparer.Ordinal))
{
    var diagnostic = WebApplication.CreateBuilder(args.Where(arg => arg != PlatformAdminDiagnostics.Argument).ToArray());
    Environment.ExitCode = await PlatformAdminDiagnostics.RunAsync(diagnostic);
    return;
}

const string verifyCentral = "--verify-central-migrations";
if (args.Contains(verifyCentral, StringComparer.Ordinal))
{
    var verification = WebApplication.CreateBuilder(args.Where(arg => arg != verifyCentral).ToArray());
    try { await CentralAuthMigrationService.VerifyAsync(verification.Configuration); }
    catch (MySqlConnector.MySqlException error)
    {
        Console.Error.WriteLine($"Central checksum verification failed. MySQL number {error.Number}.");
        Environment.ExitCode = 1;
    }
    catch (InvalidOperationException error)
    {
        Console.Error.WriteLine(error.Message);
        Environment.ExitCode = 1;
    }
    catch (OperationCanceledException)
    {
        Console.Error.WriteLine("Central checksum verification timed out.");
        Environment.ExitCode = 1;
    }
    return;
}

const string migrateCentral = "--apply-central-migrations";
if (args.Contains(migrateCentral, StringComparer.Ordinal))
{
    var migration = WebApplication.CreateBuilder(args.Where(arg => arg != migrateCentral).ToArray());
    try
    {
        await CentralAuthMigrationService.RunAsync(migration.Configuration, useLocalCredentials: false);
    }
    catch (MySqlConnector.MySqlException error)
    {
        Console.Error.WriteLine($"Central migration failed. MySQL number {error.Number}. Check server diagnostics before retrying.");
        Environment.ExitCode = 1;
    }
    return;
}

var builder = WebApplication.CreateBuilder(args);
if (builder.Environment.IsDevelopment())
{
    var connection = builder.Configuration.GetConnectionString("DefaultConnection");
    if (string.IsNullOrWhiteSpace(connection))
        Console.WriteLine("Legend Systems DefaultConnection is missing. Run tools\\Setup-LegendSystemsDevelopment.ps1 and point the API at an isolated Legend Systems MySQL server.");
    else
    {
        try
        {
            var target = new MySqlConnector.MySqlConnectionStringBuilder(connection);
            Console.WriteLine($"Legend Systems development database target: server {target.Server}; port {target.Port}; schema {target.Database}; account {target.UserID}.");
            if (!string.IsNullOrWhiteSpace(target.Server) &&
                target.Server.Contains("iqora", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Legend Systems refused to start because DefaultConnection points at an IQora host.");
        }
        catch (ArgumentException)
        {
            Console.WriteLine("Legend Systems DefaultConnection is invalid. Check the isolated development connection string.");
        }
    }
}
var localCentralAuthRequested = builder.Environment.IsDevelopment() && OperatingSystem.IsWindows() &&
    builder.Configuration.GetValue<bool>("CentralAuth:UseLocalCredentials");

// ==========================================================
// 2. CONTROLLERS AND MVC
// ==========================================================

builder.Services.AddMvc();

builder.Services.AddHttpContextAccessor();

// ==========================================================
// 3. DATA PROCESSING CENTRE
// ==========================================================

// Company-specific transaction database factory.
builder.Services.AddSingleton<
    LegendSystems.API.DataProcessing.TransactionProcessingDbContextFactory>();

// Data Processing Centre services.
builder.Services.AddScoped<
    LegendSystems.API.Services.DataProcessingCentreService>();

builder.Services.AddScoped<
    LegendSystems.API.Services.DataProcessingAuditService>();

builder.Services.AddScoped<
    LegendSystems.API.Services.ITransactionCompanyProcessor,
    LegendSystems.API.Services.TransactionCompanyProcessor>();

// Background processing service.
builder.Services.AddHostedService<
    LegendSystems.API.Services.DataProcessingBackgroundService>();

// Head Office transaction synchronization (independent of regular transaction posting).
// The worker reads HeadOfficeSync:Enabled and HeadOfficeSync:DatabaseName from configuration.
builder.Services.AddScoped<HeadOfficeTransactionSyncService>();
builder.Services.AddHostedService<HeadOfficeTransactionSyncWorker>();

// ==========================================================
// 4. DATABASE AND CASHBOOK SERVICES
// ==========================================================

builder.Services.AddScoped<CashbookPostingService>();

builder.Services.AddScoped<DatabaseMigrationService>();
builder.Services.AddHostedService<CompanyLicenceReminderService>();

builder.Services.AddScoped<LegacyPasswordDecryptor>();

// ==========================================================
// 5. PAYROLL SARS TAX MONITORING
// ==========================================================

builder.Services.AddHttpClient("SarsTaxMonitor", client =>
{
    client.Timeout = TimeSpan.FromSeconds(30);

    client.DefaultRequestHeaders.Accept.ParseAdd(
        "text/html,application/xhtml+xml");
});

builder.Services.AddScoped<
    LegendSystems.API.Services.SarsTaxUpdateService>();

builder.Services.AddHostedService<
    LegendSystems.API.Services.SarsTaxUpdateHostedService>();

// ==========================================================
// 6. DEVEXPRESS REPORTING
// ==========================================================

builder.Services.AddDevExpressControls();

// Report storage.
builder.Services.AddScoped<
    ReportStorageWebExtension,
    FileReportStorageWebExtension>();

// Report providers.
builder.Services.AddScoped<BackOfficeReportProvider>();

builder.Services.AddScoped<PrintingDocuments>();
builder.Services.AddScoped<DevExpress.XtraReports.Web.WebDocumentViewer.IWebDocumentViewerExceptionHandler, ReportViewerDiagnostics>();
builder.Services.AddScoped<CompanyReportViewerAuthorization>();
builder.Services.AddScoped<DevExpress.XtraReports.Web.WebDocumentViewer.WebDocumentViewerOperationLogger>(
    services => services.GetRequiredService<CompanyReportViewerAuthorization>());
builder.Services.AddScoped<DevExpress.XtraReports.Web.WebDocumentViewer.IWebDocumentViewerAuthorizationService>(
    services => services.GetRequiredService<CompanyReportViewerAuthorization>());
builder.Services.AddScoped<DevExpress.XtraReports.Web.WebDocumentViewer.IExportingAuthorizationService>(
    services => services.GetRequiredService<CompanyReportViewerAuthorization>());

builder.Services.AddScoped<CustomerAnalysisReports>();

// Combined report provider.
builder.Services.AddScoped<
    IReportProvider,
    CombinedReportProvider>();

// Configure DevExpress Reporting.
builder.Services.ConfigureReportingServices(configurator =>
{
    if (builder.Environment.IsDevelopment())
    {
        configurator.UseDevelopmentMode();
    }

    // Web Report Designer.
    configurator.ConfigureReportDesigner(designerConfigurator =>
    {
    });

    // Query Builder.
    configurator.ConfigureQueryBuilder(queryBuilderConfigurator =>
    {
    });

    // Document Viewer.
    configurator.ConfigureWebDocumentViewer(viewerConfigurator =>
    {
        viewerConfigurator.UseCachedReportSourceBuilder();
    });
});

// ==========================================================
// 7. SWAGGER CONFIGURATION
// ==========================================================

builder.Services.AddEndpointsApiExplorer();

builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new Microsoft.OpenApi.Models.OpenApiInfo { Title = LegendSystems.API.ProductBrand.Api, Version = "v1" });
    // Keep existing Web schema names; qualify copied POS DTOs to avoid collisions.
    options.CustomSchemaIds(type =>
    {
        string SchemaId(Type modelType)
        {
            if (modelType.IsConstructedGenericType)
            {
                var prefix = string.Concat(modelType.GetGenericArguments().Select(SchemaId));
                return prefix + modelType.Name.Split('`')[0];
            }
            if (modelType.IsArray)
                return SchemaId(modelType.GetElementType()!) + "Array";
            if (modelType.Namespace?.EndsWith(".Controllers.POS", StringComparison.Ordinal) == true)
                return (modelType.FullName ?? modelType.Name).Replace('+', '.');
            return modelType.Name.Replace("[]", "Array");
        }
        return SchemaId(type);
    });

    options.AddSecurityDefinition(
        "Bearer",
        new Microsoft.OpenApi.Models.OpenApiSecurityScheme
        {
            Name = "Authorization",

            Type = Microsoft.OpenApi.Models.SecuritySchemeType.Http,

            Scheme = "Bearer",

            BearerFormat = "JWT",

            In = Microsoft.OpenApi.Models.ParameterLocation.Header,

            Description = "Enter the JWT token. Swagger UI adds the Bearer prefix."
        });

    options.AddSecurityDefinition(
        "Company",
        new Microsoft.OpenApi.Models.OpenApiSecurityScheme
        {
            Name = "X-Company",
            Type = Microsoft.OpenApi.Models.SecuritySchemeType.ApiKey,
            In = Microsoft.OpenApi.Models.ParameterLocation.Header,
            Description = "Enter the selected company database name."
        });

    options.AddSecurityRequirement(
        new Microsoft.OpenApi.Models.OpenApiSecurityRequirement
        {
            {
                new Microsoft.OpenApi.Models.OpenApiSecurityScheme
                {
                    Reference =
                        new Microsoft.OpenApi.Models.OpenApiReference
                        {
                            Type =
                                Microsoft.OpenApi.Models.ReferenceType.SecurityScheme,

                            Id = "Bearer"
                        }
                },

                Array.Empty<string>()
            },
            {
                new Microsoft.OpenApi.Models.OpenApiSecurityScheme
                {
                    Reference = new Microsoft.OpenApi.Models.OpenApiReference
                    {
                        Type = Microsoft.OpenApi.Models.ReferenceType.SecurityScheme,
                        Id = "Company"
                    }
                },
                Array.Empty<string>()
            }
        });
});

// ==========================================================
// 8. JWT AUTHENTICATION
// ==========================================================

string jwtKey =
    builder.Configuration["Jwt:Key"]
    ?? throw new InvalidOperationException("JWT key is missing. Configure Jwt:Key in Legend Systems User Secrets. Do not reuse IQora secrets.");

string jwtIssuer =
    builder.Configuration["Jwt:Issuer"]
    ?? throw new InvalidOperationException("JWT issuer is missing. Configure Jwt:Issuer as LegendSystemsAPI.");

string jwtAudience =
    builder.Configuration["Jwt:Audience"]
    ?? throw new InvalidOperationException("JWT audience is missing. Configure Jwt:Audience as LegendSystemsERP.");

if (string.Equals(jwtIssuer, "BackOfficeAPI", StringComparison.OrdinalIgnoreCase) ||
    string.Equals(jwtAudience, "BackOfficeERP", StringComparison.OrdinalIgnoreCase))
{
    throw new InvalidOperationException(
        "Legend Systems cannot use IQora JWT issuer or audience values. Configure Jwt:Issuer=LegendSystemsAPI and Jwt:Audience=LegendSystemsERP.");
}

if (Encoding.UTF8.GetByteCount(jwtKey) < 32)
{
    throw new InvalidOperationException(
        "JWT signing key must be at least 32 bytes.");
}

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters =
            new TokenValidationParameters
            {
                ValidateIssuer = true,

                ValidIssuer = jwtIssuer,

                ValidateAudience = true,

                ValidAudiences = [jwtAudience, OperationalCompanySessions.Audience(jwtAudience)],

                ValidateIssuerSigningKey = true,

                IssuerSigningKey = new SymmetricSecurityKey(
                    Encoding.UTF8.GetBytes(jwtKey)),

                ValidateLifetime = true,

                ClockSkew = TimeSpan.FromSeconds(30)
            };
        options.Events = new Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerEvents
        {
            OnTokenValidated = context =>
            {
                var isScoped = context.Principal?.HasClaim(OperationalCompanySessions.PurposeClaim,
                    OperationalCompanySessions.Purpose) == true;
                var expected = isScoped ? OperationalCompanySessions.Audience(jwtAudience) : jwtAudience;
                var audiences = context.SecurityToken switch
                {
                    Microsoft.IdentityModel.JsonWebTokens.JsonWebToken token => token.Audiences.ToArray(),
                    System.IdentityModel.Tokens.Jwt.JwtSecurityToken token => token.Audiences.ToArray(),
                    _ => Array.Empty<string>()
                };
                if (audiences is not { Length: 1 } || audiences[0] != expected)
                    context.Fail("JWT audience and purpose did not match.");
                return Task.CompletedTask;
            }
        };
    });

builder.Services.AddAuthorization(CentralPlatformSecurity.AddPolicies);
builder.Services.AddMemoryCache();
builder.Services.AddSingleton<LegendSystems.API.Services.ErpKnowledge>();
builder.Services.AddSingleton(provider => new LegendSystems.API.Services.FinancialPeriodService(provider.GetRequiredService<CompanyRegistry>()));
builder.Services.AddSingleton(provider => new LegendSystems.API.Services.IntelligenceHistory(
    provider.GetRequiredService<CompanyRegistry>(), provider.GetRequiredService<IConfiguration>()));
builder.Services.AddSingleton(provider => new LegendSystems.API.Services.IntelligenceQuery(
    provider.GetRequiredService<IConfiguration>(),
    provider.GetRequiredService<Microsoft.Extensions.Caching.Memory.IMemoryCache>(),
    provider.GetRequiredService<ILogger<LegendSystems.API.Services.IntelligenceQuery>>(),
    provider.GetRequiredService<CompanyRegistry>()));
builder.Services.AddSingleton(provider => new LegendSystems.API.Services.PersonalizationService(
    provider.GetRequiredService<IConfiguration>(), TimeProvider.System));
builder.Services.AddSingleton<LegendSystems.API.Services.IIntelligenceInterpreter, LegendSystems.API.Services.ExternalIntelligenceInterpreter>();
builder.Services.AddHttpClient("IntelligenceProvider", client => client.MaxResponseContentBufferSize = 65536)
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddHttpClient("IntelligenceOllama", client => client.MaxResponseContentBufferSize = 65536)
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false });
builder.Services.AddSingleton(provider => new CompanyLicensingStore(provider.GetRequiredService<CentralAuthStore>(), TimeProvider.System));
builder.Services.AddSingleton(CentralAuthStore.FromConfiguration(builder.Configuration));
// Central schema upgrades use the installation account against the central schema.
if (builder.Configuration.GetValue<bool>("CentralAuthMigrations:Enabled"))
{
    Console.WriteLine("Checking central authentication migrations...");
    await CentralAuthMigrationService.RunAsync(builder.Configuration, useLocalCredentials: false);
}
else
    Console.WriteLine("Central authentication migrations disabled.");
var useLocalCentralAuth = localCentralAuthRequested && OperatingSystem.IsWindows() &&
    await CentralLocalDevelopment.TryAddAsync(builder);
if (!useLocalCentralAuth && CentralAuthStore.UsesDefaultConnection(builder.Configuration))
{
    builder.Services.AddSingleton(provider => new CompanyRegistry(
        provider.GetRequiredService<CentralAuthStore>(),
        new CompanyConnectionProbe(CentralAuthStore.ReadInstallationConnection(builder.Configuration),
            acceptExistingAccount: true, usesPrimaryAccount: true),
        TimeProvider.System));
    builder.Services.AddSingleton(provider => new CentralCompanyAssignments(
        provider.GetRequiredService<CentralAuthStore>(), provider.GetRequiredService<CompanyRegistry>(),
        builder.Configuration, provider.GetRequiredService<ILogger<CentralCompanyAssignments>>()));
    builder.Services.AddSingleton(provider => new OperationalCompanySessions(
        provider.GetRequiredService<CentralAuthStore>(), provider.GetRequiredService<CompanyRegistry>(),
        builder.Configuration, TimeProvider.System, "",
        logger: provider.GetRequiredService<ILogger<OperationalCompanySessions>>()));
}
CentralRegistrationSetup.Add(builder, useLocalCentralAuth);
CentralSessionsSetup.Add(builder, useLocalCentralAuth);
if (builder.Environment.IsDevelopment())
{
    Console.WriteLine($"Central authentication provider: {(useLocalCentralAuth ? "Windows local" : "configured")}. " +
        $"DefaultConnection source: {InstallationDiagnostics.ConnectionSource(builder.Configuration)}. " +
        $"ICentralSessions registered: {builder.Services.Any(d => d.ServiceType == typeof(ICentralSessions))}. " +
        $"ICentralRegistration registered: {builder.Services.Any(d => d.ServiceType == typeof(ICentralRegistration))}.");
    if (!builder.Services.Any(d => d.ServiceType == typeof(ICentralSessions)))
        Console.Error.WriteLine("Login unavailable. Check CentralSessions:Enabled and CentralSessions:AllowedOrigins or Cors:AllowedOrigins.");
}

var worksAdminEnabled = PlatformProductionSetup.Configure(builder);
ProductionCompanyProvisioning.Add(builder, worksAdminEnabled);
builder.Services.AddAuthentication().AddScheme<Microsoft.AspNetCore.Authentication.AuthenticationSchemeOptions, PlatformCookieHandler>(CentralPlatformSecurity.IdentityType, _ => { });

// ==========================================================
// 9. CORS CONFIGURATION
// ==========================================================

// Production origins must be explicitly configured in appsettings.json.
// Development also supports local browser and Electron ports.
// Never combine unrestricted origins with credentialed requests.
var configuredOrigins =
    builder.Configuration
        .GetSection("Cors:AllowedOrigins")
        .Get<string[]>()
    ?? Array.Empty<string>();

var allowedOrigins = configuredOrigins
    .Where(origin => !string.IsNullOrWhiteSpace(origin))
    .Select(origin => origin.Trim().TrimEnd('/'))
    .ToHashSet(StringComparer.OrdinalIgnoreCase);

// Production accepts only explicitly configured frontend origins.

var allowLocalOrigins = builder.Environment.IsDevelopment();

builder.Services.AddCors(options =>
{
    options.AddPolicy("LegendSystemsFrontend", policy =>
    {
        policy.SetIsOriginAllowed(origin =>
        {
            if (allowedOrigins.Contains(origin))
                return true;

            return allowLocalOrigins &&
                Uri.TryCreate(origin, UriKind.Absolute, out var uri) &&
                (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) &&
                uri.IsLoopback && string.IsNullOrEmpty(uri.UserInfo) &&
                uri.AbsolutePath == "/" && string.IsNullOrEmpty(uri.Query) &&
                string.IsNullOrEmpty(uri.Fragment);
        })
        .AllowAnyHeader()
        .AllowAnyMethod()
        .WithExposedHeaders("Content-Disposition")
        .AllowCredentials();
    });
});

// ==========================================================
// 10. OTHER APPLICATION SERVICES
// ==========================================================

builder.Services.AddMemoryCache();

builder.Services.AddHttpClient<SmartcallService>();
builder.Services.AddHttpClient("BanklinkSandbox", c => c.Timeout = TimeSpan.FromSeconds(30)).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddScoped<LegendSystems.API.Services.BanklinkService>();

builder.Services.AddScoped<SmartcallService>();

// Company email services.
builder.Services.AddDataProtection().SetApplicationName("LegendSystems");
builder.Services.AddScoped<EmailService>();

// ==========================================================
// 11. BUILD APPLICATION
// ==========================================================

var app = builder.Build();

// ==========================================================
// 12. SWAGGER
// ==========================================================

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI(options => options.DocumentTitle = LegendSystems.API.ProductBrand.Api);
}

// ==========================================================
// 13. ROUTING AND CORS
// ==========================================================

app.UseRouting();

// CORS must run before authentication and authorization.
if (app.Environment.IsDevelopment())
{
    app.Logger.LogInformation("Legend Systems CORS active. Configured origins: {Origins}",
        string.Join(", ", allowedOrigins));
    app.Use(async (context, next) =>
    {
        if (HttpMethods.IsOptions(context.Request.Method) &&
            context.Request.Headers.ContainsKey("Origin"))
        {
            var endpoint = context.GetEndpoint();
            var metadata = endpoint?.Metadata
                .GetOrderedMetadata<Microsoft.AspNetCore.Cors.Infrastructure.ICorsMetadata>();
            app.Logger.LogInformation("CORS preflight: {Origin}; endpoint: {Endpoint}; metadata: {Metadata}",
                context.Request.Headers["Origin"].ToString(), endpoint?.DisplayName,
                metadata == null ? "none" : string.Join(", ", metadata.Select(m => m.GetType().Name)));
            context.Response.OnStarting(() =>
            {
                app.Logger.LogInformation("CORS response: {Status}; allowed origin: {AllowedOrigin}",
                    context.Response.StatusCode,
                    context.Response.Headers["Access-Control-Allow-Origin"].ToString());
                return Task.CompletedTask;
            });
        }
        await next(context);
    });
}
app.UseCors("LegendSystemsFrontend");
app.UseRateLimiter();

// ==========================================================
// 14. HTTPS
// ==========================================================

app.UseHttpsRedirection();

// ==========================================================
// 15. AUTHENTICATION AND AUTHORIZATION
// ==========================================================

app.Use(CentralTokenBoundary.RestrictOperationalUse);
if (worksAdminEnabled)
{
    app.Use(async (context, next) =>
    {
        if (context.Request.Path.StartsWithSegments("/api/central-admin") &&
            !PlatformProductionSetup.Allows(context.Request))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
        await next(context);
    });
}
app.UseAuthentication();
app.Use(CompanyLicensingPolicy.RequireScopedSessionAsync);
app.Use(CompanyRestoreMaintenance.GuardAsync);
app.Use(CompanyScopeMiddleware.RestrictAsync);

app.UseAuthorization();

// ==========================================================
// 16. COMPANY DATABASE MIGRATIONS
// ==========================================================

app.UseMiddleware<CompanyMigrationMiddleware>();
app.Use(CompanyLicensingPolicy.GuardStoreLimitAsync);

// ==========================================================
// 17. DEVEXPRESS REPORTING MIDDLEWARE
// ==========================================================

app.UseDevExpressControls();

// ==========================================================
// 18. API HEALTH CHECK
// ==========================================================

// Public health endpoint for IIS deployment testing.
// Does not expose database credentials or configuration.


app.MapGet("/health", () =>
{
    return Results.Ok(new
    {
        success = true,

        application = "LegendSystems.API",

        status = "Running",

        environment = app.Environment.EnvironmentName,

        serverTime = DateTime.UtcNow
    });
})
.AllowAnonymous();

// ==========================================================
// 19. MAP API CONTROLLERS
// ==========================================================

app.MapControllers();

// ==========================================================
// 20. START APPLICATION
// ==========================================================

app.Run();
