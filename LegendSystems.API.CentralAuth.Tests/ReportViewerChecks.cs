using System.Data;
using System.Reflection;
using System.Security.Claims;
using LegendSystems.API.Authentication;
using LegendSystems.API.Controllers;
using LegendSystems.API.Reports;
using LegendSystems.API.ReportsFiles.Layouts;
using DevExpress.XtraReports.UI;
using DevExpress.AspNetCore;
using DevExpress.AspNetCore.Reporting;
using DevExpress.XtraReports.Services;
using DevExpress.XtraReports.Web.WebDocumentViewer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.Caching.Memory;

internal static class ReportViewerChecks
{
    internal static async Task CheckSupplierDataAsync(HttpContext context, CompanyScope scope, Action<bool, string> check)
    {
        var filters = JsonSerializer.SerializeToUtf8Bytes(new
        {
            storeFrom = "001", storeTo = "001", supplierFrom = "SUP-001", supplierTo = "SUP-001",
            dateFrom = "2026-01-01", dateTo = "2026-01-31"
        });
        var id = SupplierInvoiceDocuments.Prefix + Convert.ToBase64String(filters).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        context.Items[OperationalCompanySessions.ScopeItem] = scope;
        using var report = SupplierInvoiceDocuments.Open(id, context, scope);
        var rows = (DataTable)report.DataSource;
        check(rows.Rows.Count == 1 && (string)rows.Rows[0]["store"] == "001" &&
            (string)rows.Rows[0]["description"] == "Allowed invoice line" &&
            Convert.ToDecimal(rows.Rows[0]["total_incl"]) == 115 &&
            Convert.ToDecimal(rows.Rows[0]["total_tax"]) == 15 &&
            Convert.ToDecimal(rows.Rows[0]["excl_line_total"]) == 100 &&
            Convert.ToDecimal(rows.Rows[0]["weight_total"]) == 3,
            "Supplier invoice data preserves range, same-store lines, net sales, VAT and weight");
        CheckPdf(report, "Supplier invoice with disposable MySQL data", check);
        check((string)rows.Rows[0]["CurrencySymbol"] == "", "Supplier invoice without a currency record still prints");
        var blankDates = JsonSerializer.SerializeToUtf8Bytes(new
        {
            storeFrom = "001", storeTo = "001", invoiceFrom = "PI-1", invoiceTo = "PI-1", dateFrom = "", dateTo = ""
        });
        using var undated = SupplierInvoiceDocuments.Open(SupplierInvoiceDocuments.Prefix + ReportToken(blankDates), context, scope);
        check(((DataTable)undated.DataSource).Rows.Count == 1, "Blank browser date fields support an exact historical supplier invoice");
        check(report.FindControl("lbl_unit_price", true).ExpressionBindings.Any(binding => binding.Expression == "'****.**'"),
            "Supplier invoice layout masks unit prices when ERP cost visibility is restricted");
        var controller = new ReportsController(Microsoft.Extensions.Logging.Abstractions.NullLogger<ReportsController>.Instance)
        {
            ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext { HttpContext = context }
        };
        foreach (var (kind, term, expected) in new[] { ("supplier", "SUP-00", "SUP-001"), ("invoice", "PI-1", "PI-1") })
        {
            var found = (Microsoft.AspNetCore.Mvc.OkObjectResult)await controller.SupplierInvoiceLookup(kind, "001", term, default);
            var results = JsonSerializer.SerializeToElement(found.Value);
            check(results.GetArrayLength() == 1 && results[0].GetProperty("code").GetString() == expected &&
                results[0].GetProperty("description").GetString() == "Allowed supplier",
                kind + " lookup returns the assigned store's code and description");
        }
        check(await controller.SupplierInvoiceLookup("invoice", "002", null, default) is Microsoft.AspNetCore.Mvc.ForbidResult,
            "Supplier invoice lookup denies an unassigned store");

        await SalesByItemChecks.RunAsync(context, scope, check);
        var journalScope = scope with
        {
            Stores = ["001", "003"],
            Permissions = new Dictionary<string, int> { ["ERPReports"] = 1, ["ERPReportsCustomers"] = 1 }
        };
        context.Items[OperationalCompanySessions.ScopeItem] = journalScope;
        string JournalId(string start, string end, string from = "001", string to = "003") =>
            LegacySalesJournals.Prefix + ReportToken(JsonSerializer.SerializeToUtf8Bytes(
                new { dateFrom = start, dateTo = end, storeFrom = from, storeTo = to }));
        using var journalReport = LegacySalesJournals.Open(JournalId("2026-01-01", "2026-01-31"), context, journalScope);
        var journalRows = ((DataTable)journalReport.DataSource).Rows.Cast<DataRow>().ToArray();
        check(journalRows.Select(row => (string)row["doc_number"]).Order().SequenceEqual(["CN", "INV"]) &&
            journalRows.Select(row => (string)row["store_code"]).Order().SequenceEqual(["001", "003"]) &&
            journalRows.Sum(row => Convert.ToDecimal(row["quantity"])) == 2m &&
            journalRows.Sum(row => Convert.ToDecimal(row["cost_price"])) == 60m &&
            journalRows.Sum(row => Convert.ToDecimal(row["exclusive_total"])) == 200m &&
            journalRows.Sum(row => Convert.ToDecimal(row["tax"])) == 30m &&
            journalRows.Sum(row => Convert.ToDecimal(row["incl_line_total"])) == 230m,
            "Sales Journals preserves signs, original values and leading-zero store codes across assigned stores");
        CheckPdf(journalReport, "Sales Journals with disposable MySQL data", check);
        CheckListingExports(journalReport, "Journal item", check);
        using var credit = LegacySalesJournals.Open(JournalId("2026-01-31", "2026-01-31", "001", "001"), context, journalScope);
        check(((DataTable)credit.DataSource).Rows.Count == 1 &&
            (string)((DataTable)credit.DataSource).Rows[0]["doc_number"] == "CN",
            "A single-day, single-store journal includes a credit note dated just before midnight");
        using var later = LegacySalesJournals.Open(JournalId("2026-02-01", "2026-02-01", "003", "003"), context, journalScope);
        check(((DataTable)later.DataSource).Rows.Count == 1 &&
            Convert.ToInt32(((DataTable)later.DataSource).Rows[0]["doc_type"]) == 7, "Sales Journals includes legacy document type 7");
        using var empty = LegacySalesJournals.Open(JournalId("2026-02-02", "2026-02-02"), context, journalScope);
        check(((DataTable)empty.DataSource).Rows.Count == 0 && empty.label1.Text.Contains("no data found"),
            "A valid range with no journal rows reports an empty result");
        var noCost = journalScope with
        {
            Permissions = new Dictionary<string, int>(journalScope.Permissions) { ["ERPHideCostPrice"] = 1 }
        };
        context.Items[OperationalCompanySessions.ScopeItem] = noCost;
        using var maskedJournal = LegacySalesJournals.Open(JournalId("2026-01-01", "2026-01-31"), context, noCost);
        check(((DataTable)maskedJournal.DataSource).Rows.Cast<DataRow>().All(row => row.IsNull("cost_price")) &&
            new[] { "lbl_unit_cost", "xrTableCell17", "xrTableCell21" }.All(cell =>
                maskedJournal.FindControl(cell, true).ExpressionBindings.Count == 0),
            "Restricted journal data and all original cost totals omit cost prices");
        check(await controller.SalesJournalAll(new(2026, 1, 1), new(2026, 1, 31), "001", "002", default)
            is Microsoft.AspNetCore.Mvc.ForbidResult, "Sales Journals denies an unassigned store endpoint");

        using var rendered = new MemoryStream();
        journalReport.ExportToCsv(rendered);
        var csvText = System.Text.Encoding.UTF8.GetString(rendered.ToArray());
        check(csvText.Contains("First") && csvText.Contains("Third") &&
            csvText.Contains("115.00") && csvText.Contains("345.00") && csvText.Contains("230.00"),
            "Sales Journals renders both store groups, group totals and the original inclusive grand total");
        var saved = await controller.SalesJournalSettings(default) as Microsoft.AspNetCore.Mvc.OkObjectResult;
        var dates = JsonSerializer.SerializeToElement(saved?.Value);
        check(dates.GetProperty("dateFrom").GetString() == "2026-01-01" &&
            dates.GetProperty("dateTo").GetString() == "2026-01-31",
            "Sales Journals restores valid legacy dates for the mapped ERP user only");
        var otherDatabase = noCost with { Company = noCost.Company with { Database = "mapping_second" } };
        context.Items[OperationalCompanySessions.ScopeItem] = otherDatabase;
        try
        {
            using var crossCompany = LegacySalesJournals.Open(JournalId("2026-01-01", "2026-01-31"), context, otherDatabase);
            check(false, "Sales Journals rejects a company scope whose database does not match its registered credential");
        }
        catch (InvalidOperationException error) when (error.Message == "The registered company connection is unavailable.")
        {
            check(true, "Sales Journals rejects a company scope whose database does not match its registered credential");
        }

        context.Items[OperationalCompanySessions.ScopeItem] = journalScope;
        await using (var db = await LegacySalesJournals.ConnectAsync(context, default))
        {
            await using var setLogo = db.CreateCommand();
            setLogo.CommandText = "UPDATE tblparameters SET com_logo = X'89504E470D0A1A0A' WHERE ID = 1";
            await setLogo.ExecuteNonQueryAsync();
        }
        await CheckViewerCallbacksAsync(journalScope, check, context.RequestServices.GetRequiredService<CompanyRegistry>(),
            JournalId("2026-03-01", "2026-03-01"));
        await using (var db = await LegacySalesJournals.ConnectAsync(context, default))
        {
            await using var clearLogo = db.CreateCommand();
            clearLogo.CommandText = "UPDATE tblparameters SET com_logo = NULL WHERE ID = 1";
            await clearLogo.ExecuteNonQueryAsync();
        }

        var ledgerScope = scope with
        {
            Permissions = new Dictionary<string, int> { ["ERPReports"] = 1, ["ERPReportsGeneralLedger"] = 1 }
        };
        context.Items[OperationalCompanySessions.ScopeItem] = ledgerScope;
        var trialFilter = JsonSerializer.SerializeToUtf8Bytes(new
        {
            store = "001", periodFrom = 13, periodTo = 13, useLastPeriods = true,
            startDate = "2026-01-01", endDate = "2026-01-31"
        });
        using var trial = BackOfficeReportProvider.OpenCompanyFinancialReport(
            BackOfficeReportProvider.TrialBalancePrefix + ReportToken(trialFilter), context, ledgerScope);
        var trialRows = ((DataTable)trial.DataSource).Rows.Cast<DataRow>().ToList();
        check(trialRows.All(row => (string)row["AccountCode"] != "1002000") &&
            trialRows.Any(row => (string)row["AccountCode"] == "1001000" && (decimal)row["PeriodDebit"] == 11m),
            "Trial Balance uses configured prior-year period 13 despite NULL StartYear and stale browser dates");
        CheckPdf(trial, "Trial Balance", check);
        var statements = new[]
        {
            (BackOfficeReportProvider.IncomeStatementPrefix,
                JsonSerializer.SerializeToUtf8Bytes(new { store = "001", periodFrom = 1, periodTo = 1 }),
                "1001000", "Amount", 25m),
            (BackOfficeReportProvider.BalanceSheetPrefix,
                JsonSerializer.SerializeToUtf8Bytes(new { store = "001", period = 1, detailedAccounts = true }),
                "1003000", "CurrentAmount", 45m)
        };
        foreach (var (prefix, payload, account, amountColumn, expected) in statements)
        {
            using var statement = BackOfficeReportProvider.OpenCompanyFinancialReport(prefix + ReportToken(payload), context, ledgerScope);
            var entries = ((DataTable)statement.DataSource).Rows.Cast<DataRow>().ToList();
            check(entries.All(row => (string)row["AccountCode"] != "1002000") &&
                entries.Any(row => (string)row["AccountCode"] == account && (decimal)row[amountColumn] == expected),
                statement.DisplayName + " uses the assigned store and retains the existing period amount");
            CheckPdf(statement, statement.DisplayName, check);
        }

        var listingFilter = JsonSerializer.SerializeToUtf8Bytes(new
        {
            storeFrom = "001", storeTo = "001", glFrom = "1001000", glTo = "1002000"
        });
        using var listing = LegacyLedgerListing.Open(LegacyLedgerListing.Prefix + ReportToken(listingFilter), context, ledgerScope);
        var listingRows = (DataTable)listing.DataSource;
        check(listing is LegendSystems.API.ReportsFiles.Layouts.GeneralLedger.rpt_gl_list_report &&
            listingRows.Rows.Count == 1 && (string)listingRows.Rows[0]["Number"] == "1001000" &&
            (string)listingRows.Rows[0]["LedgerDescription"] == "Allowed ledger" &&
            (string)listingRows.Rows[0]["Description"] == "Sales",
            "Original General Ledger Account Listing uses the legacy columns and assigned store");
        CheckPdf(listing, "Original General Ledger Account Listing", check);
        CheckListingExports(listing, "Allowed ledger", check);
        using var categoryListing = LegacyLedgerListing.OpenCategory(context, ledgerScope);
        var categoryRows = ((DataTable)categoryListing.DataSource).Rows.Cast<DataRow>();
        check(categoryListing is LegendSystems.API.ReportsFiles.Layouts.GeneralLedger.rpt_gl_cate_reporting &&
            categoryRows.Any(row => (string)row["Code"] == "I10" && (string)row["Description"] == "Sales"),
            "Original General Ledger Category Listing uses the legacy company category source");
        CheckPdf(categoryListing, "Original General Ledger Category Listing", check);
        CheckListingExports(categoryListing, "Sales", check);

        var inventoryScope = scope with
        {
            Permissions = new Dictionary<string, int> { ["ERPReports"] = 1, ["ERPReportsInventory"] = 1 }
        };
        context.Items[OperationalCompanySessions.ScopeItem] = inventoryScope;
        using var inventoryCategory = LegacyInventoryCategoryListing.Open(context, inventoryScope);
        var inventoryRows = (DataTable)inventoryCategory.DataSource;
        check(inventoryCategory is LegendSystems.API.ReportsFiles.Layouts.Legacy.Inventory.rpt_item_cate_reporting &&
            inventoryRows.Rows.Cast<DataRow>().Any(row => (string)row["Code"] == "MAIN" && (string)row["Description"] == "Main fixture"),
            "Original Inventory Category Listing uses the registered company's category definitions");
        CheckPdf(inventoryCategory, "Original Inventory Category Listing", check);
        CheckListingExports(inventoryCategory, "Main fixture", check);

        context.Items[OperationalCompanySessions.ScopeItem] = scope with
        {
            Permissions = new Dictionary<string, int> { ["ERPReports"] = 1, ["ERPReportsCustomers"] = 1 }
        };
        var codes = (Microsoft.AspNetCore.Mvc.OkObjectResult)await controller.SalesAnalysisCodes("001", "002", default);
        var codeRows = JsonSerializer.SerializeToElement(codes.Value);
        check(codeRows.EnumerateArray().Select(row => row.GetProperty("code").GetString()).Order().SequenceEqual(["001", "002"]),
            "Sales Analysis Codes retains leading zeros and the legacy inclusive code range");
        context.Items[OperationalCompanySessions.ScopeItem] = inventoryScope;
        check(await controller.SalesAnalysisCodes("001", "002", default) is Microsoft.AspNetCore.Mvc.ForbidResult,
            "Sales Analysis Codes denies users without Customer Reports permission");
        context.Items[OperationalCompanySessions.ScopeItem] = inventoryScope with { Stores = ["001", "003"] };
        var prices = (Microsoft.AspNetCore.Mvc.OkObjectResult)await controller.InventoryPriceListing("001", "003", "001", "001", default);
        var price = JsonSerializer.SerializeToElement(prices.Value).EnumerateArray().Single();
        check(price.GetProperty("item_code").GetString() == "A" &&
            price.GetProperty("selling_incl_1").GetDecimal() == 11.25m &&
            price.GetProperty("special_price_incl").GetDecimal() == 9.50m,
            "Inventory Price Listing keeps the original prices and filters the category and assigned stores");
        check(await controller.InventoryPriceListing("002", "003", "001", "001", default) is Microsoft.AspNetCore.Mvc.ForbidResult,
            "Inventory Price Listing denies an unassigned range endpoint");
        var stockResult = (Microsoft.AspNetCore.Mvc.OkObjectResult)await controller.StockOnHandByItem("001", "002", "001", "003", true, default);
        var stock = JsonSerializer.SerializeToElement(stockResult.Value).EnumerateArray().Single();
        check(stock.GetProperty("ItemCode").GetString() == "001" && stock.GetProperty("QuantityOnHand").GetDecimal() == -2 &&
            stock.GetProperty("QuantityPO").GetDecimal() == 3, "Stock by Item preserves negative stock, excludes zero and enforces assigned stores");
        check(await controller.SalesJournalAll(new(2026, 1, 1), new(2026, 1, 31), "001", "003", default)
            is Microsoft.AspNetCore.Mvc.ForbidResult, "Sales Journal requires Customer Reports permission");
        context.Items[OperationalCompanySessions.ScopeItem] = scope with
        {
            Stores = ["001", "003"],
            Permissions = new Dictionary<string, int>
            {
                ["ERPReports"] = 1, ["ERPReportsCustomers"] = 1, ["ERPHideCostPrice"] = 1
            }
        };
        var journalResult = (Microsoft.AspNetCore.Mvc.OkObjectResult)await controller.SalesJournalAll(
            new(2026, 1, 31), new(2026, 1, 31), "001", "003", default);
        var journal = JsonSerializer.SerializeToElement(journalResult.Value).EnumerateArray().Single();
        check(journal.GetProperty("doc_number").GetString() == "CN" &&
            journal.GetProperty("tax").GetDecimal() == -15 && journal.GetProperty("incl_line_total").GetDecimal() == -115 &&
            journal.GetProperty("cost_price").ValueKind == JsonValueKind.Null,
            "Sales Journal keeps credit-note VAT and signs, filters dates, stores and types, and masks restricted cost");
    }

