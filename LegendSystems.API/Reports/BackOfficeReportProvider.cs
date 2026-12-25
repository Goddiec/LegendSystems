using System;
using System.Collections.Generic;
using System.Linq;
using System.Data;
using System.Drawing;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using DevExpress.XtraReports.Services;
using DevExpress.XtraReports.UI;
using MySqlConnector;
using LegendSystems.API.Authentication;
using LegendSystems.API.Controllers;

namespace LegendSystems.API.Reports
{
    public sealed class BackOfficeReportProvider : IReportProvider
    {
        internal const string TrialBalancePrefix = "TrialBalanceReport~";
        internal const string IncomeStatementPrefix = "IncomeStatementReport~";
        internal const string BalanceSheetPrefix = "BalanceSheetReport~";
        private readonly IConfiguration _configuration;
        private readonly IHttpContextAccessor _httpContextAccessor;
        private readonly IWebHostEnvironment _environment;

        public BackOfficeReportProvider(
            IConfiguration configuration,
            IHttpContextAccessor httpContextAccessor,
            IWebHostEnvironment environment)
        {
            _configuration = configuration;
            _httpContextAccessor = httpContextAccessor;
            _environment = environment;
        }

        public XtraReport? GetReport(string id, ReportProviderContext context)
        {
            if (TryReadTrialBalanceRequest(id, out var criteria))
            {
                using var connection = new MySqlConnection(GetCompanyConnectionString());
                connection.Open();
                var data = LoadTrialBalance(connection, criteria);
                return CreateTrialBalanceReport(data, criteria);
            }

            if (TryReadIncomeStatementRequest(id, out var incomeCriteria))
            {
                using var connection = new MySqlConnection(GetCompanyConnectionString());
                connection.Open();
                var data = LoadIncomeStatement(connection, incomeCriteria);
                return CreateIncomeStatementReport(data, incomeCriteria);
            }

            if (TryReadBalanceSheetRequest(id, out var balanceCriteria))
            {
                using var connection = new MySqlConnection(GetCompanyConnectionString());
                connection.Open();
                var data = LoadBalanceSheet(connection, balanceCriteria);
                return CreateBalanceSheetReport(data, balanceCriteria);
            }

            if (TryReadCashMovementRequest(id, out var cashMovementCriteria))
            {
                var connectionString = GetCompanyConnectionString();
                var data = LoadCashMovement(connectionString, cashMovementCriteria);
                return CreateCashMovementReport(data, cashMovementCriteria);
            }

            if (!IsSafeReportName(id))
                return null;

            var reportPath = Path.Combine(
                _environment.ContentRootPath, "ReportsFiles", "Layouts", id + ".repx");

            if (string.Equals(id, "UsersReport", StringComparison.OrdinalIgnoreCase))
            {
                var connectionString = GetCompanyConnectionString();

                if (File.Exists(reportPath))
                {
                    var designedReport = new XtraReport();
                    LegacyReportLayoutCompatibility.Load(designedReport, reportPath);
                    designedReport.DataSource = LoadUsers(connectionString);
                    designedReport.DataMember = string.Empty;
                    designedReport.DisplayName = "User Listing";
                    return designedReport;
                }

                return CreateUsersReport(connectionString);
            }

            if (File.Exists(reportPath))
            {
                var report = new XtraReport();
                LegacyReportLayoutCompatibility.Load(report, reportPath);
                report.DisplayName = id;
                return report;
            }

            return null;
        }

        internal static bool IsCompanyFinancialReport(string id) =>
            id.StartsWith(TrialBalancePrefix, StringComparison.Ordinal) ||
            id.StartsWith(IncomeStatementPrefix, StringComparison.Ordinal) ||
            id.StartsWith(BalanceSheetPrefix, StringComparison.Ordinal);

        internal static XtraReport OpenCompanyFinancialReport(string id, HttpContext request, CompanyScope scope)
        {
            if (!CanOpenCompanyFinancialReports(scope))
                throw new UnauthorizedAccessException("General Ledger report access denied.");

            if (TryReadIncomeStatementRequest(id, out var income))
            {
                using var db = OpenScopedStore(request, scope, income.Store);
                var (firstIncome, lastIncome) = RequirePeriods(db, false, income.PeriodFrom, income.PeriodTo, request.RequestAborted);
                income.ReportingDates = $"{firstIncome.StartDate} to {lastIncome.EndDate}";
                return CreateIncomeStatementReport(LoadIncomeStatement(db, income), income);
            }

            if (TryReadBalanceSheetRequest(id, out var balance))
            {
                using var db = OpenScopedStore(request, scope, balance.Store);
                var (period, _) = RequirePeriods(db, false, balance.Period, balance.Period, request.RequestAborted);
                balance.ReportingDate = period.EndDate;
                return CreateBalanceSheetReport(LoadBalanceSheet(db, balance), balance);
            }

            if (!TryReadTrialBalanceRequest(id, out var criteria, validateDates: false))
                throw new InvalidOperationException("Unknown General Ledger report.");

            using var connection = OpenScopedStore(request, scope, criteria.Store);
            var (first, last) = RequirePeriods(connection, criteria.UseLastPeriods, criteria.PeriodFrom, criteria.PeriodTo, request.RequestAborted);
            criteria.StartDate = DateTime.ParseExact(first.StartDate, "yyyy-MM-dd", CultureInfo.InvariantCulture);
            criteria.EndDate = DateTime.ParseExact(last.EndDate, "yyyy-MM-dd", CultureInfo.InvariantCulture);
            criteria.FinancialYear = first.FinancialYear;
            if (criteria.EndDate < criteria.StartDate || criteria.EndDate == DateTime.MaxValue.Date)
                throw new InvalidOperationException("The configured Trial Balance period dates are invalid.");
            return CreateTrialBalanceReport(LoadTrialBalance(connection, criteria), criteria);
        }

        internal static bool CanOpenCompanyFinancialReports(CompanyScope scope) =>
            scope.Permissions.TryGetValue("ERPReports", out var reporting) && reporting == 1 &&
            scope.Permissions.TryGetValue("ERPReportsGeneralLedger", out var ledger) && ledger == 1;

        private static MySqlConnection OpenScopedStore(HttpContext request, CompanyScope scope, string? store)
        {
            if (!CompanyAssignedStores.Allows(scope, store))
                throw new UnauthorizedAccessException("Select an assigned store for this report.");
            return CompanyOperationalConnection.OpenAsync(request,
                () => throw new InvalidOperationException("A central company session is required."),
                request.RequestAborted).GetAwaiter().GetResult();
        }

        private static (FinancialPeriod First, FinancialPeriod Last) RequirePeriods(
            MySqlConnection connection, bool previous, int from, int to, CancellationToken cancellationToken)
        {
            var periods = PeriodController.ReadConfiguredPeriodsAsync(connection, previous, cancellationToken).GetAwaiter().GetResult();
            var first = periods.Find(period => period.PeriodNumber == from);
            var last = periods.Find(period => period.PeriodNumber == to);
            if (first is null || last is null)
                throw new InvalidOperationException("The selected accounting periods are not configured.");
            return (first, last);
        }

        private string GetCompanyConnectionString()
        {
            var companyDatabase = _httpContextAccessor.HttpContext?
                .Request.Headers["X-Company"].ToString().Trim();

            if (string.IsNullOrWhiteSpace(companyDatabase) ||
                !System.Text.RegularExpressions.Regex.IsMatch(companyDatabase, @"^[A-Za-z0-9_]+$"))
                throw new InvalidOperationException("A valid X-Company header is required to generate this report.");

            var defaultConnectionString = _configuration.GetConnectionString("DefaultConnection");
            if (string.IsNullOrWhiteSpace(defaultConnectionString))
                throw new InvalidOperationException("ConnectionStrings:DefaultConnection is not configured.");

            var builder = new MySqlConnectionStringBuilder(defaultConnectionString)
            {
                Database = companyDatabase
            };
            return builder.ConnectionString;
        }

        private static bool IsSafeReportName(string? reportName) =>
            !string.IsNullOrWhiteSpace(reportName) &&
            System.Text.RegularExpressions.Regex.IsMatch(reportName, @"^[A-Za-z0-9][A-Za-z0-9_-]{0,79}$");

        private static bool TryReadTrialBalanceRequest(string id, out TrialBalanceCriteria criteria, bool validateDates = true)
        {
            criteria = new TrialBalanceCriteria();
            const string prefix = TrialBalancePrefix;
            if (string.IsNullOrWhiteSpace(id) || !id.StartsWith(prefix, StringComparison.Ordinal))
                return false;

            var token = id.Substring(prefix.Length);
            if (token.Length < 4 || token.Length > 12000)
                throw new InvalidOperationException("The Trial Balance filter request is invalid.");

            try
            {
                var padded = token.Replace('-', '+').Replace('_', '/');
                padded += new string('=', (4 - padded.Length % 4) % 4);
                var json = Encoding.UTF8.GetString(Convert.FromBase64String(padded));
                criteria = JsonSerializer.Deserialize<TrialBalanceCriteria>(
                    json, new JsonSerializerOptions
                    {
                        PropertyNameCaseInsensitive = true,
                        NumberHandling = JsonNumberHandling.AllowReadingFromString
                    })
                    ?? throw new InvalidOperationException("Trial Balance filters are missing.");
            }
            catch (FormatException)
            {
                throw new InvalidOperationException("The Trial Balance filter request could not be decoded.");
            }
            catch (JsonException)
            {
                throw new InvalidOperationException("The Trial Balance filters are malformed.");
            }

            if (!System.Text.RegularExpressions.Regex.IsMatch(criteria.Store ?? "", @"^[A-Za-z0-9_-]{1,20}$"))
                throw new InvalidOperationException("A valid store is required for the Trial Balance.");

            if (criteria.PeriodFrom < 1 || criteria.PeriodFrom > 13 ||
                criteria.PeriodTo < criteria.PeriodFrom || criteria.PeriodTo > 13)
                throw new InvalidOperationException("The selected accounting period range is invalid.");

            if (validateDates && (criteria.StartDate == default || criteria.EndDate == default || criteria.EndDate < criteria.StartDate))
                throw new InvalidOperationException("The selected accounting period dates are invalid.");

            return true;
        }

