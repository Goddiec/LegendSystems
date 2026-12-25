using LegendSystems.API.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;

namespace LegendSystems.API.Controllers;

[ApiController]
[Authorize]
[Route("api/intelligence/catalogue")]
public sealed class IntelligenceCatalogueController : ControllerBase
{
    [HttpGet]
    [CompanyOperation("GET", "learning-administration", "page", "search")]
    public async Task<IActionResult> Catalogue(int page = 1, string? search = null, CancellationToken ct = default)
    {
        if (CompanyAssignedStores.Resolve(HttpContext) is not { ErpAdministrator: true }) return Forbid();
        if (page is < 1 or > 1000 || search is { Length: > 64 }) return BadRequest();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(12));
        var token = deadline.Token;
        await using var db = await CompanyOperationalConnection.OpenAsync(HttpContext,
            () => throw new InvalidOperationException("Company session required."), token);
        var tables = new Dictionary<string, string>(StringComparer.Ordinal);
        await using (var command = new MySqlCommand("""
            SELECT t.TABLE_NAME,t.TABLE_TYPE FROM information_schema.TABLES t
            WHERE BINARY t.TABLE_SCHEMA=BINARY DATABASE() AND
                (@search='' OR LOCATE(@search,t.TABLE_NAME)>0 OR EXISTS (
                    SELECT 1 FROM information_schema.COLUMNS c
                    WHERE BINARY c.TABLE_SCHEMA=BINARY t.TABLE_SCHEMA AND c.TABLE_NAME=t.TABLE_NAME
                    AND LOCATE(@search,c.COLUMN_NAME)>0))
            ORDER BY t.TABLE_NAME LIMIT 21 OFFSET @offset
            """, db) { CommandTimeout = 8 })
        {
            command.Parameters.AddWithValue("@search", search?.Trim() ?? "");
            command.Parameters.AddWithValue("@offset", (page - 1) * 20);
            await using var reader = await command.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token)) tables.Add(reader.GetString(0), reader.GetString(1));
        }
        var hasMore = tables.Count == 21;
        if (hasMore) tables.Remove(tables.Keys.Last());
        const string published = " IN (SELECT name FROM JSON_TABLE(@names, '$[*]' COLUMNS(name VARCHAR(64) PATH '$')) allowed)";
        async Task<IReadOnlyList<Dictionary<string, object>>> Metadata(string sql)
        {
            await using var query = new MySqlCommand(sql + published, db) { CommandTimeout = 8 };
            query.Parameters.AddWithValue("@names", System.Text.Json.JsonSerializer.Serialize(tables.Keys));
            await using var reader = await query.ExecuteReaderAsync(token);
            var rows = new List<Dictionary<string, object>>();
            while (await reader.ReadAsync(token))
            {
                var row = new Dictionary<string, object>();
                for (var i = 0; i < reader.FieldCount; i++)
                    if (!reader.IsDBNull(i)) row.Add(reader.GetName(i), reader.GetValue(i));
                rows.Add(row);
            }
            return rows;
        }
        Response.Headers.CacheControl = "no-store";
        return Ok(new
        {
            page, hasMore, tables = tables.Select(table => new { name = table.Key, kind = table.Value }).ToArray(),
            columns = await Metadata("""
                SELECT TABLE_NAME AS tableName,COLUMN_NAME AS columnName,DATA_TYPE AS dataType,
                       IS_NULLABLE AS nullable, ORDINAL_POSITION AS ordinal
                FROM information_schema.COLUMNS
                WHERE BINARY TABLE_SCHEMA=BINARY DATABASE() AND TABLE_NAME
                """),
            indexes = await Metadata("""
                SELECT TABLE_NAME AS tableName, INDEX_NAME AS indexName, COLUMN_NAME AS columnName,
                       NON_UNIQUE AS nonUnique, SEQ_IN_INDEX AS ordinal
                FROM information_schema.STATISTICS
                WHERE BINARY TABLE_SCHEMA=BINARY DATABASE() AND TABLE_NAME
                """),
            constraints = await Metadata("""
                SELECT c.TABLE_NAME AS tableName,c.CONSTRAINT_NAME AS constraintName,c.CONSTRAINT_TYPE AS kind,
                       k.COLUMN_NAME AS columnName,
                       CASE WHEN BINARY k.REFERENCED_TABLE_SCHEMA=BINARY DATABASE() THEN k.REFERENCED_TABLE_NAME END AS referencedTable,
                       CASE WHEN BINARY k.REFERENCED_TABLE_SCHEMA=BINARY DATABASE() THEN k.REFERENCED_COLUMN_NAME END AS referencedColumn,
                       k.ORDINAL_POSITION AS ordinal
                FROM information_schema.TABLE_CONSTRAINTS c LEFT JOIN information_schema.KEY_COLUMN_USAGE k
                ON c.CONSTRAINT_SCHEMA=k.CONSTRAINT_SCHEMA AND c.TABLE_NAME=k.TABLE_NAME AND c.CONSTRAINT_NAME=k.CONSTRAINT_NAME
                WHERE BINARY c.TABLE_SCHEMA=BINARY DATABASE() AND c.TABLE_NAME
                """)
        });
    }
}
