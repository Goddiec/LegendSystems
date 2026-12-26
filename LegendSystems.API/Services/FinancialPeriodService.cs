using System.Globalization;
using System.Text.RegularExpressions;
using LegendSystems.API.Authentication;
using MySqlConnector;

namespace LegendSystems.API.Services;

internal sealed record FiscalPeriod(int Number, string Description, DateOnly Start, DateOnly End, bool PriorYear);
internal sealed record FiscalRange(DateOnly From, DateOnly Until, string Label);
internal sealed record FiscalRequest(string Subject, int? First, int? Last, bool Prior, bool Year, bool YearToDate, string Comparison, bool PreviousPeriod = false, bool MatchingDate = false);

internal sealed class FinancialPeriodService(CompanyRegistry registry)
{
    private static readonly string[] Suffixes = ["This", "Last"];
    private static readonly string Columns = string.Join(',', from suffix in Suffixes
        from period in Enumerable.Range(1, 13)
        from part in new[] { "Start", "End", "Desc" }
        select $"Period{part}{period.ToString("00", CultureInfo.InvariantCulture)}{suffix}");

    private const string CalendarTerm = @"\b(?:periods?|financial year(?:[- ]to[- ]date)?)\b";
    private static readonly Regex Numbered = new(@"\b(?:financial |accounting )?periods? (?<first>[0-9]{1,2})(?: (?:to|through) (?<last>[0-9]{1,2}))?\b");
    private static readonly Regex Year = new(@"\b(?:(?<year>this|current|last|previous) )?financial year(?<ytd>[- ]to[- ]date)?\b");
    private static readonly Regex DateMatching = new(@"\b(?:the )?(?:accounting |financial )?period (?:containing|for) today\b");
    private static readonly Regex Relative = new(@"\b(?:this|current|configured|previous) (?:accounting |financial )?period\b");
    private static readonly Regex Comparison = new(@"\b(?:with|against|versus) (?:the )?(?<kind>previous (?:accounting )?period|same (?:accounting )?period last (?:financial )?year|last financial year|previous financial year)\b");

    internal static bool IsFiscal(string text) => Regex.IsMatch(text, CalendarTerm, RegexOptions.IgnoreCase);

    internal static FiscalRequest? Interpret(string question)
    {
        var text = IntelligenceQuestionParts.Normalize(question);
        var comparison = Comparison.Match(text);
        text = Comparison.Replace(text, "", 1).Trim();
        var number = Numbered.Match(text);
        var year = Year.Match(text);
        var relative = Relative.Match(text);
        var matchDate = DateMatching.IsMatch(text);
        if (!number.Success && !year.Success && !relative.Success && !matchDate) return null;
        var prior = year.Groups["year"].Value is "last" or "previous";
        var ytd = year.Groups["ytd"].Success;
        int? first = number.Success ? int.Parse(number.Groups["first"].Value, CultureInfo.InvariantCulture) : null;
        int? last = number.Groups["last"].Success ? int.Parse(number.Groups["last"].Value, CultureInfo.InvariantCulture) : first;
        text = DateMatching.Replace(Relative.Replace(Year.Replace(Numbered.Replace(text, "", 1), "", 1), "", 1), "", 1);
        if (IsFiscal(text)) return null;
        var subject = Regex.Replace(text.Trim(), @"\b(?:compare|for the|in the|for|in)\s*$", "").Trim();
        subject = Regex.Replace(subject, @"^compare\s*", "").Trim();
        return new(subject, first, last, prior, year.Success && !number.Success, ytd, comparison.Groups["kind"].Value,
            relative.Value.StartsWith("previous", StringComparison.Ordinal), matchDate);
    }

