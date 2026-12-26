using LegendSystems.API.Authentication;
using Microsoft.Extensions.Caching.Memory;
using MySqlConnector;

namespace LegendSystems.API.Services;

internal sealed record IntelligencePlan(string Metric, string Group, DateOnly From, DateOnly Until, bool Compare = false, IntelligenceStockFilter? Stock = null, string? Store = null,
    IntelligenceChart Chart = IntelligenceChart.None, int? CalendarMonths = null, int? ForecastDays = null, FiscalRange? Fiscal = null, FiscalRange? FiscalComparison = null);
internal sealed record IntelligenceRow(string Label, decimal Value, string? Description = null, decimal? NetSales = null, string? LastPurchase = null, string? GroupName = null, string? AccountStatus = null, string? AccountCode = null, string? StoreCode = null,
    string? StoreName = null, string? Category = null, decimal? PriorBalance = null);
internal sealed record IntelligenceResult(string Metric, string Group, DateOnly From, DateOnly Until, decimal? Total,
    decimal? Previous, decimal? ChangePercent, string? Currency, string Definition, string[] Stores, IReadOnlyList<IntelligenceRow> Rows, string? Locale = null, bool IncludesNetSales = false, int? MatchCount = null, int Page = 1, int PageSize = 0, int? RequestedLimit = null,
    string? Chart = null, DateOnly? PreviousFrom = null, DateOnly? PreviousUntil = null, decimal? TotalUnits = null, decimal? TotalNetSales = null, string? FiscalLabel = null, string? FiscalComparisonLabel = null);

internal static class IntelligenceQuestions
{
    internal static IntelligencePlan? Interpret(string question, DateOnly today, IntelligencePlan? previous)
    {
        var text = IntelligenceQuestionParts.Normalize(question);
        var chart = IntelligenceQuestionParts.ReadChart(ref text);
        bool Has(string word) => text.Contains(word, StringComparison.Ordinal);
        if (Has("margin") || Has("cost") ||
            Has("credit limit")) return null;
        if (IntelligenceStockQuestions.Matches(text))
        {
            var filter = IntelligenceStockQuestions.Parse(text);
            return filter is null ? null : new("stock", filter.Comparison == StockComparison.Reorder ? "reorder" : "stock",
                today, today.AddDays(1), Stock: filter, Chart: chart);
        }
        if (text == "low on stock")
            return new("stock", "reorder", today, today.AddDays(1), Stock: IntelligenceStockQuestions.Parse("below reorder level"));
        if (System.Text.RegularExpressions.Regex.IsMatch(text, @"^(?:(?:show|list)(?: me)? (?:all )?)?(?:products?|items?) (?:that have not sold|with no sales|not selling) in (?:the last )?90 days$"))
            return new("stock", "inactive", today.AddDays(-90), today.AddDays(1));
        if (!IntelligenceQuestionParts.ReadStore(ref text, out var store) ||
            System.Text.RegularExpressions.Regex.IsMatch(text, @"\b(?:store|branch) [a-z0-9-]*[0-9][a-z0-9-]*\b")) return null;
        if (Has("stock value") || Has("stock valuation"))
            return System.Text.RegularExpressions.Regex.IsMatch(text, @"^(?:(?:show|give|list)(?: me)? (?:the )?)?(?:current )?stock (?:value|valuation)$")
                ? new("stock-value", "valuation", today, today.AddDays(1), Store: store, Chart: chart) : null;
        if (Has("forecast") || Has("predict") || Has("project sales"))
        {
            var match = System.Text.RegularExpressions.Regex.Match(text,
                @"^(?:(?:show|give)(?: me)? (?:a |the )?)?(?:forecast (?:our )?sales|predict (?:our )?sales|project sales|sales forecast) (?:for )?(?:the )?next (7|30|90) days$");
            return match.Success ? new("sales", "forecast", today.AddDays(-84), today,
                Store: store, Chart: chart, ForecastDays: int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)) : null;
        }
        var withoutPeriod = text;
        if (!IntelligenceQuestionParts.ReadPeriod(ref withoutPeriod, today, out var period)) return null;
        if (IntelligenceCustomerQuestions.Interpret(withoutPeriod, today, period, store) is { } entity)
            return entity with { Chart = chart };
        if ((Has("customer") || Has("receivable")) && (Has("owe") || Has("overdue") || Has("outstanding")))
            return new("receivable", Has("overdue") ? "overdue" : "balance", today, today.AddDays(1), Store: store, Chart: chart);
        if ((Has("supplier") || Has("payable")) && (Has("paid") || Has("due")) && Has("this week"))
        {
            var monday = today.AddDays(-((int)today.DayOfWeek + 6) % 7);
            return new("payable", "due", monday, monday.AddDays(7), Store: store, Chart: chart);
        }
        var month = new DateOnly(today.Year, today.Month, 1);
        if (Has("financial year") || Has("financial period") || Has("ledger accounts") || Has("tax invoice") || Has("credit note") ||
            Has("invoice") || Has("ledger") || Has("trial balance") || Has("supplier") || Has("vendor") ||
            Has("including vat") || Has("including tax") || Has(" by customer") || Has("above ") || Has("below ")) return null;
        var instruction = withoutPeriod.Trim();
        if (previous is not null &&
            (chart != IntelligenceChart.None && instruction is "" or "now" or "now the same results" or "the same results" or "now show the same results" or "show the same results" ||
             store is not null && instruction is "" or "only"))
            return previous with { Store = store ?? previous.Store, Chart = chart == IntelligenceChart.None ? previous.Chart : chart,
                Stock = store is null || previous.Stock is null ? previous.Stock : previous.Stock with { Store = store } };
        if (System.Text.RegularExpressions.Regex.IsMatch(instruction, @"\b(?:posted|unposted|cancelled|canceled|voided|cash|credit|online|wholesale|retail|excluding (?!tax\b|vat\b)|only\b)"))
            return null;
        var itemList = System.Text.RegularExpressions.Regex.IsMatch(instruction,
            @"\b(?:which|list|show) (?:me )?(?:all )?(?:items|products) (?:were |we )?sold\b");
        if (itemList)
            return period is null ? null : new("units", "sold-items", period.From, period.Until, Store: store, Chart: chart);
        var gross = Has("gross profit");
        var group = gross ? "gross" : Has("daily") || Has("each day") || Has("by day") ? "day" : Has("branch") || Has("store") ? "branch" :
            Has("trend") || Has("monthly sales") ? "month" :
            Has("product") && (Has("top") || Has("selling the most") || Has("best sell")) ? "product" : "total";
        var compare = Has("compare") && (period is not null || previous is not null) && group == "total";
        var topic = gross || Has("sales") || Has("turnover") || Has("sell") || Has("sold") || group == "product";
        if (!topic && (previous is null || (group == "total" && !compare))) return null;
        if (Has("90 days") || Has("reorder") || Has("customer") || Has("purchase") ||
            Has("how many") && group != "product") return null;
        var latest = today.AddDays(1);
        if ((compare || period is null) && previous is { Metric: "sales" or "units" } && (!topic || group == "product" || compare))
            return previous with { Group = group, Metric = group == "product" ? "units" : "sales", Compare = compare,
                Store = store ?? previous.Store, Chart = chart };
        if (period is null && group is ("total" or "gross")) return null;
        if (group == "day" && (period is null || period.Until.DayNumber - period.From.DayNumber > 366)) return null;
        period ??= new(group == "month" ? month.AddMonths(-11) : month, latest);
        if (group == "total" && !compare && period.CalendarMonths is > 1 && chart != IntelligenceChart.Table) group = "month";
        return new(group == "product" ? "units" : gross ? "profit" : "sales", group, period.From, period.Until,
            compare, Store: store, Chart: chart, CalendarMonths: period.CalendarMonths);
    }
}

