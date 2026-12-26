using System.Text.RegularExpressions;

namespace LegendSystems.API.Services;

internal static class IntelligenceCustomerQuestions
{
    private const string Customer = @"(?:customers?|clients?)";
    private const string Supplier = @"(?:suppliers?|vendors?)";
    private const string Request = @"(?:(?:i want )?(?:a )?(?:list|show|find|give)(?: me)? (?:of )?(?:all )?(?:(?:my|our|the) )?|which )?";
    private static readonly Regex Master = new("^" + Request + "(?<entity>" + Customer + "|" + Supplier + ")$");
    private static readonly Regex Buyers = new("^" + Request + Customer + @" (?:(?:who|that) )?(?:bought|purchased)(?: from us)?(?: (?:during|in|for)(?: the)?)?$|^who did we sell to$");
    private static readonly Regex Active = new("^" + Request + "'s active " + Customer + "$");
    private static readonly Regex Ledger = new("^" + Request +
        @"(?:general )?ledger accounts?(?: (?:and (?:(?:their|there) )?balances|with zero balances))?$");
    private static readonly Regex Documents = new("^" + Request + @"(?:only )?(?<type>tax invoices?|credit notes?)(?: (?:for|during|in)(?: (?:the|that))?)?$");

    internal static bool IsDirectoryQuestion(string question) =>
        Regex.IsMatch(question, @"\b(?:users?|user groups?)\b", RegexOptions.IgnoreCase);

    internal static IntelligencePlan? Interpret(string text, DateOnly today, IntelligencePeriod? period, string? store)
    {
        text = Regex.Replace(text, @"\s+", " ").Trim();
        var master = Master.Match(text);
        if (master.Success && period is null)
        {
            var entity = Regex.IsMatch(master.Groups["entity"].Value, "^" + Supplier + "$") ? "suppliers" : "customers";
            return new(entity, "directory", today, today.AddDays(1), Store: store);
        }
        if (period is null && Ledger.IsMatch(text))
            return new("ledger", text.EndsWith("zero balances", StringComparison.Ordinal) ? "zero-ledger" : "ledger",
                today, today.AddDays(1), Store: store);
        if (period is null) return null;
        if (Buyers.IsMatch(text) || Active.IsMatch(text))
            return new("customers", "buyers", period.From, period.Until, Store: store);
        var documents = Documents.Match(text);
        if (!documents.Success) return null;
        var credit = documents.Groups["type"].Value.StartsWith("credit", StringComparison.Ordinal);
        return new(credit ? "credit-notes" : "tax-invoices", "documents", period.From, period.Until, Store: store);
    }
}