        private static DataTable LoadTrialBalance(MySqlConnection connection, TrialBalanceCriteria criteria)
        {
            // Amount convention confirmed by the customer:
            // positive = debit; negative = credit. Only GDC='G' is included.
            // Opening is all ledger activity before the selected start date.
            const string sql = @"
SELECT
    l.Number AS AccountCode,
    l.Description AS AccountDescription,
    COALESCE(t.OpeningNet, 0) AS OpeningNet,
    COALESCE(t.PeriodDebit, 0) AS PeriodDebit,
    COALESCE(t.PeriodCredit, 0) AS PeriodCredit,
    COALESCE(t.ClosingNet, 0) AS ClosingNet
FROM tblledger l
LEFT JOIN
(
    SELECT
        Acc,
        Store,
        SUM(CASE WHEN `Date` < @StartDate THEN Amount ELSE 0 END) AS OpeningNet,
        SUM(CASE WHEN `Date` >= @StartDate AND `Date` < DATE_ADD(@EndDate, INTERVAL 1 DAY)
                      AND Amount > 0 THEN Amount ELSE 0 END) AS PeriodDebit,
        SUM(CASE WHEN `Date` >= @StartDate AND `Date` < DATE_ADD(@EndDate, INTERVAL 1 DAY)
                      AND Amount < 0 THEN -Amount ELSE 0 END) AS PeriodCredit,
        SUM(CASE WHEN `Date` < DATE_ADD(@EndDate, INTERVAL 1 DAY)
                      THEN Amount ELSE 0 END) AS ClosingNet
    FROM tblledgertrn
    WHERE GDC = 'G'
      AND Store = @Store
      AND `Date` < DATE_ADD(@EndDate, INTERVAL 1 DAY)
    GROUP BY Acc, Store
) t ON t.Acc = l.Number AND t.Store = l.Store
WHERE l.Store = @Store
ORDER BY l.ViewOrder, l.Number, l.Description;";

            var raw = new DataTable("TrialBalanceRaw");
            using (var command = new MySqlCommand(sql, connection))
            using (var adapter = new MySqlDataAdapter(command))
            {
                command.Parameters.Add("@Store", MySqlDbType.VarChar, 20).Value = criteria.Store!;
                command.Parameters.Add("@StartDate", MySqlDbType.Date).Value = criteria.StartDate.Date;
                command.Parameters.Add("@EndDate", MySqlDbType.Date).Value = criteria.EndDate.Date;
                adapter.Fill(raw);
            }

            var result = new DataTable("TrialBalance");
            result.Columns.Add("AccountCode", typeof(string));
            result.Columns.Add("AccountDescription", typeof(string));
            result.Columns.Add("OpeningDebit", typeof(decimal));
            result.Columns.Add("OpeningCredit", typeof(decimal));
            result.Columns.Add("PeriodDebit", typeof(decimal));
            result.Columns.Add("PeriodCredit", typeof(decimal));
            result.Columns.Add("ClosingDebit", typeof(decimal));
            result.Columns.Add("ClosingCredit", typeof(decimal));

            foreach (DataRow row in raw.Rows)
            {
                decimal opening = Convert.ToDecimal(row["OpeningNet"], CultureInfo.InvariantCulture);
                decimal periodDebit = Convert.ToDecimal(row["PeriodDebit"], CultureInfo.InvariantCulture);
                decimal periodCredit = Convert.ToDecimal(row["PeriodCredit"], CultureInfo.InvariantCulture);
                decimal closing = Convert.ToDecimal(row["ClosingNet"], CultureInfo.InvariantCulture);

                if (criteria.ExcludeZeroBalance && closing == 0m)
                    continue;

                result.Rows.Add(
                    Convert.ToString(row["AccountCode"]) ?? "",
                    Convert.ToString(row["AccountDescription"]) ?? "",
                    criteria.IncludeOpeningBalance && opening > 0 ? opening : 0m,
                    criteria.IncludeOpeningBalance && opening < 0 ? -opening : 0m,
                    periodDebit,
                    periodCredit,
                    closing > 0 ? closing : 0m,
                    closing < 0 ? -closing : 0m);
            }

            return result;
        }

        private static XtraReport CreateTrialBalanceReport(DataTable data, TrialBalanceCriteria criteria)
        {
            var report = new XtraReport
            {
                PaperKind = System.Drawing.Printing.PaperKind.A4,
                Landscape = true,
                Margins = new System.Drawing.Printing.Margins(25, 25, 30, 30),
                DataSource = data,
                DisplayName = "Trial Balance"
            };

            const float width = 1110f;
            var header = new ReportHeaderBand { HeightF = 105f };
            var pageHeader = new PageHeaderBand { HeightF = 38f };
            var detail = new DetailBand { HeightF = 22f };
            var footer = new ReportFooterBand { HeightF = 56f };
            var pageFooter = new PageFooterBand { HeightF = 22f };
            report.Bands.AddRange(new Band[] { header, pageHeader, detail, footer, pageFooter });

            header.Controls.Add(new XRLabel
            {
                Text = "TRIAL BALANCE",
                BoundsF = new RectangleF(0, 0, width, 30),
                Font = new Font("Arial", 18f, FontStyle.Bold),
                ForeColor = Color.FromArgb(25, 48, 79),
                TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleLeft
            });
            header.Controls.Add(new XRLabel
            {
                Text = $"Store: {criteria.Store}    |    Financial Year: {criteria.FinancialYear}    |    Periods: {criteria.PeriodFrom:00} - {criteria.PeriodTo:00}",
                BoundsF = new RectangleF(0, 34, width, 20),
                Font = new Font("Arial", 9f, FontStyle.Bold),
                TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleLeft
            });
            header.Controls.Add(new XRLabel
            {
                Text = $"{criteria.StartDate:dd MMM yyyy} to {criteria.EndDate:dd MMM yyyy}    |    Generated: {DateTime.Now:dd MMM yyyy HH:mm}",
                BoundsF = new RectangleF(0, 56, width, 20),
                Font = new Font("Arial", 9f),
                ForeColor = Color.DimGray,
                TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleLeft
            });

            string[] captions = {
                "Account Code", "Account Description", "Opening Debit", "Opening Credit",
                "Period Debit", "Period Credit", "Closing Debit", "Closing Credit"
            };
            string[] fields = {
                "AccountCode", "AccountDescription", "OpeningDebit", "OpeningCredit",
                "PeriodDebit", "PeriodCredit", "ClosingDebit", "ClosingCredit"
            };
            float[] widths = { 105, 275, 120, 120, 120, 120, 120, 130 };
            float x = 0;
            for (int i = 0; i < captions.Length; i++)
            {
                pageHeader.Controls.Add(new XRLabel
                {
                    Text = captions[i],
                    BoundsF = new RectangleF(x, 0, widths[i], 38),
                    BackColor = Color.FromArgb(31, 63, 97),
                    ForeColor = Color.White,
                    Font = new Font("Arial", 8f, FontStyle.Bold),
                    Padding = new DevExpress.XtraPrinting.PaddingInfo(4, 4, 0, 0),
                    Borders = DevExpress.XtraPrinting.BorderSide.All,
                    BorderColor = Color.White,
                    TextAlignment = i < 2
                        ? DevExpress.XtraPrinting.TextAlignment.MiddleLeft
                        : DevExpress.XtraPrinting.TextAlignment.MiddleRight
                });

                var cell = new XRLabel
                {
                    BoundsF = new RectangleF(x, 0, widths[i], 22),
                    Font = new Font("Arial", 8f),
                    Padding = new DevExpress.XtraPrinting.PaddingInfo(4, 4, 0, 0),
                    Borders = DevExpress.XtraPrinting.BorderSide.Bottom,
                    BorderColor = Color.LightGray,
                    TextAlignment = i < 2
                        ? DevExpress.XtraPrinting.TextAlignment.MiddleLeft
                        : DevExpress.XtraPrinting.TextAlignment.MiddleRight,
                    CanGrow = false
                };
                cell.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", $"[{fields[i]}]"));
                if (i >= 2) cell.TextFormatString = "{0:n2}";
                detail.Controls.Add(cell);
                x += widths[i];
            }

            decimal SumField(string field)
            {
                var value = data.Compute($"SUM([{field}])", string.Empty);
                return value == DBNull.Value
                    ? 0m
                    : Convert.ToDecimal(value, CultureInfo.InvariantCulture);
            }

            // Calculate totals in code and print literal values. This avoids
            // DevExpress ReportFooter summary expressions rendering as blanks.
            decimal openingDebitTotal = SumField("OpeningDebit");
            decimal openingCreditTotal = SumField("OpeningCredit");
            decimal periodDebitTotal = SumField("PeriodDebit");
            decimal periodCreditTotal = SumField("PeriodCredit");
            decimal closingDebitTotal = SumField("ClosingDebit");
            decimal closingCreditTotal = SumField("ClosingCredit");

            string[] totalValues =
            {
                openingDebitTotal.ToString("N2", CultureInfo.InvariantCulture),
                openingCreditTotal.ToString("N2", CultureInfo.InvariantCulture),
                periodDebitTotal.ToString("N2", CultureInfo.InvariantCulture),
                periodCreditTotal.ToString("N2", CultureInfo.InvariantCulture),
                closingDebitTotal.ToString("N2", CultureInfo.InvariantCulture),
                closingCreditTotal.ToString("N2", CultureInfo.InvariantCulture)
            };

            float[] totalX = { 380, 500, 620, 740, 860, 980 };

            // The TOTAL label spans the two descriptive columns.
            footer.Controls.Add(new XRLabel
            {
                Text = "TOTAL",
                BoundsF = new RectangleF(0, 0, 380, 27),
                Font = new Font("Arial", 9f, FontStyle.Bold),
                BackColor = Color.FromArgb(232, 238, 246),
                ForeColor = Color.FromArgb(25, 48, 79),
                Borders = DevExpress.XtraPrinting.BorderSide.Top | DevExpress.XtraPrinting.BorderSide.Bottom,
                BorderColor = Color.FromArgb(31, 63, 97),
                Padding = new DevExpress.XtraPrinting.PaddingInfo(5, 4, 0, 0),
                TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleLeft
            });

            for (int i = 0; i < totalValues.Length; i++)
            {
                footer.Controls.Add(new XRLabel
                {
                    Text = totalValues[i],
                    BoundsF = new RectangleF(totalX[i], 0, widths[i + 2], 27),
                    Font = new Font("Arial", 8.5f, FontStyle.Bold),
                    BackColor = Color.FromArgb(232, 238, 246),
                    ForeColor = Color.FromArgb(25, 48, 79),
                    Borders = DevExpress.XtraPrinting.BorderSide.Top | DevExpress.XtraPrinting.BorderSide.Bottom,
                    BorderColor = Color.FromArgb(31, 63, 97),
                    Padding = new DevExpress.XtraPrinting.PaddingInfo(3, 5, 0, 0),
                    TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleRight
                });
            }

            decimal openingDifference = openingDebitTotal - openingCreditTotal;
            decimal periodDifference = periodDebitTotal - periodCreditTotal;
            decimal closingDifference = closingDebitTotal - closingCreditTotal;

            string reconciliation =
                $"Difference (Debit - Credit)     Opening: {openingDifference:N2}     " +
                $"Period: {periodDifference:N2}     Closing: {closingDifference:N2}";

            footer.Controls.Add(new XRLabel
            {
                Text = reconciliation,
                BoundsF = new RectangleF(0, 31, width, 22),
                Font = new Font("Arial", 8.5f, FontStyle.Bold),
                ForeColor = (openingDifference == 0m && periodDifference == 0m && closingDifference == 0m)
                    ? Color.DarkGreen : Color.DarkRed,
                TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleLeft
            });

            pageFooter.Controls.Add(new XRPageInfo
            {
                PageInfo = DevExpress.XtraPrinting.PageInfo.Number,
                BoundsF = new RectangleF(width - 100, 0, 100, 20),
                Font = new Font("Arial", 8f),
                TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleRight,
                TextFormatString = "Page {0}"
            });

            return report;
        }


