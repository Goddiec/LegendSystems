using LegendSystems.API.Authentication;
using LegendSystems.API.Models.DataProcessing;
using MySqlConnector;

namespace LegendSystems.API.Services;

/// <summary>
/// Reads the central processing registry. The central database is deliberately
/// derived from DefaultConnection because it resides on the same MySQL server.
/// </summary>
public sealed class DataProcessingCentreService
{
    public const string DatabaseName = "dataprocessingcentre";

    private readonly IConfiguration _configuration;
    private readonly ILogger<DataProcessingCentreService> _logger;
    private readonly IServiceProvider _services;

    public DataProcessingCentreService(
        IConfiguration configuration,
        ILogger<DataProcessingCentreService> logger, IServiceProvider services)
    {
        _configuration = configuration;
        _logger = logger;
        _services = services;
    }

    public MySqlConnection CreateCentralConnection()
    {
        var builder = CentralAuthStore.ReadInstallationConnection(_configuration);
        builder.Database = DatabaseName;

        return new MySqlConnection(builder.ConnectionString);
    }

    /// <summary>
    /// Returns null when the central database/table is unavailable. This allows
    /// the hosted worker to retry on its next cycle without stopping the API.
    /// </summary>
    public async Task<IReadOnlyList<ProcessingCompany>?> GetEnabledCompaniesAsync(
        CancellationToken cancellationToken = default)
    {
        await using var connection = CreateCentralConnection();

        try
        {
            await connection.OpenAsync(cancellationToken);

            const string sql = """
                SELECT idx, company_name, host, db, port, prefix, country, currencyCode
                FROM tblcompanies
                WHERE is_enabled = 1
                ORDER BY idx
                """;

            await using var command = new MySqlCommand(sql, connection);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);

            var companies = new List<ProcessingCompany>();
            var idxOrdinal = reader.GetOrdinal("idx");
            var companyNameOrdinal = reader.GetOrdinal("company_name");
            var hostOrdinal = reader.GetOrdinal("host");
            var databaseOrdinal = reader.GetOrdinal("db");
            var portOrdinal = reader.GetOrdinal("port");
            var prefixOrdinal = reader.GetOrdinal("prefix");
            var countryOrdinal = reader.GetOrdinal("country");
            var currencyOrdinal = reader.GetOrdinal("currencyCode");

            while (await reader.ReadAsync(cancellationToken))
            {
                companies.Add(new ProcessingCompany
                {
                    Idx = reader.GetInt64(idxOrdinal),
                    CompanyName = reader.GetString(companyNameOrdinal),
                    Host = reader.GetString(hostOrdinal),
                    DatabaseName = reader.GetString(databaseOrdinal),
                    Port = reader.IsDBNull(portOrdinal) ? CentralAuthStore.ReadInstallationConnection(_configuration).Port : reader.GetUInt32(portOrdinal),
                    Prefix = reader.IsDBNull(prefixOrdinal) ? null : reader.GetString(prefixOrdinal),
                    Country = reader.IsDBNull(countryOrdinal) ? null : reader.GetString(countryOrdinal),
                    CurrencyCode = reader.IsDBNull(currencyOrdinal) ? null : reader.GetString(currencyOrdinal)
                });
            }

            return companies;
        }
        catch (MySqlException ex) when (ex.Number == 1049 || ex.Number == 1146)
        {
            _logger.LogWarning(
                "Data processing centre is not ready ({DatabaseName}). Create the database and its tables; the worker will retry later.",
                DatabaseName);
            return null;
        }
        catch (MySqlException ex)
        {
            _logger.LogError(ex,
                "Could not read enabled companies from {DatabaseName}. The next cycle will retry.",
                DatabaseName);
            return null;
        }
    }

    public async Task<MySqlConnection> CreateCompanyConnectionAsync(ProcessingCompany company, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(company);

        var primary = CentralAuthStore.ReadInstallationConnection(_configuration);
        var registry = _services.GetService<CompanyRegistry>();
        if (registry is not { UsesPrimaryAccount: true } || company.Port > 65535 ||
            !MySqlEndpoint.SameHost(primary.Server, company.Host) || primary.Port != company.Port ||
            await registry.FindActiveTargetAsync(company.Host, (int)company.Port, company.DatabaseName, ct) is not { } registered)
            throw new InvalidOperationException("The processing target is not an active registered company on the configured endpoint.");

        if (CompanyLicensingPolicy.Enforced(_configuration))
        {
            var licences = _services.GetRequiredService<CompanyLicensingStore>();
            var licence = await licences.GetAsync(registered.Id, ct);
            if (!CompanyLicensingPolicy.Allows(licence, licences.Now, "ProcessTransactions", "", "POST", ""))
                throw new InvalidOperationException("The processing company has no active accounting entitlement.");
        }

        if (primary.Server is not ("127.0.0.1" or "::1" or "localhost") && primary.SslMode != MySqlSslMode.VerifyFull)
            throw new InvalidOperationException("Remote primary-account processing requires verified TLS.");
        primary.Database = company.DatabaseName;
        primary.AllowLoadLocalInfile = false;
        primary.AllowUserVariables = true;
        primary.DefaultCommandTimeout = 120;
        return new MySqlConnection(primary.ConnectionString);
    }
}
