using LegendSystems.API.Authentication;
using System;
using System.Data;
using System.Drawing;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.IO;
using DevExpress.XtraReports.Services;
using DevExpress.XtraReports.UI;
using MySqlConnector;
using LegendSystems.API.Reports.InvoiceReports;

namespace LegendSystems.API.Reports
{
    /// <summary>
    /// Dedicated provider for printing customer sales documents:
    /// Tax Invoices, Credit Notes, Quotations and Sales Orders.
    /// </summary>
    public sealed class PrintingDocuments : IReportProvider
    {
        private readonly IConfiguration _configuration;
        private readonly IHttpContextAccessor _httpContextAccessor;

        public PrintingDocuments(IConfiguration configuration, IHttpContextAccessor httpContextAccessor)
        {
            _configuration = configuration;
            _httpContextAccessor = httpContextAccessor;
        }

        public XtraReport? GetReport(string id, ReportProviderContext context)
        {
            if (!TryReadInvoiceDocumentsRequest(id, out var criteria))
                return null;

            var scope = RequireScope();
            if (!Allowed(scope, "ERPReports") || !Allowed(scope, "ERPReportsCustomers"))
                throw new UnauthorizedAccessException("Customer Documents report access denied.");

            using var connection = OpenCompanyConnection();
            var data = LoadInvoiceDocuments(connection, criteria, scope);
            return InvoiceReportLayout.Create(data, criteria.DocType);
        }

        /// <summary>
        /// Exports exactly one saved sales document using the same DevExpress layout
        /// used by the Customer Documents report.
        /// </summary>
        public byte[] ExportSingleDocumentPdf(string documentNumber, int docType, string storeCode) =>
            ExportDocumentPdf(documentNumber, docType, storeCode, null, false);

        internal byte[] ExportPosDocumentPdf(string documentNumber, int docType, string storeCode, string till, bool reprint) =>
            ExportDocumentPdf(documentNumber, docType, storeCode, till, reprint);

        private byte[] ExportDocumentPdf(string documentNumber, int docType, string storeCode, string? posTill, bool reprint)
        {
            documentNumber = (documentNumber ?? string.Empty).Trim();
            storeCode = (storeCode ?? string.Empty).Trim();

            if (string.IsNullOrWhiteSpace(documentNumber))
                throw new InvalidOperationException("A document number is required.");
            if (!System.Text.RegularExpressions.Regex.IsMatch(storeCode, @"^[A-Za-z0-9_-]{3}$"))
                throw new InvalidOperationException("A valid 3-character store code is required.");
            if (docType is < 1 or > 4)
                throw new InvalidOperationException("Unsupported sales document type.");

            var criteria = new InvoiceDocumentsCriteria
            {
                DocType = docType,
                StoreFrom = storeCode,
                StoreTo = storeCode,
                CustomerFrom = string.Empty,
                CustomerTo = "ZZZZZZZZZZZZZZZZZZZZ",
                DocumentFrom = documentNumber,
                DocumentTo = documentNumber,
                StartDate = new DateTime(1900, 1, 1),
                // Keep one day below MySQL's maximum DATE value because the shared
                // report query uses DATE_ADD(@EndDate, INTERVAL 1 DAY).
                // Adding a day to 9999-12-31 returns NULL in MySQL and filters
                // every row out of the single-document print query.
                EndDate = new DateTime(9998, 12, 31)
            };

            var scope = RequireScope();
            if (!CompanyAssignedStores.Allows(scope, storeCode) ||
                (posTill is null ? !CanPrint(scope, docType) : !CanPrintPos(scope, docType, reprint)))
                throw new UnauthorizedAccessException("Document access denied.");
            if (posTill is not null)
            {
                criteria.PosTill = posTill;
                criteria.PosUser = reprint ? null : scope.Username;
            }
            if (documentNumber.Length > 60)
                throw new InvalidOperationException("Invalid document number.");
            using var connection = OpenCompanyConnection();
            var data = LoadInvoiceDocuments(connection, criteria, scope);
            if (data.Rows.Count == 0)
                throw new InvalidOperationException(
                    $"Document {documentNumber} was found, but no printable sales lines were returned. " +
                    "Check that tblsaleslines contains rows for this document and that the customer/store records exist.");

            using var report = InvoiceReportLayout.Create(data, criteria.DocType);
            report.CreateDocument();

            using var output = new MemoryStream();
            report.ExportToPdf(output);
            if (output.Length == 0)
                throw new InvalidOperationException("DevExpress generated an empty PDF for this document.");

            return output.ToArray();
        }

