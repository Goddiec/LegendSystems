using System;
using System.Data;
using System.Drawing;
using System.Drawing.Printing;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using DevExpress.XtraPrinting;
using DevExpress.XtraReports.Services;
using DevExpress.XtraReports.UI;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using MySqlConnector;

namespace LegendSystems.API.Reports
{
    /// <summary>
    /// Dedicated provider for customer analysis reports.
    /// Keep customer analysis report logic in this class/module rather than
    /// adding it to BackOfficeReportProvider or PrintingDocuments.
    /// </summary>
    public sealed class CustomerAnalysisReports : IReportProvider
    {
        private const string SalesJournalPrefix = "SalesJournalReport~";
        private const string SalesByItemPrefix = "SalesByItemReport~";

        private readonly IConfiguration _configuration;
        private readonly IHttpContextAccessor _httpContextAccessor;

        public CustomerAnalysisReports(
            IConfiguration configuration,
            IHttpContextAccessor httpContextAccessor)
        {
            _configuration = configuration;
            _httpContextAccessor = httpContextAccessor;
        }

        public XtraReport? GetReport(string id, ReportProviderContext context)
        {
            if (TryReadSalesByItemCriteria(id, out SalesByItemCriteria itemCriteria))
            {
                ValidateSalesByItemCriteria(itemCriteria);

                itemCriteria.CompanyName = _httpContextAccessor.HttpContext?
                    .Request.Headers["X-Company"].ToString().Trim() ?? string.Empty;
                itemCriteria.PreparedBy = _httpContextAccessor.HttpContext?
                    .User?.Identity?.Name ?? Environment.UserName;

                DataTable itemData = LoadSalesByItemData(
                    GetCompanyConnectionString(),
                    itemCriteria);

                return SalesByItemReport.Create(itemData, itemCriteria);
            }

            if (!TryReadSalesJournalCriteria(id, out SalesJournalCriteria criteria))
                return null;

            ValidateCriteria(criteria);

            DataTable data = LoadSalesJournalData(
                GetCompanyConnectionString(),
                criteria);

            return SalesJournalReport.Create(data, criteria);
        }

        private static bool TryReadSalesByItemCriteria(
            string id,
            out SalesByItemCriteria criteria)
        {
            criteria = new SalesByItemCriteria();

            if (string.IsNullOrWhiteSpace(id) ||
                !id.StartsWith(SalesByItemPrefix, StringComparison.Ordinal))
                return false;

            string token = id.Substring(SalesByItemPrefix.Length);
            if (token.Length < 4 || token.Length > 20000)
                throw new InvalidOperationException("The Sales By Item filter request is invalid.");

            try
            {
                string paddedToken = token.Replace('-', '+').Replace('_', '/');
                paddedToken += new string('=', (4 - paddedToken.Length % 4) % 4);
                string json = Encoding.UTF8.GetString(Convert.FromBase64String(paddedToken));

                criteria = JsonSerializer.Deserialize<SalesByItemCriteria>(
                    json,
                    new JsonSerializerOptions
                    {
                        PropertyNameCaseInsensitive = true,
                        NumberHandling = JsonNumberHandling.AllowReadingFromString
                    }) ?? throw new InvalidOperationException("The Sales By Item filters are missing.");
            }
            catch (FormatException)
            {
                throw new InvalidOperationException("The Sales By Item filter request could not be decoded.");
            }
            catch (JsonException)
            {
                throw new InvalidOperationException("The Sales By Item filters are malformed.");
            }

            return true;
        }

        private static void ValidateSalesByItemCriteria(SalesByItemCriteria criteria)
        {
            if (string.IsNullOrWhiteSpace(criteria.StoreFrom) ||
                string.IsNullOrWhiteSpace(criteria.StoreTo))
                throw new InvalidOperationException("Please select both the starting and ending store.");

            if (string.IsNullOrWhiteSpace(criteria.CategoryFrom) ||
                string.IsNullOrWhiteSpace(criteria.CategoryTo))
                throw new InvalidOperationException("Please select both the starting and ending category.");

            if (!DateTime.TryParseExact(criteria.DateFrom, "yyyy-MM-dd",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime fromDate))
                throw new InvalidOperationException("Please provide a valid starting date.");

            if (!DateTime.TryParseExact(criteria.DateTo, "yyyy-MM-dd",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime toDate))
                throw new InvalidOperationException("Please provide a valid ending date.");

            if (fromDate.Date > toDate.Date)
                throw new InvalidOperationException("The Sales By Item starting date cannot be later than the ending date.");

            if (string.Compare(criteria.StoreFrom, criteria.StoreTo, StringComparison.Ordinal) > 0)
                throw new InvalidOperationException("The starting store cannot be after the ending store.");

            if (string.Compare(criteria.CategoryFrom, criteria.CategoryTo, StringComparison.Ordinal) > 0)
                throw new InvalidOperationException("The starting category cannot be after the ending category.");

            criteria.StartDate = fromDate.Date;
            criteria.EndDate = toDate.Date;
        }