        private static bool TryReadIncomeStatementRequest(string id, out IncomeStatementCriteria criteria)
        {
            criteria = new IncomeStatementCriteria();
            const string prefix = IncomeStatementPrefix;
            if (string.IsNullOrWhiteSpace(id) || !id.StartsWith(prefix, StringComparison.Ordinal))
                return false;

            var token = id.Substring(prefix.Length);
            if (token.Length < 4 || token.Length > 12000)
                throw new InvalidOperationException("The Income Statement filter request is invalid.");

            try
            {
                var padded = token.Replace('-', '+').Replace('_', '/');
                padded += new string('=', (4 - padded.Length % 4) % 4);
                var json = Encoding.UTF8.GetString(Convert.FromBase64String(padded));
                criteria = JsonSerializer.Deserialize<IncomeStatementCriteria>(
                    json, new JsonSerializerOptions
                    {
                        PropertyNameCaseInsensitive = true,
                        NumberHandling = JsonNumberHandling.AllowReadingFromString
                    })
                    ?? throw new InvalidOperationException("Income Statement filters are missing.");
            }
            catch (FormatException)
            {
                throw new InvalidOperationException("The Income Statement filter request could not be decoded.");
            }
            catch (JsonException)
            {
                throw new InvalidOperationException("The Income Statement filters are malformed.");
            }

            if (!System.Text.RegularExpressions.Regex.IsMatch(criteria.Store ?? "", @"^[A-Za-z0-9_-]{1,20}$"))
                throw new InvalidOperationException("A valid store is required for the Income Statement.");

            if (criteria.PeriodFrom < 1 || criteria.PeriodFrom > 13 ||
                criteria.PeriodTo < criteria.PeriodFrom || criteria.PeriodTo > 13)
                throw new InvalidOperationException("The selected Income Statement period range is invalid.");

            return true;
        }

        private static DataTable LoadIncomeStatement(MySqlConnection connection, IncomeStatementCriteria criteria)
        {
            // BalanceThis01..13 are individual period movements, not cumulative balances.
            var periodColumns = new StringBuilder();
            for (int period = criteria.PeriodFrom; period <= criteria.PeriodTo; period++)
            {
                if (periodColumns.Length > 0) periodColumns.Append(" + ");
                periodColumns.Append("COALESCE(l.`BalanceThis")
                    .Append(period.ToString("00", CultureInfo.InvariantCulture))
                    .Append("`, 0)");
            }

            string sql = $@"
SELECT
    l.Number AS AccountCode,
    l.Description AS AccountDescription,
    l.Category AS CategoryCode,
    e.Description AS CategoryName,
    ({periodColumns}) AS PeriodAmount
FROM tblledger l
INNER JOIN tblentrytype e ON l.Category = e.Code
WHERE l.Store = @Store
  AND l.Category IN ('I05', 'I10', 'I15', 'I20', 'I25', 'I30', 'I35', 'I40')
ORDER BY
    CASE l.Category
        WHEN 'I10' THEN 10
        WHEN 'I15' THEN 20
        WHEN 'I40' THEN 30
        WHEN 'I20' THEN 40
        WHEN 'I25' THEN 50
        WHEN 'I05' THEN 60
        WHEN 'I30' THEN 70
        WHEN 'I35' THEN 70
        ELSE 99
    END,
    l.ViewOrder, l.Number;";

            var raw = new DataTable("IncomeStatementRaw");
            using (var command = new MySqlCommand(sql, connection))
            using (var adapter = new MySqlDataAdapter(command))
            {
                command.Parameters.Add("@Store", MySqlDbType.VarChar, 20).Value = criteria.Store!;
                adapter.Fill(raw);
            }

            var result = new DataTable("IncomeStatement");
            result.Columns.Add("SectionOrder", typeof(int));
            result.Columns.Add("SectionName", typeof(string));
            result.Columns.Add("SectionTotalCaption", typeof(string));
            result.Columns.Add("CategoryCode", typeof(string));
            result.Columns.Add("CategoryName", typeof(string));
            result.Columns.Add("AccountCode", typeof(string));
            result.Columns.Add("AccountDescription", typeof(string));
            result.Columns.Add("Amount", typeof(decimal));

            foreach (DataRow row in raw.Rows)
            {
                string category = Convert.ToString(row["CategoryCode"]) ?? "";
                decimal rawAmount = row["PeriodAmount"] == DBNull.Value ? 0m :
                    Convert.ToDecimal(row["PeriodAmount"], CultureInfo.InvariantCulture);

                // Debit-positive / credit-negative convention.
                decimal displayAmount = category switch
                {
                    "I10" or "I20" or "I05" => -rawAmount,
                    "I15" or "I25" or "I30" or "I35" or "I40" => rawAmount,
                    _ => rawAmount
                };

                if (criteria.ExcludeZeroBalances && displayAmount == 0m)
                    continue;

                int sectionOrder;
                string sectionName;
                string sectionTotalCaption;
                switch (category)
                {
                    case "I10":
                        sectionOrder = 10;
                        sectionName = "Sales";
                        sectionTotalCaption = "Total Income";
                        break;
                    case "I15":
                        sectionOrder = 20;
                        sectionName = "Cost of Sales";
                        sectionTotalCaption = "Total Cost of Sales";
                        break;
                    case "I40":
                        sectionOrder = 30;
                        sectionName = "Variable Costs";
                        sectionTotalCaption = "Total Variable Costs";
                        break;
                    case "I20":
                        sectionOrder = 40;
                        sectionName = "Other Income";
                        sectionTotalCaption = "Total Other Income";
                        break;
                    case "I25":
                        sectionOrder = 50;
                        sectionName = "Operating Expenses";
                        sectionTotalCaption = "Total Expenses";
                        break;
                    case "I05":
                        sectionOrder = 60;
                        sectionName = "Unallocated Income Statement";
                        sectionTotalCaption = "Total Unallocated";
                        break;
                    case "I30":
                    case "I35":
                        sectionOrder = 70;
                        sectionName = "Tax";
                        sectionTotalCaption = "Total Tax";
                        break;
                    default:
                        sectionOrder = 99;
                        sectionName = "Other";
                        sectionTotalCaption = "Total Other";
                        break;
                }

                result.Rows.Add(sectionOrder, sectionName, sectionTotalCaption, category,
                    Convert.ToString(row["CategoryName"]) ?? "",
                    Convert.ToString(row["AccountCode"]) ?? "",
                    Convert.ToString(row["AccountDescription"]) ?? "",
                    displayAmount);
            }

            return result;
        }

