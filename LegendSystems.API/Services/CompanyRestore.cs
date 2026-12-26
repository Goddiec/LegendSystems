using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LegendSystems.API.Authentication;
using MySqlConnector;

namespace LegendSystems.API.Services;

internal sealed class CompanyRestoreException(string message) : InvalidOperationException(message);

// This format contains values only. Definitions, SQL programs and privileges
// remain outside application-managed restore.
internal static class CompanyRestore
{
    internal const int MaximumArchiveBytes = 32 * 1024 * 1024;
    private const int MaximumCellBytes = 256 * 1024;
    private const string HistoryTable = "tblschema_migrations";
    private const string Magic = "BOR1";
    private sealed record Column(string Name, string Type, string Definition, string? Charset, string? Collation,
        string Nullable, string Extra);
    private sealed record Table(string Name, Column[] Columns);
    private sealed record Rows(string Name, string?[][] Values);
    private sealed record Archive(int Version, ulong CompanyId, string Database, string Server, int Port,
        string Layout, Rows[] Tables);

    internal static byte[] ReadSigningKey(IConfiguration configuration)
    {
        try
        {
            var bytes = Convert.FromBase64String(configuration["CompanyBackup:RestoreSigningKey"] ?? "");
            if (bytes.Length == 32) return bytes;
        }
        catch (FormatException) { }
        throw new CompanyRestoreException("Configure a private 32-byte restore signing key before using restore.");
    }

    internal static async Task<byte[]> ExportAsync(MySqlConnectionStringBuilder settings, AssignmentCompany target,
        byte[] key, CancellationToken ct)
    {
        await using var db = await OpenAsync(settings, target, ct);
        await RequireMetadataVisibilityAsync(db, ct);
        var tables = await ReadLayoutAsync(db, ct);
        await LockAsync(db, tables, write: false, ct);
        tables = await VerifyLayoutUnderLockAsync(db, tables, ct);
        return await SnapshotAsync(db, target, tables, key, ct);
    }

    internal static async Task<string> RestoreAsync(MySqlConnectionStringBuilder settings, AssignmentCompany target,
        byte[] key, byte[] input, string checkpointDirectory, CancellationToken ct,
        Func<string, string?, Task>? reportStage = null)
    {
        var data = Decode(input, target, key);
        if (!Path.IsPathFullyQualified(checkpointDirectory) || !Directory.Exists(checkpointDirectory))
            throw new CompanyRestoreException("Configure a private existing recovery checkpoint directory.");

        if (reportStage is not null) await reportStage("Validating", null);
        await using var db = await OpenAsync(settings, target, ct);
        await RequireMetadataVisibilityAsync(db, ct);
        var tables = await ReadLayoutAsync(db, ct);
        ValidateRows(data, tables);
        if (data.Layout != await FingerprintAsync(db, tables, ct))
            throw new CompanyRestoreException("The backup layout or migration history differs from the destination.");

        var restored = tables.Where(table => table.Name != HistoryTable).ToArray();
        var stages = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (table, index) in restored.Select((table, index) => (table, index)))
        {
            var stage = "bo_restore_" + Guid.NewGuid().ToString("N");
            stages.Add(table.Name, stage);
            await ExecuteAsync(db, $"CREATE TEMPORARY TABLE {Quote(stage)} LIKE {Quote(table.Name)}", ct);
            await StageAsync(db, table, stage, data.Tables[index], ct);
        }

