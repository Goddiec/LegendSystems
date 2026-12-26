using LegendSystems.API.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;
using System.Globalization;

namespace LegendSystems.API.Controllers
{
    [ApiController]
    [Route("api/periods")]
    [Authorize]
    public sealed class PeriodController : ControllerBase
    {
        private readonly ILogger<PeriodController> _logger;

        public PeriodController(ILogger<PeriodController> logger)
        {
            _logger = logger;
        }

        // GET: api/periods/current-year
        // Returns all configured periods for the current financial year.
        // IsCurrent is based on today's date falling within the period dates.
        [HttpGet("current-year")]
        [CompanyOperation("GET", "financial-periods-read")]
        public Task<IActionResult> GetCurrentYearPeriods(
            CancellationToken cancellationToken)
            => GetYearPeriods("This", cancellationToken);

        // GET: api/periods/last-year
        // Returns all configured periods for the previous financial year.
        [HttpGet("last-year")]
        [CompanyOperation("GET", "financial-periods-read")]
        public Task<IActionResult> GetLastYearPeriods(
            CancellationToken cancellationToken)
            => GetYearPeriods("Last", cancellationToken);

        // GET: api/periods/current
        // Returns only the period containing today's date, if configured.
        [HttpGet("current")]
        [CompanyOperation("GET", "financial-periods-read")]
        public async Task<IActionResult> GetCurrentPeriod(
            CancellationToken cancellationToken)
        {
            var result = await ReadPeriods("This", cancellationToken);
            if (result.Error != null)
                return result.Error;

            var current = result.Periods.FirstOrDefault(p => p.IsCurrent);
            if (current == null)
            {
                return NotFound(new
                {
                    success = false,
                    message = "No financial period contains today's date."
                });
            }

            return Ok(new
            {
                success = true,
                message = "Current month period loaded successfully.",
                data = current
            });
        }

        private async Task<IActionResult> GetYearPeriods(
            string suffix,
            CancellationToken cancellationToken)
        {
            var result = await ReadPeriods(suffix, cancellationToken);
            if (result.Error != null)
                return result.Error;

            return Ok(new
            {
                success = true,
                message = suffix == "This"
                    ? "Current financial-year periods loaded successfully."
                    : "Previous financial-year periods loaded successfully.",
                data = new
                {
                    financialYear = result.FinancialYear,
                    periods = result.Periods
                }
            });
        }

        private async Task<PeriodReadResult> ReadPeriods(
            string suffix,
            CancellationToken cancellationToken)
        {
            if (HttpContext.Items[OperationalCompanySessions.ScopeItem] is not CompanyScope)
                return PeriodReadResult.Failed(StatusCode(403, new
                {
                    success = false,
                    message = "A valid central company session is required."
                }));

            try
            {
                await using var connection = await CompanyOperationalConnection.OpenAsync(
                    HttpContext, () => throw new InvalidOperationException("A central company session is required."), cancellationToken);
                var periods = await ReadConfiguredPeriodsAsync(connection, suffix == "Last", cancellationToken);
                if (periods.Count == 0)
                {
                    return PeriodReadResult.Failed(NotFound(new
                    {
                        success = false,
                        message = "This financial year has no valid configured periods."
                    }));
                }
                return PeriodReadResult.Succeeded(periods[0].FinancialYear, periods);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return PeriodReadResult.Failed(StatusCode(499));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load {PeriodYear} financial periods.", suffix);

                return PeriodReadResult.Failed(StatusCode(500, new
                {
                    success = false,
                    message = "Unable to load financial periods. Check the API log for details."
                }));
            }
        }

