using MySqlConnector;

namespace LegendSystems.API.Services;

/// <summary>
/// Runs one sequential queue. The next cycle starts 30 seconds after the
/// previous cycle completes. A MySQL named lock prevents multiple API
/// instances from running the queue at the same time.
/// </summary>
public sealed class DataProcessingBackgroundService : BackgroundService
{
    private const string LockName = "BackOffice.TransactionProcessing.Queue";
    private static readonly TimeSpan DelayAfterCycle = TimeSpan.FromSeconds(30);
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<DataProcessingBackgroundService> _logger;

    public DataProcessingBackgroundService(
        IServiceScopeFactory scopeFactory,
        ILogger<DataProcessingBackgroundService> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation(
            "Transaction processing worker started. Cycles are separated by 30 seconds after completion.");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ProcessCycleAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unexpected transaction processing cycle error.");
            }

            try
            {
                await Task.Delay(DelayAfterCycle, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    private async Task ProcessCycleAsync(CancellationToken cancellationToken)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var centre = scope.ServiceProvider.GetRequiredService<DataProcessingCentreService>();
        var processor = scope.ServiceProvider.GetRequiredService<ITransactionCompanyProcessor>();
        var audit = scope.ServiceProvider.GetRequiredService<DataProcessingAuditService>();

        // Keep this connection open for the complete queue; MySQL releases the
        // named lock automatically if the connection is lost.
        await using var lockConnection = centre.CreateCentralConnection();
        try
        {
            await lockConnection.OpenAsync(cancellationToken);
        }
        catch (MySqlException ex) when (ex.Number == 1049 || ex.Number == 1146)
        {
            _logger.LogWarning(ex,
                "Central database {DatabaseName} or its registry table is unavailable. No transactions will be processed.",
                DataProcessingCentreService.DatabaseName);
            return;
        }

        await using (var lockCommand = new MySqlCommand("SELECT GET_LOCK(@lockName, 0);", lockConnection))
        {
            lockCommand.Parameters.AddWithValue("@lockName", LockName);
            var result = await lockCommand.ExecuteScalarAsync(cancellationToken);
            if (Convert.ToInt32(result) != 1)
            {
                _logger.LogDebug("Another BackOffice API instance owns the transaction queue lock.");
                return;
            }
        }

        try
        {
            var companies = await centre.GetEnabledCompaniesAsync(cancellationToken);
            if (companies is null || companies.Count == 0)
                return;

            var enforceLicensing = LegendSystems.API.Authentication.CompanyLicensingPolicy.Enforced(
                scope.ServiceProvider.GetRequiredService<IConfiguration>());
            var licensing = scope.ServiceProvider.GetRequiredService<LegendSystems.API.Authentication.CompanyLicensingStore>();
            foreach (var company in companies)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (CompanyRestoreMaintenance.IsRestoring(company.DatabaseName)) continue;
                var companySucceeded = false;
                var auditStarted = false;
                string? companyError = null;

                try
                {
                    if (enforceLicensing)
                    {
                        var licence = await licensing.FindByEndpointAsync(company.Host, company.Port, company.DatabaseName, cancellationToken);
                        if (licence is null || !licence.CanWrite(licensing.Now) ||
                            !licence.Modules.Contains("accounting", StringComparer.Ordinal))
                        {
                            _logger.LogInformation("Transaction processing skipped for company {CompanyName} because its licence does not permit it.", company.CompanyName);
                            continue;
                        }
                    }
                    await audit.StartCompanyAsync(company, cancellationToken);
                    auditStarted = true;
                    _logger.LogInformation(
                        "Processing enabled company {CompanyName}, database {DatabaseName}.",
                        company.CompanyName, company.DatabaseName);

                    await processor.ProcessCompanyAsync(company, cancellationToken);
                    companySucceeded = true;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    companyError = ex.Message;
                    _logger.LogError(ex,
                        "Processing failed for company {CompanyName} ({DatabaseName}). Continuing with the next company.",
                        company.CompanyName, company.DatabaseName);
                }
                finally
                {
                    try
                    {
                        if (auditStarted)
                            await audit.FinishCompanyAsync(
                                company, companySucceeded, companyError, CancellationToken.None);
                    }
                    catch (Exception auditException)
                    {
                        _logger.LogError(auditException,
                            "Could not update processing status for company {CompanyName}.",
                            company.CompanyName);
                    }
                }
            }
        }
        finally
        {
            try
            {
                await using var releaseCommand = new MySqlCommand(
                    "SELECT RELEASE_LOCK(@lockName);", lockConnection);
                releaseCommand.Parameters.AddWithValue("@lockName", LockName);
                await releaseCommand.ExecuteScalarAsync(CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "Could not explicitly release the transaction queue lock. MySQL will release it when the connection closes.");
            }
        }
    }
}
