using System.Security.Cryptography;
using System.Text;
using MySqlConnector;

namespace LegendSystems.API.Services
{
    public sealed record SarsTaxCheckResult(bool Changed, string Status, string Message);

    public sealed class SarsTaxUpdateService
    {
        private static string SourceUrlFor(string year) => $"https://www.sars.gov.za/guide-for-employers-in-respect-of-employees-tax-{year}/";
        private readonly IConfiguration _configuration;
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly ILogger<SarsTaxUpdateService> _logger;

        public SarsTaxUpdateService(IConfiguration configuration, IHttpClientFactory httpClientFactory, ILogger<SarsTaxUpdateService> logger)
        { _configuration = configuration; _httpClientFactory = httpClientFactory; _logger = logger; }

        private MySqlConnection CreateConnection()
        {
            var cs = _configuration.GetConnectionString("DefaultConnection");
            if (string.IsNullOrWhiteSpace(cs)) throw new InvalidOperationException("ConnectionStrings:DefaultConnection is not configured.");
            return new MySqlConnection(cs);
        }

        public async Task<SarsTaxCheckResult> CheckAsync(string taxYear, bool force, CancellationToken ct)
        {
            if (!int.TryParse(taxYear, out var endYear) || endYear < 2000 || endYear > 2200)
                throw new ArgumentException("A valid tax-year ending year is required.", nameof(taxYear));

            var sourceUrl = SourceUrlFor(taxYear);
            using var request = new HttpRequestMessage(HttpMethod.Get, sourceUrl);
            request.Headers.UserAgent.ParseAdd("BackOfficePayrollTaxMonitor/1.0");
            using var response = await _httpClientFactory.CreateClient("SarsTaxMonitor").SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();
            var html = await response.Content.ReadAsStringAsync(ct);
            if (string.IsNullOrWhiteSpace(html) || html.Length < 1000)
                throw new InvalidOperationException("The SARS publication returned an unexpectedly small response; no changes were made.");
            var normalized = System.Text.RegularExpressions.Regex.Replace(html, @"\s+", " ").Trim();
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized))).ToLowerInvariant();

            await using var cn = CreateConnection(); await cn.OpenAsync(ct);
            string? previousHash = null;
            await using (var cmd = new MySqlCommand("SELECT content_hash FROM tblbo_payroll_tax_check_log WHERE tax_year=@Year ORDER BY ID DESC LIMIT 1;", cn))
            { cmd.Parameters.AddWithValue("@Year", taxYear); previousHash = await cmd.ExecuteScalarAsync(ct) as string; }
            var changed = previousHash != null && !string.Equals(previousHash, hash, StringComparison.OrdinalIgnoreCase);
            long? draftId = null;
            string message;
            string status;
            if (changed)
            {
                // The page fingerprint changed. We deliberately do not scrape numeric rates from HTML.
                // Create a review copy of the active table so an administrator can compare and approve it.
                long? activeId = null; DateTime? from = null, to = null;
                await using (var cmd = new MySqlCommand("SELECT ID,effective_from,effective_to FROM tblbo_payroll_tax_tables WHERE tax_year=@Year AND is_active=1 ORDER BY ID DESC LIMIT 1;", cn))
                {
                    cmd.Parameters.AddWithValue("@Year", taxYear); await using var rd = await cmd.ExecuteReaderAsync(ct);
                    if (await rd.ReadAsync(ct)) { activeId = rd.GetInt64(0); from = rd.GetDateTime(1); to = rd.IsDBNull(2) ? null : rd.GetDateTime(2); }
                }
                if (activeId.HasValue)
                {
                    var draftName = $"SARS update review {DateTime.UtcNow:yyyyMMdd-HHmmss}";
                    await using var tx = await cn.BeginTransactionAsync(ct);
                    await using (var cmd = new MySqlCommand(@"INSERT INTO tblbo_payroll_tax_tables(tax_year,tax_table_name,effective_from,effective_to,is_active,source_reference,tax_status,created_by)
VALUES(@Year,@Name,@From,@To,0,@Source,'Draft','SARS monitor'); SELECT LAST_INSERT_ID();", cn, tx))
                    {
                        cmd.Parameters.AddWithValue("@Year", taxYear); cmd.Parameters.AddWithValue("@Name", draftName); cmd.Parameters.AddWithValue("@From", from!.Value); cmd.Parameters.AddWithValue("@To", (object?)to ?? DBNull.Value); cmd.Parameters.AddWithValue("@Source", sourceUrl);
                        draftId = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct));
                    }
                    await using (var cmd = new MySqlCommand("INSERT INTO tblbo_payroll_tax_brackets(tax_table_id,bracket_order,income_from,income_to,base_tax,marginal_rate,rebate_amount) SELECT @New,bracket_order,income_from,income_to,base_tax,marginal_rate,rebate_amount FROM tblbo_payroll_tax_brackets WHERE tax_table_id=@Old;", cn, tx))
                    { cmd.Parameters.AddWithValue("@New", draftId.Value); cmd.Parameters.AddWithValue("@Old", activeId.Value); await cmd.ExecuteNonQueryAsync(ct); }
                    await using (var cmd = new MySqlCommand("INSERT INTO tblbo_payroll_tax_rebates(tax_table_id,age_from,age_to,rebate_amount) SELECT @New,age_from,age_to,rebate_amount FROM tblbo_payroll_tax_rebates WHERE tax_table_id=@Old;", cn, tx))
                    { cmd.Parameters.AddWithValue("@New", draftId.Value); cmd.Parameters.AddWithValue("@Old", activeId.Value); await cmd.ExecuteNonQueryAsync(ct); }
                    await tx.CommitAsync(ct);
                }
                status = "Publication changed - review required";
                message = draftId.HasValue
                    ? "The SARS publication has changed. A draft copy of the current tax table was created for administrator review. Compare the official SARS figures and edit the draft before activation; no rates were automatically changed."
                    : "The SARS publication has changed, but no active tax table exists for this year. Create or copy a draft and review the official figures.";
            }
            else
            {
                status = previousHash == null ? "Baseline recorded" : "No publication change detected";
                message = previousHash == null ? "Initial SARS publication fingerprint recorded. Future changes will create a review draft." : "SARS publication checked; no content change was detected.";
            }

            var next = NextCheck(DateTime.UtcNow, "Weekly");
            await using (var cmd = new MySqlCommand(@"INSERT INTO tblbo_payroll_tax_check_log(tax_year,content_hash,source_url,result_status,result_message,draft_tax_table_id)
VALUES(@Year,@Hash,@Url,@Status,@Message,@Draft);", cn))
            {
                cmd.Parameters.AddWithValue("@Year", taxYear); cmd.Parameters.AddWithValue("@Hash", hash); cmd.Parameters.AddWithValue("@Url", sourceUrl); cmd.Parameters.AddWithValue("@Status", status); cmd.Parameters.AddWithValue("@Message", message); cmd.Parameters.AddWithValue("@Draft", (object?)draftId ?? DBNull.Value); await cmd.ExecuteNonQueryAsync(ct);
            }
            await using (var cmd = new MySqlCommand("UPDATE tblbo_payroll_tax_automation SET last_checked_at=UTC_TIMESTAMP(),next_check_at=@Next,last_result=@Result WHERE ID=1;", cn))
            { cmd.Parameters.AddWithValue("@Next", next); cmd.Parameters.AddWithValue("@Result", message); await cmd.ExecuteNonQueryAsync(ct); }
            _logger.LogInformation("SARS tax publication check for {TaxYear}: {Status}", taxYear, status);
            return new SarsTaxCheckResult(changed, status, message);
        }

        internal static DateTime NextCheck(DateTime nowUtc, string frequency) => frequency switch
        { "Daily" => nowUtc.AddDays(1), "Monthly" => nowUtc.AddMonths(1), _ => nowUtc.AddDays(7) };
    }

    public sealed class SarsTaxUpdateHostedService : BackgroundService
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly IConfiguration _configuration;
        private readonly ILogger<SarsTaxUpdateHostedService> _logger;
        public SarsTaxUpdateHostedService(IServiceScopeFactory scopeFactory, IConfiguration configuration, ILogger<SarsTaxUpdateHostedService> logger)
        { _scopeFactory = scopeFactory; _configuration = configuration; _logger = logger; }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
            while (!stoppingToken.IsCancellationRequested)
            {
                try { await CheckDueAsync(stoppingToken); }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
                catch (Exception ex) { _logger.LogError(ex, "Scheduled SARS tax publication check failed."); }
                try { await timer.WaitForNextTickAsync(stoppingToken); }
                catch (OperationCanceledException) { break; }
            }
        }

        private async Task CheckDueAsync(CancellationToken ct)
        {
            var cs = _configuration.GetConnectionString("DefaultConnection");
            if (string.IsNullOrWhiteSpace(cs)) return;
            string? taxYear = null; string frequency = "Weekly";
            await using (var cn = new MySqlConnection(cs))
            {
                await cn.OpenAsync(ct);
                await using var cmd = new MySqlCommand("SELECT is_enabled,frequency,next_check_at FROM tblbo_payroll_tax_automation WHERE ID=1;", cn);
                await using var rd = await cmd.ExecuteReaderAsync(ct);
                if (!await rd.ReadAsync(ct) || !rd.GetBoolean(0)) return;
                frequency = rd.GetString(1);
                if (!rd.IsDBNull(2) && rd.GetDateTime(2) > DateTime.UtcNow) return;
            }
            await using (var cn = new MySqlConnection(cs))
            {
                await cn.OpenAsync(ct);
                await using var cmd = new MySqlCommand("SELECT tax_year FROM tblbo_payroll_tax_tables WHERE is_active=1 ORDER BY effective_from DESC,ID DESC LIMIT 1;", cn);
                taxYear = await cmd.ExecuteScalarAsync(ct) as string;
            }
            if (string.IsNullOrWhiteSpace(taxYear)) return;
            await using var scope = _scopeFactory.CreateAsyncScope();
            var checker = scope.ServiceProvider.GetRequiredService<SarsTaxUpdateService>();
            await checker.CheckAsync(taxYear, false, ct);
            // Apply the selected cadence to the next scheduled run.
            await using var updateCn = new MySqlConnection(cs); await updateCn.OpenAsync(ct);
            await using var update = new MySqlCommand("UPDATE tblbo_payroll_tax_automation SET next_check_at=@Next WHERE ID=1;", updateCn);
            update.Parameters.AddWithValue("@Next", SarsTaxUpdateService.NextCheck(DateTime.UtcNow, frequency)); await update.ExecuteNonQueryAsync(ct);
        }
    }
}