internal sealed class IntelligenceQuery(IConfiguration configuration, IMemoryCache cache, ILogger<IntelligenceQuery> logger, CompanyRegistry registry)
{
    private sealed class SchemaColumns : Dictionary<string, HashSet<string>>
    {
        internal SchemaColumns() : base(StringComparer.OrdinalIgnoreCase) { }
    }

    private const string Sales = "COALESCE(h.total_incl, 0) - COALESCE(h.total_tax, 0)";
    private const string SalesFilter = " WHERE h.sale_date >= @from AND h.sale_date < @until AND h.doc_type IN (1, 2)";
    private const string LinesFilter = " WHERE h.sale_date >= @from AND h.sale_date < @until AND CAST(h.doc_type AS UNSIGNED) IN (1, 2) AND h.type = 'I'";

    internal async Task<MySqlConnection> OpenTargetAsync(CompanyScope scope, CancellationToken ct) =>
        await registry.OpenOperationalAsync(scope.Company, ct) ??
            throw new InvalidOperationException("The validated company connection is unavailable.");

    internal async Task<IntelligenceResult> ExecuteAsync(CompanyScope scope, IntelligencePlan plan, CancellationToken ct, int page = 1)
    {
        if (plan is { Group: "forecast", ForecastDays: { } horizon })
        {
            if (plan.Store is null && scope.Stores.Count != 1)
                throw new InvalidOperationException("Choose one store for a sales forecast.");
            var history = await ExecuteAsync(scope, plan with { Group = "day", ForecastDays = null }, ct);
            var observed = history.Rows.Select(row => row.Value).ToArray();
            if (observed.Count(value => value != 0) < 7)
                throw new InvalidOperationException("There is insufficient recent activity for this forecast.");
            var forecast = IntelligenceForecasting.Evaluate(observed, horizon);
            var forecastRows = forecast.Values.Select((value, i) => new IntelligenceRow(
                plan.Until.AddDays(i).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), value)).ToArray();
            var definition = FormattableString.Invariant(
                $"Estimated net sales from observed sales over 84 complete days. {forecast.Method} selected using {forecast.Holdout} rolling validation days. Validation MAE {forecast.MeanAbsoluteError:F2} per day.");
            if (forecast.Wape is { } wape) definition += FormattableString.Invariant($" Validation WAPE {wape:F1}%.");
            return history with { Group = "forecast", From = plan.Until, Until = plan.Until.AddDays(horizon),
                Rows = forecastRows, Total = forecastRows.Sum(row => row.Value), Definition = definition, Chart = plan.Chart.ToString().ToLowerInvariant() };
        }
        if (plan.Group == "day" && (plan.Until.DayNumber - plan.From.DayNumber is < 1 or > 366))
            throw new InvalidOperationException("Daily reports support up to 366 days.");
        if (plan.Store is { } requested)
        {
            var assigned = scope.Stores.FirstOrDefault(code => code.Equals(requested, StringComparison.OrdinalIgnoreCase));
            if (assigned is null) throw new InvalidOperationException("Requested store is outside the current company scope.");
            scope = scope with { Stores = [assigned] };
        }
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        var token = deadline.Token;
        await using var db = await OpenTargetAsync(scope, token);
        if (plan.Group == "sold-items") return await QuerySoldItemsAsync(db, scope, plan, page, token);
        if (plan.Metric == "ledger") return await QueryLedgerAsync(db, scope, plan, page, token);
        if (plan.Metric is "customers" or "suppliers" or "tax-invoices" or "credit-notes")
        {
            var directory = await QueryEntitiesAsync(db, scope, plan, page, token);
            return directory with { Chart = plan.Chart.ToString().ToLowerInvariant() };
        }
        if (plan.Metric is "receivable" or "payable")
        {
            var balances = await QueryBalancesAsync(db, scope, plan, token);
            return balances with { Chart = plan.Chart.ToString().ToLowerInvariant() };
        }
        var schema = await GetColumnsAsync(db, scope, token);
        if (plan.Stock is { } stockFilter)
        {
            var stockResult = await QueryStockAsync(db, scope, plan, stockFilter, schema, page, token);
            return stockResult with { Chart = plan.Chart.ToString().ToLowerInvariant() };
        }
        bool stock = plan.Metric == "stock";
        bool valuation = plan.Metric == "stock-value";
        bool product = plan.Group == "product";
        bool productSales = product && scope.Permissions.TryGetValue("ERPFinancialDash", out var financial) && financial == 1;
        bool productDescription = product && schema.TryGetValue("tblinventory", out var inventory) &&
            inventory.Contains("item_code") && inventory.Contains("description_1");
        bool gross = plan.Group == "gross";
        if (stock)
        {
            Require(schema, "tblinventory", ["item_code", "physical_item"]);
            string[] extra = plan.Group == "reorder" ? ["reorder_min"] : plan.Group == "inactive" ? ["last_sale_date"] : [];
            Require(schema, "tblmultistoretrn", StockColumns.Concat(["item_code", "store_code", "opening_qty"]).Concat(extra).ToArray());
        }
        else if (valuation) Require(schema, "vw_stock_aging", ["InventoryValue", "StoreCode"]);
        else Require(schema, product || gross ? "tblsaleslines" : "tblsalesheader", product
            ? ["item_code", "quantity", "sale_date", "doc_type", "type", "store"]
            : gross ? ["incl_line_total", "tax", "cost_price", "quantity", "sale_date", "doc_type", "type", "store"]
            : ["total_incl", "total_tax", "sale_date", "doc_type", "store"]);

