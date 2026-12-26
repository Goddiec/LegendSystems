using System.Text.Json;
using System.Text.RegularExpressions;

namespace LegendSystems.API.Services;

internal sealed record ErpKnowledgeRule(string Id, int Version, string Module, string Status, string ModifiedOn,
    string Source, string Title, string[] Terms, string Explanation);

internal sealed class ErpKnowledge(IConfiguration configuration)
{
    internal async Task<IReadOnlyList<ErpKnowledgeRule>> FindAsync(string text, CancellationToken ct)
    {
        var file = configuration["Intelligence:BusinessKnowledgePath"] ??
            Path.Combine(AppContext.BaseDirectory, "Knowledge", "business-rules.v1.json");
        await using var stream = File.OpenRead(file);
        if (stream.Length > 524288) throw new InvalidDataException("The knowledge file exceeds its size limit.");
        var rules = await JsonSerializer.DeserializeAsync<ErpKnowledgeRule[]>(stream, new JsonSerializerOptions(JsonSerializerDefaults.Web), ct) ?? [];
        return Match(rules, text);
    }

    internal static IReadOnlyList<ErpKnowledgeRule> Match(IEnumerable<ErpKnowledgeRule> rules, string text)
    {
        var normalized = text.ToLowerInvariant();
        return rules.Where(rule => rule is { Status: "verified", Version: > 0, Terms.Length: > 0 } &&
                !string.IsNullOrWhiteSpace(rule.Id) && !string.IsNullOrWhiteSpace(rule.Source) &&
                DateOnly.TryParseExact(rule.ModifiedOn, "yyyy-MM-dd", out _))
            .Select(rule => (rule, score: rule.Terms.Count(term => !string.IsNullOrWhiteSpace(term) &&
                Regex.IsMatch(normalized, @"\b" + Regex.Escape(term.ToLowerInvariant()) + @"\b"))))
            .Where(item => item.score > 0).OrderByDescending(item => item.score)
            .ThenBy(item => item.rule.Id, StringComparer.Ordinal).Take(3).Select(item => item.rule).ToArray();
    }
}
