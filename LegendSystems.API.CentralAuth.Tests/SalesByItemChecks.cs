using System.Data;
using System.Diagnostics;
using System.Text.Json;
using LegendSystems.API.Authentication;
using LegendSystems.API.Reports;

internal static class SalesByItemChecks
{
    internal static async Task RunAsync(HttpContext context, CompanyScope baseScope, Action<bool, string> check)
    {
        var scope = baseScope with
        {
            Stores = ["001", "003"],
            Permissions = new Dictionary<string, int> { ["ERPReports"] = 1, ["ERPReportsCustomers"] = 1, ["ERPHideCostPrice"] = 0 }
        };
        context.Items[OperationalCompanySessions.ScopeItem] = scope;
        await using var db = await LegacySalesByItem.ConnectAsync(context, default);
        var filters = new LegacySalesByItem.Criteria(new(2023, 12, 30), new(2023, 12, 30), "001", "003",
            "category", "Hardware", "Tools", null, null, false, null);
        using var summary = await LegacySalesByItem.ReadAsync(db, scope, filters, default);
        var item = summary.Rows.Cast<DataRow>().Single(row => (string)row["item_code"] == "0001");
        check(summary.Rows.Count == 2 && Convert.ToDecimal(item["Quantity"]) == 2m &&
            Convert.ToDecimal(item["ExclusiveTotal"]) == 200m && Convert.ToDecimal(item["Tax"]) == 30m &&
            Convert.ToDecimal(item["InclLineTotal"]) == 230m && Convert.ToDecimal(item["total_cost"]) == 130m &&
            Convert.ToDecimal(item["gp_amnt"]) == 70m && Convert.ToDecimal(item["gp_per"]) == 35m &&
            Convert.ToDecimal(summary.Rows.Cast<DataRow>().Single(row => (string)row["item_code"] == "0002")["gp_per"]) == 0m,
            "Sales by Item reconciles sales, costs, VAT, credit signs, zero sales, end-day timestamps and assigned stores");
        var itemFilter = filters with { FilterBy = "item", ItemFrom = "0001", ItemTo = "0001",
            DetailedSummary = true, CustomerCategories = ["Retail"] };
        using var details = await LegacySalesByItem.ReadAsync(db, scope, itemFilter, default);
        check(details.Rows.Cast<DataRow>().Select(row => (string)row["doc_number"]).Order().SequenceEqual(["CN-1", "INV-1"]),
            "Detailed Summary preserves both transactions and the request-specific customer category and item ranges");

        var restricted = scope with { Permissions = new Dictionary<string, int>(scope.Permissions) { ["ERPHideCostPrice"] = 1 } };
        using var restrictedRows = await LegacySalesByItem.ReadAsync(db, restricted, itemFilter, default);
        check(restrictedRows.Rows.Cast<DataRow>().All(row =>
            new[] { "cost_price", "total_cost", "gp_amnt", "gp_per" }.All(row.IsNull)), "Sales by Item masks cost and GP at the data boundary");

        var controller = new LegendSystems.API.Controllers.ReportsController(
            Microsoft.Extensions.Logging.Abstractions.NullLogger<LegendSystems.API.Controllers.ReportsController>.Instance)
        {
            ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext { HttpContext = context }
        };
        var options = (Microsoft.AspNetCore.Mvc.OkObjectResult)await controller.SalesByItemOptions(default);
        var saved = JsonSerializer.SerializeToElement(options.Value);
        check(saved.GetProperty("dateFrom").GetString() == "2023-12-01" &&
            saved.GetProperty("dateTo").GetString() == "2023-12-30",
            "Sales by Item restores the signed-in ERP user's valid legacy dates");

        foreach (var mode in new[] { filters, filters with { DetailedSummary = true }, filters with { FilterBy = "store" } })
        {
            var payload = JsonSerializer.SerializeToUtf8Bytes(mode, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            using var report = LegacySalesByItem.Open(LegacySalesByItem.Prefix +
                Convert.ToBase64String(payload).TrimEnd('=').Replace('+', '-').Replace('/', '_'), context, scope);
            using var pdf = new MemoryStream();
            using var csv = new MemoryStream();
            report.CreateDocument();
            report.ExportToPdf(pdf);
            report.ExportToCsv(csv);
            check(report.Pages.Count > 0 && pdf.ToArray().AsSpan().StartsWith("%PDF-"u8) &&
                System.Text.Encoding.UTF8.GetString(csv.ToArray()).Contains("Fixture item"),
                $"Sales by Item original {mode.FilterBy}/{mode.DetailedSummary} layout renders and exports its bound data");
        }

        var start = new DateOnly(2024, 1, 1);
        foreach (var days in new[] { 1, 31, 73, 182, 365, 730 })
        {
            var range = filters with { DateFrom = start, DateTo = start.AddDays(days - 1), FilterBy = "store" };
            var timer = Stopwatch.StartNew();
            var memory = GC.GetTotalAllocatedBytes(false);
            using var bulkSummary = await LegacySalesByItem.ReadAsync(db, scope, range, default);
            var summaryMs = timer.ElapsedMilliseconds;
            var summaryAllocation = GC.GetTotalAllocatedBytes(false) - memory;
            timer.Restart();
            memory = GC.GetTotalAllocatedBytes(false);
            using var bulkDetails = await LegacySalesByItem.ReadAsync(db, scope, range with { DetailedSummary = true }, default);
            var expected = (days * 100000 + 729) / 730;
            check(bulkDetails.Rows.Count == expected && bulkSummary.Rows.Count <= 100 &&
                bulkSummary.Rows.Cast<DataRow>().Sum(row => Convert.ToDecimal(row["Quantity"])) == expected,
                $"Sales by Item {days} days: {expected} source lines, {bulkSummary.Rows.Count} summary rows ({summaryMs} ms, {summaryAllocation / 1024} KiB allocated), detail {timer.ElapsedMilliseconds} ms, {(GC.GetTotalAllocatedBytes(false) - memory) / 1024} KiB allocated");
        }
        var twoYears = filters with { DateFrom = start, DateTo = start.AddDays(729), FilterBy = "store" };
        string ReportId(LegacySalesByItem.Criteria mode) => LegacySalesByItem.Prefix +
            Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(mode, new JsonSerializerOptions(JsonSerializerDefaults.Web)))
                .TrimEnd('=').Replace('+', '-').Replace('/', '_');

        foreach (var mode in new[] { filters, itemFilter })
        {
            using var report = LegacySalesByItem.Open(ReportId(mode), context, scope);
            report.CreateDocument();
            using var csv = new MemoryStream();
            using var excel = new MemoryStream();
            using var html = new MemoryStream();
            using var pdf = new MemoryStream();
            report.ExportToCsv(csv);
            report.ExportToXlsx(excel);
            report.ExportToHtml(html);
            report.ExportToPdf(pdf);
            var export = System.Text.Encoding.UTF8.GetString(csv.ToArray());
            using var workbook = new System.IO.Compression.ZipArchive(excel, System.IO.Compression.ZipArchiveMode.Read);
            using var shared = new StreamReader(workbook.GetEntry("xl/sharedStrings.xml")!.Open());
            var strings = await shared.ReadToEndAsync();
            check(export.Contains("130.00") && export.Contains("70.00") && export.Contains("35.00") &&
                strings.Contains("130.00") && strings.Contains("70.00") &&
                pdf.ToArray().AsSpan().StartsWith("%PDF-"u8) && !export.Contains("None"),
                $"Authorized Sales by Item {(mode.DetailedSummary ? "detail" : "summary")} exports cost, GP and weighted GP percentage");
            if (mode.DetailedSummary)
            {
                foreach (var subtotal in new[] { "Total for Item", "Total for Category", "Total for Store", "Grand Total" })
                {
                    var row = export.Split('\n').SingleOrDefault(line => line.Contains(subtotal, StringComparison.Ordinal));
                    check(row is not null && row.Contains("130.00") && row.Contains("70.00") && row.Contains("35.00"),
                        $"Detailed Sales by Item renders weighted GP correctly at {subtotal}");
                }
                check(export.Contains("60.00") && export.Contains("-50.00") && export.Contains("180.00") &&
                    System.Text.Encoding.UTF8.GetString(html.ToArray()).Contains("#backoffice-invoice?doc=INV-1"),
                    "Sales by Item detail retains unit costs, signed credit cost and document navigation");
            }
        }

        context.Items[OperationalCompanySessions.ScopeItem] = restricted;
        foreach (var mode in new[] { filters, itemFilter })
        {
            using var report = LegacySalesByItem.Open(ReportId(mode), context, restricted);
            using var csv = new MemoryStream();
            using var excel = new MemoryStream();
            using var pdf = new MemoryStream();
            report.ExportToCsv(csv);
            report.ExportToXlsx(excel);
            report.ExportToPdf(pdf);
            var export = System.Text.Encoding.UTF8.GetString(csv.ToArray());
            using var workbook = new System.IO.Compression.ZipArchive(excel, System.IO.Compression.ZipArchiveMode.Read);
            using var shared = new StreamReader(workbook.GetEntry("xl/sharedStrings.xml")!.Open());
            var strings = await shared.ReadToEndAsync();
            string[] restrictedValues = ["R130.00", "R70.00", "R180.00", "R120.00", "None"];
            check(export.Contains("Fixture item") && strings.Contains("Fixture item") &&
                restrictedValues.All(value => !export.Contains(value) && !strings.Contains(value)) &&
                pdf.ToArray().AsSpan().StartsWith("%PDF-"u8),
                $"Restricted Sales by Item {(mode.DetailedSummary ? "detail" : "summary")} generates PDF and omits cost, GP and None from CSV and Excel");
        }
        context.Items[OperationalCompanySessions.ScopeItem] = scope;

        await using (var setLogo = db.CreateCommand())
        {
            setLogo.CommandText = "UPDATE tblparameters SET com_logo = X'89504E470D0A1A0A' WHERE ID = 1";
            await setLogo.ExecuteNonQueryAsync();
            try
            {
                var renderTimer = Stopwatch.StartNew();
                using var bulkReport = LegacySalesByItem.Open(ReportId(twoYears), context, scope);
                bulkReport.CreateDocument();
                check(bulkReport.Pages.Count > 1,
                    $"Sales by Item renders the two-year, 100,000-line summary into {bulkReport.Pages.Count} pages in {renderTimer.ElapsedMilliseconds} ms with a damaged optional logo");
                foreach (var mode in new[] { filters, itemFilter })
                {
                    var id = await GenerateFrontendReportIdAsync(mode);
                    await ReportViewerChecks.CheckViewerCallbacksAsync(scope, check,
                        context.RequestServices.GetRequiredService<CompanyRegistry>(), id);
                }
            }
            finally
            {
                setLogo.CommandText = "UPDATE tblparameters SET com_logo = NULL WHERE ID = 1";
                await setLogo.ExecuteNonQueryAsync();
            }
        }
        await using var explain = db.CreateCommand();
        explain.CommandText = """
            EXPLAIN SELECT item_code, SUM(Quantity) FROM sales_item_fixture
            WHERE store IN ('001','003') AND sale_date >= @From AND sale_date < @To
            GROUP BY store, item_code
            """;
        explain.Parameters.AddWithValue("@From", start.ToDateTime(TimeOnly.MinValue));
        var until = explain.Parameters.Add("@To", MySqlConnector.MySqlDbType.DateTime);
        foreach (var days in new[] { 1, 730 })
        {
            until.Value = start.AddDays(days).ToDateTime(TimeOnly.MinValue);
            await using var plan = await explain.ExecuteReaderAsync();
            while (await plan.ReadAsync())
                Console.WriteLine($"Sales by Item fixture plan ({days} days): access={plan["type"]}, key={plan["key"]}, estimated rows={plan["rows"]}, extra={plan["Extra"]}");
        }
        context.Items[OperationalCompanySessions.ScopeItem] = baseScope;
    }

    private static async Task<string> GenerateFrontendReportIdAsync(LegacySalesByItem.Criteria criteria)
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../.."));
        var options = new ProcessStartInfo("node")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            UseShellExecute = false
        };
        options.ArgumentList.Add(Path.Combine(root, "LegendSystems.API.CentralAuth.Tests", "sales-by-item-frontend.cjs"));
        options.ArgumentList.Add(Path.Combine(root, "LegendSystems.Web", "wwwroot"));
        using var process = Process.Start(options) ?? throw new InvalidOperationException("Could not start the frontend regression.");
        await process.StandardInput.WriteAsync(JsonSerializer.Serialize(criteria, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        process.StandardInput.Close();
        var reportId = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0) throw new InvalidOperationException("The Sales by Item frontend regression failed.");
        return reportId;
    }
}
