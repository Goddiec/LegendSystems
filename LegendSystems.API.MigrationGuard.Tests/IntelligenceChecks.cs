using System.Text;
using LegendSystems.API.Services;

internal static class IntelligenceChecks
{
    internal static void Run()
    {
        var today = new DateOnly(2026, 12, 14);
        var sales = IntelligenceQuestions.Interpret("How much did we sell last month?", today, null);
        Check(sales is { From: var from, Until: var end, Metric: "sales" } &&
            from == new DateOnly(2026, 11, 1) && end == new DateOnly(2026, 12, 1), "last month resolves to exclusive calendar bounds");
        Check(IntelligenceQuestions.Interpret("Break down by branch", today, sales) is { Group: "branch" } follow &&
            follow.From == sales!.From && follow.Until == sales.Until, "follow-up preserves the authorized period");
        Check(IntelligenceQuestions.Interpret("How much did we sell?", today, null) is null, "missing period requests clarification");
        Check(IntelligenceQuestions.Interpret("Which suppliers need to be paid this week?", today, null) is
            { Metric: "payable", From: var week } && week == today, "supplier due dates use the business week");
        Check(IntelligenceQuestions.Interpret("Gross profit last month", today, null) is { Metric: "profit" },
            "profit is a distinct report with separate permission checks");
        Check(ExternalIntelligenceInterpreter.FromCode("SELECT * FROM tblusers", today) is null &&
            ExternalIntelligenceInterpreter.FromCode("TOP_THIS_MONTH", today) is { Metric: "units" },
            "provider output must be an exact approved intent");
        Check(IntelligenceQuestions.Interpret("current stock valuation", today, null) is { Metric: "stock-value" } &&
            IntelligenceQuestions.Interpret("which products are below their reorder level", today, null) is { Group: "reorder" } &&
            IntelligenceQuestions.Interpret("show products that have not sold in 90 days", today, null) is { Group: "inactive" },
            "inventory intents select explicit valuation, reorder and inactivity reports");
        Stock("Give me all inventory items which are below zero on stock on hand.", StockComparison.Less, 0);
        Stock("Show products with positive stock", StockComparison.Greater, 0);
        Stock("Show products with no stock", StockComparison.Equal, 0);
        Stock("Show stock on hand below 100", StockComparison.Less, 100);
        Check(IntelligenceStockQuestions.Parse("stock on hand between 10 and 50") is
            { Comparison: StockComparison.Between, Lower: 10, Upper: 50 }, "inclusive quantity range");
        Check(IntelligenceStockQuestions.Parse("Show me all products in store 001 with stock below zero and sort them by quantity") is
            { Store: "001", Comparison: StockComparison.Less, Order: StockOrder.Lowest }, "stock store and sort are retained");
        Check(IntelligenceStockQuestions.Parse("top 10 stock on hand") is { Limit: 10, Order: StockOrder.Highest } &&
            IntelligenceStockQuestions.Parse("bottom 5 stock on hand") is { Limit: 5, Order: StockOrder.Lowest }, "stock rank and limit");
        Check(IntelligenceQuestions.Interpret("stock on hand below zero with outstanding purchase orders", today, null) is null,
            "unknown stock conditions cannot be discarded");
        Check(IntelligenceQuestions.Interpret("List all customer that bought last month.", today, null) is
            { Metric: "customers", Group: "buyers", From.Month: 11, Until.Month: 12 } &&
            IntelligenceQuestions.Interpret("Who did we sell to last month?", today, null) is { Group: "buyers" },
            "customer purchase relationship and calendar month");
        Check(IntelligenceQuestions.Interpret("List all customers", today, null) is { Group: "directory" },
            "customer directory needs no period");
        Check(IntelligenceUserDirectory.Interpret("List me all the users in the system.") is { Status: null } &&
            IntelligenceUserDirectory.Interpret("Which users are blocked?") is { Status: "blocked" } &&
            IntelligenceUserDirectory.Interpret("Show users in group Finance") is { Group: "Finance" } &&
            IntelligenceUserDirectory.Interpret("Show users and passwords") is null, "restricted user directory grammar");
        var historical = IntelligenceQuestions.Interpret("Give me all the sales for the last 6 months.", today, null);
        Check(historical is { Metric: "sales", Group: "month", CalendarMonths: 6 } &&
            historical.From == new DateOnly(2026, 6, 1) && historical.Until == new DateOnly(2026, 12, 1),
            "six completed months are resolved and grouped chronologically");
        Check(IntelligenceQuestions.Interpret("Show turnover for the last six months in store 002", today, null) is
            { Store: "002", CalendarMonths: 6 }, "word quantities and store filters compose");
        Check(IntelligenceQuestions.Interpret("List customers who bought last month in store 001.", today, null) is
            { Metric: "customers", Group: "buyers", Store: "001", From.Month: 11 }, "buyer period and store are retained");
        Check(IntelligenceQuestions.Interpret("I want a list of all my customers for store 002.", today, null) is
            { Metric: "customers", Group: "directory", Store: "002" }, "customer master search targets a requested store");
        Check(IntelligenceQuestions.Interpret("List of my suppliers.", today, null) is
            { Metric: "suppliers", Group: "directory" }, "supplier master search needs no period");
        Check(IntelligenceQuestions.Interpret("Give me the credit notes for the laste 6 months.", today, null) is
            { Metric: "credit-notes", Group: "documents", From.Month: 6 } &&
            IntelligenceQuestions.Interpret("Give me only Tax Invoices for that last 6 months.", today, null) is
            { Metric: "tax-invoices", Group: "documents", From.Month: 6 }, "exclusive final document types and typo correction");
        Check(IntelligenceQuestions.Interpret("Compare with the previous month with a graphs.", today, sales) is
            { Compare: true, Chart: IntelligenceChart.Auto } comparison && comparison.From == sales!.From,
            "chart request and equivalent comparison preserve the current period");
        Check(IntelligenceQuestions.Interpret("Now show the same results as a graph.", today, historical) is
            { Group: "month", Chart: IntelligenceChart.Auto, From.Month: 6 }, "chart follow-up preserves the original report");
        Check(IntelligenceQuestions.Interpret("Show sales from 2026-01-01 to 2026-01-31", today, null) is
            { From.Month: 1, Until.Month: 2 }, "custom ranges have an inclusive end date");
        Check(IntelligenceQuestions.Interpret("Show stock between 10 and 50", today, null) is { Stock.Comparison: StockComparison.Between } &&
            IntelligenceQuestions.Interpret("Show stock valuation for store 002", today, null) is { Metric: "stock-value", Store: "002" },
            "stock range and scoped valuation select distinct validated operations");
        Check(IntelligenceQuestions.Interpret("Show tax invoices above R10,000 for store 001", today, null) is null &&
            IntelligenceQuestions.Interpret("Show sales for the previous financial year", today, null) is null &&
            IntelligenceQuestions.Interpret("Show sales last month in store 001 and in store 002", today, null) is null,
            "unsupported amount, fiscal period and multiple-store filters are not dropped");
        Check(IntelligenceQuestions.Interpret("Give me all the ledger accounts and there balances for store 002.", today, null)
                is { Metric: "ledger", Group: "ledger", Store: "002" } &&
            IntelligenceQuestions.Interpret("Show all ledger accounts with zero balances.", today, null) is { Group: "zero-ledger" } &&
            IntelligenceQuestions.Interpret("Show the trial balance for store 002.", today, null) is null,
            "ledger stored balances and zero filters are distinguished from unsupported trial balance");
        const string providerPlan = """
            {"report":"sales","from":"2026-11-01","through":"2026-11-30","store":"001","compare":true}
            """;
        Check(ExternalIntelligenceInterpreter.FromProvider(providerPlan,today) is { Store: "001", Compare: true, Until.Month: 12 },
            "structured provider plans use typed dates, stores and comparisons");
        Check(ExternalIntelligenceInterpreter.FromProvider(providerPlan.Replace("sales","tblusers"),today) is null &&
            ExternalIntelligenceInterpreter.FromProvider(providerPlan.Replace("001","001 OR 1=1"),today) is null &&
            ExternalIntelligenceInterpreter.FromProvider(providerPlan.Replace("\"compare\":true","\"compare\":true,\"sql\":\"SELECT 1\""),today) is null,
            "provider cannot add SQL, unapproved reports or store expressions");
        Check(IntelligenceQuestions.Interpret("Show sales for each day over the last seven days", today, null) is
            { Metric: "sales", Group: "day", From.Day: 8, Until.Day: 15 }, "daily sales selects day granularity and seven dates");
        ErpKnowledgeRule knowledge = new("sales", 1, "Sales", "verified", "2026-12-14", "Fixture source",
            "Net sales", ["sales"], "Use signed invoice totals.");
        Check(ErpKnowledge.Match([knowledge, knowledge with { Id = "open", Status = "open" }], "Explain sales totals") is [{ Id: "sales" }] &&
            ErpKnowledge.Match([knowledge], "resales").Count == 0, "knowledge retrieval excludes open rules and matches whole terms");
        Check(IntelligenceQuestions.Interpret("Which items were sold today?", today, null) is { Group: "sold-items", Metric: "units" },
            "sold item question requests item-level output");
        Check(IntelligenceQuestions.Interpret("List products we sold yesterday", today, null) is { Group: "sold-items", From.Day: 13 },
            "sold item paraphrase preserves the date");
        Check(IntelligenceQuestions.Interpret("Forecast sales for the next 30 days", today, null) is
            { Group: "forecast", ForecastDays: 30, Until: var cutoff } && cutoff == today,
            "forecast excludes the current incomplete day from training");
        var series = Enumerable.Range(0, 84).Select(index => (decimal)(index % 7) * 10).ToArray();
        var forecast = IntelligenceForecasting.Evaluate(series, 7);
        Check(forecast.Method == "Weekly seasonal naive" && forecast.MeanAbsoluteError == 0 &&
            forecast.Values.SequenceEqual(series.Take(7)), "forecast selects seasonal model using rolling holdout");
        Check(IntelligenceForecasting.Evaluate(new decimal[84], 7).Wape is null,
            "forecast validation omits WAPE with a zero denominator");
        foreach (var monthStart in new[] { 1, 3, 7 })
        {
            var first = new DateOnly(2026, monthStart, 10);
            var fiscalCalendar = Enumerable.Range(1, 12).SelectMany(index => new[] {
                new FiscalPeriod(index, "Current", first.AddMonths(index-1), first.AddMonths(index).AddDays(-1), false),
                new FiscalPeriod(index, "Prior", first.AddMonths(index-13).AddDays(1), first.AddMonths(index-12), true)
            }).ToArray();
            var request = FinancialPeriodService.Interpret("Show sales for period 5 this financial year with the same period last year")!;
            var resolved = FinancialPeriodService.Resolve(fiscalCalendar, 3, 12, 12, request, first);
            Check(resolved.Current.From == first.AddMonths(4) && resolved.Previous?.From == first.AddMonths(-8).AddDays(1),
                "configured current and independently mapped prior period for start month " + monthStart);
            var fallback = FinancialPeriodService.Resolve(fiscalCalendar, 1, 12, 12,
                FinancialPeriodService.Interpret("Sales for the previous accounting period")!, first);
            Check(fallback.Current.From == first.AddMonths(-1).AddDays(1), "previous period crosses the year boundary");
        }
        Check(IntelligenceQuestions.Interpret("Sales this calendar month", today, null) is { From.Day: 1 },
            "explicit calendar month stays a calendar range");
        var overlap = new[] { new FiscalPeriod(12, "December", new(2026,12,1), new(2026,12,31), false),
            new FiscalPeriod(13, "Adjustments", new(2026,12,31), new(2026,12,31), false) };
        var rejectedOverlap = false;
        try { FinancialPeriodService.Resolve(overlap, 13, 13, 0, new("sales",13,13,false,false,false,""),today); }
        catch (InvalidOperationException) { rejectedOverlap = true; }
        Check(rejectedOverlap, "overlapping adjustment period requires posting-period rules");
        var csv = Convert.ToBase64String(Encoding.UTF8.GetBytes("Item,Qty\r\nA,5\r\n"));
        Check(IntelligenceTextDocument.Inspect("fixture.csv", csv, "describe document") is not null, "bounded CSV inspection");
        Reject("fixture.csv", Convert.ToBase64String([0xFF, 0xFE, 0x00]), "binary document rejected");
        Reject("fixture.csv", Convert.ToBase64String(Encoding.UTF8.GetBytes("Item,Qty\nA,5,extra\n")), "malformed CSV rejected");
        Reject("fixture.docx", csv, "unsupported extension rejected");
    }

    private static void Stock(string text, StockComparison comparison, decimal quantity) =>
        Check(IntelligenceStockQuestions.Parse(text) is { } filter && filter.Comparison == comparison &&
            filter.Lower == quantity, text);

    private static void Reject(string name, string data, string message)
    {
        try { IntelligenceTextDocument.Inspect(name, data, "describe document"); }
        catch (ArgumentException) { Check(true, message); return; }
        Check(false, message);
    }

    private static void Check(bool passed, string message)
    {
        if (!passed) throw new InvalidOperationException("Intelligence: " + message);
        Console.WriteLine("Passed Intelligence: " + message);
    }
}
