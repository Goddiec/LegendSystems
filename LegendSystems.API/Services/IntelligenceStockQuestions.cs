using System.Globalization;
using System.Text.RegularExpressions;

namespace LegendSystems.API.Services;

internal enum StockComparison { Any, Less, Greater, Equal, AtLeast, AtMost, Between, Reorder }
internal enum StockOrder { Item, Lowest, Highest }

internal sealed record IntelligenceStockFilter(StockComparison Comparison, decimal Lower, decimal Upper,
    string? Store, bool ByStore, StockOrder Order, int? Limit);

internal static class IntelligenceStockQuestions
{
    private const string Quantity = @"(?:-?[0-9]{1,12}(?:\.[0-9]{1,4})?|zero)";
    private const string Topic = @"\b(?:stock on hand|on hand stock|stock quantity|negative stock|positive stock|no stock|stock below|stock above|stock between|below (?:their )?reorder(?: level| minimum)?)\b";
    private static readonly Regex Condition = new(
        @"\b(?:(?<op>between) (?<lower>" + Quantity + @") and (?<upper>" + Quantity +
        @")|(?<op>less than|below|greater than|above|equal to|at least|at most) (?<lower>" + Quantity + @"))\b");
    private static readonly Regex Store = new(@"\b(?:in|for|only) (?:store|branch) (?<code>[a-z0-9][a-z0-9-]{0,19})\b");
    private static readonly Regex Ranking = new(@"\b(?<order>top|bottom) (?<count>[0-9]{1,3})\b");
    private static readonly Regex Sort = new(@"\b(?:sort|order)(?: them| results)? by (?:stock|quantity)(?: (?<direction>ascending|descending|asc|desc))?\b");
    private static readonly Regex Fillers = new(
        @"\b(?:show|give|me|all|list|find|please|which|that|are|is|with|of|the|what|do|we|have|how|much|and|inventory|products?|items?|stock on hand|on hand stock|stock quantity|stock|on hand|on)\b");

    internal static bool Matches(string text) => Regex.IsMatch(text.ToLowerInvariant(), Topic);

    internal static IntelligenceStockFilter? Parse(string text)
    {
        text = Regex.Replace(text.Trim().ToLowerInvariant(), @"\s+", " ");
        var byStore = Regex.IsMatch(text, @"\b(?:by|per|each|across) (?:store|branch)(?:s)?\b");
        text = Regex.Replace(text, @"\b(?:by|per|each|across) (?:store|branch)(?:s)?\b", "");
        var store = Store.Match(text).Groups["code"].Value;
        text = Store.Replace(text, "", 1);
        var ranking = Ranking.Match(text);
        int? limit = ranking.Success ? int.Parse(ranking.Groups["count"].Value, CultureInfo.InvariantCulture) : null;
        if (limit is < 1 or > 100) return null;
        text = Ranking.Replace(text, "", 1);
        var sort = Sort.Match(text);
        if (sort.Success && ranking.Success) return null;
        text = Sort.Replace(text, "", 1);
        var order = ranking.Groups["order"].Value == "top" || sort.Groups["direction"].Value is "desc" or "descending"
            ? StockOrder.Highest : ranking.Success || sort.Success ? StockOrder.Lowest : StockOrder.Item;
        var reorder = Regex.IsMatch(text, @"\bbelow (?:their )?reorder(?: level| minimum)?\b");
        text = Regex.Replace(text, @"\bbelow (?:their )?reorder(?: level| minimum)?\b", "");
        text = Regex.Replace(text, @"\bnegative stock\b", "stock below zero");
        text = Regex.Replace(text, @"\bpositive stock\b", "stock above zero");
        text = Regex.Replace(text, @"\bno stock\b", "stock equal to zero");
        var match = Condition.Match(text);
        if (reorder && match.Success) return null;
        text = Condition.Replace(text, "", 1);
        if (Fillers.Replace(text, "").Trim(' ', '?', '.', '!').Length != 0) return null;
        var lower = Number(match.Groups["lower"].Value);
        var upper = Number(match.Groups["upper"].Value);
        var comparison = match.Groups["op"].Value switch
        {
            "less than" or "below" => StockComparison.Less,
            "greater than" or "above" => StockComparison.Greater,
            "equal to" => StockComparison.Equal,
            "at least" => StockComparison.AtLeast,
            "at most" => StockComparison.AtMost,
            "between" => StockComparison.Between,
            _ => reorder ? StockComparison.Reorder : StockComparison.Any
        };
        if (comparison == StockComparison.Between && lower > upper) return null;
        return new(comparison, lower, upper, store.Length == 0 ? null : store, byStore || reorder, order, limit);
    }

    private static decimal Number(string value) => value is "" or "zero" ? 0 :
        decimal.Parse(value, CultureInfo.InvariantCulture);
}