        private static XtraReport CreateIncomeStatementReport(DataTable data, IncomeStatementCriteria criteria)
        {
            decimal SumFor(string filter)
            {
                var value = data.Compute("SUM(Amount)", filter);
                return value == DBNull.Value ? 0m : Convert.ToDecimal(value, CultureInfo.InvariantCulture);
            }

            decimal sales = SumFor("CategoryCode = 'I10'");
            decimal costOfSales = SumFor("CategoryCode = 'I15'");
            decimal variableCosts = SumFor("CategoryCode = 'I40'");
            decimal otherIncome = SumFor("CategoryCode = 'I20'");
            decimal operatingExpenses = SumFor("CategoryCode = 'I25'");
            // I05 accounts are unallocated. Display their details separately,
            // but never include them in gross profit or either net profit calculation.
            decimal unallocated = SumFor("CategoryCode = 'I05'");
            decimal tax = SumFor("CategoryCode = 'I30' OR CategoryCode = 'I35'");

            decimal grossProfit = sales - costOfSales;
            decimal profitBeforeTax = grossProfit - variableCosts + otherIncome - operatingExpenses;
            decimal profitAfterTax = profitBeforeTax - tax;

            var report = new XtraReport
            {
                PaperKind = System.Drawing.Printing.PaperKind.A4,
                Landscape = false,
                Margins = new System.Drawing.Printing.Margins(45, 45, 35, 40),
                DataSource = data,
                DisplayName = "Income Statement"
            };

            const float width = 700f;
            var header = new ReportHeaderBand { HeightF = 108f };
            var groupHeader = new GroupHeaderBand { HeightF = 25f };
            var pageHeader = new PageHeaderBand { HeightF = 26f };
            var detail = new DetailBand { HeightF = 20f };
            var groupFooter = new GroupFooterBand { HeightF = 22f };
            var reportFooter = new ReportFooterBand { HeightF = 250f };
            var pageFooter = new PageFooterBand { HeightF = 22f };
            report.Bands.AddRange(new Band[] { header, pageHeader, groupHeader, detail, groupFooter, reportFooter, pageFooter });

            groupHeader.GroupFields.Add(new GroupField("SectionOrder"));
            var title = new XRLabel
            {
                BoundsF = new RectangleF(0, 0, width, 25),
                BackColor = Color.FromArgb(232, 238, 246),
                ForeColor = Color.FromArgb(25, 48, 79),
                Font = new Font("Arial", 9f, FontStyle.Bold),
                Padding = new DevExpress.XtraPrinting.PaddingInfo(6, 6, 0, 0),
                TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleLeft
            };
            title.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", "[SectionName]"));
            groupHeader.Controls.Add(title);

            header.Controls.Add(new XRLabel
            {
                Text = "INCOME STATEMENT",
                BoundsF = new RectangleF(0, 0, width, 30),
                Font = new Font("Arial", 18f, FontStyle.Bold),
                ForeColor = Color.FromArgb(25, 48, 79),
                TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleCenter
            });
            header.Controls.Add(new XRLabel
            {
                Text = $"Store: {criteria.Store}    |    Periods: {criteria.PeriodFrom:00} - {criteria.PeriodTo:00}    {criteria.ReportingDates}",
                BoundsF = new RectangleF(0, 36, width, 20),
                Font = new Font("Arial", 9f, FontStyle.Bold),
                TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleCenter
            });
            header.Controls.Add(new XRLabel
            {
                Text = $"Generated: {DateTime.Now:dd MMM yyyy HH:mm}",
                BoundsF = new RectangleF(0, 58, width, 18),
                Font = new Font("Arial", 8.5f),
                ForeColor = Color.DimGray,
                TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleCenter
            });

            if (data.AsEnumerable().Any(r =>
                    Convert.ToString(r["CategoryCode"]) == "I05" &&
                    Convert.ToDecimal(r["Amount"], CultureInfo.InvariantCulture) != 0m))
            {
                header.Controls.Add(new XRLabel
                {
                    Text = "WARNING: Unallocated Income Statement accounts were found. Their details are shown separately and are excluded from profit calculations.",
                    BoundsF = new RectangleF(0, 78, width, 24),
                    BackColor = Color.FromArgb(255, 244, 214),
                    ForeColor = Color.FromArgb(145, 75, 0),
                    Font = new Font("Arial", 8f, FontStyle.Bold),
                    Padding = new DevExpress.XtraPrinting.PaddingInfo(6, 6, 0, 0),
                    CanGrow = true,
                    TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleLeft
                });
            }

            var code = new XRLabel { BoundsF = new RectangleF(8, 0, 90, 20), Font = new Font("Arial", 8f) };
            code.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", "[AccountCode]"));
            detail.Controls.Add(code);

            var description = new XRLabel { BoundsF = new RectangleF(105, 0, 470, 20), Font = new Font("Arial", 8f) };
            description.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", "[AccountDescription]"));
            detail.Controls.Add(description);

            var amount = new XRLabel
            {
                BoundsF = new RectangleF(575, 0, 125, 20),
                Font = new Font("Arial", 8f),
                TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleRight,
                TextFormatString = "{0:n2}"
            };
            amount.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", "[Amount]"));
            detail.Controls.Add(amount);

            var sectionTotalCaption = new XRLabel
            {
                BoundsF = new RectangleF(390, 0, 185, 22),
                Font = new Font("Arial", 8f, FontStyle.Bold),
                Borders = DevExpress.XtraPrinting.BorderSide.Top,
                TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleRight
            };
            sectionTotalCaption.ExpressionBindings.Add(
                new ExpressionBinding("BeforePrint", "Text", "[SectionTotalCaption]"));
            groupFooter.Controls.Add(sectionTotalCaption);
            var sectionTotal = new XRLabel
            {
                BoundsF = new RectangleF(575, 0, 125, 22),
                Font = new Font("Arial", 8f, FontStyle.Bold),
                Borders = DevExpress.XtraPrinting.BorderSide.Top,
                TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleRight,
                TextFormatString = "{0:n2}",
                Summary = new XRSummary { Func = SummaryFunc.Sum, Running = SummaryRunning.Group }
            };
            sectionTotal.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", "[Amount]"));
            groupFooter.Controls.Add(sectionTotal);

            void AddSummaryLine(string caption, decimal value, float y, bool strong = false)
            {
                reportFooter.Controls.Add(new XRLabel
                {
                    Text = caption,
                    BoundsF = new RectangleF(330, y, 245, 22),
                    Font = new Font("Arial", 9f, strong ? FontStyle.Bold : FontStyle.Regular),
                    Borders = strong ? DevExpress.XtraPrinting.BorderSide.Top : DevExpress.XtraPrinting.BorderSide.None,
                    TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleRight
                });
                reportFooter.Controls.Add(new XRLabel
                {
                    Text = value.ToString("N2", CultureInfo.InvariantCulture),
                    BoundsF = new RectangleF(575, y, 125, 22),
                    Font = new Font("Arial", 9f, FontStyle.Bold),
                    Borders = strong ? DevExpress.XtraPrinting.BorderSide.Top : DevExpress.XtraPrinting.BorderSide.None,
                    TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleRight
                });
            }

            AddSummaryLine("Gross Profit", grossProfit, 0, true);
            AddSummaryLine("Less: Variable Costs", variableCosts, 28);
            AddSummaryLine("Add: Other Income", otherIncome, 52);
            AddSummaryLine("Less: Operating Expenses", operatingExpenses, 76);
            AddSummaryLine("Unallocated accounts (excluded from profit)", unallocated, 100);
            AddSummaryLine("NET PROFIT BEFORE TAX", profitBeforeTax, 132, true);
            AddSummaryLine("Less: Tax", tax, 160);
            AddSummaryLine("NET PROFIT AFTER TAX", profitAfterTax, 192, true);

            reportFooter.Controls.Add(new XRLabel
            {
                Text = "Unallocated I05 accounts are displayed separately for review and reclassification. They are not included in Gross Profit, Profit Before Tax or Profit After Tax.",
                BoundsF = new RectangleF(0, 222, width, 25),
                Font = new Font("Arial", 7.5f, FontStyle.Italic),
                ForeColor = Color.DarkRed,
                CanGrow = true
            });

            pageFooter.Controls.Add(new XRPageInfo
            {
                PageInfo = DevExpress.XtraPrinting.PageInfo.Number,
                BoundsF = new RectangleF(width - 80, 0, 80, 20),
                Font = new Font("Arial", 8f),
                TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleRight,
                TextFormatString = "Page {0}"
            });

            return report;
        }

        private XtraReport CreateUsersReport(string connectionString)
        {
            var data = LoadUsers(connectionString);
            var report = new XtraReport
            {
                PaperKind = System.Drawing.Printing.PaperKind.A4,
                Landscape = true,
                Margins = new System.Drawing.Printing.Margins(30, 30, 35, 35),
                DataSource = data,
                DisplayName = "User Listing"
            };

            const float reportWidth = 1110f;
            var reportHeader = new ReportHeaderBand { HeightF = 66f };
            var pageHeader = new PageHeaderBand { HeightF = 34f };
            var detail = new DetailBand { HeightF = 25f };
            var pageFooter = new PageFooterBand { HeightF = 24f };
            report.Bands.AddRange(new Band[] { reportHeader, pageHeader, detail, pageFooter });

            reportHeader.Controls.Add(new XRLabel
            {
                Text = "USER LISTING",
                BoundsF = new RectangleF(0, 0, reportWidth, 30),
                Font = new Font("Arial", 17f, FontStyle.Bold),
                ForeColor = Color.FromArgb(25, 48, 79),
                TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleLeft
            });
            reportHeader.Controls.Add(new XRLabel
            {
                Text = $"Registered system users    |    Generated: {DateTime.Now:dd MMM yyyy HH:mm}",
                BoundsF = new RectangleF(0, 34, reportWidth, 22),
                Font = new Font("Arial", 9f),
                ForeColor = Color.DimGray,
                TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleLeft
            });

            string[] headers = { "Code", "Username", "First name", "Last name", "Description", "Department", "Job title", "Email", "Cellphone", "Admin", "Blocked" };
            string[] fields = { "code", "username", "first_name", "last_name", "description", "department", "job_title", "email", "cellphone", "admin_status", "blocked_status" };
            float[] widths = { 65, 100, 95, 95, 125, 105, 110, 165, 90, 75, 85 };
            float x = 0;
            for (int i = 0; i < headers.Length; i++)
            {
                pageHeader.Controls.Add(new XRLabel
                {
                    Text = headers[i],
                    BoundsF = new RectangleF(x, 0, widths[i], 34),
                    BackColor = Color.FromArgb(31, 63, 97),
                    ForeColor = Color.White,
                    Font = new Font("Arial", 8f, FontStyle.Bold),
                    Padding = new DevExpress.XtraPrinting.PaddingInfo(4, 3, 0, 0),
                    Borders = DevExpress.XtraPrinting.BorderSide.All,
                    BorderColor = Color.White,
                    TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleLeft
                });
                var cell = new XRLabel
                {
                    BoundsF = new RectangleF(x, 0, widths[i], 25),
                    Font = new Font("Arial", 7.5f),
                    Padding = new DevExpress.XtraPrinting.PaddingInfo(4, 3, 0, 0),
                    Borders = DevExpress.XtraPrinting.BorderSide.Bottom,
                    BorderColor = Color.LightGray,
                    TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleLeft,
                    CanGrow = false
                };
                cell.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", $"[{fields[i]}]"));
                detail.Controls.Add(cell);
                x += widths[i];
            }
            pageFooter.Controls.Add(new XRPageInfo
            {
                PageInfo = DevExpress.XtraPrinting.PageInfo.Number,
                BoundsF = new RectangleF(reportWidth - 100, 0, 100, 20),
                Font = new Font("Arial", 8f),
                TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleRight
            });
            return report;
        }


