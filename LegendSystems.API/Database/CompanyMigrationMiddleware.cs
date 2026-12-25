
using System.Collections.Concurrent;
using MySqlConnector;
using LegendSystems.API.Authentication;

namespace LegendSystems.API.Database;

public sealed class CompanyMigrationMiddleware
{
    private readonly ConcurrentDictionary<ulong, DateTimeOffset> _retryAfter = new();

    private readonly RequestDelegate _next;
    private readonly ILogger<CompanyMigrationMiddleware> _logger;
    private readonly bool _autoApply;

    public CompanyMigrationMiddleware(
        RequestDelegate next,
        IConfiguration configuration,
        IWebHostEnvironment environment,
        ILogger<CompanyMigrationMiddleware> logger)
    {
        _next = next;
        _logger = logger;

        _autoApply = environment.IsDevelopment() &&
            configuration.GetValue<bool>("Migrations:AutoApply");

        _logger.LogInformation(
            "Automatic company database migrations enabled: {AutoApply} ({Environment}).",
            _autoApply,
            environment.EnvironmentName);
    }

    public async Task InvokeAsync(HttpContext context)
    {
        if (!_autoApply ||
            context.User.Identity?.IsAuthenticated != true ||
            context.Items[OperationalCompanySessions.ScopeItem] is not CompanyScope scope)
        {
            _logger.LogDebug(
                "Company migration check skipped. Automatic migrations enabled: {AutoApply}.",
                _autoApply);

            await _next(context);
            return;
        }

        var migrationUnavailable =
            _retryAfter.TryGetValue(
                scope.Company.Id,
                out var retryAfter) &&
            retryAfter > DateTimeOffset.UtcNow;

        if (!migrationUnavailable)
        {
            try
            {
                var migrations = context.RequestServices
                    .GetRequiredService<DatabaseMigrationService>();

                await migrations.RunMigrationsAsync(scope.Company, context.RequestAborted,
                    context.RequestServices.GetService<CompanyRegistry>());

                _retryAfter.TryRemove(scope.Company.Id, out _);
            }
            catch (Exception exception)
                when (exception is not OperationCanceledException)
            {
                _retryAfter[scope.Company.Id] =
                    DateTimeOffset.UtcNow.AddMinutes(1);

                migrationUnavailable = true;

                _logger.LogWarning(
                    "Company migration check failed for {CompanyId} ({CompanyName}), database {Database}. " +
                    "{Reason} Continuing the request and retrying on a later request.",
                    scope.Company.Id, scope.Company.Name, scope.Company.Database,
                    exception switch
                    {
                        MySqlException sql => $"MySQL error {sql.Number}.",
                        CompanyMigrationCredentialException credential => credential.Message,
                        _ => exception.GetType().Name + "."
                    });
            }
        }

        try
        {
            await _next(context);
        }
        catch (MySqlException exception)
            when (migrationUnavailable &&
                  !context.Response.HasStarted &&
                  exception.Number is 1054 or 1146)
        {
            _logger.LogWarning(
                exception,
                "Route {Route} requires unavailable schema for company {CompanyId}.",
                context.GetEndpoint()?.DisplayName,
                scope.Company.Id);

            context.Response.StatusCode =
                StatusCodes.Status503ServiceUnavailable;

            await context.Response.WriteAsJsonAsync(new
            {
                success = false,
                message =
                    "This operation requires a table or column missing " +
                    "from the selected company database. " +
                    "Check the API migration log."
            });
        }
    }
}
