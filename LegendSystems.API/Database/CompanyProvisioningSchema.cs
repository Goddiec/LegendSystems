using System.Text.RegularExpressions;
using LegendSystems.API.Controllers;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;

namespace LegendSystems.API.Database;

internal sealed class CompanyProvisioningSchema
{
    private static readonly HashSet<string> ReferenceSeeds = new(StringComparer.OrdinalIgnoreCase)
    {
        "tbldescription",
        "tblincoterms", "tblledgerparameters"
    };

    internal async Task BuildAsync(MySqlConnection db, Action<string, int, int> progress, CancellationToken ct)
    {
        await Execute(db, "SET SESSION FOREIGN_KEY_CHECKS=0;", ct);
        var index = 0;
        var tables = NewCompanyController.GetInitialSchemaScripts();
        var definitions = NewCompanyController.GetScripts();
        var total = tables.Count + definitions.Count;
        try
        {
            progress("Creating ERP tables", index, total);
            foreach (var statement in tables)
            {
                await ApplyAtAsync(db, statement, index + 1, ct);
                progress("Creating ERP tables", ++index, total);
            }
            await NewCompanyController.EnsureColumnExistsAsync(db, "tblrental", "country", "VARCHAR(45) NULL AFTER `Type`");
            progress("Creating views, triggers and ERP definitions", index, total);
            foreach (var statement in definitions)
            {
                await ApplyAtAsync(db, statement, index + 1, ct);
                progress("Creating views, triggers and ERP definitions", ++index, total);
            }
        }
        finally
        {
            if (db.State == System.Data.ConnectionState.Open)
                await Execute(db, "SET SESSION FOREIGN_KEY_CHECKS=1;", CancellationToken.None);
        }
    }

    private static async Task ApplyAtAsync(MySqlConnection db, string statement, int ordinal, CancellationToken ct)
    {
        try { await ApplyAsync(db, statement, ct); }
        catch (MySqlException error)
        {
            throw new CompanySchemaException(ordinal, $"MySql{error.Number}");
        }
        catch (InvalidOperationException error)
        {
            throw new CompanySchemaException(ordinal, error.Message.StartsWith("Unapproved", StringComparison.Ordinal)
                ? "RejectedStatement" : "InvalidOperation");
        }
    }

    internal static async Task ApplyMigrationsAsync(MySqlConnection db)
    {
        var migrator = new DatabaseMigrationService(new ConfigurationBuilder().Build(),
            NullLogger<DatabaseMigrationService>.Instance);
        await migrator.InitializeProvisionedSchemaAsync(db);
    }

    private static async Task ApplyAsync(MySqlConnection db, string statement, CancellationToken ct)
    {
        var sql = statement.Trim();
        if (sql.Length == 0) return;
        if (Regex.IsMatch(sql, @"\b(?:USE\s+`?\w+|(?:CREATE|DROP|ALTER)\s+(?:DATABASE|SCHEMA|USER)\b|GRANT\s|DEFINER\s*=|SET\s+(?:GLOBAL|PERSIST)|INTO\s+(?:OUTFILE|DUMPFILE)|LOAD\s+DATA|ENGINE\s*=\s*FEDERATED)", RegexOptions.IgnoreCase))
            throw new InvalidOperationException("Unapproved legacy schema operation.");

        var insert = Regex.Match(sql, @"^INSERT(?:\s+IGNORE)?\s+INTO\s+`?(\w+)", RegexOptions.IgnoreCase);
        var definition = Regex.IsMatch(sql, @"^(?:(?:DROP\s+(?:PROCEDURE|TRIGGER)\b[^;]*;\s*)?CREATE\s+(?:PROCEDURE|TRIGGER))\b",
            RegexOptions.IgnoreCase);
        var targets = Regex.Matches(sql, @"\bINSERT(?:\s+IGNORE)?\s+INTO\s+`?(\w+)", RegexOptions.IgnoreCase);
        if (!definition && targets.Any(match => !ReferenceSeeds.Contains(match.Groups[1].Value))) return;
        if (insert.Success)
        {
            if (insert.Groups[1].Value.Equals("tblledgerparameters", StringComparison.OrdinalIgnoreCase) &&
                Convert.ToInt32(await Scalar(db, "SELECT COUNT(*) FROM tblledgerparameters", ct)) != 0) return;
        }
        else if (!Regex.IsMatch(sql, @"^(?:CREATE|ALTER|DROP|SET|PREPARE|EXECUTE|DEALLOCATE)\b", RegexOptions.IgnoreCase))
        {
            // Customer-specific DML is excluded from the central provisioning profile.
            return;
        }

        await ApplyLegacyAlterAsync(db, NewCompanyController.MakeCreateTableIfNotExists(sql), ct);
    }