        private static DataTable LoadSalesByItemData(
            string connectionString,
            SalesByItemCriteria criteria)
        {
            const string sql = @"
SELECT
    CurrencySymbol,
    doc_number,
    item_code,
    Description,
    COALESCE(Quantity, 0) AS Quantity,
    COALESCE(ExclPrice, 0) AS ExclPrice,
    COALESCE(InclPrice, 0) AS InclPrice,
    COALESCE(Tax, 0) AS Tax,
    COALESCE(ExclusiveTotal, 0) AS ExclusiveTotal,
    COALESCE(InclLineTotal, 0) AS InclLineTotal,
    category,
    sale_date,
    store,
    StoreDesc,
    doc_type,
    customer,
    COALESCE(cost_price, 0) AS cost_price,
    COALESCE(total_cost, 0) AS total_cost,
    COALESCE(gp_amnt, 0) AS gp_amnt,
    COALESCE(gp_per, 0) AS gp_per
FROM view_sales_summary_by_item_category
WHERE doc_type IN (1, 2, 7)
  AND sale_date >= @DateFrom
  AND sale_date < DATE_ADD(@DateTo, INTERVAL 1 DAY)
  AND Store >= @StoreFrom
  AND Store <= @StoreTo
  AND category >= @CategoryFrom
  AND category <= @CategoryTo
ORDER BY Store, category, item_code, sale_date, doc_number;";

            var table = new DataTable("SalesByItem");
            using var connection = new MySqlConnection(connectionString);
            using var command = new MySqlCommand(sql, connection);

            command.Parameters.Add("@DateFrom", MySqlDbType.Date).Value = criteria.StartDate;
            command.Parameters.Add("@DateTo", MySqlDbType.Date).Value = criteria.EndDate;
            command.Parameters.Add("@StoreFrom", MySqlDbType.VarChar).Value = criteria.StoreFrom.Trim();
            command.Parameters.Add("@StoreTo", MySqlDbType.VarChar).Value = criteria.StoreTo.Trim();
            command.Parameters.Add("@CategoryFrom", MySqlDbType.VarChar).Value = criteria.CategoryFrom.Trim();
            command.Parameters.Add("@CategoryTo", MySqlDbType.VarChar).Value = criteria.CategoryTo.Trim();

            using var adapter = new MySqlDataAdapter(command);
            adapter.Fill(table);

            if (table.Rows.Count == 0)
                throw new InvalidOperationException(
                    "No Sales By Item transactions were found for the selected stores, categories and date range.");

            return table;
        }

        private string GetCompanyConnectionString()
        {
            string companyDatabase = _httpContextAccessor.HttpContext?
                .Request.Headers["X-Company"].ToString().Trim() ?? string.Empty;

            if (string.IsNullOrWhiteSpace(companyDatabase) ||
                !Regex.IsMatch(companyDatabase, @"^[A-Za-z0-9_]+$"))
            {
                throw new InvalidOperationException(
                    "A valid X-Company header is required to generate the Sales Journal.");
            }

            string? defaultConnectionString =
                _configuration.GetConnectionString("DefaultConnection");

            if (string.IsNullOrWhiteSpace(defaultConnectionString))
            {
                throw new InvalidOperationException(
                    "ConnectionStrings:DefaultConnection is not configured.");
            }

            var builder = new MySqlConnectionStringBuilder(defaultConnectionString)
            {
                Database = companyDatabase
            };

            return builder.ConnectionString;
        }

        private static bool TryReadSalesJournalCriteria(
            string id,
            out SalesJournalCriteria criteria)
        {
            criteria = new SalesJournalCriteria();

            if (string.IsNullOrWhiteSpace(id) ||
                !id.StartsWith(SalesJournalPrefix, StringComparison.Ordinal))
            {
                return false;
            }

            string token = id.Substring(SalesJournalPrefix.Length);

            if (token.Length < 4 || token.Length > 20000)
            {
                throw new InvalidOperationException(
                    "The Sales Journal filter request is invalid.");
            }

            try
            {
                string paddedToken = token
                    .Replace('-', '+')
                    .Replace('_', '/');

                paddedToken += new string(
                    '=',
                    (4 - paddedToken.Length % 4) % 4);

                string json = Encoding.UTF8.GetString(
                    Convert.FromBase64String(paddedToken));

                criteria = JsonSerializer.Deserialize<SalesJournalCriteria>(
                    json,
                    new JsonSerializerOptions
                    {
                        PropertyNameCaseInsensitive = true,
                        NumberHandling = JsonNumberHandling.AllowReadingFromString
                    }) ?? throw new InvalidOperationException(
                        "The Sales Journal filters are missing.");
            }
            catch (FormatException)
            {
                throw new InvalidOperationException(
                    "The Sales Journal filter request could not be decoded.");
            }
            catch (JsonException)
            {
                throw new InvalidOperationException(
                    "The Sales Journal filters are malformed.");
            }

            return true;
        }