        private static bool TryReadBalanceSheetRequest(string id, out BalanceSheetCriteria criteria)
        {
            criteria = new BalanceSheetCriteria();
            const string prefix = BalanceSheetPrefix;
            if (string.IsNullOrWhiteSpace(id) || !id.StartsWith(prefix, StringComparison.Ordinal))
                return false;

            var token = id.Substring(prefix.Length);
            if (token.Length < 4 || token.Length > 12000)
                throw new InvalidOperationException("The Balance Sheet filter request is invalid.");

            try
            {
                var padded = token.Replace('-', '+').Replace('_', '/');
                padded += new string('=', (4 - padded.Length % 4) % 4);
                var json = Encoding.UTF8.GetString(Convert.FromBase64String(padded));
                criteria = JsonSerializer.Deserialize<BalanceSheetCriteria>(
                    json, new JsonSerializerOptions
                    {
                        PropertyNameCaseInsensitive = true,
                        NumberHandling = JsonNumberHandling.AllowReadingFromString
                    }) ?? throw new InvalidOperationException("Balance Sheet filters are missing.");
            }
            catch (FormatException)
            {
                throw new InvalidOperationException("The Balance Sheet filter request could not be decoded.");
            }
            catch (JsonException)
            {
                throw new InvalidOperationException("The Balance Sheet filters are malformed.");
            }

            if (!System.Text.RegularExpressions.Regex.IsMatch(criteria.Store ?? "", @"^[A-Za-z0-9_-]{1,20}$"))
                throw new InvalidOperationException("A valid store is required for the Balance Sheet.");

            if (criteria.Period < 1 || criteria.Period > 13)
                throw new InvalidOperationException("The selected Balance Sheet period is invalid.");

            return true;
        }

        private static DataTable LoadBalanceSheet(MySqlConnection connection, BalanceSheetCriteria criteria)
        {
            // Balance is the previous financial-year closing balance.
            // BalanceThis01..13 are individual current-year period movements.
            var movementColumns = new StringBuilder();
            for (int period = 1; period <= criteria.Period; period++)
            {
                if (movementColumns.Length > 0) movementColumns.Append(" + ");
                movementColumns.Append("COALESCE(l.`BalanceThis")
                    .Append(period.ToString("00", CultureInfo.InvariantCulture))
                    .Append("`, 0)");
            }

            var previousMovementColumns = new StringBuilder();
            for (int period = 1; period < criteria.Period; period++)
            {
                if (previousMovementColumns.Length > 0) previousMovementColumns.Append(" + ");
                previousMovementColumns.Append("COALESCE(l.`BalanceThis")
                    .Append(period.ToString("00", CultureInfo.InvariantCulture))
                    .Append("`, 0)");
            }

            string previousExpression = criteria.Period == 1
                ? "COALESCE(l.Balance, 0)"
                : $"COALESCE(l.Balance, 0) + ({previousMovementColumns})";

            string sql = $@"
SELECT
    l.Number AS AccountCode,
    l.Description AS AccountDescription,
    l.Category AS CategoryCode,
    COALESCE(e.Description, 'Unmapped category') AS CategoryName,
    COALESCE(l.Balance, 0) + ({movementColumns}) AS CurrentBalance,
    {previousExpression} AS PreviousBalance
FROM tblledger l
LEFT JOIN tblentrytype e ON l.Category = e.Code
WHERE l.Store = @Store
  AND l.Category IN ('B05','B10','B15','B20','B25','B30','B35','B40',
                     'B45','B50','B55','B60','B65','B70','B75','B80')
ORDER BY
    CASE l.Category
        WHEN 'B35' THEN 10
        WHEN 'B45' THEN 20
        WHEN 'B40' THEN 30
        WHEN 'B50' THEN 40
        WHEN 'B55' THEN 50
        WHEN 'B60' THEN 60
        WHEN 'B65' THEN 70
        WHEN 'B10' THEN 80
        WHEN 'B15' THEN 90
        WHEN 'B20' THEN 100
        WHEN 'B25' THEN 110
        WHEN 'B30' THEN 120
        WHEN 'B70' THEN 130
        WHEN 'B75' THEN 140
        WHEN 'B80' THEN 150
        WHEN 'B05' THEN 160
        ELSE 999
    END,
    l.ViewOrder, l.Number;";

            var raw = new DataTable("BalanceSheetRaw");
            using (var command = new MySqlCommand(sql, connection))
            using (var adapter = new MySqlDataAdapter(command))
            {
                command.Parameters.Add("@Store", MySqlDbType.VarChar, 20).Value = criteria.Store!;
                adapter.Fill(raw);
            }

            var result = new DataTable("BalanceSheet");
            result.Columns.Add("SectionOrder", typeof(int));
            result.Columns.Add("SectionName", typeof(string));
            result.Columns.Add("SectionTotalCaption", typeof(string));
            result.Columns.Add("CategoryCode", typeof(string));
            result.Columns.Add("CategoryName", typeof(string));
            result.Columns.Add("AccountCode", typeof(string));
            result.Columns.Add("AccountDescription", typeof(string));
            result.Columns.Add("CurrentAmount", typeof(decimal));
            result.Columns.Add("PreviousAmount", typeof(decimal));

            foreach (DataRow row in raw.Rows)
            {
                string category = Convert.ToString(row["CategoryCode"]) ?? "";
                decimal rawCurrent = Convert.ToDecimal(row["CurrentBalance"], CultureInfo.InvariantCulture);
                decimal rawPrevious = Convert.ToDecimal(row["PreviousBalance"], CultureInfo.InvariantCulture);

                // Debit balances are positive in the ledger. Assets are naturally debit;
                // equity and liabilities are naturally credit and are reversed for display.
                bool creditCategory = category is "B10" or "B15" or "B20" or "B25" or
                    "B30" or "B70" or "B75" or "B80" or "B05";
                decimal current = creditCategory ? -rawCurrent : rawCurrent;
                decimal previous = creditCategory ? -rawPrevious : rawPrevious;

                if (criteria.ExcludeZeroBalances && current == 0m &&
                    (!criteria.ComparePreviousPeriod || previous == 0m))
                    continue;

                string section = category switch
                {
                    "B35" or "B45" or "B40" or "B50" or "B55" or "B60" or "B65" => "Assets",
                    "B10" or "B15" => "Equity",
                    "B20" or "B25" or "B30" or "B70" or "B75" or "B80" => "Liabilities",
                    "B05" => "Unallocated Balance Sheet",
                    _ => "Other"
                };

                int order = section switch
                {
                    "Assets" => 10,
                    "Equity" => 20,
                    "Liabilities" => 30,
                    "Unallocated Balance Sheet" => 40,
                    _ => 99
                };

                string totalCaption = section switch
                {
                    "Assets" => "Total Assets",
                    "Equity" => "Total Equity",
                    "Liabilities" => "Total Liabilities",
                    "Unallocated Balance Sheet" => "Total Unallocated",
                    _ => "Total Other"
                };

                result.Rows.Add(order, section, totalCaption, category,
                    Convert.ToString(row["CategoryName"]) ?? "",
                    criteria.DetailedAccounts ? Convert.ToString(row["AccountCode"]) ?? "" : "",
                    criteria.DetailedAccounts
                        ? Convert.ToString(row["AccountDescription"]) ?? ""
                        : Convert.ToString(row["CategoryName"]) ?? "",
                    current, previous);
            }

            if (!criteria.DetailedAccounts)
            {
                var summary = result.Clone();
                foreach (var group in result.AsEnumerable().GroupBy(r => new
                {
                    Order = r.Field<int>("SectionOrder"),
                    Section = r.Field<string>("SectionName"),
                    Caption = r.Field<string>("SectionTotalCaption"),
                    Code = r.Field<string>("CategoryCode"),
                    Name = r.Field<string>("CategoryName")
                }))
                {
                    summary.Rows.Add(group.Key.Order, group.Key.Section, group.Key.Caption,
                        group.Key.Code, group.Key.Name, "",
                        group.Key.Name,
                        group.Sum(r => r.Field<decimal>("CurrentAmount")),
                        group.Sum(r => r.Field<decimal>("PreviousAmount")));
                }
                result = summary;
            }

            return result;
        }

