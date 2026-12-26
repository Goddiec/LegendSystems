using System.Globalization;
using System.Text.RegularExpressions;

namespace LegendSystems.API.Services;

internal enum IntelligenceChart { None, Auto, Bar, Line, Pie, Table }
internal sealed record IntelligencePeriod(DateOnly From, DateOnly Until, int? CalendarMonths = null);

internal static class IntelligenceQuestionParts
{
    private const string IsoDate = @"[0-9]{4}-[0-9]{2}-[0-9]{2}";
    private const string Months = "january|february|march|april|may|june|july|august|september|october|november|december";
    private const string Number = @"[1-9][0-9]?|one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve";
    private static readonly string[] NumberWords = ["", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve"];
    private static readonly Regex Date = new(@"\b(?:from |between )?(?<start>" + IsoDate + @") (?:to|through|and) (?<end>" + IsoDate +
        @")\b|\b(?<named>" + Months + @") (?<year>20[0-9]{2})\b|\b(?:(?:rolling|last|previous) (?<n>" + Number +
        @") (?:(?<mode>completed|rolling) )?(?<unit>days?|weeks?|months?|years?)|(?<relative>today|yesterday|this week|last week|previous week|this month|last month|previous month|this quarter|last quarter|previous quarter|this year|last year|previous year|month-to-date|quarter-to-date|year-to-date))\b");
    private static readonly Regex Store = new(@"\b(?:in|at|for) (?:store|branch) (?<store>[a-z0-9][a-z0-9-]{0,19})\b");
    private static readonly Regex Presentation = new(@"\b(?:(?:with|as|show(?: me)?|display|give me) (?:me )?(?:a |an |the |some )?(?<kind>(?:bar|line|pie) (?:charts?|graphs?)|charts?|graphs?|table)|(?<visual>compare visually))\b");

    internal static string Normalize(string text) =>
        Regex.Replace(text.Trim().ToLowerInvariant().TrimEnd('.', '?', '!'), @"\s+", " ").Replace("laste ", "last ").Replace("this calendar month", "this month").Replace("last calendar month", "last month");

    internal static IntelligenceChart ReadChart(ref string text)
    {
        var match = Presentation.Match(text);
        if (!match.Success) return IntelligenceChart.None;
        var kind = match.Groups["kind"].Value.Split(' ')[0];
        text = Presentation.Replace(text, " ", 1).Trim();
        return kind switch
        {
            "bar" => IntelligenceChart.Bar, "line" => IntelligenceChart.Line, "pie" => IntelligenceChart.Pie,
            "table" => IntelligenceChart.Table, _ => IntelligenceChart.Auto
        };
    }

    internal static bool ReadStore(ref string text, out string? store)
    {
        var matches = Store.Matches(text);
        store = null;
        if (matches.Count > 1) return false;
        if (matches.Count == 0) return true;
        store = matches[0].Groups["store"].Value;
        text = Store.Replace(text, " ", 1).Trim();
        return true;
    }

    internal static bool ReadPeriod(ref string text, DateOnly today, out IntelligencePeriod? period)
    {
        period = null;
        var matches = Date.Matches(text);
        if (matches.Count == 0) return true;
        if (matches.Count != 1) return false;
        var match = matches[0];
        var remaining = Date.Replace(text, " ", 1).Trim();
        if (Regex.IsMatch(remaining, @"\bfinancial (?:year|period)\b")) return false;
        period = Resolve(match, today);
        if (period is null) return false;
        text = remaining;
        return true;
    }

    private static IntelligencePeriod? Resolve(Match match, DateOnly today)
    {
        var tomorrow = today.AddDays(1);
        var month = new DateOnly(today.Year, today.Month, 1);
        var year = new DateOnly(today.Year, 1, 1);
        var quarter = new DateOnly(today.Year, 1 + 3 * ((today.Month - 1) / 3), 1);
        var week = today.AddDays(-((int)today.DayOfWeek + 6) % 7);
        if (match.Groups["start"].Success)
        {
            if (!DateOnly.TryParseExact(match.Groups["start"].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start) ||
                !DateOnly.TryParseExact(match.Groups["end"].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var end) ||
                start.Year < 1900 || end == DateOnly.MaxValue || end < start || end.DayNumber - start.DayNumber > 3653) return null;
            return new(start, end.AddDays(1));
        }
        if (match.Groups["named"].Success && DateOnly.TryParseExact(match.Value, "MMMM yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var named))
            return new(named, named.AddMonths(1), 1);
        if (match.Groups["n"].Success)
        {
            var number = match.Groups["n"].Value;
            var count = int.TryParse(number, CultureInfo.InvariantCulture, out var value) ? value : Array.IndexOf(NumberWords, number);
            var unit = match.Groups["unit"].Value.TrimEnd('s');
            var rolling = match.Value.Contains("rolling", StringComparison.Ordinal);
            if (count < 1 || (unit == "year" && count > 10)) return null;
            return unit switch
            {
                "day" => new(tomorrow.AddDays(-count), tomorrow),
                "week" when rolling => new(tomorrow.AddDays(-7 * count), tomorrow),
                "week" => new(week.AddDays(-7 * count), week),
                "month" when rolling => new(tomorrow.AddMonths(-count), tomorrow),
                "month" => new(month.AddMonths(-count), month, count),
                "year" when rolling => new(tomorrow.AddYears(-count), tomorrow),
                "year" => new(year.AddYears(-count), year, count * 12),
                _ => null
            };
        }
        return match.Groups["relative"].Value switch
        {
            "today" => new(today, tomorrow),
            "yesterday" => new(today.AddDays(-1), today),
            "this week" => new(week, tomorrow),
            "last week" or "previous week" => new(week.AddDays(-7), week),
            "this month" or "month-to-date" => new(month, tomorrow, 1),
            "last month" or "previous month" => new(month.AddMonths(-1), month, 1),
            "this quarter" or "quarter-to-date" => new(quarter, tomorrow, 3),
            "last quarter" or "previous quarter" => new(quarter.AddMonths(-3), quarter, 3),
            "this year" or "year-to-date" => new(year, tomorrow, 12),
            "last year" or "previous year" => new(year.AddYears(-1), year, 12),
            _ => null
        };
    }
}