    private static async Task ApplyLegacyAlterAsync(MySqlConnection db, string sql, CancellationToken ct)
    {
        var alter = Regex.Match(sql, @"\A(?<head>ALTER\s+TABLE\s+(?<table>[\x60\w]+)\s+)(?<clauses>.*?);?\s*\z",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);
        if (!alter.Success) { await Execute(db, sql, ct); return; }
        var clauses = SplitAlterClauses(alter.Groups["clauses"].Value);
        for (var retries = Math.Max(8, clauses.Count * 3); retries > 0; retries--)
        {
            try
            {
                await Execute(db, alter.Groups["head"].Value + string.Join(", ", clauses), ct);
                return;
            }
            catch (MySqlException error) when (error.Number is 1060 or 1061 or 1068 or 1091)
            {
                if (error.Number == 1068)
                {
                    var primary = clauses.FindIndex(part => Regex.IsMatch(part, @"^ADD\s+PRIMARY\s+KEY\s*\(",
                        RegexOptions.IgnoreCase));
                    if (primary < 0 || clauses.Any(part => part.StartsWith("DROP PRIMARY KEY", StringComparison.OrdinalIgnoreCase)))
                        throw;
                    clauses.Insert(primary, "DROP PRIMARY KEY");
                    continue;
                }
                var name = Regex.Match(error.Message, "'(?<name>[a-zA-Z0-9_]+)'").Groups["name"].Value;
                if (name.Length == 0) throw;
                var identifier = $@"(?:\x60{Regex.Escape(name)}\x60|{Regex.Escape(name)})(?=\s|\(|$)";
                var pattern = error.Number switch
                {
                    1060 => $@"^ADD\s+(?:COLUMN\s+)?{identifier}",
                    1061 => $@"^ADD\s+(?:UNIQUE\s+)?(?:INDEX|KEY)\s+{identifier}",
                    _ => $@"^DROP\s+(?:(?:COLUMN|INDEX|KEY|FOREIGN KEY)\s+)?{identifier}"
                };
                if (error.Number == 1091 && name == "PRIMARY") pattern = @"^DROP\s+PRIMARY\s+KEY\s*$";
                var index = clauses.FindIndex(part => Regex.IsMatch(part, pattern, RegexOptions.IgnoreCase));
                if (index < 0 && error.Number == 1060)
                {
                    var rename = new Regex($@"^CHANGE\s+(?:COLUMN\s+)?(?<source>[\x60\w]+)\s+{identifier}",
                        RegexOptions.IgnoreCase);
                    index = clauses.FindIndex(part => rename.IsMatch(part));
                    if (index >= 0)
                    {
                        var table = alter.Groups["table"].Value;
                        if (Convert.ToInt32(await Scalar(db, $"SELECT EXISTS(SELECT 1 FROM {table})", ct)) != 0) throw;
                        var match = rename.Match(clauses[index]);
                        var source = match.Groups["source"].Value;
                        clauses[index] = $"MODIFY COLUMN \x60{name}\x60" + clauses[index][match.Length..];
                        clauses.Insert(index, $"DROP COLUMN {source}");
                        continue;
                    }
                }
                if (index < 0) throw;
                if (error.Number == 1060)
                    clauses[index] = Regex.Replace(clauses[index], @"^ADD\s+(?:COLUMN\s+)?", "MODIFY COLUMN ",
                        RegexOptions.IgnoreCase);
                else if (error.Number == 1061)
                    clauses.Insert(index, $"DROP INDEX \x60{name}\x60");
                else
                    clauses.RemoveAt(index);
                if (clauses.Count == 0) return;
            }
            catch (MySqlException error) when (error.Number == 1118 &&
                Regex.IsMatch(alter.Groups["head"].Value, @"\b[\x60]?tblparameters[\x60]?\s*$", RegexOptions.IgnoreCase))
            {
                using var query = new MySqlCommand("""
                    SELECT c.COLUMN_NAME,c.COLUMN_DEFAULT,c.CHARACTER_SET_NAME,c.COLLATION_NAME
                    FROM information_schema.COLUMNS c
                    WHERE c.TABLE_SCHEMA=DATABASE() AND c.TABLE_NAME='tblparameters'
                        AND c.COLUMN_NAME IN ('InvoiceMsg3','StatementComment','StatementMsg','emailbody','email_body','default_remarks')
                        AND c.DATA_TYPE='varchar' AND c.IS_NULLABLE='YES'
                        AND (c.COLUMN_DEFAULT IS NULL OR c.COLUMN_DEFAULT='')
                        AND NOT EXISTS(SELECT 1 FROM information_schema.STATISTICS s WHERE s.TABLE_SCHEMA=DATABASE()
                           AND s.TABLE_NAME=c.TABLE_NAME AND s.COLUMN_NAME=c.COLUMN_NAME)
                    """, db);
                var offPage = new List<string>();
                await using (var rows = await query.ExecuteReaderAsync(ct))
                {
                    while (await rows.ReadAsync(ct))
                    {
                        var charset = rows.GetString(2);
                        var collation = rows.GetString(3);
                        if (!Regex.IsMatch(charset, @"^[a-zA-Z0-9_]+$") || !Regex.IsMatch(collation, @"^[a-zA-Z0-9_]+$")) throw;
                        offPage.Add($"MODIFY COLUMN \x60{rows.GetString(0)}\x60 TEXT CHARACTER SET {charset} COLLATE {collation} NULL" +
                            (rows.IsDBNull(1) ? "" : " DEFAULT ('')"));
                    }
                }
                if (offPage.Count == 0) throw;
                await Execute(db, "ALTER TABLE tblparameters " + string.Join(", ", offPage), ct);
            }
        }
        throw new InvalidOperationException("The legacy ALTER could not be reconciled.");
    }

    private static List<string> SplitAlterClauses(string text)
    {
        var result = new List<string>();
        var depth = 0;
        var start = 0;
        char quote = '\0';
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (quote != '\0')
            {
                if (ch == '\\') i++;
                else if (ch == quote) quote = '\0';
            }
            else if (ch is '\'' or '"' or '\x60') quote = ch;
            else if (ch == '(') depth++;
            else if (ch == ')') depth--;
            else if (ch == ',' && depth == 0)
            {
                result.Add(text[start..i].Trim());
                start = i + 1;
            }
        }
        result.Add(text[start..].Trim());
        return result;
    }

    internal static async Task<object?> Scalar(MySqlConnection db, string sql, CancellationToken ct)
    {
        await using var command = new MySqlCommand(sql, db);
        return await command.ExecuteScalarAsync(ct);
    }

    internal static async Task Execute(MySqlConnection db, string sql, CancellationToken ct)
    {
        await using var command = new MySqlCommand(sql, db);
        await command.ExecuteNonQueryAsync(ct);
    }
}

internal sealed class CompanySchemaException(int ordinal, string outcome)
    : InvalidOperationException($"LegacySql{ordinal}{outcome}");