        private static XtraReport CreateBalanceSheetReport(DataTable data, BalanceSheetCriteria criteria)
        {
            decimal SumFor(string field, string filter)
            {
                var value = data.Compute($"SUM([{field}])", filter);
                return value == DBNull.Value ? 0m : Convert.ToDecimal(value, CultureInfo.InvariantCulture);
            }

            decimal assets = SumFor("CurrentAmount", "SectionName = 'Assets'");
            decimal equity = SumFor("CurrentAmount", "SectionName = 'Equity'");
            decimal liabilities = SumFor("CurrentAmount", "SectionName = 'Liabilities'");
            decimal unallocated = SumFor("CurrentAmount", "SectionName = 'Unallocated Balance Sheet'");

            decimal previousAssets = SumFor("PreviousAmount", "SectionName = 'Assets'");
            decimal previousEquity = SumFor("PreviousAmount", "SectionName = 'Equity'");
            decimal previousLiabilities = SumFor("PreviousAmount", "SectionName = 'Liabilities'");
            decimal previousUnallocated = SumFor("PreviousAmount", "SectionName = 'Unallocated Balance Sheet'");

            float codeWidth = criteria.ComparePreviousPeriod ? 100f : 110f;
            float descWidth = criteria.ComparePreviousPeriod ? 480f : 420f;
            float amountWidth = criteria.ComparePreviousPeriod ? 180f : 190f;
            float previousWidth = criteria.ComparePreviousPeriod ? 180f : 0f;
            float width = codeWidth + descWidth + amountWidth + previousWidth;

            var report = new XtraReport
            {
                PaperKind = System.Drawing.Printing.PaperKind.A4,
                Landscape = criteria.ComparePreviousPeriod,
                Margins = new System.Drawing.Printing.Margins(35, 35, 35, 35),
                DataSource = data,
                DisplayName = "Balance Sheet"
            };

            var header = new ReportHeaderBand { HeightF = 105f };
            var pageHeader = new PageHeaderBand { HeightF = 26f };
            var groupHeader = new GroupHeaderBand { HeightF = 25f };
            var detail = new DetailBand { HeightF = 20f };
            var groupFooter = new GroupFooterBand { HeightF = 22f };
            var reportFooter = new ReportFooterBand { HeightF = 155f };
            var pageFooter = new PageFooterBand { HeightF = 22f };
            report.Bands.AddRange(new Band[] { header, pageHeader, groupHeader, detail, groupFooter, reportFooter, pageFooter });

            groupHeader.GroupFields.Add(new GroupField("SectionOrder"));
            groupHeader.RepeatEveryPage = true;

            header.Controls.Add(new XRLabel
            {
                Text = "BALANCE SHEET",
                BoundsF = new RectangleF(0, 0, width, 30),
                Font = new Font("Arial", 18f, FontStyle.Bold),
                ForeColor = Color.FromArgb(25, 48, 79),
                TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleCenter
            });
            header.Controls.Add(new XRLabel
            {
                Text = $"Store: {criteria.Store}    |    Reporting Period: {criteria.Period:00}    {criteria.ReportingDate}",
                BoundsF = new RectangleF(0, 36, width, 20),
                Font = new Font("Arial", 9f, FontStyle.Bold),
                TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleCenter
            });
            header.Controls.Add(new XRLabel
            {
                Text = $"Generated: {DateTime.Now:dd MMM yyyy HH:mm}",
                BoundsF = new RectangleF(0, 58, width, 18),
                Font = new Font("Arial", 8.5f),
                ForeColor = Color.DimGray,
                TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleCenter
            });

            if (data.AsEnumerable().Any(r =>
                r.Field<string>("SectionName") == "Unallocated Balance Sheet" &&
                r.Field<decimal>("CurrentAmount") != 0m))
            {
                header.Controls.Add(new XRLabel
                {
                    Text = "WARNING: Unallocated Balance Sheet accounts were found. Review these accounts; they are excluded from classified totals.",
                    BoundsF = new RectangleF(0, 78, width, 22),
                    BackColor = Color.FromArgb(255, 244, 214),
                    ForeColor = Color.FromArgb(145, 75, 0),
                    Font = new Font("Arial", 8f, FontStyle.Bold),
                    Padding = new DevExpress.XtraPrinting.PaddingInfo(6, 6, 0, 0),
                    CanGrow = true,
                    TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleLeft
                });
            }

            void AddColumnHeader(string text, float x, float w, bool right = false)
            {
                pageHeader.Controls.Add(new XRLabel
                {
                    Text = text,
                    BoundsF = new RectangleF(x, 0, w, 26),
                    BackColor = Color.FromArgb(31, 63, 97),
                    ForeColor = Color.White,
                    Font = new Font("Arial", 8f, FontStyle.Bold),
                    Padding = new DevExpress.XtraPrinting.PaddingInfo(5, 5, 0, 0),
                    Borders = DevExpress.XtraPrinting.BorderSide.All,
                    BorderColor = Color.White,
                    TextAlignment = right
                        ? DevExpress.XtraPrinting.TextAlignment.MiddleRight
                        : DevExpress.XtraPrinting.TextAlignment.MiddleLeft
                });
            }

            AddColumnHeader(criteria.DetailedAccounts ? "Account Code" : "Category", 0, codeWidth);
            AddColumnHeader("Description", codeWidth, descWidth);
            AddColumnHeader("Closing Balance", codeWidth + descWidth, amountWidth, true);
            if (criteria.ComparePreviousPeriod)
                AddColumnHeader("Previous Period", codeWidth + descWidth + amountWidth, previousWidth, true);

            groupHeader.Controls.Add(new XRLabel
            {
                ExpressionBindings = { new ExpressionBinding("BeforePrint", "Text", "[SectionName]") },
                BoundsF = new RectangleF(0, 0, width, 25),
                BackColor = Color.FromArgb(232, 238, 246),
                ForeColor = Color.FromArgb(25, 48, 79),
                Font = new Font("Arial", 9f, FontStyle.Bold),
                Padding = new DevExpress.XtraPrinting.PaddingInfo(6, 6, 0, 0)
            });

            void AddDetailCell(string field, float x, float w, bool right = false, bool money = false)
            {
                var cell = new XRLabel
                {
                    BoundsF = new RectangleF(x, 0, w, 20),
                    Font = new Font("Arial", 8f),
                    Padding = new DevExpress.XtraPrinting.PaddingInfo(4, 5, 0, 0),
                    TextAlignment = right
                        ? DevExpress.XtraPrinting.TextAlignment.MiddleRight
                        : DevExpress.XtraPrinting.TextAlignment.MiddleLeft,
                    CanGrow = false
                };
                cell.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", $"[{field}]"));
                if (money) cell.TextFormatString = "{0:n2}";
                detail.Controls.Add(cell);
            }

            AddDetailCell("AccountCode", 0, codeWidth);
            AddDetailCell("AccountDescription", codeWidth, descWidth);
            AddDetailCell("CurrentAmount", codeWidth + descWidth, amountWidth, true, true);
            if (criteria.ComparePreviousPeriod)
                AddDetailCell("PreviousAmount", codeWidth + descWidth + amountWidth, previousWidth, true, true);

            // Section totals are aligned exactly under the closing/previous balance columns.
            groupFooter.Controls.Add(new XRLabel
            {
                ExpressionBindings = { new ExpressionBinding("BeforePrint", "Text", "[SectionTotalCaption]") },
                BoundsF = new RectangleF(codeWidth, 0, descWidth, 22),
                Font = new Font("Arial", 8f, FontStyle.Bold),
                Borders = DevExpress.XtraPrinting.BorderSide.Top,
                Padding = new DevExpress.XtraPrinting.PaddingInfo(4, 5, 0, 0),
                TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleRight
            });

            var currentSectionTotal = new XRLabel
            {
                BoundsF = new RectangleF(codeWidth + descWidth, 0, amountWidth, 22),
                Font = new Font("Arial", 8f, FontStyle.Bold),
                Borders = DevExpress.XtraPrinting.BorderSide.Top,
                Padding = new DevExpress.XtraPrinting.PaddingInfo(4, 5, 0, 0),
                TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleRight,
                TextFormatString = "{0:n2}",
                Summary = new XRSummary { Func = SummaryFunc.Sum, Running = SummaryRunning.Group }
            };
            currentSectionTotal.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", "[CurrentAmount]"));
            groupFooter.Controls.Add(currentSectionTotal);

            if (criteria.ComparePreviousPeriod)
            {
                var previousSectionTotal = new XRLabel
                {
                    BoundsF = new RectangleF(codeWidth + descWidth + amountWidth, 0, previousWidth, 22),
                    Font = new Font("Arial", 8f, FontStyle.Bold),
                    Borders = DevExpress.XtraPrinting.BorderSide.Top,
                    Padding = new DevExpress.XtraPrinting.PaddingInfo(4, 5, 0, 0),
                    TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleRight,
                    TextFormatString = "{0:n2}",
                    Summary = new XRSummary { Func = SummaryFunc.Sum, Running = SummaryRunning.Group }
                };
                previousSectionTotal.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", "[PreviousAmount]"));
                groupFooter.Controls.Add(previousSectionTotal);
            }

            // Final reconciliation block uses the same three amount columns as the detail grid.
            var summaryRows = new[]
            {
                ("TOTAL ASSETS", assets, previousAssets),
                ("TOTAL EQUITY", equity, previousEquity),
                ("TOTAL LIABILITIES", liabilities, previousLiabilities),
                ("TOTAL EQUITY AND LIABILITIES", equity + liabilities, previousEquity + previousLiabilities),
                ("UNALLOCATED (EXCLUDED)", unallocated, previousUnallocated),
                ("ASSETS LESS EQUITY AND LIABILITIES", assets - equity - liabilities,
                    previousAssets - previousEquity - previousLiabilities)
            };

            for (int i = 0; i < summaryRows.Length; i++)
            {
                var (caption, currentValue, previousValue) = summaryRows[i];
                float y = i * 24f;
                bool emphasized = i == 0 || i == 3 || i == 5;

                reportFooter.Controls.Add(new XRLabel
                {
                    Text = caption,
                    BoundsF = new RectangleF(codeWidth, y, descWidth, 22),
                    Font = new Font("Arial", 8.5f, FontStyle.Bold),
                    ForeColor = Color.FromArgb(25, 48, 79),
                    Borders = emphasized ? DevExpress.XtraPrinting.BorderSide.Top : DevExpress.XtraPrinting.BorderSide.None,
                    Padding = new DevExpress.XtraPrinting.PaddingInfo(4, 5, 0, 0),
                    TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleRight
                });
                reportFooter.Controls.Add(new XRLabel
                {
                    Text = currentValue.ToString("N2", CultureInfo.InvariantCulture),
                    BoundsF = new RectangleF(codeWidth + descWidth, y, amountWidth, 22),
                    Font = new Font("Arial", 8.5f, FontStyle.Bold),
                    ForeColor = Color.FromArgb(25, 48, 79),
                    Borders = emphasized ? DevExpress.XtraPrinting.BorderSide.Top : DevExpress.XtraPrinting.BorderSide.None,
                    Padding = new DevExpress.XtraPrinting.PaddingInfo(4, 5, 0, 0),
                    TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleRight
                });

                if (criteria.ComparePreviousPeriod)
                {
                    reportFooter.Controls.Add(new XRLabel
                    {
                        Text = previousValue.ToString("N2", CultureInfo.InvariantCulture),
                        BoundsF = new RectangleF(codeWidth + descWidth + amountWidth, y, previousWidth, 22),
                        Font = new Font("Arial", 8.5f, FontStyle.Bold),
                        ForeColor = Color.FromArgb(25, 48, 79),
                        Borders = emphasized ? DevExpress.XtraPrinting.BorderSide.Top : DevExpress.XtraPrinting.BorderSide.None,
                        Padding = new DevExpress.XtraPrinting.PaddingInfo(4, 5, 0, 0),
                        TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleRight
                    });
                }
            }

            pageFooter.Controls.Add(new XRPageInfo
            {
                PageInfo = DevExpress.XtraPrinting.PageInfo.Number,
                BoundsF = new RectangleF(width - 80, 0, 80, 20),
                Font = new Font("Arial", 8f),
                TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleRight,
                TextFormatString = "Page {0}"
            });

            return report;
        }


