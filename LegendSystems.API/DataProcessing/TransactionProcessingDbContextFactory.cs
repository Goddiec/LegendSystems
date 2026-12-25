using Microsoft.EntityFrameworkCore;
using MySqlConnector;
using LegendSystems.API.Authentication;

namespace LegendSystems.API.DataProcessing;

public sealed class TransactionProcessingDbContextFactory
{
    public const string ConnectionStringItemKey = "TransactionProcessing.ConnectionString";
    private readonly IConfiguration _configuration;
    private readonly IHttpContextAccessor _httpContextAccessor;

    public TransactionProcessingDbContextFactory(
        IConfiguration configuration, IHttpContextAccessor httpContextAccessor)
    {
        _configuration = configuration;
        _httpContextAccessor = httpContextAccessor;
    }

    public async Task<TransactionProcessingDbContext> CreateAsync(string databaseName, CancellationToken ct)
    {
        var request = _httpContextAccessor.HttpContext;
        if (request?.Items[OperationalCompanySessions.ScopeItem] is CompanyScope scope)
        {
            if (!string.Equals(databaseName, scope.Company.Database, StringComparison.Ordinal))
                throw new InvalidOperationException("The requested company does not match the validated company scope.");

            var connection = await CompanyOperationalConnection.OpenAsync(request,
                () => throw new InvalidOperationException("The validated company connection is required."), ct, forEntityFramework: true);
            var options = new DbContextOptionsBuilder<TransactionProcessingDbContext>()
                .UseMySql(ServerVersion, sql => sql.CommandTimeout(120))
                .Options;
            var context = new TransactionProcessingDbContext(options);
            try
            {
                context.Database.SetDbConnection(connection, contextOwnsConnection: true);
                return context;
            }
            catch
            {
                await context.DisposeAsync();
                await connection.DisposeAsync();
                throw;
            }
        }
        return Create(databaseName);
    }

    private static readonly MySqlServerVersion ServerVersion = new(new Version(8, 0, 44));

    public TransactionProcessingDbContext Create(string databaseName)
    {
        if (string.IsNullOrWhiteSpace(databaseName))
            throw new InvalidOperationException("Company database name is required.");

        var request = _httpContextAccessor.HttpContext;
        if (request?.User.HasClaim(OperationalCompanySessions.PurposeClaim, OperationalCompanySessions.Purpose) == true ||
            request?.Items[OperationalCompanySessions.ScopeItem] is CompanyScope)
            throw new InvalidOperationException("A scoped request must use the registered company connection.");

        var workerConnection = request?.Items[ConnectionStringItemKey]?.ToString();
        var connectionString = workerConnection;

        if (string.IsNullOrWhiteSpace(connectionString))
            connectionString = _configuration.GetConnectionString("DefaultConnection");

        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException("No company database connection is available.");

        var builder = new MySqlConnectionStringBuilder(connectionString)
        {
            Database = databaseName,
            AllowUserVariables = true,
            TreatTinyAsBoolean = true,
            DefaultCommandTimeout = 120
        };

        var options = new DbContextOptionsBuilder<TransactionProcessingDbContext>()
            .UseMySql(builder.ConnectionString, ServerVersion)
            .Options;

        return new TransactionProcessingDbContext(options);
    }
}
