using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LegendSystems.API.Authentication;
using MySqlConnector;

namespace LegendSystems.API.Services;

internal sealed record IntelligenceSavedTurn(string Question, IntelligencePlan Plan, IntelligenceResult Result);
internal sealed record IntelligenceChatEntry(string Id, string Title, DateTime Updated, bool Pinned, bool Archived);

internal sealed class IntelligenceHistory(CompanyRegistry registry, IConfiguration configuration)
{
    internal static string Stamp(CompanyScope scope) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        JsonSerializer.Serialize(new
        {
            format = 2, scope.ErpUser, scope.ErpGroupId, scope.ErpAdministrator, scope.ErpExplorer,
            stores = scope.Stores.Order(StringComparer.Ordinal),
            permissions = scope.Permissions.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
        }))));

    internal static bool IsSensitive(string text) => System.Text.RegularExpressions.Regex.IsMatch(text,
        @"password|api[ _-]?key|secret|bearer|access[ _-]?token|-----BEGIN|\beyJ[\w-]+\.[\w-]+\.[\w-]+|\bsk-[\w-]{12,}",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    private async Task<MySqlConnection> Open(CompanyScope scope, CancellationToken ct) =>
        await registry.OpenOperationalAsync(scope.Company, ct) ?? throw new InvalidOperationException("A company connection is required.");

    private MySqlCommand Command(MySqlConnection db, CompanyScope scope, string sql, Guid? id = null)
    {
        var command = new MySqlCommand(sql, db) { CommandTimeout = 8 };
        command.Parameters.AddWithValue("@company", scope.Company.Id);
        command.Parameters.AddWithValue("@user", scope.CentralUser);
        command.Parameters.AddWithValue("@stamp", Stamp(scope));
        command.Parameters.AddWithValue("@id", id?.ToString("D"));
        command.Parameters.AddWithValue("@days", Math.Clamp(configuration.GetValue("Intelligence:HistoryRetentionDays", 90), 1, 365));
        return command;
    }

    private const string Owner = " company_id=@company AND user_id=@user ";
    private const string Accessible = Owner + " AND access_stamp=@stamp AND updated_at >= UTC_TIMESTAMP(6) - INTERVAL @days DAY ";

    internal async Task<bool> Append(CompanyScope scope, Guid chat, IntelligenceSavedTurn turn, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(turn);
        if (json.Length > 65536 || IsSensitive(json)) return false;
        await using var db = await Open(scope, ct);
        await using (var cleanup = Command(db, scope, "DELETE FROM tblintelligencehistory WHERE " + Owner +
            " AND updated_at < UTC_TIMESTAMP(6) - INTERVAL @days DAY"))
            await cleanup.ExecuteNonQueryAsync(ct);
        await using var command = Command(db, scope, """
            INSERT INTO tblintelligencehistory (company_id,user_id,chat_id,access_stamp,title,turns,updated_at)
            VALUES (@company,@user,@id,@stamp,@title,JSON_ARRAY(CAST(@turn AS JSON)),UTC_TIMESTAMP(6))
            ON DUPLICATE KEY UPDATE
              updated_at=IF(access_stamp=@stamp AND JSON_LENGTH(turns)<40,UTC_TIMESTAMP(6),updated_at),
              turns=IF(access_stamp=@stamp AND JSON_LENGTH(turns)<40,JSON_ARRAY_APPEND(turns,'$',CAST(@turn AS JSON)),turns)
            """, chat);
        var title = string.Join(' ', turn.Question.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        command.Parameters.AddWithValue("@title", title[..Math.Min(100, title.Length)]);
        command.Parameters.AddWithValue("@turn", json);
        return await command.ExecuteNonQueryAsync(ct) > 0;
    }

    internal async Task<IntelligenceSavedTurn[]?> Read(CompanyScope scope, Guid chat, CancellationToken ct)
    {
        await using var db = await Open(scope, ct);
        await using var command = Command(db, scope, "SELECT turns FROM tblintelligencehistory WHERE " + Accessible + " AND chat_id=@id", chat);
        return await command.ExecuteScalarAsync(ct) is string json ? JsonSerializer.Deserialize<IntelligenceSavedTurn[]>(json) : null;
    }

    internal async Task<IReadOnlyList<IntelligenceChatEntry>> List(CompanyScope scope, int page, string search, CancellationToken ct)
    {
        await using var db = await Open(scope, ct);
        await using var command = Command(db, scope, """
            SELECT chat_id,title,updated_at,pinned,archived FROM tblintelligencehistory WHERE
            """ + Accessible + """
             AND (@search='' OR LOCATE(@search,title)>0 OR LOCATE(@search,CAST(JSON_EXTRACT(turns,'$[*].Question') AS CHAR))>0)
             ORDER BY archived,pinned DESC,updated_at DESC,chat_id LIMIT 20 OFFSET @offset
            """);
        command.Parameters.AddWithValue("@search", search);
        command.Parameters.AddWithValue("@offset", (page - 1) * 20);
        await using var reader = await command.ExecuteReaderAsync(ct);
        var rows = new List<IntelligenceChatEntry>();
        while (await reader.ReadAsync(ct))
            rows.Add(new(Convert.ToString(reader.GetValue(0))!, reader.GetString(1),
                DateTime.SpecifyKind(reader.GetDateTime(2), DateTimeKind.Utc), reader.GetBoolean(3), reader.GetBoolean(4)));
        return rows;
    }

    internal async Task<bool> Update(CompanyScope scope, Guid chat, string? title, bool? pinned, bool? archived, CancellationToken ct)
    {
        await using var db = await Open(scope, ct);
        await using var command = Command(db, scope, """
            UPDATE tblintelligencehistory SET title=COALESCE(@title,title), pinned=COALESCE(@pinned,pinned),
                archived=COALESCE(@archived,archived) WHERE
            """ + Accessible + " AND chat_id=@id", chat);
        command.Parameters.AddWithValue("@title", title);
        command.Parameters.AddWithValue("@pinned", pinned);
        command.Parameters.AddWithValue("@archived", archived);
        return await command.ExecuteNonQueryAsync(ct) > 0;
    }

    internal async Task Delete(CompanyScope scope, Guid chat, CancellationToken ct)
    {
        await using var db = await Open(scope, ct);
        await using var command = Command(db, scope, "DELETE FROM tblintelligencehistory WHERE " + Owner + " AND chat_id=@id", chat);
        await command.ExecuteNonQueryAsync(ct);
    }
}