        private CompanyScope RequireScope() =>
            _httpContextAccessor.HttpContext is HttpContext context &&
            CompanyAssignedStores.Resolve(context) is CompanyScope scope
                ? scope : throw new UnauthorizedAccessException("A central company session is required.");

        private MySqlConnection OpenCompanyConnection()
        {
            var context = _httpContextAccessor.HttpContext
                ?? throw new UnauthorizedAccessException("A central company session is required.");
            return CompanyOperationalConnection.OpenAsync(context,
                () => throw new InvalidOperationException("A central company session is required."),
                context.RequestAborted).GetAwaiter().GetResult();
        }

        private static bool Allowed(CompanyScope scope, string permission) =>
            scope.Permissions.TryGetValue(permission, out var value) && value == 1;

        private static bool CanPrintPos(CompanyScope scope, int type, bool reprint) => type switch
        {
            1 => reprint ? Allowed(scope, "POSReprintInvoice") || Allowed(scope, "POSReprintDocument") || Allowed(scope, "POSCopyInvoice")
                         : Allowed(scope, "POSCashSales") || Allowed(scope, "POSCardSales") || Allowed(scope, "POSAccountSales"),
            2 => Allowed(scope, "POSCreditNote") && (!reprint || Allowed(scope, "POSReprintDocument")),
            _ => false
        };

        internal static bool CanPrint(CompanyScope scope, int type) => type switch
        {
            1 => Allowed(scope, "ERPTaxinvoice") || Allowed(scope, "ERPCopyInvoice") ||
                 Allowed(scope, "POSReprintInvoice") || Allowed(scope, "POSReprintDocument"),
            2 => Allowed(scope, "ERPCreditNote") || Allowed(scope, "POSCreditNote"),
            3 => Allowed(scope, "ERPQuotation"),
            4 => Allowed(scope, "ERPSalesOrder"),
            _ => false
        };

        private static bool TryReadInvoiceDocumentsRequest(string id, out InvoiceDocumentsCriteria criteria)
        {
            criteria = new InvoiceDocumentsCriteria();
            const string prefix = "InvoiceDocumentsReport~";

            if (string.IsNullOrWhiteSpace(id) || !id.StartsWith(prefix, StringComparison.Ordinal))
                return false;

            var token = id.Substring(prefix.Length);
            if (token.Length < 4 || token.Length > 20000)
                throw new InvalidOperationException("The Customer Documents filter request is invalid.");

            try
            {
                var padded = token.Replace('-', '+').Replace('_', '/');
                padded += new string('=', (4 - padded.Length % 4) % 4);
                var json = Encoding.UTF8.GetString(Convert.FromBase64String(padded));
                criteria = JsonSerializer.Deserialize<InvoiceDocumentsCriteria>(
                    json,
                    new JsonSerializerOptions
                    {
                        PropertyNameCaseInsensitive = true,
                        NumberHandling = JsonNumberHandling.AllowReadingFromString
                    })
                    ?? throw new InvalidOperationException("Customer Documents filters are missing.");
            }
            catch (FormatException)
            {
                throw new InvalidOperationException("The Customer Documents filter request could not be decoded.");
            }
            catch (JsonException)
            {
                throw new InvalidOperationException("The Customer Documents filters are malformed.");
            }

            if ((criteria.DocType is < 1 or > 4) && criteria.DocType != 7)
                throw new InvalidOperationException("Select a supported sales document type.");

            if (!System.Text.RegularExpressions.Regex.IsMatch(criteria.StoreFrom ?? "", @"^[A-Za-z0-9_-]{1,20}$") ||
                !System.Text.RegularExpressions.Regex.IsMatch(criteria.StoreTo ?? "", @"^[A-Za-z0-9_-]{1,20}$"))
                throw new InvalidOperationException("Select a valid starting and ending store.");

            if (criteria.StartDate == default || criteria.EndDate == default ||
                criteria.EndDate.Date < criteria.StartDate.Date)
                throw new InvalidOperationException("A valid document date range is required.");

            criteria.CustomerFrom = string.IsNullOrWhiteSpace(criteria.CustomerFrom) ? "" : criteria.CustomerFrom.Trim();
            criteria.CustomerTo = string.IsNullOrWhiteSpace(criteria.CustomerTo) ? "ZZZZZZZZZZ" : criteria.CustomerTo.Trim();
            criteria.DocumentFrom = string.IsNullOrWhiteSpace(criteria.DocumentFrom) ? "" : criteria.DocumentFrom.Trim();
            criteria.DocumentTo = string.IsNullOrWhiteSpace(criteria.DocumentTo) ? "ZZZZZZZZZZ" : criteria.DocumentTo.Trim();

            if (criteria.CustomerFrom.Length > 50 || criteria.CustomerTo.Length > 50 ||
                criteria.DocumentFrom.Length > 60 || criteria.DocumentTo.Length > 60)
                throw new InvalidOperationException("A customer or document number filter is too long.");

            if (string.Compare(criteria.CustomerFrom, criteria.CustomerTo, StringComparison.OrdinalIgnoreCase) > 0)
                throw new InvalidOperationException("The starting customer cannot be greater than the ending customer.");

            if (string.Compare(criteria.DocumentFrom, criteria.DocumentTo, StringComparison.OrdinalIgnoreCase) > 0)
                throw new InvalidOperationException("The starting document number cannot be greater than the ending document number.");

            return true;
        }