        await using var transaction = await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, isReadOnly: true, token);
        var stores = scope.Stores;
        if (productSales) Require(schema, "tblsaleslines", ["incl_line_total", "tax"]);
        var rows = new List<IntelligenceRow>();
        var sql = plan.Group switch
        {
            "stock" or "inactive" => $"SELECT TRIM(m.item_code), SUM({StockOnHand})" + StockSource,
            "reorder" => $"SELECT CONCAT(TRIM(m.store_code),' · ',TRIM(m.item_code)), ({StockOnHand})" + StockSource +
                $" AND m.reorder_min IS NOT NULL AND ({StockOnHand}) < m.reorder_min",
            "valuation" => "SELECT 'Stock value', COALESCE(SUM(h.InventoryValue),0) FROM vw_stock_aging h WHERE 1=1",
            "gross" => "SELECT 'Gross profit', COALESCE(SUM((COALESCE(h.incl_line_total,0)-COALESCE(h.tax,0))-(COALESCE(h.cost_price,0)*COALESCE(h.quantity,0))),0) FROM tblsaleslines h" + LinesFilter,
            "branch" => $"SELECT TRIM(h.store), COALESCE(SUM({Sales}),0) FROM tblsalesheader h" + SalesFilter,
            "day" => $"SELECT DATE_FORMAT(h.sale_date, '%Y-%m-%d'), COALESCE(SUM({Sales}),0) FROM tblsalesheader h" + SalesFilter,
            "month" => $"SELECT DATE_FORMAT(h.sale_date, '%Y-%m'), COALESCE(SUM({Sales}),0) FROM tblsalesheader h" + SalesFilter,
            "product" => "SELECT TRIM(h.item_code) AS ItemCode, COALESCE(SUM(h.quantity),0) AS Quantity, " +
                (productSales ? "COALESCE(SUM(COALESCE(h.incl_line_total,0)-COALESCE(h.tax,0)),0)" : "NULL") +
                " AS NetSales FROM tblsaleslines h" + LinesFilter,
            _ => $"SELECT 'Sales', COALESCE(SUM({Sales}),0) FROM tblsalesheader h" + SalesFilter
        };
        sql += CompanyAssignedStores.Filter(scope, stock ? "TRIM(m.store_code)" : valuation ? "TRIM(h.StoreCode)" : "TRIM(h.store)");
        sql += plan.Group switch
        {
            "branch" => " GROUP BY 1 ORDER BY 1 LIMIT 100",
            "month" => " GROUP BY 1 ORDER BY 1 LIMIT 125",
            "day" => " GROUP BY 1 ORDER BY 1 LIMIT 366",
            "stock" => " GROUP BY 1 ORDER BY 1 LIMIT 100",
            "inactive" => " GROUP BY 1 HAVING MAX(m.last_sale_date) IS NULL OR MAX(m.last_sale_date) < @from ORDER BY 1 LIMIT 100",
            "reorder" => " ORDER BY 1 LIMIT 100",
            "product" => " AND h.item_code IS NOT NULL GROUP BY 1 ORDER BY 2 DESC, 1 LIMIT 10",
            _ => ""
        };
        // Resolve at most one description per ranked item after the sales lines have been aggregated.
        if (product)
        {
            var description = productDescription
                ? "(SELECT MIN(NULLIF(TRIM(i.description_1),'')) FROM tblinventory i WHERE i.item_code=p.ItemCode)"
                : "NULL";
            sql = $"SELECT p.ItemCode, p.Quantity, {description}, p.NetSales FROM ({sql}) p ORDER BY p.Quantity DESC, p.ItemCode";
        }
        await using (var command = CreateCommand(db, transaction, scope, sql, plan.From, plan.Until))
        await using (var reader = await command.ExecuteReaderAsync(token))
            while (await reader.ReadAsync(token)) rows.Add(new(reader.GetString(0), reader.GetDecimal(1),
                product && !reader.IsDBNull(2) ? reader.GetString(2) : null,
                productSales && !reader.IsDBNull(3) ? reader.GetDecimal(3) : null));

        if (plan.Group == "day")
        {
            var values = rows.ToDictionary(row => row.Label, row => row.Value, StringComparer.Ordinal);
            rows = Enumerable.Range(0, plan.Until.DayNumber - plan.From.DayNumber).Select(offset =>
            {
                var label = plan.From.AddDays(offset).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
                return new IntelligenceRow(label, values.GetValueOrDefault(label));
            }).ToList();
        }
        decimal? total = product || stock || plan.Group == "branch" ? null : rows.Sum(r => r.Value);
        decimal? previous = null;
        DateOnly? previousStart = null, previousEnd = null;
        if (plan.Compare && plan.Metric == "sales")
        {
            var days = plan.Until.DayNumber - plan.From.DayNumber;
            var previousFrom = plan.CalendarMonths is { } months ? plan.From.AddMonths(-months) : plan.From.AddDays(-days);
            var previousUntil = plan.From;
            if (plan.Until.Day != 1)
            {
                var sameLength = previousFrom.AddDays(plan.Until.DayNumber - plan.From.DayNumber);
                if (sameLength < previousUntil) previousUntil = sameLength;
            }
            if (plan.FiscalComparison is { } fiscal)
            {
                previousFrom = fiscal.From;
                previousUntil = fiscal.Until;
            }
            previousStart = previousFrom;
            previousEnd = previousUntil;
            await using var command = CreateCommand(db, transaction, scope,
                $"SELECT COALESCE(SUM({Sales}),0) FROM tblsalesheader h" + SalesFilter +
                CompanyAssignedStores.Filter(scope, "TRIM(h.store)"), previousFrom, previousUntil);
            previous = Convert.ToDecimal(await command.ExecuteScalarAsync(token));
        }

        var currency = Currency(scope);
        logger.LogInformation("Intelligence query {Metric}/{Group} returned {Rows} rows for company {CompanyId}, user {UserId}.",
            plan.Metric, plan.Group, rows.Count, scope.Company.Id, scope.CentralUser);
        return new(plan.Metric, plan.Group, plan.From, plan.Until, total, previous,
            previous > 0 && total.HasValue ? (total.Value - previous.Value) / previous.Value * 100 : null, stock || (product && !productSales) ? null : currency,
            valuation ? "Inventory value from the ERP stock-aging view, restricted to assigned stores." :
            plan.Group == "reorder" ? "On-hand units below the stored reorder minimum, by store and item. First 100 results." :
            plan.Group == "inactive" ? "On-hand units for physical items with no recorded sale in 90 days across assigned stores. First 100 items." :
            gross ? "Gross profit from item lines, using the ERP dashboard calculation of net sales less quantity times cost." :
            stock ? "On hand for physical items, using the ERP Global Stock Qty formula. First 100 item codes." :
            product ? "Net item quantities on sales and returns, using item lines and document types 1 and 2."
                : "Sales excluding tax, using the same document types (1 and 2) as the ERP dashboard.",
            stores.ToArray(), rows, Locale(scope), productSales,
            Chart: plan.Chart.ToString().ToLowerInvariant(), PreviousFrom: previousStart, PreviousUntil: previousEnd,
            FiscalLabel: plan.Fiscal?.Label, FiscalComparisonLabel: plan.FiscalComparison?.Label);
    }

    private async Task<IntelligenceResult> QuerySoldItemsAsync(MySqlConnection db, CompanyScope scope, IntelligencePlan plan,
        int page, CancellationToken ct)
    {
        const int size = 50;
        var amounts = scope.Permissions.TryGetValue("ERPFinancialDash", out var permission) && permission == 1;
        var amount = amounts ? "SUM(COALESCE(h.incl_line_total,0)-COALESCE(h.tax,0))" : "NULL";
        var data = "SELECT TRIM(h.item_code) AS Code, COALESCE(SUM(h.quantity),0) AS Units, " + amount +
            " AS NetSales FROM tblsaleslines h" + LinesFilter + CompanyAssignedStores.Filter(scope, "TRIM(h.store)") +
            " AND NULLIF(TRIM(h.item_code),'') IS NOT NULL GROUP BY TRIM(h.item_code)";
        await using var transaction = await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, isReadOnly: true, ct);
        await using var totals = CreateCommand(db, transaction, scope, "SELECT COUNT(*),COALESCE(SUM(Units),0),SUM(NetSales) FROM (" + data + ") q",
            plan.From, plan.Until);
        int count;
        decimal totalUnits;
        decimal? totalSales;
        await using (var reader = await totals.ExecuteReaderAsync(ct))
        {
            if (!await reader.ReadAsync(ct)) throw new InvalidOperationException("Sales totals unavailable.");
            count = Convert.ToInt32(reader.GetValue(0));
            totalUnits = Convert.ToDecimal(reader.GetValue(1));
            totalSales = reader.IsDBNull(2) ? null : Convert.ToDecimal(reader.GetValue(2));
        }
        var sql = """
            SELECT q.Code,q.Units,(SELECT MIN(NULLIF(TRIM(i.description_1),''))
                FROM tblinventory i WHERE TRIM(i.item_code)=q.Code),q.NetSales FROM (
            """ + data + ") q ORDER BY q.Units DESC,q.Code LIMIT @size OFFSET @offset";
        await using var command = CreateCommand(db, transaction, scope, sql, plan.From, plan.Until);
        command.Parameters.AddWithValue("@size", size);
        command.Parameters.AddWithValue("@offset", (page - 1) * size);
        var rows = new List<IntelligenceRow>();
        await using var result = await command.ExecuteReaderAsync(ct);
        while (await result.ReadAsync(ct))
            rows.Add(new(result.GetString(0), Convert.ToDecimal(result.GetValue(1)), result.IsDBNull(2) ? null : result.GetString(2),
                result.IsDBNull(3) ? null : Convert.ToDecimal(result.GetValue(3))));
        return new(plan.Metric, plan.Group, plan.From, plan.Until, null, null, null, amounts ? Currency(scope) : null,
            "Signed item quantities and sales excluding VAT for invoice and credit-note lines. Totals cover all matching items.",
            scope.Stores.ToArray(), rows, Locale(scope), amounts, count, page, size, TotalUnits: totalUnits, TotalNetSales: totalSales);
    }

    private async Task<IntelligenceResult> QueryLedgerAsync(MySqlConnection db, CompanyScope scope,
        IntelligencePlan plan, int page, CancellationToken ct)
    {
        const int size = 50;
        var current = LedgerAccountBalances.Current;
        var previous = LedgerAccountBalances.Previous;
        var source = " FROM tblledger l WHERE 1=1" + CompanyAssignedStores.Filter(scope, "TRIM(l.Store)") +
            (plan.Group == "zero-ledger" ? $" AND {current}=0" : "");
        await using var transaction = await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, isReadOnly: true, ct);
        await using var countCommand = CreateCommand(db, transaction, scope, "SELECT COUNT(*)" + source, plan.From, plan.Until);
        var count = Convert.ToInt32(await countCommand.ExecuteScalarAsync(ct));
        var sql = $"""
            SELECT l.Number, COALESCE(l.Description,''), {current}, {previous}, TRIM(l.Store),
                (SELECT COALESCE(MIN(NULLIF(TRIM(ms.alias),'')), MIN(NULLIF(TRIM(ms.description),'')))
                 FROM tblmultistore ms WHERE ms.code=l.Store),
                COALESCE((SELECT MIN(NULLIF(TRIM(et.Description),'')) FROM tblentrytype et
                          WHERE TRIM(et.Code)=TRIM(l.Category)), l.Category, '')
            """ + source + " ORDER BY l.Number,l.Store,l.ID LIMIT @size OFFSET @offset";
        await using var command = CreateCommand(db, transaction, scope, sql, plan.From, plan.Until);
        command.Parameters.AddWithValue("@size", size);
        command.Parameters.AddWithValue("@offset", (page - 1) * size);
        var rows = new List<IntelligenceRow>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            rows.Add(new(reader.GetString(0), reader.GetDecimal(2), reader.GetString(1), StoreCode: reader.GetString(4),
                StoreName: reader.IsDBNull(5) ? null : reader.GetString(5), Category: reader.GetString(6),
                PriorBalance: reader.GetDecimal(3)));
        return new(plan.Metric, plan.Group, plan.From, plan.Until, null, null, null, Currency(scope),
            "Chart of Accounts balances summed over periods 1–13 in the ERP current and previous accounting years.",
            scope.Stores.ToArray(), rows, Locale(scope), MatchCount: count, Page: page, PageSize: size,
            Chart: plan.Chart.ToString().ToLowerInvariant());
    }

    private async Task<IntelligenceResult> QueryEntitiesAsync(MySqlConnection db, CompanyScope scope,
        IntelligencePlan plan, int page, CancellationToken ct)
    {
        const int size = 50;
        var buyers = plan.Group == "buyers";
        var supplier = plan.Metric == "suppliers";
        var documents = plan.Group == "documents";
        var amounts = (buyers || documents) && scope.Permissions.TryGetValue("ERPFinancialDash", out var permission) && permission == 1;
        var customerCode = "TRIM(c.Code)";
        var saleCustomer = "TRIM(h.customer)";
        var salesScope = SalesFilter + CompanyAssignedStores.Filter(scope, "TRIM(h.store)") +
            $" AND NULLIF({saleCustomer},'') IS NOT NULL";
        var master = $"SELECT {customerCode} AS Code, MIN(NULLIF(TRIM(c.Description),'')) AS Name, " +
            $"0 AS Invoices, NULL AS LastPurchase, NULL AS NetSales FROM {(supplier ? "tblsuppliers" : "tblcustomers")} c WHERE NULLIF(TRIM(c.Code),'') IS NOT NULL" +
            CompanyAssignedStores.Filter(scope, "TRIM(c.Store)") + " GROUP BY 1";
        var sales = $"""
            SELECT {saleCustomer} AS Code,
                MIN((SELECT MIN(NULLIF(TRIM(c.Description),''))
                    FROM tblcustomers c WHERE TRIM(c.Store)=TRIM(h.store) AND {customerCode}={saleCustomer})) AS Name,
                SUM(h.doc_type=1) AS Invoices,
                MAX(CASE WHEN h.doc_type=1 THEN h.sale_date END) AS LastPurchase,
                {(amounts ? $"SUM({Sales})" : "NULL")} AS NetSales
            FROM tblsalesheader h
            """ + salesScope + " GROUP BY 1 HAVING SUM(h.doc_type=1)>0";
        var documentType = plan.Metric == "tax-invoices" ? 1 : 2;
        var documentSource = $"""
            SELECT h.doc_number AS Code,
                (SELECT MIN(NULLIF(TRIM(c.Description),'')) FROM tblcustomers c
                 WHERE TRIM(c.Store)=TRIM(h.store) AND {customerCode}={saleCustomer}) AS Name,
                0 AS Invoices, h.sale_date AS LastPurchase,
                {(amounts ? Sales : "NULL")} AS NetSales, h.customer AS AccountCode, TRIM(h.store) AS StoreCode
            FROM tblsalesheader h
            """ + SalesFilter + " AND h.doc_type=@documentType" + CompanyAssignedStores.Filter(scope, "TRIM(h.store)");
        var source = $" FROM ({(documents ? documentSource : buyers ? sales : master)}) q";
        await using var transaction = await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, isReadOnly: true, ct);
        await using var countCommand = CreateCommand(db, transaction, scope, "SELECT COUNT(*)" + source, plan.From, plan.Until);
        if (documents) countCommand.Parameters.AddWithValue("@documentType", documentType);
        var count = Convert.ToInt32(await countCommand.ExecuteScalarAsync(ct));
        await using var data = CreateCommand(db, transaction, scope,
            "SELECT q.Code,q.Name,q.Invoices,q.LastPurchase,q.NetSales" + (documents ? ",q.AccountCode,q.StoreCode" : "") + source +
            (documents ? " ORDER BY q.LastPurchase DESC,q.Code,q.StoreCode" : " ORDER BY q.Code") + " LIMIT @size OFFSET @offset",
            plan.From, plan.Until);
        if (documents) data.Parameters.AddWithValue("@documentType", documentType);
        data.Parameters.AddWithValue("@size", size);
        data.Parameters.AddWithValue("@offset", (page - 1) * size);
        var rows = new List<IntelligenceRow>();
        await using var reader = await data.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            rows.Add(new(reader.GetString(0), buyers ? Convert.ToDecimal(reader.GetValue(2)) : 0m, reader.IsDBNull(1) ? null : reader.GetString(1),
                reader.IsDBNull(4) ? null : reader.GetDecimal(4),
                reader.IsDBNull(3) ? null : reader.GetDateTime(3).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                AccountCode: documents && !reader.IsDBNull(5) ? reader.GetString(5) : null,
                StoreCode: documents && !reader.IsDBNull(6) ? reader.GetString(6) : null));
        var definition = documents ? "Final ERP sales document type only. Amounts exclude tax and retain the stored sign." : buyers ? "Customers with at least one sales invoice (type 1) in assigned stores. Net sales use the dashboard’s tax-exclusive invoice and return totals." :
            supplier ? "Supplier master records within assigned stores, grouped by supplier code." :
            "Customer master records within assigned stores, grouped by customer code.";
        return new(plan.Metric, plan.Group, plan.From, plan.Until, null, null, null, amounts ? Currency(scope) : null,
            definition, scope.Stores.ToArray(), rows, Locale(scope), amounts, count, page, size);
    }

    private async Task<IntelligenceResult> QueryStockAsync(MySqlConnection db, CompanyScope scope,
        IntelligencePlan plan, IntelligenceStockFilter filter, SchemaColumns schema, int page, CancellationToken ct)
    {
        Require(schema, "tblinventory", ["item_code", "physical_item", "description_1"]);
        var columns = StockColumns.Concat(["item_code", "store_code", "opening_qty"]);
        if (filter.Comparison == StockComparison.Reorder) columns = columns.Append("reorder_min");
        Require(schema, "tblmultistoretrn", columns.ToArray());
        var selectStore = filter.ByStore ? "TRIM(m.store_code)" : "NULL";
        var quantity = $"SELECT TRIM(m.item_code) AS ItemCode, {selectStore} AS StoreCode, SUM({StockOnHand}) AS Quantity" +
            StockSource + CompanyAssignedStores.Filter(scope, "TRIM(m.store_code)") +
            (filter.Store is null ? "" : " AND TRIM(m.store_code) = @store") +
            (filter.Comparison == StockComparison.Reorder ? " AND m.reorder_min IS NOT NULL" : "") +
            " GROUP BY 1, 2";
        var predicate = filter.Comparison switch
        {
            StockComparison.Less => " WHERE q.Quantity < @lower",
            StockComparison.Greater => " WHERE q.Quantity > @lower",
            StockComparison.Equal => " WHERE q.Quantity = @lower",
            StockComparison.AtLeast => " WHERE q.Quantity >= @lower",
            StockComparison.AtMost => " WHERE q.Quantity <= @lower",
            StockComparison.Between => " WHERE q.Quantity BETWEEN @lower AND @upper",
            StockComparison.Reorder => " WHERE q.Quantity < q.Minimum",
            _ => ""
        };
        if (filter.Comparison == StockComparison.Reorder)
            quantity = quantity.Replace(" AS Quantity", " AS Quantity, MAX(m.reorder_min) AS Minimum", StringComparison.Ordinal);
        var source = $" FROM ({quantity}) q" + predicate;
        var sort = filter.Order switch
        {
            StockOrder.Lowest => "q.Quantity ASC, ",
            StockOrder.Highest => "q.Quantity DESC, ",
            _ => ""
        };
        await using var transaction = await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, isReadOnly: true, ct);
        MySqlCommand Command(string sql)
        {
            var command = CreateCommand(db, transaction, scope, sql, plan.From, plan.Until);
            command.Parameters.AddWithValue("@store", filter.Store);
            command.Parameters.AddWithValue("@lower", filter.Lower);
            command.Parameters.AddWithValue("@upper", filter.Upper);
            return command;
        }
        await using var countCommand = Command("SELECT COUNT(*)" + source);
        var count = Convert.ToInt32(await countCommand.ExecuteScalarAsync(ct));
        var size = filter.Limit ?? 50;
        var rows = new List<IntelligenceRow>();
        await using var query = Command("""
            SELECT q.ItemCode, q.Quantity,
                (SELECT MIN(NULLIF(TRIM(i.description_1),'')) FROM tblinventory i WHERE i.item_code=q.ItemCode),
                q.StoreCode
            """ + source + $" ORDER BY {sort}q.ItemCode, q.StoreCode LIMIT @size OFFSET @offset");
        query.Parameters.AddWithValue("@size", size);
        query.Parameters.AddWithValue("@offset", (page - 1) * size);
        await using var reader = await query.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var item = reader.GetString(0);
            var label = reader.IsDBNull(3) ? item : $"{reader.GetString(3)} · {item}";
            rows.Add(new(label, reader.GetDecimal(1), reader.IsDBNull(2) ? null : reader.GetString(2)));
        }
        var definition = filter.ByStore ? "Stock on hand by store using the ERP Global Stock Qty formula." :
            filter.Store is null ? "Stock on hand summed across assigned stores using the ERP Global Stock Qty formula." :
            "Stock on hand for the requested store using the ERP Global Stock Qty formula.";
        return new(plan.Metric, plan.Group, plan.From, plan.Until, null, null, null, null, definition,
            filter.Store is null ? scope.Stores.ToArray() : [filter.Store], rows, Locale(scope), MatchCount: count,
            Page: page, PageSize: size, RequestedLimit: filter.Limit);
    }

    private string? Locale(CompanyScope scope) => configuration[$"Intelligence:Companies:{scope.Company.Id}:Locale"];

    private string? Currency(CompanyScope scope)
    {
        var currency = configuration[$"Intelligence:Companies:{scope.Company.Id}:Currency"]?.Trim().ToUpperInvariant();
        return currency is { Length: 3 } && currency.All(char.IsAsciiLetterUpper) ? currency : null;
    }

    private async Task<IntelligenceResult> QueryBalancesAsync(MySqlConnection db, CompanyScope scope, IntelligencePlan plan, CancellationToken ct)
    {
        if (scope.Stores.Count > 100) throw new InvalidOperationException("The query exceeds the assigned-store limit.");
        await using var transaction = await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, isReadOnly: true, ct);
        var receivable = plan.Metric == "receivable";
        var sql = receivable
            ? "SELECT CustomerCode, SUM(OutstandingAmount), MIN(NULLIF(TRIM(CustomerName),'')) FROM (" + TradeBalanceQueries.Receivables +
                ") q WHERE OutstandingAmount > 0 AND (@overdue=0 OR DueDate < @from) GROUP BY CustomerCode ORDER BY 2 DESC, 1 LIMIT 100"
            : "SELECT supplierCode, SUM(GREATEST(invoiceAmount-amountPaid,0)), MIN(NULLIF(TRIM(supplierName),'')) FROM (" + TradeBalanceQueries.Payables +
                ") q WHERE dueDate >= @from AND dueDate < @until AND invoiceAmount > amountPaid GROUP BY supplierCode ORDER BY 2 DESC, 1 LIMIT 100";
        var rows = new List<IntelligenceRow>();
        foreach (var store in scope.Stores)
        {
            await using var command = CreateCommand(db, transaction, scope, sql, plan.From, plan.Until);
            command.Parameters.AddWithValue("@store", store);
            command.Parameters.AddWithValue("@overdue", plan.Group == "overdue");
            if (!receivable)
            {
                command.Parameters.AddWithValue("@fromDate", DBNull.Value);
                command.Parameters.AddWithValue("@toDate", DBNull.Value);
                command.Parameters.AddWithValue("@search", "");
                command.Parameters.AddWithValue("@searchLike", "");
            }
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                rows.Add(new($"{store} · {reader.GetString(0)}", reader.GetDecimal(1), reader.IsDBNull(2) ? null : reader.GetString(2)));
        }
        return new(plan.Metric, plan.Group, plan.From, plan.Until, null, null, null, Currency(scope),
            receivable ? "Positive unpaid invoice amounts from Accounts Receivable, after direct payments and allocations. Up to 100 customers."
                : "Unpaid supplier invoices due in the date range from Accounts Payable. Unapproved payments are excluded. Up to 100 suppliers.",
            scope.Stores.ToArray(), rows.OrderByDescending(row => row.Value).ThenBy(row => row.Label, StringComparer.Ordinal).Take(100).ToArray(), Locale(scope));
    }

    private static MySqlCommand CreateCommand(MySqlConnection db, MySqlTransaction transaction, CompanyScope scope, string sql, DateOnly from, DateOnly until)
    {
        var command = new MySqlCommand(sql, db, transaction) { CommandTimeout = 8 };
        command.Parameters.AddWithValue("@from", from.ToDateTime(TimeOnly.MinValue));
        command.Parameters.AddWithValue("@until", until.ToDateTime(TimeOnly.MinValue));
        CompanyAssignedStores.Bind(command, scope);
        return command;
    }

    private async Task<SchemaColumns> GetColumnsAsync(MySqlConnection db, CompanyScope scope, CancellationToken ct)
    {
        // The schema history digest is read from the validated company database.
        var version = "";
        if (configuration.GetValue<bool>("Intelligence:TrackMigrationHistory"))
        {
            await using var history = new MySqlCommand("SELECT COALESCE(MAX(version),'') FROM tblschema_migrations", db);
            version = Convert.ToString(await history.ExecuteScalarAsync(ct)) ?? "";
        }
        var key = (typeof(SchemaColumns), scope.Company.Id, scope.Company.Server, scope.Company.Port, scope.Company.Database, new MySqlConnectionStringBuilder(db.ConnectionString).UserID, version);
        if (cache.TryGetValue(key, out SchemaColumns? cached) && cached is not null) return cached;
        var columns = new SchemaColumns();
        await using var query = new MySqlCommand("""
            SELECT TABLE_NAME,COLUMN_NAME FROM information_schema.COLUMNS
            WHERE BINARY TABLE_SCHEMA=BINARY DATABASE() AND TABLE_NAME IN ('tblsalesheader','tblsaleslines','tblinventory','tblmultistoretrn','vw_stock_aging')
            """, db);
        await using var reader = await query.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var table = reader.GetString(0);
            if (!columns.TryGetValue(table, out var fields))
                columns[table] = fields = new(StringComparer.OrdinalIgnoreCase);
            fields.Add(reader.GetString(1));
        }
        cache.Set(key, columns, TimeSpan.FromMinutes(2));
        return columns;
    }

    private const string StockSource = " FROM tblmultistoretrn m WHERE m.item_code IS NOT NULL AND EXISTS (SELECT 1 FROM tblinventory i WHERE i.item_code=m.item_code AND i.physical_item<>0)";
    private static readonly string[][] StockParts = new[] { "buy", "adjust", "sell" }
        .Select(kind => Enumerable.Range(1, 13).Select(period => $"qty_{kind}_this_{period:00}")
            .Append($"qty_{kind}_last").ToArray()).ToArray();
    private static readonly string[] StockColumns = StockParts.SelectMany(parts => parts).ToArray();
    private static readonly string StockOnHand = "COALESCE(m.opening_qty,0) + " +
        StockSum(StockParts[0]) + " + " + StockSum(StockParts[1]) + " - (" + StockSum(StockParts[2]) + ")";
    private static string StockSum(IEnumerable<string> columns) =>
        string.Join(" + ", columns.Select(column => $"COALESCE(m.{column},0)"));

    private static void Require(SchemaColumns schema, string table, string[] columns)
    {
        if (!schema.TryGetValue(table, out var available) || !columns.All(available.Contains))
            throw new InvalidOperationException("This company schema does not support the selected report.");
    }
}
