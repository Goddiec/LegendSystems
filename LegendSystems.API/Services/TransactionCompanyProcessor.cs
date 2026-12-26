using LegendSystems.API.Controllers;
using LegendSystems.API.DataProcessing;
using LegendSystems.API.DataProcessing.DTOs;
using LegendSystems.API.Models.DataProcessing;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;

namespace LegendSystems.API.Services;

/// <summary>Invokes the six existing posting batches sequentially for one company.</summary>
public sealed class TransactionCompanyProcessor : ITransactionCompanyProcessor
{
    private readonly TransactionProcessingDbContextFactory _dbFactory;
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly ILogger<ProcessTransactionsController> _controllerLogger;
    private readonly ILogger<TransactionCompanyProcessor> _logger;
    private readonly DataProcessingAuditService _audit;
    private readonly DataProcessingCentreService _connections;

    public TransactionCompanyProcessor(
        TransactionProcessingDbContextFactory dbFactory,
        IHttpContextAccessor httpContextAccessor,
        ILogger<ProcessTransactionsController> controllerLogger,
        ILogger<TransactionCompanyProcessor> logger,
        DataProcessingAuditService audit, DataProcessingCentreService connections)
    {
        _dbFactory = dbFactory;
        _httpContextAccessor = httpContextAccessor;
        _controllerLogger = controllerLogger;
        _logger = logger;
        _audit = audit;
        _connections = connections;
    }

    public async Task ProcessCompanyAsync(
        ProcessingCompany company,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(company);
        cancellationToken.ThrowIfCancellationRequested();

        string connectionString;
        await using (var testConnection = await _connections.CreateCompanyConnectionAsync(company, cancellationToken))
        {
            connectionString = testConnection.ConnectionString;
            await testConnection.OpenAsync(cancellationToken);
        }

        var previousContext = _httpContextAccessor.HttpContext;
        var context = new DefaultHttpContext();
        context.Request.Headers["X-Company"] = company.DatabaseName;
        context.Items[TransactionProcessingDbContextFactory.ConnectionStringItemKey] =
            connectionString;
        _httpContextAccessor.HttpContext = context;

        try
        {
            var controller = new ProcessTransactionsController(_dbFactory, _controllerLogger)
            {
                ControllerContext = new ControllerContext { HttpContext = context }
            };

            var jobs = new (string Name, Func<PostTransProcessRequestDto, Task<IActionResult>> Run)[]
            {
                ("Invoice", controller.PostInvoiceBatch),
                ("GRN", controller.PostGRNBatch),
                ("Supplier invoice", controller.PostSupplierInvoiceBatch),
                ("Return/debit", controller.PostReturnDebitBatch),
                ("Receipt", controller.PostReceiptBatch),
                ("Payout", controller.PostPayoutBatch)
            };

            var failures = new List<string>();

            foreach (var job in jobs)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var started = DateTime.UtcNow;
                try
                {
                    _logger.LogInformation(
                        "Starting {Batch} posting for {Company} ({Database}).",
                        job.Name, company.CompanyName, company.DatabaseName);

                    var actionResult = await job.Run(new PostTransProcessRequestDto
                    {
                        IsLastYear = false
                    });

                    var errorMessages = ExtractErrors(actionResult);
                    if (actionResult is ObjectResult objectResult &&
                        objectResult.StatusCode is >= 400)
                    {
                        errorMessages.Insert(0, $"Posting action returned HTTP {objectResult.StatusCode}.");
                    }

                    if (errorMessages.Count > 0)
                        throw new InvalidOperationException(string.Join(" | ", errorMessages.Take(5)));

                    var duration = (long)(DateTime.UtcNow - started).TotalMilliseconds;
                    await _audit.RecordBatchAsync(
                        company, job.Name, true,
                        $"{job.Name} batch completed. Review the API processing logs for document-level details.",
                        duration, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    var duration = (long)(DateTime.UtcNow - started).TotalMilliseconds;
                    failures.Add($"{job.Name}: {ex.Message}");
                    _logger.LogError(ex,
                        "{Batch} posting failed for company {Company}.",
                        job.Name, company.CompanyName);

                    await _audit.RecordBatchAsync(
                        company, job.Name, false, ex.Message, duration, cancellationToken);
                }
            }

            if (failures.Count > 0)
            {
                throw new InvalidOperationException(
                    "One or more posting batches reported errors: " + string.Join("; ", failures));
            }
        }
        finally
        {
            _httpContextAccessor.HttpContext = previousContext;
        }
    }

    private static List<string> ExtractErrors(IActionResult result)
    {
        if (result is not ObjectResult objectResult || objectResult.Value is null)
            return new List<string>();

        if (objectResult.Value is IEnumerable<ProcessLogDto> logs)
        {
            return logs
                .Where(x => string.Equals(x.Level, "ERROR", StringComparison.OrdinalIgnoreCase))
                .Select(x => string.IsNullOrWhiteSpace(x.Message) ? "A posting error was reported." : x.Message)
                .ToList();
        }

        return new List<string>();
    }
}
