using LegendSystems.API.Authentication;
using LegendSystems.API.Database.Migrations;
using LegendSystems.API.Reports;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;

namespace LegendSystems.API.Controllers;

[ApiController]
[Authorize]
[Route("api/reports/turnover-comparison")]
public sealed class TurnoverComparisonPreparationController : ControllerBase
{
    public sealed record PrepareRequest(
        string StoreFrom,
        string StoreTo,
        string DateFrom,
        string DateTo);

    private readonly ILogger<TurnoverComparisonPreparationController> _logger;

    public TurnoverComparisonPreparationController(
        ILogger<TurnoverComparisonPreparationController> logger)
    {
        _logger = logger;
    }

    [HttpPost("prepare")]
    public async Task<IActionResult> Prepare([FromBody] PrepareRequest criteria)
    {
        var traceId = HttpContext.TraceIdentifier;
        var cancellationToken = HttpContext.RequestAborted;
        string? database = null;
        var stage = "authorization";

        _logger.LogInformation(
            "Turnover comparison preparation started. Trace: {TraceId}", traceId);

        try
        {
            var scope = CompanyAssignedStores.Resolve(HttpContext);
            if (User.Identity?.IsAuthenticated != true || scope is null ||
                scope.Permissions.GetValueOrDefault("ERPReports") != 1)
                return StatusCode(403, new
                {
                    success = false, stage, traceId,
                    message = "Turnover comparison report access denied."
                });

            stage = "validation";
            var validated = LegacyTurnoverComparison.ValidateCriteria(
                new LegacyTurnoverComparison.Criteria(
                    criteria.StoreFrom, criteria.StoreTo, criteria.DateFrom, criteria.DateTo));

            if (!CompanyAssignedStores.Allows(scope, validated.FromStore) ||
                !CompanyAssignedStores.Allows(scope, validated.ToStore))
                return StatusCode(403, new
                {
                    success = false, stage, traceId,
                    message = "Store access denied."
                });

            stage = "connect";
            var registry = HttpContext.RequestServices.GetRequiredService<CompanyRegistry>();
            if (!registry.UsesPrimaryAccount)
                throw new InvalidOperationException("Turnover view preparation requires the configured DefaultConnection account.");

            await using var db = await registry.OpenOperationalAsync(scope.Company, cancellationToken)
                ?? throw new UnauthorizedAccessException("The registered company connection is unavailable.");

            stage = "identify";
            using (var identity = new MySqlCommand("SELECT DATABASE(), CURRENT_USER()", db))
            {
                await using var reader = await identity.ExecuteReaderAsync(cancellationToken);
                if (!await reader.ReadAsync(cancellationToken) || reader.IsDBNull(0))
                    throw new InvalidOperationException("No company database is selected.");

                database = reader.GetString(0);
                if (!string.Equals(database, scope.Company.Database, StringComparison.Ordinal))
                    throw new InvalidOperationException("The open connection does not match the assigned company database.");
                _logger.LogInformation(
                    "Turnover preparation connected to {Server}/{Database} as {MySqlUser}. Trace: {TraceId}",
                    db.DataSource, database, reader.GetString(1), traceId);
            }

            stage = "create";
            using (var create = new MySqlCommand(V084_CreateTurnoverComparisonView.Sql, db))
            {
                create.CommandTimeout = 120;
                await create.ExecuteNonQueryAsync(cancellationToken);
            }

            stage = "verify";
            using (var verify = new MySqlCommand(
                @"SELECT store, storename, sale_date, month, monthname, year,
                         total_sales_value, average_sale_value, number_of_sales,
                         CurrencySymbol, prev_month_sales, growth_percentage
                  FROM view_turnover_monthly_new LIMIT 1", db))
            {
                verify.CommandTimeout = 120;
                await using var reader = await verify.ExecuteReaderAsync(cancellationToken);
                if (reader.FieldCount != 12)
                    throw new InvalidOperationException("Unexpected turnover view structure.");
                await reader.ReadAsync(cancellationToken);
            }

            _logger.LogInformation(
                "Turnover view verified in {Database}. Trace: {TraceId}",
                database, traceId);

            return Ok(new
            {
                success = true,
                database,
                view = "view_turnover_monthly_new",
                traceId
            });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (UnauthorizedAccessException ex)
        {
            _logger.LogWarning(ex, "Turnover preparation denied. Trace: {TraceId}", traceId);
            return StatusCode(403, new
            {
                success = false, stage, traceId,
                message = "Company or report access denied."
            });
        }
        catch (ArgumentException ex) when (stage == "validation")
        {
            return BadRequest(new { success = false, stage, traceId, message = ex.Message });
        }
        catch (MySqlException ex)
        {
            _logger.LogError(ex,
                "Turnover preparation failed at {Stage} in {Database}. MySQL error {Number}. Trace: {TraceId}",
                stage, database, ex.Number, traceId);

            return StatusCode(500, new
            {
                success = false, stage, database, traceId,
                mysqlError = ex.Number,
                message = stage == "create" && ex.Number is 1044 or 1142 or 1143
                    ? "The configured MySQL account needs CREATE VIEW and DROP to replace the turnover view and SELECT on its source tables."
                    : stage == "verify" && ex.Number is 1044 or 1142 or 1143
                        ? "The company MySQL account needs SELECT on the turnover view and its source tables."
                        : $"MySQL could not prepare the turnover view at {stage} (error {ex.Number})."
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "Turnover preparation failed at {Stage} in {Database}. Trace: {TraceId}",
                stage, database, traceId);

            return StatusCode(500, new
            {
                success = false, stage, database, traceId,
                message = "The API could not prepare the turnover view. Check the API log."
            });
        }
    }
}