        if (reportStage is not null) await reportStage("WaitingForExclusiveAccess", null);
        await LockAsync(db, tables, write: true, ct);
        try
        {
            tables = await VerifyLayoutUnderLockAsync(db, tables, ct);
            if (data.Layout != await FingerprintAsync(db, tables, ct))
                throw new CompanyRestoreException("The destination changed while the restore was staged.");

            if (reportStage is not null) await reportStage("WritingCheckpoint", null);
            byte[] checkpoint = await SnapshotAsync(db, target, tables, key, ct);
            var checkpointName = $"company-{target.Id}-{Guid.NewGuid():N}.bor";
            var checkpointPath = Path.Combine(checkpointDirectory, checkpointName);
            var stagedCheckpoint = checkpointPath + ".partial";
            try
            {
                await using (var file = new FileStream(stagedCheckpoint, FileMode.CreateNew,
                    FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous | FileOptions.WriteThrough))
                {
                    await file.WriteAsync(checkpoint, ct);
                    await file.FlushAsync(ct);
                    file.Flush(flushToDisk: true);
                }
                File.Move(stagedCheckpoint, checkpointPath);
            }
            finally
            {
                if (File.Exists(stagedCheckpoint)) File.Delete(stagedCheckpoint);
            }

            if (reportStage is not null) await reportStage("Applying", checkpointName);
            foreach (var table in restored)
            {
                string columns = string.Join(", ", table.Columns.Select(column => Quote(column.Name)));
                await ExecuteAsync(db, $"DELETE FROM {Quote(table.Name)}", ct);
                await ExecuteAsync(db, $"INSERT INTO {Quote(table.Name)} ({columns}) SELECT {columns} FROM {Quote(stages[table.Name])}", ct);
            }
            if (reportStage is not null) await reportStage("Committing", checkpointName);
            await ExecuteAsync(db, "COMMIT", ct);
            return checkpointName;
        }
        catch
        {
            // Closing this non-pooled connection also rolls back if cancellation
            // or a connection loss prevents an explicit rollback.
            try { await ExecuteAsync(db, "ROLLBACK", CancellationToken.None, 5); }
            catch (Exception error) when (error is MySqlException or InvalidOperationException) { }
            throw;
        }
    }

    private static async Task<MySqlConnection> OpenAsync(MySqlConnectionStringBuilder settings, AssignmentCompany target,
        CancellationToken ct)
    {
        if (!MySqlEndpoint.SameHost(settings.Server, target.Server) || settings.Port != target.Port ||
            (settings.Server is not ("127.0.0.1" or "::1" or "localhost") && settings.SslMode != MySqlSslMode.VerifyFull) ||
            !Regex.IsMatch(target.Database, @"\A[A-Za-z0-9_]{1,64}\z") ||
            target.Database.ToLowerInvariant() is "mysql" or "sys" or "performance_schema" or "information_schema" or "backoffice_auth" or "dataprocessingcentre")
            throw new CompanyRestoreException("The restore target does not match the configured company endpoint.");

        var connection = new MySqlConnection(new MySqlConnectionStringBuilder(settings.ConnectionString)
        {
            Database = target.Database, Pooling = false, AllowLoadLocalInfile = false
        }.ConnectionString);
        try
        {
            await connection.OpenAsync(ct);
            await ExecuteAsync(connection, "SET SESSION time_zone = '+00:00', SESSION sql_mode = 'STRICT_ALL_TABLES,NO_AUTO_VALUE_ON_ZERO', SESSION lock_wait_timeout = 10", ct);
            return connection;
        }
        catch { await connection.DisposeAsync(); throw; }
    }

    private static async Task RequireMetadataVisibilityAsync(MySqlConnection db, CancellationToken ct)
    {
        // Without server-wide metadata visibility the account could miss an
        // incoming cross-schema FK or a trigger that writes elsewhere.
        var global = new HashSet<string>(StringComparer.Ordinal);
        await using var command = new MySqlCommand("SHOW GRANTS FOR CURRENT_USER()", db);
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            string grant = reader.GetString(0);
            if (grant.StartsWith("REVOKE ", StringComparison.Ordinal))
                throw new CompanyRestoreException("Restore cannot prove complete object visibility with partial MySQL revokes.");
            int end = grant.IndexOf(" ON *.* TO ", StringComparison.Ordinal);
            if (end > 6 && grant.StartsWith("GRANT ", StringComparison.Ordinal))
                foreach (string privilege in grant[6..end].Split(", ", StringSplitOptions.TrimEntries))
                    global.Add(privilege);
        }
        if (!global.Contains("ALL PRIVILEGES") &&
            !new[] { "SELECT", "TRIGGER", "EVENT", "SHOW VIEW" }.All(global.Contains))
            throw new CompanyRestoreException("Restore requires verified metadata visibility across the MySQL instance.");
    }

    private static async Task<Table[]> ReadLayoutAsync(MySqlConnection db, CancellationToken ct)
    {
        const string unsafeObjects = """
            SELECT
                (SELECT COUNT(*) FROM information_schema.TRIGGERS WHERE EVENT_OBJECT_SCHEMA=DATABASE())
              + (SELECT COUNT(*) FROM information_schema.EVENTS WHERE EVENT_SCHEMA=DATABASE())
              + (SELECT COUNT(*) FROM information_schema.ROUTINES WHERE ROUTINE_SCHEMA=DATABASE())
              + (SELECT COUNT(*) FROM information_schema.REFERENTIAL_CONSTRAINTS
                 WHERE CONSTRAINT_SCHEMA=DATABASE() OR UNIQUE_CONSTRAINT_SCHEMA=DATABASE())
              + (SELECT COUNT(*) FROM information_schema.VIEWS WHERE TABLE_SCHEMA=DATABASE() AND SECURITY_TYPE='DEFINER')
              + (SELECT COUNT(*) FROM information_schema.TABLES WHERE TABLE_SCHEMA=DATABASE()
                 AND TABLE_TYPE='BASE TABLE' AND (ENGINE IS NULL OR ENGINE <> 'InnoDB'))
            """;
        await using (var blocked = new MySqlCommand(unsafeObjects, db))
            if (Convert.ToInt64(await blocked.ExecuteScalarAsync(ct)) != 0)
                throw new CompanyRestoreException("Restore requires InnoDB tables without foreign keys, triggers, events, stored routines or DEFINER views.");

        const string sql = """
            SELECT c.TABLE_NAME,c.COLUMN_NAME,c.DATA_TYPE,c.COLUMN_TYPE,c.CHARACTER_SET_NAME,c.COLLATION_NAME,
                   c.IS_NULLABLE,c.EXTRA
            FROM information_schema.COLUMNS c JOIN information_schema.TABLES t
                ON t.TABLE_SCHEMA=c.TABLE_SCHEMA AND t.TABLE_NAME=c.TABLE_NAME
            WHERE c.TABLE_SCHEMA=DATABASE() AND t.TABLE_TYPE='BASE TABLE'
            ORDER BY BINARY c.TABLE_NAME,c.ORDINAL_POSITION
            """;
        var columns = new Dictionary<string, List<Column>>(StringComparer.Ordinal);
        await using var command = new MySqlCommand(sql, db);
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var name = reader.GetString(0);
            if (!columns.TryGetValue(name, out var list))
                columns.Add(name, list = []);
            var column = new Column(reader.GetString(1), reader.GetString(2), reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4), reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.GetString(6), reader.GetString(7));
            if (column.Extra.Contains("GENERATED", StringComparison.OrdinalIgnoreCase) ||
                column.Extra.Contains("INVISIBLE", StringComparison.OrdinalIgnoreCase) ||
                column.Type is not ("tinyint" or "smallint" or "mediumint" or "int" or "bigint" or "decimal" or "char" or
                    "varchar" or "tinytext" or "text" or "mediumtext" or "longtext" or "binary" or "varbinary" or
                    "tinyblob" or "blob" or "mediumblob" or "longblob" or "date" or "time" or "datetime" or "timestamp" or "year" or "enum" or "set") ||
                column.Charset is not (null or "ascii" or "latin1" or "utf8mb3" or "utf8mb4"))
                throw new CompanyRestoreException("A destination table uses a column type or charset unsupported by data restore.");
            list.Add(column);
        }
        if (columns.Count == 0 || columns.Keys.All(name => name == HistoryTable))
            throw new CompanyRestoreException("The company has no supported data tables.");
        return columns.Select(pair => new Table(pair.Key, [.. pair.Value])).ToArray();
    }

    private static async Task<Table[]> VerifyLayoutUnderLockAsync(MySqlConnection db, Table[] tables, CancellationToken ct)
    {
        var locked = await ReadLayoutAsync(db, ct);
        if (JsonSerializer.Serialize(locked) != JsonSerializer.Serialize(tables))
            throw new CompanyRestoreException("Company table definitions changed before exclusive access was acquired.");
        return locked;
    }

    private static async Task<string> FingerprintAsync(MySqlConnection db, Table[] tables, CancellationToken ct)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(tables));
        if (tables.Any(table => table.Name == HistoryTable))
        {
            await using var command = new MySqlCommand("SELECT version, checksum FROM tblschema_migrations ORDER BY version", db);
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(new[]
                { reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1) }));
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static async Task<byte[]> SnapshotAsync(MySqlConnection db, AssignmentCompany target, Table[] tables, byte[] key,
        CancellationToken ct)
    {
        var allRows = new List<Rows>();
        long estimated = 0;
        foreach (var table in tables.Where(table => table.Name != HistoryTable))
        {
            var rows = new List<string?[]>();
            string expressions = string.Join(", ", table.Columns.Select(column =>
                $"CASE WHEN OCTET_LENGTH({Quote(column.Name)}) > {MaximumCellBytes} THEN '!' ELSE HEX(CAST({Quote(column.Name)} AS BINARY)) END"));
            await using var command = new MySqlCommand($"SELECT {expressions} FROM {Quote(table.Name)}", db);
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var row = new string?[table.Columns.Length];
                for (int i = 0; i < row.Length; i++)
                {
                    string? value = reader.IsDBNull(i) ? null : reader.GetString(i);
                    if (value == "!") throw new CompanyRestoreException("A company field exceeds the recovery archive limit.");
                    row[i] = value;
                    estimated += (value?.Length ?? 4) + 5;
                }
                if (estimated > MaximumArchiveBytes)
                    throw new CompanyRestoreException("Company data exceeds the recovery archive limit.");
                rows.Add(row);
            }
            allRows.Add(new Rows(table.Name, [.. rows]));
        }
        var data = new Archive(1, target.Id, target.Database, MySqlEndpoint.CanonicalHost(target.Server)!.ToLowerInvariant(),
            target.Port, await FingerprintAsync(db, tables, ct), [.. allRows]);
        var payload = JsonSerializer.SerializeToUtf8Bytes(data);
        if (payload.Length > MaximumArchiveBytes - 36)
            throw new CompanyRestoreException("Company data exceeds the recovery archive limit.");
        var archive = new byte[payload.Length + 36];
        Encoding.ASCII.GetBytes(Magic).CopyTo(archive, 0);
        HMACSHA256.HashData(key, payload).CopyTo(archive, 4);
        payload.CopyTo(archive, 36);
        return archive;
    }

    private static Archive Decode(byte[] input, AssignmentCompany target, byte[] key)
    {
        if (input.Length is <= 36 or > MaximumArchiveBytes ||
            !input.AsSpan(0, 4).SequenceEqual("BOR1"u8) ||
            !CryptographicOperations.FixedTimeEquals(input.AsSpan(4, 32), HMACSHA256.HashData(key, input.AsSpan(36))))
            throw new CompanyRestoreException("The archive is invalid, unsigned or has been modified.");
        Archive? archive;
        try { archive = JsonSerializer.Deserialize<Archive>(input.AsSpan(36)); }
        catch (JsonException) { throw new CompanyRestoreException("The signed archive format is unsupported."); }
        if (archive is not { Version: 1 } || archive.CompanyId != target.Id || archive.Database != target.Database ||
            !MySqlEndpoint.SameHost(archive.Server, target.Server) || archive.Port != target.Port || archive.Tables is null)
            throw new CompanyRestoreException("The archive belongs to a different company or endpoint.");
        return archive;
    }

    private static void ValidateRows(Archive archive, Table[] tables)
    {
        var dataTables = tables.Where(table => table.Name != HistoryTable).ToArray();
        if (archive.Tables.Length != dataTables.Length)
            throw new CompanyRestoreException("The archive does not cover the complete company table set.");
        for (int i = 0; i < dataTables.Length; i++)
        {
            var archiveTable = archive.Tables[i];
            var table = dataTables[i];
            if (archiveTable is null || archiveTable.Name != table.Name || archiveTable.Values is null)
                throw new CompanyRestoreException("An archive table does not match the destination.");
            foreach (var row in archiveTable.Values)
            {
                if (row is null || row.Length != table.Columns.Length || row.Any(value =>
                    value is not null && (value.Length > MaximumCellBytes * 2 || value.Length % 2 != 0 || !value.All(Uri.IsHexDigit))))
                    throw new CompanyRestoreException("The archive contains an invalid row or value.");
            }
        }
    }

    private static async Task StageAsync(MySqlConnection db, Table table, string stage, Rows source, CancellationToken ct)
    {
        var columns = string.Join(", ", table.Columns.Select(column => Quote(column.Name)));
        var values = string.Join(", ", table.Columns.Select((column, index) =>
            column.Charset is { } charset ? $"CONVERT(@p{index} USING {charset})" : $"@p{index}"));
        await using var command = new MySqlCommand($"INSERT INTO {Quote(stage)} ({columns}) VALUES ({values})", db);
        foreach (int index in Enumerable.Range(0, table.Columns.Length))
            command.Parameters.Add(new MySqlParameter($"@p{index}", MySqlDbType.VarBinary));
        foreach (var row in source.Values)
        {
            for (int i = 0; i < row.Length; i++)
            {
                if (row[i] is not { } value) { command.Parameters[i].Value = DBNull.Value; continue; }
                var bytes = Convert.FromHexString(value);
                var column = table.Columns[i];
                if (column.Charset is null && column.Type is not ("binary" or "varbinary" or "tinyblob" or "blob" or "mediumblob" or "longblob"))
                {
                    command.Parameters[i].MySqlDbType = MySqlDbType.VarChar;
                    command.Parameters[i].Value = Encoding.ASCII.GetString(bytes);
                }
                else command.Parameters[i].Value = bytes;
            }
            await command.ExecuteNonQueryAsync(ct);
        }
    }

    private static async Task LockAsync(MySqlConnection db, Table[] tables, bool write, CancellationToken ct)
    {
        // START TRANSACTION would release these server-side table locks.
        await ExecuteAsync(db, "SET autocommit=0", ct);
        string mode = write ? "WRITE" : "READ";
        await ExecuteAsync(db, "LOCK TABLES " + string.Join(", ", tables.Select(table => $"{Quote(table.Name)} {mode}")), ct, 15);
    }

    private static string Quote(string identifier) => "`" + identifier.Replace("`", "``", StringComparison.Ordinal) + "`";

    private static async Task ExecuteAsync(MySqlConnection db, string sql, CancellationToken ct, int timeout = 120)
    {
        await using var command = new MySqlCommand(sql, db) { CommandTimeout = timeout };
        await command.ExecuteNonQueryAsync(ct);
    }
}