        // CASH MOVEMENT REPORT - added independently; existing reports remain unchanged.
        private static bool TryReadCashMovementRequest(string id, out CashMovementCriteria criteria)
        {
            criteria = new CashMovementCriteria();
            const string prefix = "CashMovementReport~";

            if (string.IsNullOrWhiteSpace(id) || !id.StartsWith(prefix, StringComparison.Ordinal))
                return false;

            var token = id.Substring(prefix.Length);
            if (token.Length < 4 || token.Length > 12000)
                throw new InvalidOperationException("The Cash Movement filter request is invalid.");

            try
            {
                var padded = token.Replace('-', '+').Replace('_', '/');
                padded += new string('=', (4 - padded.Length % 4) % 4);
                var json = Encoding.UTF8.GetString(Convert.FromBase64String(padded));

                criteria = JsonSerializer.Deserialize<CashMovementCriteria>(
                    json,
                    new JsonSerializerOptions
                    {
                        PropertyNameCaseInsensitive = true,
                        NumberHandling = JsonNumberHandling.AllowReadingFromString
                    })
                    ?? throw new InvalidOperationException("Cash Movement filters are missing.");
            }
            catch (FormatException)
            {
                throw new InvalidOperationException("The Cash Movement filter request could not be decoded.");
            }
            catch (JsonException)
            {
                throw new InvalidOperationException("The Cash Movement filters are malformed.");
            }

            if (!System.Text.RegularExpressions.Regex.IsMatch(criteria.Store ?? "", @"^[A-Za-z0-9_-]{1,20}$"))
                throw new InvalidOperationException("A valid store is required for the Cash Movement Report.");

            if (criteria.StartDate == default || criteria.EndDate == default ||
                criteria.EndDate.Date < criteria.StartDate.Date)
                throw new InvalidOperationException("A valid Cash Movement date range is required.");

            if (!string.IsNullOrWhiteSpace(criteria.Account) &&
                !System.Text.RegularExpressions.Regex.IsMatch(criteria.Account, @"^[A-Za-z0-9_-]{1,30}$"))
                throw new InvalidOperationException("The selected cash/bank account is invalid.");

            return true;
        }

        private static DataTable LoadCashMovement(
            string connectionString,
            CashMovementCriteria criteria)
        {
            // Confirmed posting convention:
            // Negative Amount = Receipt; Positive Amount = Payment.
            // GDC: C = Customer, S = Supplier, G = General Ledger.
            // Receipts are sorted first, followed by payments, then by date.
            const string sql = @"
SELECT
    l.ID,
    l.GDC,
    l.Acc,
    l.Date,
    l.Type,
    l.Reference,
    l.Amount,
    l.Tax,
    l.Description,
    l.LinkAcc AS ContraAccount,
    l.Store
FROM tblledgertrn l
WHERE l.Type = 300
  AND l.Reference != 'ZContras'
  AND l.Amount <> 0
  AND l.Store = @Store
  AND l.Date >= @StartDate
  AND l.Date < DATE_ADD(@EndDate, INTERVAL 1 DAY)
  AND (@Account = '' OR l.Acc = @Account)
ORDER BY
    CASE WHEN l.Amount < 0 THEN 1 ELSE 2 END,
    l.Date,
    l.ID;";

            var raw = new DataTable("CashMovementRaw");

            using (var connection = new MySqlConnection(connectionString))
            using (var command = new MySqlCommand(sql, connection))
            using (var adapter = new MySqlDataAdapter(command))
            {
                command.Parameters.Add("@Store", MySqlDbType.VarChar, 20).Value = criteria.Store!;
                command.Parameters.Add("@StartDate", MySqlDbType.Date).Value = criteria.StartDate.Date;
                command.Parameters.Add("@EndDate", MySqlDbType.Date).Value = criteria.EndDate.Date;
                command.Parameters.Add("@Account", MySqlDbType.VarChar, 30).Value =
                    criteria.Account?.Trim() ?? string.Empty;

                connection.Open();
                adapter.Fill(raw);
            }

            var result = new DataTable("CashMovement");
            result.Columns.Add("SectionOrder", typeof(int));
            result.Columns.Add("MovementType", typeof(string));
            result.Columns.Add("Date", typeof(DateTime));
            result.Columns.Add("Reference", typeof(string));
            result.Columns.Add("Description", typeof(string));
            result.Columns.Add("Account", typeof(string));
            result.Columns.Add("AccountType", typeof(string));
            result.Columns.Add("ContraAccount", typeof(string));
            result.Columns.Add("Receipts", typeof(decimal));
            result.Columns.Add("Payments", typeof(decimal));
            result.Columns.Add("Accumulative", typeof(decimal));
            result.Columns.Add("Tax", typeof(decimal));

            decimal accumulative = 0m;

            foreach (DataRow row in raw.Rows)
            {
                decimal amount = Convert.ToDecimal(row["Amount"], CultureInfo.InvariantCulture);
                bool isReceipt = amount < 0m;

                decimal receipt = isReceipt ? -amount : 0m;
                decimal payment = isReceipt ? 0m : amount;
                accumulative += receipt - payment;

                string gdc = Convert.ToString(row["GDC"])?.Trim().ToUpperInvariant() ?? "";
                string accountType = gdc switch
                {
                    "C" => "Customer",
                    "S" => "Supplier",
                    "G" => "General Ledger",
                    _ => "Other"
                };

                result.Rows.Add(
                    isReceipt ? 1 : 2,
                    isReceipt ? "RECEIPTS" : "PAYMENTS",
                    Convert.ToDateTime(row["Date"], CultureInfo.InvariantCulture),
                    Convert.ToString(row["Reference"]) ?? "",
                    Convert.ToString(row["Description"]) ?? "",
                    Convert.ToString(row["Acc"]) ?? "",
                    accountType,
                    Convert.ToString(row["ContraAccount"]) ?? "",
                    receipt,
                    payment,
                    accumulative,
                    row["Tax"] == DBNull.Value
                        ? 0m
                        : Convert.ToDecimal(row["Tax"], CultureInfo.InvariantCulture));
            }

            return result;
        }