        private static DataTable LoadInvoiceDocuments(
            MySqlConnection connection,
            InvoiceDocumentsCriteria criteria,
            CompanyScope scope)
        {
            // This uses the user's supplied tblsalesheader/tblsaleslines query as its source.
            // The selected DocType narrows the report to exactly one document class:
            // 1 = Tax Invoice, 2 = Credit Note, 3 = Quotation, 4 = Sales Order.
            string sql = $@"
SELECT
    h.count_num AS CountNumber,
    h.currency_code AS CurrencyCode,
    h.exchange_rate AS ExchangeRate,
    CASE
        WHEN h.doc_type = 1 THEN 'Invoice by: '
        WHEN h.doc_type = 2 THEN 'Credit by: '
        WHEN h.doc_type = 3 THEN 'Quote by: '
        WHEN h.doc_type = 4 THEN 'Order by: '
    END AS DocumentByCaption,
    CASE
        WHEN h.doc_type = 1 THEN 'Invoice Date: '
        WHEN h.doc_type = 2 THEN 'Credit Date: '
        WHEN h.doc_type = 3 THEN 'Quote Date: '
        WHEN h.doc_type = 4 THEN 'Order Date: '
    END AS DocumentDateCaption,
    h.doc_number AS DocumentNumber,
    h.till_num AS TillNumber,
    h.user_id AS UserId,
    h.weight_total AS WeightTotal,
    h.shift_num AS ShiftNumber,
    h.doc_type AS DocumentType,
    h.doc_desc AS DocumentDescription,
    CASE
        WHEN h.doc_type = 1 THEN 'TAX INVOICE'
        WHEN h.doc_type = 2 THEN 'CREDIT NOTE'
        WHEN h.doc_type = 3 THEN 'QUOTATION'
        WHEN h.doc_type = 4 THEN 'SALES ORDER'
    END AS DocumentTitle,
    h.sale_date AS SaleDate,
    h.sale_time AS SaleTime,
    ROUND(h.total_incl, 2) AS TotalInclusive,
    ROUND(-h.discount, 2) AS Discount,
    COALESCE(h.disc_per, 0) AS DiscountPercent,
    COALESCE(c.Creditlimit, 0) AS CustomerCreditLimit,
    COALESCE(c.balance, 0) AS CustomerCurrentBalance,
    (COALESCE(c.Creditlimit, 0) - COALESCE(c.balance, 0)) AS CreditLeft,
    COALESCE(c.VatNumber, c.TaxRef, h.customer_VAT_reg, '') AS CustomerVatNumber,
    COALESCE(c.Tel, '') AS CustomerTelephone,
    COALESCE(c.Cellphone, '') AS CustomerMobile,
    COALESCE(c.Email, '') AS CustomerEmail,
    ROUND(h.total_tax, 2) AS TotalTax,
    ROUND(h.total_incl - h.total_tax, 2) AS TotalExclusive,
    ROUND(h.change_amnt, 2) AS ChangeAmount,
    h.customer AS CustomerCode,
    c.Description AS CustomerName,
    h.sales_code AS SalesCode,
    ROUND(h.total_tender, 2) AS TotalTender,
    ROUND(h.cash, 2) AS CashAmount,
    ROUND(h.credit_card, 2) AS CreditCardAmount,
    ROUND(h.debit_card, 2) AS DebitCardAmount,
    ROUND(h.cheque, 2) AS ChequeAmount,
    ROUND(h.voucher, 2) AS VoucherAmount,
    ROUND(h.account, 2) AS AccountAmount,
    ROUND(h.snap_scan, 2) AS SnapScanAmount,
    ROUND(h.zapper, 2) AS ZapperAmount,
    ROUND(h.extra, 2) AS ExtraAmount,
    ROUND(h.offline_card, 2) AS OfflineCardAmount,
    ROUND(h.fnb_qr, 2) AS FnbQrAmount,
    h.CC_detail AS CreditCardDetails,
    h.DC_detail AS DebitCardDetails,
    h.CQ_detail AS ChequeDetails,
    h.store AS StoreCode,
    CASE
        WHEN COALESCE(h.delivery_1, '') = ''
        THEN CONCAT_WS(' ', c.PhysicalAddress1, c.PhysicalAddress2, c.PhysicalAddress3,
                            c.PhysicalAddress4, c.PhysicalAddress5, c.PhysicalAddress6,
                            c.PhysicalAddress7, c.PhysicalAddress8)
        ELSE CONCAT_WS(' ', h.delivery_1, h.delivery_2, h.delivery_3, h.delivery_4, h.delivery_5)
    END AS CustomerAddress,
    h.delivery_1 AS DeliveryAddress1,
    h.delivery_2 AS DeliveryAddress2,
    h.delivery_3 AS DeliveryAddress3,
    h.delivery_4 AS DeliveryAddress4,
    h.delivery_5 AS DeliveryAddress5,
    h.contact_name AS ContactName,
    h.customer_VAT_reg AS CustomerVatRegistration,
    h.delivery_date AS DeliveryDate,
    h.total_cost AS TotalCost,
    h.supplier_num AS SupplierNumber,
    h.reference_1 AS Reference1,
    h.reference_2 AS Reference2,
    h.deliveryTel AS DeliveryTelephone,
    h.disc_per AS DiscountPercent,
    h.excl_invoice AS ExclusiveInvoice,
    ROW_NUMBER() OVER (PARTITION BY h.doc_number ORDER BY l.item_code, l.description) AS LineNumber,
    l.item_code AS ItemCode,
    l.description AS ItemDescription,
    l.serialNumber AS SerialNumber,
    l.unit AS Unit,
    l.quantity AS Quantity,
    ROUND(l.excl_price, 2) AS ExclusivePrice,
    ROUND(l.incl_price, 2) AS InclusivePrice,
    ROUND(l.tax, 2) AS LineTax,
    l.tax_per AS TaxPercent,
    ROUND(l.incl_line_total, 2) AS InclusiveLineTotal,
    ROUND(l.incl_line_total / NULLIF((l.tax_per + 100) / 100, 0), 2) AS ExclusiveLineTotal,
    l.deposit AS Deposit,
    l.total_incl_disc AS TotalInclusiveDiscount,
    l.deliver AS Deliver,
    l.cost_price AS CostPrice,
    (l.quantity * l.net_mass) AS NetMass,
    m.Description AS SalesmanName,
    r.InvoiceMsg1 AS InvoiceMessage1,
    r.InvoiceMsg2 AS InvoiceMessage2,
    r.InvoiceMsg3 AS InvoiceMessage3,
    p.description AS CompanyName,
    p.address_1 AS CompanyAddress1,
    p.address_2 AS CompanyAddress2,
    p.address_3 AS CompanyAddress3,
    p.address_4 AS CompanyAddress4,
    p.address_5 AS CompanyAddress5,
    p.Info1 AS CompanyInfo1,
    p.Info2 AS CompanyInfo2,
    p.Info3 AS CompanyInfo3,
    p.Info4 AS CompanyInfo4,
    p.Info5 AS CompanyInfo5,
    p.BankDetails AS BankDetails,
    r.com_logo AS CompanyLogo,
    p.Message1 AS CompanyMessage1,
    p.Message2 AS CompanyMessage2,
    p.Message3 AS CompanyMessage3,
    COALESCE(cy.Symbol, '') AS CurrencySymbol,
    CONCAT('*', h.doc_number, '*') AS BarcodeText,
    COALESCE(h.Reprinted_By, '') AS ReprintedBy,
    v.description AS ReprintedByName,
    h.smart_invoice AS SmartInvoice,
    h.smart_invoice_number AS SmartInvoiceNumber,
    h.sdcId AS SdcId,
    h.rcptSign AS ReceiptSignature,
    h.mrcNo AS MrcNumber,
    h.vsdcRcptPbctDate AS VsdcReceiptPublicDate,
    h.zraqrcodelink AS ZraqQrCodeLink
FROM tblsalesheader h
INNER JOIN tblsaleslines l
    ON h.doc_number = l.doc_number AND h.store = l.store AND h.doc_type = l.doc_type AND COALESCE(h.customer, '') = COALESCE(l.customer, '')
LEFT JOIN tblcustomers c
    ON h.customer = c.Code AND h.store = c.store
LEFT JOIN tblsalesman m
    ON h.sales_code = m.Code
LEFT JOIN tblmultistore p
    ON h.store = p.code
LEFT JOIN tblmulticurrency cy
    ON h.currency_code = cy.Code
LEFT JOIN tblusers v
    ON h.user_id = v.username
LEFT JOIN tblparameters r
    ON 1 = 1
WHERE h.doc_type = @DocType
  AND h.store >= @StoreFrom
  AND h.store <= @StoreTo
  AND h.customer >= @CustomerFrom
  AND h.customer <= @CustomerTo
  AND h.doc_number >= @DocumentFrom
  AND h.doc_number <= @DocumentTo
  AND h.sale_date >= @StartDate
  AND h.sale_date < DATE_ADD(@EndDate, INTERVAL 1 DAY)
{CompanyAssignedStores.Filter(scope, "h.store")}
{(criteria.PosTill is null ? "" : " AND h.till_num = @PosTill")}
{(criteria.PosUser is null ? "" : " AND h.user_id = @PosUser AND TIMESTAMP(h.sale_date, h.sale_time) BETWEEN DATE_SUB(NOW(), INTERVAL 5 MINUTE) AND DATE_ADD(NOW(), INTERVAL 1 MINUTE)")}
ORDER BY h.doc_number, l.item_code, l.description;";

            var table = new DataTable("InvoiceDocuments");
            using (var command = new MySqlCommand(sql, connection))
            using (var adapter = new MySqlDataAdapter(command))
            {
                command.Parameters.Add("@DocType", MySqlDbType.Int32).Value = criteria.DocType;
                command.Parameters.Add("@StoreFrom", MySqlDbType.VarChar, 20).Value = criteria.StoreFrom!;
                command.Parameters.Add("@StoreTo", MySqlDbType.VarChar, 20).Value = criteria.StoreTo!;
                command.Parameters.Add("@CustomerFrom", MySqlDbType.VarChar, 50).Value = criteria.CustomerFrom!;
                command.Parameters.Add("@CustomerTo", MySqlDbType.VarChar, 50).Value = criteria.CustomerTo!;
                command.Parameters.Add("@DocumentFrom", MySqlDbType.VarChar, 60).Value = criteria.DocumentFrom!;
                command.Parameters.Add("@DocumentTo", MySqlDbType.VarChar, 60).Value = criteria.DocumentTo!;
                command.Parameters.Add("@StartDate", MySqlDbType.Date).Value = criteria.StartDate.Date;
                command.Parameters.Add("@EndDate", MySqlDbType.Date).Value = criteria.EndDate.Date;

                if (criteria.PosTill is not null) command.Parameters.AddWithValue("@PosTill", criteria.PosTill);
                if (criteria.PosUser is not null) command.Parameters.AddWithValue("@PosUser", criteria.PosUser);
                CompanyAssignedStores.Bind(command, scope);
                adapter.Fill(table);
            }

            return table;
        }

        private sealed class InvoiceDocumentsCriteria
        {
            public string? PosTill { get; set; }
            public string? PosUser { get; set; }
            public int DocType { get; set; }
            public string? StoreFrom { get; set; }
            public string? StoreTo { get; set; }
            public string? CustomerFrom { get; set; }
            public string? CustomerTo { get; set; }
            public string? DocumentFrom { get; set; }
            public string? DocumentTo { get; set; }
            public DateTime StartDate { get; set; }
            public DateTime EndDate { get; set; }
            public bool ReprintDeliveryNote { get; set; }
            public string? PrintTo { get; set; }
        }
    }
}