        private static void ValidateCriteria(SalesJournalCriteria criteria)
        {
            if (string.IsNullOrWhiteSpace(criteria.StoreFrom) ||
                string.IsNullOrWhiteSpace(criteria.StoreTo))
            {
                throw new InvalidOperationException(
                    "Please select both the starting and ending store.");
            }

            if (!DateTime.TryParseExact(
                    criteria.DateFrom,
                    "yyyy-MM-dd",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out DateTime fromDate))
            {
                throw new InvalidOperationException(
                    "Please provide a valid starting date.");
            }

            if (!DateTime.TryParseExact(
                    criteria.DateTo,
                    "yyyy-MM-dd",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out DateTime toDate))
            {
                throw new InvalidOperationException(
                    "Please provide a valid ending date.");
            }

            if (fromDate.Date > toDate.Date)
            {
                throw new InvalidOperationException(
                    "The Sales Journal starting date cannot be later than the ending date.");
            }

            criteria.StartDate = fromDate.Date;
            criteria.EndDate = toDate.Date;
        }

        private static DataTable LoadSalesJournalData(
            string connectionString,
            SalesJournalCriteria criteria)
        {
            const string sql = @"
SELECT
    m.CurrencySymbol AS currency_symbol,
    l.doc_number,
    s.doc_type,
    s.doc_desc,
    s.sale_date,
    l.item_code,
    l.description,
    l.quantity,
    (l.cost_price * l.exchange_rate_line) AS cost_price,
    (l.incl_price * l.exchange_rate_line) AS incl_price,
    (l.excl_price * l.exchange_rate_line) AS excl_price,
    (l.tax * l.exchange_rate_line) AS tax,
    ROUND((l.incl_line_total * l.exchange_rate_line), 2) AS incl_line_total,
    ((l.incl_line_total - l.tax) * l.exchange_rate_line) AS exclusive_total,
    l.store AS store_code,
    CONCAT(
        l.store,
        ' - ',
        CASE
            WHEN m.alias IS NULL OR m.alias = '' THEN m.description
            ELSE m.alias
        END
    ) AS store,
    CONCAT(l.customer, ' - ', c.Description) AS customer,
    c.Description AS customer_name
FROM tblsaleslines l
INNER JOIN tblcustomers c
    ON l.customer = c.code
   AND l.store = c.store
INNER JOIN tblsalesheader s
    ON l.doc_number = s.doc_number
   AND l.store = s.store
INNER JOIN tblmultistore m
    ON l.store = m.code
WHERE l.doc_type IN (1, 2, 7)
  AND l.item_code <> '.'
  AND l.item_code <> '\\'
  AND s.sale_date >= @DateFrom
  AND s.sale_date < DATE_ADD(@DateTo, INTERVAL 1 DAY)
  AND l.store >= @StoreFrom
  AND l.store <= @StoreTo
ORDER BY
    l.store,
    l.customer,
    l.item_code,
    s.sale_date,
    l.doc_number;";

            var table = new DataTable("SalesJournal");

            using var connection = new MySqlConnection(connectionString);
            using var command = new MySqlCommand(sql, connection);

            command.Parameters.Add("@DateFrom", MySqlDbType.Date).Value =
                criteria.StartDate;

            command.Parameters.Add("@DateTo", MySqlDbType.Date).Value =
                criteria.EndDate;

            command.Parameters.Add("@StoreFrom", MySqlDbType.VarChar).Value =
                criteria.StoreFrom.Trim();

            command.Parameters.Add("@StoreTo", MySqlDbType.VarChar).Value =
                criteria.StoreTo.Trim();

            using var adapter = new MySqlDataAdapter(command);
            adapter.Fill(table);

            if (table.Rows.Count == 0)
            {
                throw new InvalidOperationException(
                    "No Sales Journal transactions were found for the selected stores and date range.");
            }

            return table;
        }
    }


    public sealed class SalesByItemCriteria
    {
        [JsonPropertyName("storeFrom")]
        public string StoreFrom { get; set; } = string.Empty;

        [JsonPropertyName("storeTo")]
        public string StoreTo { get; set; } = string.Empty;

        [JsonPropertyName("categoryFrom")]
        public string CategoryFrom { get; set; } = string.Empty;

        [JsonPropertyName("categoryTo")]
        public string CategoryTo { get; set; } = string.Empty;

        [JsonPropertyName("dateFrom")]
        public string DateFrom { get; set; } = string.Empty;

        [JsonPropertyName("dateTo")]
        public string DateTo { get; set; } = string.Empty;

        [JsonPropertyName("printTo")]
        public string PrintTo { get; set; } = "screen";

        [JsonIgnore]
        public DateTime StartDate { get; set; }

        [JsonIgnore]
        public DateTime EndDate { get; set; }

        [JsonIgnore]
        public string CompanyName { get; set; } = string.Empty;

        [JsonIgnore]
        public string PreparedBy { get; set; } = string.Empty;
    }

    internal static class SalesByItemReport
    {
        private static readonly string[] TotalFields =
        {
            "Quantity", "cost_price", "total_cost",
            "ExclusiveTotal", "gp_amnt"
        };

