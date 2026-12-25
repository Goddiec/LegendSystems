using System.Text.RegularExpressions;
using LegendSystems.API.Authentication;
using MySqlConnector;

namespace LegendSystems.API.Services;

internal sealed record IntelligenceUserFilter(string? Status, string? Group);

internal static class IntelligenceUserDirectory
{
    private static readonly Regex Request = new(
        @"^(?:(?:list|show|find|give)(?: me)? (?:all (?:the )?|the )?|which |who are (?:all )?the )?(?:(?<before>active|blocked|administrative|administrator) )?(?:system )?users?(?: (?:in the system|in this company|are (?<after>active|blocked|administrators)|(?:in|belong(?:ing)? to) (?:the )?(?:user )?group (?<group>[\p{L}\p{N}][\p{L}\p{N} _-]{0,63})))?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static IntelligenceUserFilter? Interpret(string question)
    {
        var match = Request.Match(Regex.Replace(question.Trim().TrimEnd('?', '.', '!'), @"\s+", " "));
        if (!match.Success || (match.Groups["before"].Success && match.Groups["after"].Success)) return null;
        var status = (match.Groups["before"].Success ? match.Groups["before"].Value : match.Groups["after"].Value).ToLowerInvariant();
        return new(status.Length == 0 ? null : status, match.Groups["group"].Success ? match.Groups["group"].Value : null);
    }

    internal static async Task<IntelligenceResult> SearchAsync(HttpContext context, DateOnly today,
        IntelligenceUserFilter filter, int page, CancellationToken ct)
    {
        if (CompanyAssignedStores.Resolve(context) is not { } scope ||
            !IntelligenceCapability.Allows(scope, "users"))
            throw new InvalidOperationException("User administration is required.");
        const int size = 50;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(12));
        var token = deadline.Token;
        await using var db = await CompanyOperationalConnection.OpenAsync(context,
            () => throw new InvalidOperationException("A validated company session is required."), token);
        await using var transaction = await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, isReadOnly: true, token);
        var source = " FROM tblusers u WHERE NULLIF(TRIM(u.username),'') IS NOT NULL" +
            (filter.Status switch
            {
                "blocked" => " AND COALESCE(u.blocked,0)<>0",
                "active" => " AND COALESCE(u.blocked,0)=0",
                "administrative" or "administrator" or "administrators" => " AND COALESCE(u.admin,0)<>0",
                _ => ""
            }) + (filter.Group is null ? "" :
                " AND EXISTS (SELECT 1 FROM tblusergroups g WHERE g.code=u.group_id AND (g.name=@group OR CAST(g.code AS CHAR)=@group))");
        MySqlCommand Command(string sql)
        {
            var command = new MySqlCommand(sql, db, transaction) { CommandTimeout = 8 };
            if (filter.Group is not null) command.Parameters.AddWithValue("@group", filter.Group);
            return command;
        }
        await using var countCommand = Command("SELECT COUNT(*)" + source);
        var count = Convert.ToInt32(await countCommand.ExecuteScalarAsync(token));
        await using var query = Command("""
            SELECT u.username, COALESCE(u.description,''), COALESCE(u.blocked,0),
                (SELECT MIN(NULLIF(TRIM(g.name),'')) FROM tblusergroups g WHERE g.code=u.group_id)
            """ + source + " ORDER BY u.username,u.code LIMIT @size OFFSET @offset");
        query.Parameters.AddWithValue("@size", size);
        query.Parameters.AddWithValue("@offset", (page - 1) * size);
        var rows = new List<IntelligenceRow>();
        await using var reader = await query.ExecuteReaderAsync(token);
        while (await reader.ReadAsync(token))
            rows.Add(new(reader.GetString(0), 0, reader.GetString(1), GroupName: reader.IsDBNull(3) ? null : reader.GetString(3),
                AccountStatus: reader.GetInt32(2) == 0 ? "Active" : "Blocked"));
        return new("users", "users", today, today.AddDays(1), null, null, null, null,
            "ERP accounts in the selected company, visible to user account administrators.",
            [], rows, MatchCount: count, Page: page, PageSize: size);
    }
}