    internal async Task<(FiscalRange Current, FiscalRange? Previous)> ResolveAsync(
        CompanyScope scope, FiscalRequest request, DateOnly today, CancellationToken ct)
    {
        await using var db = await registry.OpenOperationalAsync(scope.Company, ct) ??
            throw new InvalidOperationException("The selected company's accounting calendar is unavailable.");
        await using var command = new MySqlCommand(
            "SELECT CurrentPeriod,NumberPeriodsThis,NumberPeriodsLast," + Columns + " FROM tblledgerparameters ORDER BY ID LIMIT 2",
            db) { CommandTimeout = 5 };
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) throw new InvalidOperationException("The selected company has no accounting calendar.");
        var current = reader.IsDBNull(0) ? 0 : Convert.ToInt32(reader.GetValue(0));
        var counts = new[] { reader.IsDBNull(1) ? 0 : Convert.ToInt32(reader.GetValue(1)),
            reader.IsDBNull(2) ? 0 : Convert.ToInt32(reader.GetValue(2)) };
        var periods = new List<FiscalPeriod>();
        for (var year = 0; year < 2; year++)
        for (var index = 0; index < Math.Clamp(counts[year], 0, 13); index++)
        {
            var offset = 3 + (year * 13 + index) * 3;
            if (reader.IsDBNull(offset) || reader.IsDBNull(offset + 1) || reader.IsDBNull(offset + 2)) continue;
            periods.Add(new(index + 1, reader.GetString(offset + 2), DateOnly.FromDateTime(reader.GetDateTime(offset)),
                DateOnly.FromDateTime(reader.GetDateTime(offset + 1)), year == 1));
        }
        if (await reader.ReadAsync(ct)) throw new InvalidOperationException("The selected company has multiple accounting configurations.");
        return Resolve(periods, current, counts[0], counts[1], request, today);
    }

    internal static (FiscalRange Current, FiscalRange? Previous) Resolve(IReadOnlyList<FiscalPeriod> periods, int current,
        int thisCount, int priorCount, FiscalRequest request, DateOnly today)
    {
        FiscalRange Range(bool prior, int first, int last)
        {
            var count = prior ? priorCount : thisCount;
            if (count is < 1 or > 13 || first < 1 || last < first || last > count)
                throw new InvalidOperationException("The requested accounting periods are not configured.");
            var configured = periods.Where(period => period.PriorYear == prior).OrderBy(period => period.Number).ToArray();
            var selected = configured.Where(period => period.Number >= first && period.Number <= last).ToArray();
            if (selected.Length != last - first + 1 || selected.Any(period => period.End < period.Start ||
                period.End == DateOnly.MaxValue || string.IsNullOrWhiteSpace(period.Description)))
                throw new InvalidOperationException("The requested accounting periods have missing or invalid dates or descriptions.");
            if (selected.Zip(selected.Skip(1)).Any(pair => pair.First.End.AddDays(1) != pair.Second.Start) ||
                configured.Where(period => period.Number < first || period.Number > last)
                    .Any(period => period.Start <= selected[^1].End && period.End >= selected[0].Start))
                throw new InvalidOperationException("The accounting dates overlap or contain gaps. A date-based report cannot resolve this request.");
            var year = prior ? "Previous financial year" : "Current financial year";
            var label = first == last ? $"Period {first:00} · {selected[0].Description}" : $"Periods {first:00}–{last:00}";
            return new(selected[0].Start, selected[^1].End.AddDays(1), $"{year} · {label}");
        }
        if (request.YearToDate && request.Prior) throw new InvalidOperationException("Specify a prior financial-period range for prior-year-to-date.");
        if (request.MatchingDate)
        {
            var matches = periods.Where(period => period.Start <= today && period.End >= today).ToArray();
            if (matches.Length != 1 || request.Comparison.Length != 0)
                throw new InvalidOperationException("Today's date does not match exactly one configured accounting period.");
            return (Range(matches[0].PriorYear, matches[0].Number, matches[0].Number), null);
        }
        var start = request.Year ? 1 : request.First ?? current;
        var end = request.Year ? (request.YearToDate ? current : request.Prior ? priorCount : thisCount) : request.Last ?? start;
        if (request.PreviousPeriod)
        {
            if (current < 1 || current > thisCount || request.Comparison.Length != 0)
                throw new InvalidOperationException("The configured current period is invalid for this comparison.");
            return (current == 1 ? Range(true, priorCount, priorCount) : Range(false, current - 1, current - 1), null);
        }
        if (request.Year && (end == 13 || request.Comparison.Length != 0 && priorCount == 13))
            throw new InvalidOperationException("A whole-year date report needs an approved rule for including adjustment period 13.");
        var range = Range(request.Prior, start, end);
        if (request.YearToDate)
        {
            if (today < range.From) throw new InvalidOperationException("Today's date precedes the configured financial year.");
            range = range with { Until = today >= range.Until ? range.Until : today.AddDays(1) };
        }
        var previous = request.Comparison switch
        {
            "" => null,
            "previous period" or "previous accounting period" when !request.Prior && start == end =>
                start == 1 ? Range(true, priorCount, priorCount) : Range(false, start - 1, start - 1),
            "same period last year" or "same accounting period last year" or "same period last financial year" or "same accounting period last financial year"
                when !request.Prior && !request.Year => Range(true, start, end),
            "last financial year" or "previous financial year" when request.Year && !request.Prior && !request.YearToDate =>
                Range(true, 1, priorCount),
            _ => throw new InvalidOperationException("This financial-period comparison is not supported.")
        };
        if (previous is not null && previous.From < range.Until && range.From < previous.Until)
            throw new InvalidOperationException("The configured comparison periods overlap.");
        return (range, previous);
    }
}