        public static XtraReport Create(DataTable data, SalesByItemCriteria criteria)
        {
            const float pageWidth = 1030f;

            var report = new XtraReport
            {
                DataSource = data,
                DataMember = data.TableName,
                PaperKind = PaperKind.A4,
                Landscape = true,
                Margins = new Margins(28, 28, 25, 25),
                Font = new Font("Arial", 8f),
                DisplayName = "Sales By Item"
            };

            var reportHeader = new ReportHeaderBand { HeightF = 76f };
            var pageHeader = new PageHeaderBand { HeightF = 32f };
            var storeHeader = new GroupHeaderBand
            {
                Level = 2,
                HeightF = 24f,
                RepeatEveryPage = true,
                KeepTogether = true
            };
            storeHeader.GroupFields.Add(new GroupField("store", XRColumnSortOrder.Ascending));

            var categoryHeader = new GroupHeaderBand
            {
                Level = 1,
                HeightF = 25f,
                KeepTogether = true
            };
            categoryHeader.GroupFields.Add(new GroupField("category", XRColumnSortOrder.Ascending));

            var itemHeader = new GroupHeaderBand
            {
                Level = 0,
                HeightF = 25f,
                KeepTogether = true
            };
            itemHeader.GroupFields.Add(new GroupField("item_code", XRColumnSortOrder.Ascending));

            var detail = new DetailBand { HeightF = 19f, KeepTogether = true };
            var itemFooter = new GroupFooterBand { Level = 0, HeightF = 22f, KeepTogether = true };
            var categoryFooter = new GroupFooterBand { Level = 1, HeightF = 22f, KeepTogether = true };
            var storeFooter = new GroupFooterBand { Level = 2, HeightF = 22f, KeepTogether = true };
            var reportFooter = new ReportFooterBand { HeightF = 24f };
            var pageFooter = new PageFooterBand { HeightF = 18f };

            string currentStore = string.Empty;
            string currentCategory = string.Empty;
            string currentItem = string.Empty;

            // Capture group keys from the actual detail row being printed.
            // GroupHeader.BeforePrint can run before DevExpress has advanced its
            // current data row, which caused intermittent zero subtotals.
            detail.BeforePrint += (s, e) =>
            {
                currentStore = GetCurrentValue(report, "store");
                currentCategory = GetCurrentValue(report, "category");
                currentItem = GetCurrentValue(report, "item_code");
            };

            report.Bands.AddRange(new Band[]
            {
                reportHeader, pageHeader,
                storeHeader, categoryHeader, itemHeader,
                detail, itemFooter, categoryFooter, storeFooter,
                reportFooter, pageFooter
            });

            AddLabel(reportHeader, "SALES BY INVENTORY CATEGORY DETAILS", 0, 0, pageWidth, 25,
                15, true, TextAlignment.MiddleLeft);
            AddLabel(reportHeader,
                $"FROM {criteria.StartDate:yyyy-MM-dd} TO {criteria.EndDate:yyyy-MM-dd}",
                0, 27, pageWidth, 18, 11, false, TextAlignment.MiddleLeft);
            AddLabel(reportHeader, $"Company: {criteria.CompanyName}", 0, 47, pageWidth, 14,
                8, false, TextAlignment.MiddleLeft);
            AddLabel(reportHeader, $"Prepared by: {criteria.PreparedBy}", 0, 61, pageWidth, 14,
                8, false, TextAlignment.MiddleLeft);

            float[] widths = { 115f, 95f, 150f, 75f, 105f, 110f, 130f, 130f, 75f };
            string[] headers =
            {
                "Doc no.", "Date", "Customer", "Qty", "Unit Cost",
                "Total Cost", "Total Selling (Exclusive)", "G.P. Amount", "G.P. %"
            };
            AddTable(pageHeader, headers, widths, null, true);

            string[] detailFields =
            {
                "doc_number", "sale_date", "customer", "Quantity", "cost_price",
                "total_cost", "ExclusiveTotal", "gp_amnt", "gp_per"
            };
            AddTable(detail, detailFields, widths, detailFields, false);

            var storeLabel = AddLabel(storeHeader, "", 0, 0, pageWidth, 22, 10, true,
                TextAlignment.MiddleLeft);
            storeLabel.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text",
                "'STORE: ' + ToStr([store]) + ' - ' + ToStr([StoreDesc])"));
            storeLabel.Borders = BorderSide.Bottom;
            storeLabel.BorderWidth = 2f;