    private static string ReportToken(byte[] payload) =>
        Convert.ToBase64String(payload).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static void CheckListingExports(XtraReport report, string expectedText, Action<bool, string> check)
    {
        using var csv = new MemoryStream();
        using var excel = new MemoryStream();
        report.ExportToCsv(csv);
        report.ExportToXlsx(excel);
        check(System.Text.Encoding.UTF8.GetString(csv.ToArray()).Contains(expectedText, StringComparison.Ordinal),
            report.DisplayName + " CSV includes the bound legacy detail text");
        using var workbook = new System.IO.Compression.ZipArchive(excel, System.IO.Compression.ZipArchiveMode.Read, leaveOpen: true);
        check(workbook.GetEntry("xl/worksheets/sheet1.xml") is not null,
            report.DisplayName + " generates an Excel worksheet");
    }

    internal static async Task RunAsync(Action<bool, string> check)
    {
        var imported = typeof(LegacyInventoryCategoryListing).Assembly.GetTypes()
            .Where(type => type.Namespace?.StartsWith("LegendSystems.API.ReportsFiles.Layouts.Legacy.", StringComparison.Ordinal) == true &&
                typeof(XtraReport).IsAssignableFrom(type) && !type.IsAbstract)
            .OrderBy(type => type.FullName, StringComparer.Ordinal)
            .ToList();
        check(imported.Count >= 131, "The bulk import contains at least 131 legacy report designs");
        foreach (var type in imported)
        {
            if (type == typeof(LegendSystems.API.ReportsFiles.Layouts.Legacy.Suppliers.rpt_supplier_remittance))
            {
                using var data = new DataTable();
                using var remittance = new LegendSystems.API.ReportsFiles.Layouts.Legacy.Suppliers.rpt_supplier_remittance(
                    data, "Fixture Company", "fixture", new DateTime(2026, 1, 1), new DateTime(2026, 1, 31), "all", false, null);
                check(remittance.Bands.Count > 0 && ReferenceEquals(remittance.DataSource, data),
                    "Supplier Remittance uses its supplied data and no legacy connection");
                continue;
            }

            using var importedReport = (XtraReport)Activator.CreateInstance(type)!;
            check(importedReport.Bands.Count > 0 && importedReport.DataSource is null,
                type.Name + " instantiates with its original bands and no legacy data connection");
        }

        var scope = new CompanyScope(new(1, "Test Company", "Active", "localhost", 3306, "fixture", null, null),
            1, 2, 3, "fixture", "Reports", new Dictionary<string, int>
            {
                ["ERPReports"] = 1,
                ["ERPReportsCustomers"] = 1
            }, ["001"], 1, false, false);
        var context = new DefaultHttpContext();
        var accessor = new HttpContextAccessor { HttpContext = context };
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var authorization = new CompanyReportViewerAuthorization(accessor, cache,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<CompanyReportViewerAuthorization>.Instance);
        using var report = new XtraReport();
        check(!authorization.CanCreateReport(), "Viewer rejects requests without validated company scope");
        context.Items[OperationalCompanySessions.ScopeItem] = scope;
        authorization.ReportOpening("report", "invoice", "document", report, null!);
        check(authorization.CanReadReport("report") &&
            authorization.CanReadDocument("document"), "Viewer authorizes the owning company user");
        foreach (var other in new[]
        {
            scope with { ParentSession = 8 },
            scope with { CentralUser = 8 },
            scope with { Company = scope.Company with { Id = 8 } },
            scope with { Stores = ["002"] },
            scope with { Permissions = new Dictionary<string, int> { ["ERPReports"] = 1 } }
        })
        {
            context.Items[OperationalCompanySessions.ScopeItem] = other;
            check(!authorization.CanReadReport("report") && !authorization.CanReadDocument("document"),
                "Cached reports are denied when session, user, company, stores or permissions differ");
        }

        context = new DefaultHttpContext();
        context.User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(OperationalCompanySessions.PurposeClaim, OperationalCompanySessions.Purpose)], "fixture"));
        context.Request.Scheme = "https";
        context.Request.Path = "/DXXRDV";
        context.Request.Method = HttpMethods.Post;
        context.Request.ContentType = "application/x-www-form-urlencoded";
        context.Request.ContentLength = 100;
        // Distinguish the audited request shape from scope validation through the structured denial reason.
        using var log = new DenialLog();
        using var loggingServices = new ServiceCollection().AddSingleton<ILoggerFactory>(log).BuildServiceProvider();
        context.RequestServices = loggingServices;
        var action = new ControllerActionDescriptor { ControllerTypeInfo = typeof(CustomWebDocumentViewerController).GetTypeInfo() };
        context.SetEndpoint(new RouteEndpoint(_ => Task.CompletedTask, RoutePatternFactory.Parse("DXXRDV"), 0,
            new EndpointMetadataCollection(action), "report fixture"));
        await CompanyScopeMiddleware.RestrictAsync(context, _ => throw new InvalidOperationException("Viewer bypassed company scope."));
        check(context.Response.StatusCode == 403 && log.Message.Contains("Company header missing"),
            "DXXRDV POST reaches company validation and rejects missing company header");
        context.Request.Headers["X-Company"] = "fixture";
        context.Request.ContentType = "application/json";
        await CompanyScopeMiddleware.RestrictAsync(context, _ => throw new InvalidOperationException("Viewer bypassed request shape."));
        check(log.Message.Contains("Invalid request shape"), "DXXRDV rejects unreviewed request shapes");

        using var customerData = new DataTable();
        customerData.Columns.Add("doc_number", typeof(string));
        customerData.Columns.Add("smart_invoice", typeof(string));
        customerData.Rows.Add("INV-FIXTURE", "0");
        using var customer = new customer_invoice_report();
        customer.BindDocument(customerData, 1);
        CheckPdf(customer, "Customer invoice", check);

        using var supplierData = new DataTable();
        supplierData.Columns.Add("doc_number", typeof(string));
        supplierData.Rows.Add("SUP-FIXTURE");
        using var supplier = new supplier_invoice_report();
        supplier.BindDocument(supplierData, 10, true);
        CheckPdf(supplier, "Supplier invoice", check);
        await CheckViewerCallbacksAsync(scope, check);
    }

    internal static async Task CheckViewerCallbacksAsync(CompanyScope scope, Action<bool, string> check,
        CompanyRegistry? registry = null, string reportUrl = "InvoiceFixture")
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        if (registry is not null) builder.Logging.AddSimpleConsole(options => options.IncludeScopes = true);
        builder.Services.AddControllers().AddApplicationPart(typeof(CustomWebDocumentViewerController).Assembly);
        builder.Services.AddAuthentication("fixture").AddScheme<AuthenticationSchemeOptions, FixtureAuthentication>("fixture", null);
        builder.Services.AddAuthorization();
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddMemoryCache();
        builder.Services.AddDevExpressControls();
        builder.Services.ConfigureReportingServices(config => config.ConfigureWebDocumentViewer(viewer => viewer.UseCachedReportSourceBuilder()));
        if (registry is null)
        {
            builder.Services.AddScoped<IReportProvider, FixtureReportProvider>();
        }
        else
        {
            builder.Services.AddSingleton(registry);
            builder.Services.AddScoped<PrintingDocuments>();
            builder.Services.AddScoped<BackOfficeReportProvider>();
            builder.Services.AddScoped<CustomerAnalysisReports>();
            builder.Services.AddScoped<IReportProvider, CombinedReportProvider>();
        }
        builder.Services.AddScoped<IWebDocumentViewerExceptionHandler, ReportViewerDiagnostics>();
        builder.Services.AddScoped<CompanyReportViewerAuthorization>();
        builder.Services.AddScoped<WebDocumentViewerOperationLogger>(s => s.GetRequiredService<CompanyReportViewerAuthorization>());
        builder.Services.AddScoped<IWebDocumentViewerAuthorizationService>(s => s.GetRequiredService<CompanyReportViewerAuthorization>());
        builder.Services.AddScoped<IExportingAuthorizationService>(s => s.GetRequiredService<CompanyReportViewerAuthorization>());
        await using var app = builder.Build();
        app.Use(async (context, next) =>
        {
            context.Items[OperationalCompanySessions.ScopeItem] = context.Request.Headers.ContainsKey("X-Fixture-Other-Company")
                ? scope with { Company = scope.Company with { Id = 99 } }
                : scope;
            await next(context);
        });
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseDevExpressControls();
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../LegendSystems.Web/wwwroot"));
        app.UseStaticFiles(new StaticFileOptions
        {
            FileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(root)
        });
        app.MapControllers();
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        {
            using var unauthenticated = await client.PostAsync("DXXRDV",
                new FormUrlEncodedContent(new Dictionary<string, string> { ["actionKey"] = "openReport", ["arg"] = reportUrl }));
            check(unauthenticated.StatusCode == System.Net.HttpStatusCode.Unauthorized,
                "Unauthenticated DevExpress openReport remains blocked");

            if (registry is not null)
            foreach (var (extension, signature) in new[] { ("woff2", "wOF2"), ("woff", "wOFF"), ("ttf", "\0\u0001\0\0") })
            {
                var font = await client.GetByteArrayAsync("lib/devextreme/icons/dxicons." + extension);
                check(font.AsSpan().StartsWith(System.Text.Encoding.ASCII.GetBytes(signature)),
                    "DevExtreme serves the expected " + extension + " icon font");
            }
        }
        client.DefaultRequestHeaders.Authorization = new("Fixture", "report-test");
        client.DefaultRequestHeaders.Add("X-Company", scope.Company.Database);

        async Task<JsonElement> Post(string action, string arg)
        {
            using var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["actionKey"] = action,
                ["arg"] = Uri.EscapeDataString(arg),
                ["dxversions"] = "{\"reporting\":\"22.1.15\"}"
            });
            using var response = await client.PostAsync("DXXRDV", form);
            var raw = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"DevExpress {action} returned {response.StatusCode}: {raw}");
            using var json = JsonDocument.Parse(raw);
            if (!json.RootElement.TryGetProperty("result", out var result) || result.ValueKind == JsonValueKind.Null)
                throw new InvalidOperationException($"DevExpress {action} did not return a result: {raw}");
            return result.Clone();
        }

        if (registry is not null)
        {
            using var unknown = await client.PostAsync("DXXRDV", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["actionKey"] = "openReport", ["arg"] = "UnregisteredFixtureReport",
                ["dxversions"] = "{\"reporting\":\"22.1.15\"}"
            }));
            using var denied = JsonDocument.Parse(await unknown.Content.ReadAsStringAsync());
            var response = denied.RootElement;
            check(!response.GetProperty("success").GetBoolean() &&
                response.GetProperty("error").GetString()?.StartsWith(
                    "Could not open or generate the report. Support reference ", StringComparison.Ordinal) == true,
                "An unsupported company report stays blocked and returns a safe support reference");
            using var invalid = await client.PostAsync("DXXRDV", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["actionKey"] = "openReport",
                ["arg"] = LegacySalesJournals.Prefix + "broken_criteria",
                ["dxversions"] = "{\"reporting\":\"22.1.15\"}"
            }));
            using var failure = JsonDocument.Parse(await invalid.Content.ReadAsStringAsync());
            var error = failure.RootElement.GetProperty("error").GetString();
            check(failure.RootElement.GetProperty("success").GetBoolean() == false &&
                error?.StartsWith("Could not generate Sales Journals. Contact support with reference ", StringComparison.Ordinal) == true &&
                !error.Contains("broken_criteria"), "Sales Journals viewer exposes a support reference and keeps exception details server-side");
        }

        var opened = await Post("openReport", reportUrl);
        var reportId = opened.GetProperty("reportId").GetString();
        var built = await Post("startBuild", JsonSerializer.Serialize(new { reportId, reportUrl, parameters = Array.Empty<object>() }));
        var documentId = built.GetProperty("documentId").GetString();
        var statusArgs = JsonSerializer.Serialize(new { documentId, timeOut = 5000 });
        var buildStatus = await Post("getBuildStatus", statusArgs);
        for (var attempt = 0; attempt < 40 && buildStatus.TryGetProperty("requestAgain", out var again) && again.GetBoolean(); attempt++)
        {
            await Task.Delay(250);
            buildStatus = await Post("getBuildStatus", statusArgs);
        }
        check(buildStatus.GetProperty("pageCount").GetInt32() > 0, $"DevExpress generated pages for {reportUrl.Split('~')[0]}");
        if (reportUrl.StartsWith(LegacySalesJournals.Prefix, StringComparison.Ordinal))
            check(buildStatus.GetProperty("completed").GetBoolean() && buildStatus.GetProperty("pageCount").GetInt32() > 1,
                "Sales Journals builds multiple pages with nullable fields and a damaged company logo");
        var pageArgs = Uri.EscapeDataString(JsonSerializer.Serialize(new { documentId, pageIndex = 0, resolution = 96, includeBricks = true }));
        using var page = await client.GetAsync("DXXRDV?actionKey=getPage&arg=" + pageArgs);
        check(page.IsSuccessStatusCode && (await page.Content.ReadAsStringAsync()).Contains("base64string"),
            "DevExpress opens, builds and retrieves a report page via DXXRDV");
        using var foreignRequest = new HttpRequestMessage(HttpMethod.Get, "DXXRDV?actionKey=getPage&arg=" + pageArgs);
        foreignRequest.Headers.Add("X-Fixture-Other-Company", "1");
        using var foreignPage = await client.SendAsync(foreignRequest);
        check(!foreignPage.IsSuccessStatusCode || !(await foreignPage.Content.ReadAsStringAsync()).Contains("base64string"),
            "DevExpress refuses another company's cached report page");

        foreach (var inline in new[] { false, true })
        {
            var exportArgs = Uri.EscapeDataString(JsonSerializer.Serialize(new
            {
                documentId,
                format = "pdf",
                inlineResult = inline,
                editingFieldValues = Array.Empty<object>()
            }));
            var url = "DXXRDV?actionKey=exportTo&arg=" + exportArgs;
            using var export = await client.GetAsync(url);
            check(export.IsSuccessStatusCode && (await export.Content.ReadAsByteArrayAsync()).AsSpan().StartsWith("%PDF-"u8),
                inline ? "DevExpress serves an inline printable PDF" : "DevExpress exports a downloadable PDF");
            using var foreignExport = new HttpRequestMessage(HttpMethod.Get, url);
            foreignExport.Headers.Add("X-Fixture-Other-Company", "1");
            using var denied = await client.SendAsync(foreignExport);
            check(!(await denied.Content.ReadAsByteArrayAsync()).AsSpan().StartsWith("%PDF-"u8),
                "DevExpress denies cross-company export of a cached report");
        }

        var operationId = (await Post("startExport", JsonSerializer.Serialize(new
        {
            documentId,
            format = "pdf",
            editingFieldValues = Array.Empty<object>()
        }))).GetString();
        var completed = false;
        for (var attempt = 0; attempt < 40 && !completed; attempt++)
        {
            var status = await Post("getExportStatus", JsonSerializer.Serialize(new { id = operationId, timeOut = 5000 }));
            completed = status.GetProperty("completed").GetBoolean();
            if (!completed) await Task.Delay(250);
        }
        var resultArgs = Uri.EscapeDataString(JsonSerializer.Serialize(new { id = operationId, inlineResult = false }));
        var resultUrl = "DXXRDV?actionKey=getExportResult&arg=" + resultArgs;
        using var foreignResult = new HttpRequestMessage(HttpMethod.Get, resultUrl);
        foreignResult.Headers.Add("X-Fixture-Other-Company", "1");
        using var deniedResult = await client.SendAsync(foreignResult);
        check(!(await deniedResult.Content.ReadAsByteArrayAsync()).AsSpan().StartsWith("%PDF-"u8),
            "DevExpress denies cross-company asynchronous export retrieval");
        using var asyncExport = await client.GetAsync(resultUrl);
        check(completed && asyncExport.IsSuccessStatusCode &&
            (await asyncExport.Content.ReadAsByteArrayAsync()).AsSpan().StartsWith("%PDF-"u8),
            "DevExpress completes an asynchronous PDF export");
    }

    private sealed class FixtureAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger, UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() =>
            Request.Headers.Authorization != "Fixture report-test" ? Task.FromResult(AuthenticateResult.NoResult()) : Task.FromResult(
            AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(
                new ClaimsIdentity([new Claim(ClaimTypes.Name, "fixture")], Scheme.Name)), Scheme.Name)));
    }

    private sealed class FixtureReportProvider : IReportProvider
    {
        public XtraReport? GetReport(string id, ReportProviderContext context)
        {
            if (id != "InvoiceFixture") return null;
            var data = new DataTable();
            data.Columns.Add("DocumentNumber", typeof(string));
            data.Columns.Add("Description", typeof(string));
            data.Rows.Add("INV-FIXTURE", "Disposable invoice report");
            return LegendSystems.API.Reports.InvoiceReports.InvoiceReportLayout.Create(data, 1);
        }
    }

    private static void CheckPdf(XtraReport report, string name, Action<bool, string> check)
    {
        using var output = new MemoryStream();
        report.CreateDocument();
        report.ExportToPdf(output);
        check(report.Pages.Count > 0 && output.ToArray().AsSpan().StartsWith("%PDF-"u8), name + " layout generates PDF");
    }

    private sealed class DenialLog : ILoggerFactory, ILogger
    {
        public string Message { get; private set; } = "";
        public ILogger CreateLogger(string categoryName) => this;
        public void AddProvider(ILoggerProvider provider) { }
        public void Dispose() { }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => true;
        public void Log<TState>(LogLevel level, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Message = formatter(state, exception);
    }
}
