using LegendSystems.API.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;
using System.Globalization;

namespace LegendSystems.API.Controllers;

[ApiController]
[Authorize]
[Route("api/store-performance")]
public sealed class StorePerformanceController(
    ILogger<StorePerformanceController> logger) : ControllerBase
{
    [HttpGet]
    [CompanyOperation("GET", "ERPEditStore", "periodNumber")]
    public async Task<IActionResult> Get(
        [FromQuery] int periodNumber,
        CancellationToken ct)
    {
        // Validate the selected company session.
        if (HttpContext.Items[OperationalCompanySessions.ScopeItem]
            is not CompanyScope scope)
        {
            return Forbid();
        }

        // Validate store access permission.
        if (!scope.Permissions.TryGetValue(
                "ERPEditStore", out var storePermission)
            || storePermission != 1)
        {
            return Forbid();
        }

        if (periodNumber is < 1 or > 13)
        {
            return BadRequest(new
            {
                success = false,
                message = "Invalid period."
            });
        }

        try
        {
            await using var db =
                await CompanyOperationalConnection.OpenAsync(
                    HttpContext,
                    () => throw new InvalidOperationException(
                        "Company session required."),
                    ct);

            // Load configured financial periods.
            var periods =
                await PeriodController.ReadConfiguredPeriodsAsync(
                    db, false, ct);

            var p = periods.FirstOrDefault(
                x => x.PeriodNumber == periodNumber);

            if (p is null)
            {
                return NotFound(new
                {
                    success = false,
                    message = "Period not configured."
                });
            }

            DateTime Parse(string value) =>
                DateTime.ParseExact(
                    value,
                    "yyyy-MM-dd",
                    CultureInfo.InvariantCulture);

            var start = Parse(p.StartDate);
            var end = Parse(p.EndDate);

            var days = (end - start).Days + 1;

            var elapsed = Math.Clamp(
                (DateTime.Today - start).Days + 1,
                0,
                days);

            // Load previous financial period.
            var previous = periods.FirstOrDefault(
                x => x.PeriodNumber == periodNumber - 1);

            if (periodNumber == 1)
            {
                previous =
                    (await PeriodController.ReadConfiguredPeriodsAsync(
                        db, true, ct))
                    .OrderByDescending(x => x.PeriodNumber)
                    .FirstOrDefault();
            }

            var previousStart = previous is null
                ? start
                : Parse(previous.StartDate);

            var previousDays = previous is null
                ? 0
                : (Parse(previous.EndDate) - previousStart).Days + 1;

            // Compare equal elapsed days.
            var comparable =
                elapsed > 0 && previousDays >= elapsed;

            // Respect cost-price visibility permissions.
            var showGp =
                scope.Permissions.TryGetValue(
                    "ERPHideCostPrice", out var hide)
                && hide == 0;

            var rows = new List<object>();

            // Aggregate revenue per store and currency.
            var sql = @"
                SELECT
                    h.store,

                    COALESCE(
                        NULLIF(TRIM(h.currency_code), ''),
                        'Unknown'
                    ) AS currency,

                    COALESCE(SUM(
                        CASE
                            WHEN h.sale_date >= @start
                             AND h.sale_date < @stop
                            THEN COALESCE(h.total_incl, 0)
                               - COALESCE(h.total_tax, 0)
                            ELSE 0
                        END
                    ), 0) AS revenue,

                    COALESCE(SUM(
                        CASE
                            WHEN h.sale_date >= @prior
                             AND h.sale_date < @priorStop
                            THEN COALESCE(h.total_incl, 0)
                               - COALESCE(h.total_tax, 0)
                            ELSE 0
                        END
                    ), 0) AS previousRevenue,

                    SUM(
                        CASE
                            WHEN h.sale_date >= @start
                             AND h.sale_date < @stop
                            THEN 1
                            ELSE 0
                        END
                    ) AS documents, " +

                    (showGp
                        ? @"COALESCE(SUM(
                            CASE
                                WHEN h.sale_date >= @start
                                 AND h.sale_date < @stop
                                THEN COALESCE(h.total_cost, 0)
                                ELSE 0
                            END
                        ), 0)"
                        : "NULL") +

                    @" AS cost

                FROM tblsalesheader h

                WHERE h.doc_type IN (1, 2)

                AND
                (
                    (
                        h.sale_date >= @start
                        AND h.sale_date < @stop
                    )
                    OR
                    (
                        h.sale_date >= @prior
                        AND h.sale_date < @priorStop
                    )
                )"

                + CompanyAssignedStores.Filter(scope, "h.store")

                + @"
                GROUP BY h.store, currency;";

            await using var cmd = new MySqlCommand(sql, db);

            cmd.Parameters.AddWithValue(
                "@start", start);

            cmd.Parameters.AddWithValue(
                "@stop", start.AddDays(elapsed));

            cmd.Parameters.AddWithValue(
                "@prior", previousStart);

            cmd.Parameters.AddWithValue(
                "@priorStop",
                previousStart.AddDays(comparable ? elapsed : 0));

            // Apply assigned-store restrictions.
            CompanyAssignedStores.Bind(cmd, scope);

            await using var reader =
                await cmd.ExecuteReaderAsync(ct);

            while (await reader.ReadAsync(ct))
            {
                if (reader.IsDBNull(0))
                    continue;

                var code = reader.GetString(0).Trim();

                if (!scope.Stores.Contains(
                        code, StringComparer.Ordinal))
                {
                    continue;
                }

                rows.Add(new
                {
                    storeCode = code,

                    currency = reader.GetString(1),

                    revenue = reader.GetDecimal(2),

                    previousRevenue = comparable
                        ? reader.GetDecimal(3)
                        : (decimal?)null,

                    documents = reader.GetInt64(4),

                    cost = showGp && !reader.IsDBNull(5)
                        ? reader.GetDecimal(5)
                        : (decimal?)null
                });
            }

            return Ok(new
            {
                success = true,

                data = new
                {
                    periodNumber,
                    startDate = p.StartDate,
                    endDate = p.EndDate,
                    days,
                    elapsed,
                    comparable,
                    showGp,
                    rows
                }
            });
        }
        catch (OperationCanceledException)
            when (ct.IsCancellationRequested)
        {
            return StatusCode(499);
        }
        catch (Exception ex)
        {
            logger.LogError(
                ex,
                "Store performance query failed.");

            return StatusCode(500, new
            {
                success = false,
                message =
                    "Unable to load store revenue. Check API log."
            });
        }
    }
}