        internal static async Task<List<FinancialPeriod>> ReadConfiguredPeriodsAsync(
            MySqlConnection connection, bool previous, CancellationToken cancellationToken)
        {
            var suffix = previous ? "Last" : "This";
            var periods = new List<FinancialPeriod>();
            await using var command = new MySqlCommand(BuildPeriodQuery(suffix), connection);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
                return periods;

            int? startYear = reader["StartYear"] == DBNull.Value ? null : Convert.ToInt32(reader["StartYear"]);
            int? configured = reader["CurrentPeriod"] == DBNull.Value ? null : Convert.ToInt32(reader["CurrentPeriod"]);
            var today = DateTime.Today;
            for (int i = 1; i <= 13; i++)
            {
                if (ReadPeriod(reader, suffix, i, today, configured) is { } period)
                    periods.Add(period);
            }

            if (periods.Count > 0)
            {
                var year = ResolveYear(suffix, startYear, DateTime.ParseExact(periods[0].StartDate,
                    "yyyy-MM-dd", CultureInfo.InvariantCulture));
                foreach (var period in periods)
                    period.FinancialYear = year;
            }
            return periods;
        }

        private static string BuildPeriodQuery(string suffix)
        {
            var columns = new List<string> { "`StartYear`", "`CurrentPeriod`" };

            for (int i = 1; i <= 13; i++)
            {
                string number = i.ToString("00", CultureInfo.InvariantCulture);
                columns.Add($"`PeriodStart{number}{suffix}`");
                columns.Add($"`PeriodEnd{number}{suffix}`");
                columns.Add($"`PeriodDesc{number}{suffix}`");
            }

            return $@"SELECT {string.Join(", ", columns)}
                      FROM `tblledgerparameters`
                      ORDER BY `ID`
                      LIMIT 1;";
        }

        internal static int ResolveYear(string suffix, int? configuredYear, DateTime firstPeriod) =>
            configuredYear is >= 2 and <= 9999 ? configuredYear.Value - (suffix == "Last" ? 1 : 0) : firstPeriod.Year;

        private static FinancialPeriod? ReadPeriod(
            MySqlDataReader reader,
            string suffix,
            int periodNumber,
            DateTime today,
            int? configuredCurrent)
        {
            string number = periodNumber.ToString("00", CultureInfo.InvariantCulture);
            string startColumn = $"PeriodStart{number}{suffix}";
            string endColumn = $"PeriodEnd{number}{suffix}";
            string descriptionColumn = $"PeriodDesc{number}{suffix}";

            int startOrdinal = reader.GetOrdinal(startColumn);
            int endOrdinal = reader.GetOrdinal(endColumn);
            int descriptionOrdinal = reader.GetOrdinal(descriptionColumn);

            if (reader.IsDBNull(startOrdinal) || reader.IsDBNull(endOrdinal))
                return null;

            DateTime startDate = reader.GetDateTime(startOrdinal).Date;
            DateTime endDate = reader.GetDateTime(endOrdinal).Date;

            if (endDate < startDate)
                return null;

            string description = reader.IsDBNull(descriptionOrdinal)
                ? startDate.ToString("MMMM", CultureInfo.InvariantCulture)
                : reader.GetString(descriptionOrdinal);

            return new FinancialPeriod
            {
                PeriodNumber = periodNumber,
                Description = description,
                StartDate = startDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                EndDate = endDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                PeriodType = suffix,
                IsConfiguredCurrent = suffix == "This" && configuredCurrent == periodNumber,
                IsCurrent = today >= startDate && today <= endDate,
                Label = $"{periodNumber:00} - {startDate:yyyy-MM-dd} - {endDate:yyyy-MM-dd} {description}"
            };
        }

        private sealed class PeriodReadResult
        {
            public int FinancialYear { get; private init; }
            public List<FinancialPeriod> Periods { get; private init; } = new();
            public IActionResult? Error { get; private init; }

            public static PeriodReadResult Succeeded(int year, List<FinancialPeriod> periods)
                => new() { FinancialYear = year, Periods = periods };

            public static PeriodReadResult Failed(IActionResult error)
                => new() { Error = error };
        }
    }

    public sealed class FinancialPeriod
    {
        public int PeriodNumber { get; set; }
        public string Description { get; set; } = string.Empty;
        public string StartDate { get; set; } = string.Empty;
        public string EndDate { get; set; } = string.Empty;
        public int FinancialYear { get; set; }
        public string PeriodType { get; set; } = string.Empty;
        public bool IsCurrent { get; set; }
        public bool IsConfiguredCurrent { get; set; }
        public string Label { get; set; } = string.Empty;
    }
}