            var categoryLabel = AddLabel(categoryHeader, "", 0, 0, pageWidth, 23, 9.5f, true,
                TextAlignment.MiddleLeft);
            categoryLabel.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text",
                "'CATEGORY: ' + [category]"));
            categoryLabel.Borders = BorderSide.Bottom;
            categoryLabel.BorderWidth = 2f;

            var itemLabel = AddLabel(itemHeader, "", 0, 0, pageWidth, 23, 9, true,
                TextAlignment.MiddleLeft);
            itemLabel.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text",
                "'Item : ' + [item_code] + ' - ' + [Description]"));
            itemLabel.Borders = BorderSide.Bottom;
            itemLabel.BorderWidth = 1.5f;

            AddSubtotalBand(itemFooter, "Total for Item: " + string.Empty, widths, pageWidth);
            AddSubtotalBand(categoryFooter, "Total for Category: " + string.Empty, widths, pageWidth);
            AddSubtotalBand(storeFooter, "TOTAL FOR STORE:", widths, pageWidth);
            AddSubtotalBand(reportFooter, "GRAND TOTAL:", widths, pageWidth);

            SetSubtotalHandler(itemFooter, data, widths, pageWidth,
                row => Eq(row, "store", currentStore) &&
                       Eq(row, "category", currentCategory) &&
                       Eq(row, "item_code", currentItem),
                "Total for Item: ", "item_code", "Description");

            SetSubtotalHandler(categoryFooter, data, widths, pageWidth,
                row => Eq(row, "store", currentStore) &&
                       Eq(row, "category", currentCategory),
                "Total for Category: ", "category", null);

            SetSubtotalHandler(storeFooter, data, widths, pageWidth,
                row => Eq(row, "store", currentStore),
                "TOTAL FOR STORE:", null, null);

            SetSubtotalHandler(reportFooter, data, widths, pageWidth,
                row => true, "GRAND TOTAL:", null, null);

            AddPageFooter(pageFooter, pageWidth);
            return report;
        }

        private static string GetCurrentValue(XtraReport report, string field)
        {
            object value = report.GetCurrentColumnValue(field);
            return NormalizeKey(value == null || value == DBNull.Value
                ? string.Empty
                : Convert.ToString(value, CultureInfo.InvariantCulture));
        }

        private static string NormalizeKey(string? value) =>
            (value ?? string.Empty).Trim();

        private static bool Eq(DataRow row, string field, string value)
        {
            string rowValue = NormalizeKey(
                row[field] == DBNull.Value
                    ? string.Empty
                    : Convert.ToString(row[field], CultureInfo.InvariantCulture));

            return string.Equals(
                rowValue,
                NormalizeKey(value),
                StringComparison.OrdinalIgnoreCase);
        }

        private static decimal ToDecimalValue(object value)
        {
            if (value == null || value == DBNull.Value)
                return 0m;

            return Convert.ToDecimal(value, CultureInfo.InvariantCulture);
        }

        private static void SetSubtotalHandler(
            Band band,
            DataTable data,
            float[] widths,
            float pageWidth,
            Func<DataRow, bool> filter,
            string captionPrefix,
            string? captionField,
            string? secondaryField)
        {
            XRTable table = band.Controls.OfType<XRTable>().First();

            band.BeforePrint += (s, e) =>
            {
                // Snapshot matching rows once per subtotal event. This makes
                // each subtotal independent of DevExpress summary scopes.
                DataRow[] matchingRows = data.AsEnumerable()
                    .Where(filter)
                    .ToArray();

                string caption = captionPrefix;
                if (captionField != null && matchingRows.Length > 0)
                {
                    DataRow first = matchingRows[0];
                    caption += Convert.ToString(first[captionField],
                        CultureInfo.CurrentCulture);

                    if (secondaryField != null)
                    {
                        caption += " - " + Convert.ToString(first[secondaryField],
                            CultureInfo.CurrentCulture);
                    }
                }

                table.Rows[0].Cells[0].Text = caption;

                decimal quantity = 0m;
                decimal unitCost = 0m;
                decimal totalCost = 0m;
                decimal totalSelling = 0m;
                decimal gpAmount = 0m;

                foreach (DataRow row in matchingRows)
                {
                    quantity += ToDecimalValue(row["Quantity"]);
                    unitCost += ToDecimalValue(row["cost_price"]);
                    totalCost += ToDecimalValue(row["total_cost"]);
                    totalSelling += ToDecimalValue(row["ExclusiveTotal"]);
                    gpAmount += ToDecimalValue(row["gp_amnt"]);
                }

                // GP% is weighted: total GP / total exclusive selling.
                decimal gpPercent = totalSelling == 0m
                    ? 0m
                    : (gpAmount / totalSelling) * 100m;

                decimal[] values =
                {
                    quantity,
                    unitCost,
                    totalCost,
                    totalSelling,
                    gpAmount,
                    gpPercent
                };

                // The subtotal row has one caption cell spanning the first
                // three detail columns, followed by six numeric cells.
                for (int i = 0; i < values.Length; i++)
                {
                    table.Rows[0].Cells[i + 1].Text =
                        values[i].ToString("N2", CultureInfo.CurrentCulture);
                }
            };
        }

        private static void AddSubtotalBand(
            Band band, string caption, float[] widths, float pageWidth)
        {
            // Use exactly the same width as the header/detail tables.
            // Those tables use widths.Sum(); using pageWidth here makes the
            // subtotal columns drift horizontally from the detail columns.
            var table = new XRTable
            {
                BoundsF = new RectangleF(0, 0, widths.Sum(), 21),
                Borders = BorderSide.Top,
                BorderWidth = 1.5f,
                BorderColor = Color.Black,
                Font = new Font("Arial", 8f, FontStyle.Bold)
            };
            var row = new XRTableRow();
            row.Cells.Add(new XRTableCell
            {
                Text = caption,
                Weight = widths[0] + widths[1] + widths[2],
                Padding = new PaddingInfo(3, 3, 1, 1),
                TextAlignment = TextAlignment.MiddleLeft
            });
            for (int i = 3; i < widths.Length; i++)
                row.Cells.Add(new XRTableCell
                {
                    Weight = widths[i],
                    Padding = new PaddingInfo(3, 3, 1, 1),
                    TextAlignment = TextAlignment.MiddleRight
                });
            table.Rows.Add(row);
            band.Controls.Add(table);
        }

        private static void AddTable(
            Band band, string[] columns, float[] widths, string[]? fields, bool isHeader)
        {
            var table = new XRTable
            {
                BoundsF = new RectangleF(0, 0, widths.Sum(), isHeader ? 30 : 18),
                Font = new Font("Arial", isHeader ? 7.6f : 7.4f,
                    isHeader ? FontStyle.Bold : FontStyle.Regular),
                Borders = isHeader ? BorderSide.Bottom : BorderSide.None,
                BorderColor = Color.Black
            };
            var row = new XRTableRow();
            for (int i = 0; i < widths.Length; i++)
            {
                var cell = new XRTableCell
                {
                    Text = isHeader ? columns[i] : string.Empty,
                    Weight = widths[i],
                    Padding = new PaddingInfo(2, 2, 1, 1),
                    TextAlignment = i < 3 ? TextAlignment.MiddleLeft : TextAlignment.MiddleRight
                };
                if (!isHeader && fields != null)
                {
                    cell.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text",
                        $"[{fields[i]}]"));
                    if (i == 0)
                    {
                        // Click opens this document in a separate report tab.
                        // The hash is handled by reports.js and forwarded to the ERP workspace.
                        cell.ForeColor = Color.FromArgb(0, 92, 192);
                        cell.Font = new Font("Arial", 7.4f, FontStyle.Bold);
                        cell.NavigateUrl = string.Empty;
                        cell.ExpressionBindings.Add(new ExpressionBinding(
                            "BeforePrint",
                            "NavigateUrl",
                            "'#backoffice-invoice?doc=' + ToStr([doc_number]) + " +
                            "'&type=' + ToStr([doc_type]) + " +
                            "'&store=' + ToStr([store]) + " +
                            "'&date=' + FormatString('{0:yyyy-MM-dd}', [sale_date])"));
                    }
                    else if (i == 1)
                        cell.TextFormatString = "{0:yyyy-MM-dd}";
                    else if (i >= 3)
                        cell.TextFormatString = "{0:n2}";
                }
                row.Cells.Add(cell);
            }
            table.Rows.Add(row);
            band.Controls.Add(table);
        }

        private static XRLabel AddLabel(
            Band band, string text, float x, float y, float width, float height,
            float size, bool bold, TextAlignment alignment)
        {
            var label = new XRLabel
            {
                Text = text,
                BoundsF = new RectangleF(x, y, width, height),
                Font = new Font("Arial", size, bold ? FontStyle.Bold : FontStyle.Regular),
                TextAlignment = alignment,
                Padding = new PaddingInfo(3, 3, 1, 1),
                CanGrow = false
            };
            band.Controls.Add(label);
            return label;
        }

        private static void AddPageFooter(Band band, float width)
        {
            var label = AddLabel(band, "Sales By Item", 0, 0, width * 0.55f, 16,
                6.5f, false, TextAlignment.MiddleLeft);
            var page = AddLabel(band, "", width * 0.45f, 0, width * 0.55f, 16,
                6.5f, false, TextAlignment.MiddleRight);
            page.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text",
                "'Page ' + ToStr([Arguments.PageIndex] + 1)"));
        }
    }

    public sealed class SalesJournalCriteria
    {
        [JsonPropertyName("storeFrom")]
        public string StoreFrom { get; set; } = string.Empty;

        [JsonPropertyName("storeTo")]
        public string StoreTo { get; set; } = string.Empty;

        [JsonPropertyName("dateFrom")]
        public string DateFrom { get; set; } = string.Empty;

        [JsonPropertyName("dateTo")]
        public string DateTo { get; set; } = string.Empty;

        [JsonPropertyName("printTo")]
        public string PrintTo { get; set; } = "screen";

        [JsonIgnore]
        public DateTime StartDate { get; set; }

        [JsonIgnore]
        public DateTime EndDate { get; set; }
    }

    internal static class SalesJournalReport
    {
        public static XtraReport Create(
            DataTable data,
            SalesJournalCriteria criteria)
        {
            var report = new XtraReport
            {
                DataSource = data,
                DataMember = data.TableName,
                PaperKind = PaperKind.A4,
                Landscape = true,
                Margins = new Margins(28, 28, 25, 25),
                Font = new Font("Arial", 7.5f),
                DisplayName = "Sales Journal"
            };

            // A4 landscape report content width in report units.
            const float pageWidth = 1030f;

            var reportHeader = new ReportHeaderBand
            {
                HeightF = 78f
            };

            var pageHeader = new PageHeaderBand
            {
                HeightF = 34f
            };

            var detail = new DetailBand
            {
                HeightF = 18f,
                KeepTogether = true
            };

            // IMPORTANT:
            // Higher GroupHeaderBand.Level values are outer groups.
            // Store = Level 1 (outer), Customer = Level 0 (inner).
            var storeHeader = new GroupHeaderBand
            {
                HeightF = 22f,
                RepeatEveryPage = true,
                KeepTogether = true,
                Level = 1
            };

            storeHeader.GroupFields.Add(
                new GroupField("store_code", XRColumnSortOrder.Ascending));

            var customerHeader = new GroupHeaderBand
            {
                HeightF = 20f,
                KeepTogether = true,
                Level = 0
            };

            customerHeader.GroupFields.Add(
                new GroupField("customer", XRColumnSortOrder.Ascending));

            // Footer levels must match their corresponding group header levels.
            // Customer subtotal prints at the end of each customer.
            var customerFooter = new GroupFooterBand
            {
                HeightF = 22f,
                KeepTogether = true,
                Level = 0
            };

            // Store subtotal prints after all customers in that store.
            var storeFooter = new GroupFooterBand
            {
                HeightF = 22f,
                KeepTogether = true,
                Level = 1
            };

            var reportFooter = new ReportFooterBand
            {
                HeightF = 30f
            };

            var pageFooter = new PageFooterBand
            {
                HeightF = 18f
            };

            // Track the active group keys so subtotals can be calculated
            // directly from all matching detail rows. This avoids DevExpress
            // summary-scope issues with nested GroupFooterBand levels.
            string currentStoreCode = string.Empty;
            string currentCustomer = string.Empty;

            storeHeader.BeforePrint += (sender, e) =>
            {
                currentStoreCode = Convert.ToString(
                    report.GetCurrentColumnValue("store_code")) ?? string.Empty;
                currentCustomer = string.Empty;
            };

            customerHeader.BeforePrint += (sender, e) =>
            {
                currentCustomer = Convert.ToString(
                    report.GetCurrentColumnValue("customer")) ?? string.Empty;
            };

            report.Bands.AddRange(new Band[]
            {
                reportHeader,
                pageHeader,
                storeHeader,
                customerHeader,
                detail,
                customerFooter,
                storeFooter,
                reportFooter,
                pageFooter
            });

            AddLabel(
                reportHeader,
                "SALES JOURNAL",
                0, 0, pageWidth, 24,
                15, true,
                TextAlignment.MiddleCenter);

            AddLabel(
                reportHeader,
                $"Period: {criteria.StartDate:yyyy-MM-dd} to {criteria.EndDate:yyyy-MM-dd}",
                0, 30, pageWidth, 16,
                8, false,
                TextAlignment.MiddleLeft);

            AddLabel(
                reportHeader,
                $"Generated: {DateTime.Now:yyyy-MM-dd HH:mm}",
                0, 48, pageWidth, 14,
                7, false,
                TextAlignment.MiddleLeft);

            var columnWidths = new[]
            {
                90f, 330f, 95f, 100f, 75f, 85f, 125f, 130f
            };

            var columnHeaders = new[]
            {
                "Item Code",
                "Description",
                "Unit Cost",
                "Unit Selling",
                "Qty",
                "Tax",
                "Exclusive",
                "Inclusive"
            };

            AddTable(
                pageHeader,
                columnHeaders,
                columnWidths,
                isHeader: true,
                fields: null);

            var detailFields = new[]
            {
                "item_code",
                "description",
                "cost_price",
                "incl_price",
                "quantity",
                "tax",
                "exclusive_total",
                "incl_line_total"
            };

            AddTable(
                detail,
                detailFields,
                columnWidths,
                isHeader: false,
                fields: detailFields);

            // Store heading - outer group.
            var storeLabel = AddLabel(
                storeHeader,
                string.Empty,
                0, 0, pageWidth, 21,
                9, true,
                TextAlignment.MiddleLeft);

            storeLabel.ExpressionBindings.Add(
                new ExpressionBinding("BeforePrint", "Text", "[store]"));

            storeLabel.BackColor = Color.FromArgb(232, 237, 243);

            // Customer heading - inner group.
            var customerLabel = AddLabel(
                customerHeader,
                string.Empty,
                12, 0, pageWidth - 12, 19,
                8, true,
                TextAlignment.MiddleLeft);

            customerLabel.ExpressionBindings.Add(
                new ExpressionBinding("BeforePrint", "Text", "[customer]"));

            // Customer subtotal: sum every detail row for this store/customer.
            XRTable customerSummary = AddSummaryRow(
                customerFooter,
                "Total Stock Movement for Customer:",
                columnWidths,
                pageWidth);

            customerFooter.BeforePrint += (sender, e) =>
            {
                SetSummaryValues(
                    customerSummary,
                    data,
                    row => string.Equals(
                        Convert.ToString(row["store_code"]),
                        currentStoreCode,
                        StringComparison.Ordinal) &&
                    string.Equals(
                        Convert.ToString(row["customer"]),
                        currentCustomer,
                        StringComparison.Ordinal));
            };

            // Store subtotal: sum every detail row for all customers in this store.
            XRTable storeSummary = AddSummaryRow(
                storeFooter,
                "TOTAL FOR STORE:",
                columnWidths,
                pageWidth);

            storeFooter.BeforePrint += (sender, e) =>
            {
                SetSummaryValues(
                    storeSummary,
                    data,
                    row => string.Equals(
                        Convert.ToString(row["store_code"]),
                        currentStoreCode,
                        StringComparison.Ordinal));
            };

            // Grand total: sum every detail row in the selected report.
            XRTable grandSummary = AddSummaryRow(
                reportFooter,
                "GRAND TOTAL:",
                columnWidths,
                pageWidth);

            reportFooter.BeforePrint += (sender, e) =>
            {
                SetSummaryValues(grandSummary, data, row => true);
            };

            AddPageFooter(pageFooter, pageWidth);

            return report;
        }

        private static XRLabel AddLabel(
            Band band,
            string text,
            float x,
            float y,
            float width,
            float height,
            float size,
            bool bold,
            TextAlignment alignment)
        {
            var label = new XRLabel
            {
                Text = text,
                BoundsF = new RectangleF(x, y, width, height),
                Font = new Font(
                    "Arial",
                    size,
                    bold ? FontStyle.Bold : FontStyle.Regular),
                TextAlignment = alignment,
                Padding = new PaddingInfo(3, 3, 1, 1),
                CanGrow = false
            };

            band.Controls.Add(label);
            return label;
        }

        private static void AddTable(
            Band band,
            string[] columns,
            float[] widths,
            bool isHeader,
            string[]? fields)
        {
            var table = new XRTable
            {
                BoundsF = new RectangleF(
                    0,
                    0,
                    widths.Sum(),
                    isHeader ? 32 : 18),
                Borders = BorderSide.Bottom,
                BorderColor = Color.FromArgb(170, 170, 170),
                Font = new Font(
                    "Arial",
                    isHeader ? 7.2f : 7.1f,
                    isHeader ? FontStyle.Bold : FontStyle.Regular)
            };

            var row = new XRTableRow();

            for (int i = 0; i < columns.Length; i++)
            {
                var cell = new XRTableCell
                {
                    Text = isHeader ? columns[i] : string.Empty,
                    Weight = widths[i],
                    Padding = new PaddingInfo(3, 3, 1, 1),
                    TextAlignment = i >= 2
                        ? TextAlignment.MiddleRight
                        : TextAlignment.MiddleLeft,
                    Borders = isHeader
                        ? BorderSide.Bottom
                        : BorderSide.None
                };

                if (!isHeader && fields != null && i < fields.Length)
                {
                    cell.ExpressionBindings.Add(
                        new ExpressionBinding(
                            "BeforePrint",
                            "Text",
                            $"[{fields[i]}]"));

                    if (i >= 2)
                    {
                        cell.TextFormatString = "{0:n2}";
                    }
                }

                row.Cells.Add(cell);
            }

            table.Rows.Add(row);
            band.Controls.Add(table);
        }

        private static XRTable AddSummaryRow(
            Band band,
            string caption,
            float[] widths,
            float pageWidth)
        {
            var table = new XRTable
            {
                BoundsF = new RectangleF(0, 0, pageWidth, 21),
                Borders = BorderSide.Top,
                BorderColor = Color.FromArgb(120, 120, 120),
                Font = new Font("Arial", 7.2f, FontStyle.Bold)
            };

            var row = new XRTableRow();

            var captionCell = new XRTableCell
            {
                Text = caption,
                Weight = widths[0] + widths[1],
                Padding = new PaddingInfo(3, 3, 1, 1),
                TextAlignment = TextAlignment.MiddleLeft
            };

            row.Cells.Add(captionCell);

            // These cells are populated in the corresponding band's BeforePrint
            // event using a direct sum over the source DataTable.
            for (int i = 0; i < 6; i++)
            {
                row.Cells.Add(new XRTableCell
                {
                    Weight = widths[i + 2],
                    Padding = new PaddingInfo(3, 3, 1, 1),
                    TextAlignment = TextAlignment.MiddleRight,
                    TextFormatString = "{0:n2}"
                });
            }

            table.Rows.Add(row);
            band.Controls.Add(table);

            return table;
        }

        private static void SetSummaryValues(
            XRTable table,
            DataTable source,
            Func<DataRow, bool> filter)
        {
            string[] fields =
            {
                "cost_price",
                "incl_price",
                "quantity",
                "tax",
                "exclusive_total",
                "incl_line_total"
            };

            decimal[] totals = new decimal[fields.Length];

            foreach (DataRow row in source.Rows)
            {
                if (!filter(row))
                    continue;

                for (int i = 0; i < fields.Length; i++)
                {
                    object value = row[fields[i]];

                    if (value != DBNull.Value && value != null)
                    {
                        totals[i] += Convert.ToDecimal(
                            value,
                            CultureInfo.InvariantCulture);
                    }
                }
            }

            XRTableRow summaryRow = table.Rows[0];

            for (int i = 0; i < totals.Length; i++)
            {
                summaryRow.Cells[i + 1].Text = totals[i].ToString(
                    "N2",
                    CultureInfo.CurrentCulture);
            }
        }

        private static void AddPageFooter(
            Band band,
            float width)
        {
            AddLabel(
                band,
                "Sales Journal",
                0, 0, width * 0.55f, 16,
                6.5f, false,
                TextAlignment.MiddleLeft);

            var rightLabel = AddLabel(
                band,
                string.Empty,
                width * 0.45f, 0, width * 0.55f, 16,
                6.5f, false,
                TextAlignment.MiddleRight);

            rightLabel.ExpressionBindings.Add(
                new ExpressionBinding(
                    "BeforePrint",
                    "Text",
                    "'Page ' + ToStr([Arguments.PageIndex] + 1) + ' - END OF REPORT'"));
        }
    }
}