        private static XtraReport CreateCashMovementReport(
            DataTable data,
            CashMovementCriteria criteria)
        {
            decimal receipts = data.AsEnumerable().Sum(r => r.Field<decimal>("Receipts"));
            decimal payments = data.AsEnumerable().Sum(r => r.Field<decimal>("Payments"));
            decimal netMovement = receipts - payments;

            var report = new XtraReport
            {
                PaperKind = System.Drawing.Printing.PaperKind.A4,
                Landscape = true,
                Margins = new System.Drawing.Printing.Margins(30, 30, 30, 35),
                DataSource = data,
                DisplayName = "Cash Movement Report"
            };

            const float width = 1045f;
            const float dateW = 80f;
            const float refW = 115f;
            const float descW = 280f;
            const float accountW = 95f;
            const float contraW = 95f;
            const float receiptW = 120f;
            const float paymentW = 120f;
            const float accumW = 140f;

            float dateX = 0;
            float refX = dateX + dateW;
            float descX = refX + refW;
            float accountX = descX + descW;
            float contraX = accountX + accountW;
            float receiptX = contraX + contraW;
            float paymentX = receiptX + receiptW;
            float accumX = paymentX + paymentW;

            var header = new ReportHeaderBand { HeightF = 112f };
            var pageHeader = new PageHeaderBand { HeightF = 30f };
            var groupHeader = new GroupHeaderBand { HeightF = 25f };
            var detail = new DetailBand { HeightF = 21f };
            var groupFooter = new GroupFooterBand { HeightF = 22f };
            var reportFooter = new ReportFooterBand { HeightF = 78f };
            var pageFooter = new PageFooterBand { HeightF = 22f };

            report.Bands.AddRange(new Band[]
            {
                header, pageHeader, groupHeader, detail, groupFooter, reportFooter, pageFooter
            });

            groupHeader.GroupFields.Add(new GroupField("SectionOrder"));
            groupHeader.RepeatEveryPage = true;

            header.Controls.Add(new XRLabel
            {
                Text = "CASH MOVEMENT REPORT",
                BoundsF = new RectangleF(0, 0, width, 30),
                Font = new Font("Arial", 18f, FontStyle.Bold),
                ForeColor = Color.FromArgb(25, 48, 79),
                TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleLeft
            });

            header.Controls.Add(new XRLabel
            {
                Text = $"Store: {criteria.Store}    |    Period: {criteria.StartDate:dd MMM yyyy} to {criteria.EndDate:dd MMM yyyy}" +
                       (string.IsNullOrWhiteSpace(criteria.Account) ? "    |    All Cash/Bank Accounts" : $"    |    Account: {criteria.Account}"),
                BoundsF = new RectangleF(0, 38, width, 20),
                Font = new Font("Arial", 9f, FontStyle.Bold),
                ForeColor = Color.FromArgb(65, 75, 88),
                TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleLeft
            });

            header.Controls.Add(new XRLabel
            {
                Text = $"Generated: {DateTime.Now:dd MMM yyyy HH:mm}    |    Receipts: {receipts:N2}    |    Payments: {payments:N2}    |    Net Movement: {netMovement:N2}",
                BoundsF = new RectangleF(0, 62, width, 22),
                Font = new Font("Arial", 9f, FontStyle.Bold),
                ForeColor = Color.FromArgb(25, 48, 79),
                BackColor = Color.FromArgb(232, 238, 246),
                Padding = new DevExpress.XtraPrinting.PaddingInfo(6, 6, 0, 0),
                TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleLeft
            });

            void AddHeaderCell(string caption, float x, float w, bool right = false)
            {
                pageHeader.Controls.Add(new XRLabel
                {
                    Text = caption,
                    BoundsF = new RectangleF(x, 0, w, 30),
                    BackColor = Color.FromArgb(31, 63, 97),
                    ForeColor = Color.White,
                    Font = new Font("Arial", 8f, FontStyle.Bold),
                    Padding = new DevExpress.XtraPrinting.PaddingInfo(4, 4, 0, 0),
                    Borders = DevExpress.XtraPrinting.BorderSide.All,
                    BorderColor = Color.White,
                    TextAlignment = right
                        ? DevExpress.XtraPrinting.TextAlignment.MiddleRight
                        : DevExpress.XtraPrinting.TextAlignment.MiddleLeft
                });
            }

            AddHeaderCell("Date", dateX, dateW);
            AddHeaderCell("Reference", refX, refW);
            AddHeaderCell("Description", descX, descW);
            AddHeaderCell("Account", accountX, accountW);
            AddHeaderCell("Contra Account", contraX, contraW);
            AddHeaderCell("Receipts", receiptX, receiptW, true);
            AddHeaderCell("Payments", paymentX, paymentW, true);
            AddHeaderCell("Accumulative", accumX, accumW, true);

            groupHeader.Controls.Add(new XRLabel
            {
                ExpressionBindings = { new ExpressionBinding("BeforePrint", "Text", "[MovementType]") },
                BoundsF = new RectangleF(0, 0, width, 25),
                BackColor = Color.FromArgb(232, 238, 246),
                ForeColor = Color.FromArgb(25, 48, 79),
                Font = new Font("Arial", 9f, FontStyle.Bold),
                Padding = new DevExpress.XtraPrinting.PaddingInfo(6, 6, 0, 0)
            });

            void AddDetailCell(string field, float x, float w, bool right = false, bool money = false)
            {
                var cell = new XRLabel
                {
                    BoundsF = new RectangleF(x, 0, w, 21),
                    Font = new Font("Arial", 7.8f),
                    Padding = new DevExpress.XtraPrinting.PaddingInfo(4, 4, 0, 0),
                    Borders = DevExpress.XtraPrinting.BorderSide.Bottom,
                    BorderColor = Color.Gainsboro,
                    TextAlignment = right
                        ? DevExpress.XtraPrinting.TextAlignment.MiddleRight
                        : DevExpress.XtraPrinting.TextAlignment.MiddleLeft,
                    CanGrow = false
                };
                cell.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", $"[{field}]"));
                if (money) cell.TextFormatString = "{0:n2}";
                if (field == "Date") cell.TextFormatString = "{0:dd/MM/yyyy}";
                detail.Controls.Add(cell);
            }

            AddDetailCell("Date", dateX, dateW);
            AddDetailCell("Reference", refX, refW);
            AddDetailCell("Description", descX, descW);
            AddDetailCell("Account", accountX, accountW);
            AddDetailCell("ContraAccount", contraX, contraW);
            AddDetailCell("Receipts", receiptX, receiptW, true, true);
            AddDetailCell("Payments", paymentX, paymentW, true, true);
            AddDetailCell("Accumulative", accumX, accumW, true, true);

            // Totals per group: receipts first, then payments.
            var groupCaption = new XRLabel
            {
                BoundsF = new RectangleF(descX, 0, descW + accountW + contraW, 22),
                Font = new Font("Arial", 8f, FontStyle.Bold),
                Borders = DevExpress.XtraPrinting.BorderSide.Top,
                TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleRight
            };
            groupCaption.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text",
                "Iif([SectionOrder] = 1, 'Total Receipts', 'Total Payments')"));
            groupFooter.Controls.Add(groupCaption);

            foreach (var item in new[]
            {
                (Field: "Receipts", X: receiptX, W: receiptW),
                (Field: "Payments", X: paymentX, W: paymentW)
            })
            {
                var total = new XRLabel
                {
                    BoundsF = new RectangleF(item.X, 0, item.W, 22),
                    Font = new Font("Arial", 8f, FontStyle.Bold),
                    Borders = DevExpress.XtraPrinting.BorderSide.Top,
                    TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleRight,
                    TextFormatString = "{0:n2}",
                    Summary = new XRSummary { Func = SummaryFunc.Sum, Running = SummaryRunning.Group }
                };
                total.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", $"[{item.Field}]"));
                groupFooter.Controls.Add(total);
            }

            // Report totals are literal values calculated from the loaded data.
            reportFooter.Controls.Add(new XRLabel
            {
                Text = "REPORT TOTALS",
                BoundsF = new RectangleF(0, 0, descX, 22),
                Font = new Font("Arial", 9f, FontStyle.Bold),
                ForeColor = Color.FromArgb(25, 48, 79),
                Borders = DevExpress.XtraPrinting.BorderSide.Top,
                TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleLeft
            });

            reportFooter.Controls.Add(new XRLabel
            {
                Text = receipts.ToString("N2", CultureInfo.InvariantCulture),
                BoundsF = new RectangleF(receiptX, 0, receiptW, 22),
                Font = new Font("Arial", 8.5f, FontStyle.Bold),
                Borders = DevExpress.XtraPrinting.BorderSide.Top,
                TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleRight
            });

            reportFooter.Controls.Add(new XRLabel
            {
                Text = payments.ToString("N2", CultureInfo.InvariantCulture),
                BoundsF = new RectangleF(paymentX, 0, paymentW, 22),
                Font = new Font("Arial", 8.5f, FontStyle.Bold),
                Borders = DevExpress.XtraPrinting.BorderSide.Top,
                TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleRight
            });

            reportFooter.Controls.Add(new XRLabel
            {
                Text = netMovement.ToString("N2", CultureInfo.InvariantCulture),
                BoundsF = new RectangleF(accumX, 0, accumW, 22),
                Font = new Font("Arial", 8.5f, FontStyle.Bold),
                Borders = DevExpress.XtraPrinting.BorderSide.Top,
                TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleRight
            });

            reportFooter.Controls.Add(new XRLabel
            {
                Text = "Accumulative = cumulative receipts less cumulative payments. No opening balance is calculated.",
                BoundsF = new RectangleF(0, 30, width, 20),
                Font = new Font("Arial", 8f, FontStyle.Italic),
                ForeColor = Color.DimGray,
                TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleLeft
            });

            pageFooter.Controls.Add(new XRPageInfo
            {
                PageInfo = DevExpress.XtraPrinting.PageInfo.Number,
                BoundsF = new RectangleF(width - 80, 0, 80, 20),
                Font = new Font("Arial", 8f),
                TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleRight,
                TextFormatString = "Page {0}"
            });

            return report;
        }

        private static DataTable LoadUsers(string connectionString)
        {
            const string sql = @"
SELECT code, username, user_char, description, '' AS password, sec_id, group_id,
       email, admin, explorer, blocked, t1, first_name, last_name, job_title, department, language
FROM tblusers
WHERE IFNULL(username, '') <> ''
ORDER BY code;";
            var table = new DataTable("Users");
            using var connection = new MySqlConnection(connectionString);
            using var command = new MySqlCommand(sql, connection);
            using var adapter = new MySqlDataAdapter(command);
            connection.Open();
            adapter.Fill(table);
            return table;
        }

        private sealed class CashMovementCriteria
        {
            public string? Store { get; set; }
            public DateTime StartDate { get; set; }
            public DateTime EndDate { get; set; }
            public string? Account { get; set; }
            public string? PrintTo { get; set; }
        }

        private sealed class BalanceSheetCriteria
        {
            internal string? ReportingDate { get; set; }
            public string? Store { get; set; }
            public int Period { get; set; }
            public bool ExcludeZeroBalances { get; set; } = true;
            public bool ComparePreviousPeriod { get; set; }
            public bool DetailedAccounts { get; set; }
            public string? PrintTo { get; set; }
        }

        private sealed class IncomeStatementCriteria
        {
            internal string? ReportingDates { get; set; }
            public string? Store { get; set; }
            public int PeriodFrom { get; set; }
            public int PeriodTo { get; set; }
            public bool ExcludeZeroBalances { get; set; } = true;
        }

        private sealed class TrialBalanceCriteria
        {
            public string? Store { get; set; }
            public int PeriodFrom { get; set; }
            public int PeriodTo { get; set; }
            public int FinancialYear { get; set; }
            public DateTime StartDate { get; set; }
            public DateTime EndDate { get; set; }
            public bool ExcludeZeroBalance { get; set; }
            public bool IncludeOpeningBalance { get; set; }
            public bool UseLastPeriods { get; set; }
            public string? PrintTo { get; set; }
        }
    }
}
