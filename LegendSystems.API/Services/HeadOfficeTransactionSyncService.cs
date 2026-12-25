using System.Data;
using System.Text.RegularExpressions;
using MySqlConnector;

namespace LegendSystems.API.Services;

public sealed record HoSyncResult(int Sources, int Transferred, int Failed, IReadOnlyList<string> Errors);

/// <summary>
/// Copies each completed store document to the HO reporting tables and updates source ho_sales.
/// One MySQL connection, one InnoDB transaction per document, spanning the two schemas.
/// The target copy is marked import_status=2 so the HO posting worker will not repost it.
/// </summary>
public sealed class HeadOfficeTransactionSyncService(
    IConfiguration configuration,
    ILogger<HeadOfficeTransactionSyncService> logger)
{
    private static readonly Regex SchemaPattern = new(@"\A[A-Za-z0-9_]{1,64}\z", RegexOptions.Compiled);
    private const string LockName = "IQora.HeadOffice.TransactionSync.v1";

    private static string Quote(string identifier)
    {
        if (!SchemaPattern.IsMatch(identifier))
            throw new InvalidOperationException("The configured database name is invalid.");
        return $"`{identifier}`";
    }

    private string HeadOfficeSchema => configuration["HeadOfficeSync:DatabaseName"] is { } schema && SchemaPattern.IsMatch(schema)
        ? schema : throw new InvalidOperationException("HeadOfficeSync:DatabaseName must name the existing HO database.");

    public bool Enabled => configuration.GetValue<bool>("HeadOfficeSync:Enabled");

    public async Task<HoSyncResult> RunCycleAsync(CancellationToken ct)
    {
        if (!Enabled) return new(0, 0, 0, new[] { "HeadOfficeSync is disabled." });
        var builder = new MySqlConnectionStringBuilder(configuration.GetConnectionString("DefaultConnection")
            ?? throw new InvalidOperationException("DefaultConnection is missing."));
        if (builder.Server is not ("localhost" or "127.0.0.1" or "::1") && builder.SslMode != MySqlSslMode.VerifyFull)
            throw new InvalidOperationException("Remote MySQL connections require verified TLS.");
        builder.AllowLoadLocalInfile = false;
        builder.AllowUserVariables = true;
        builder.DefaultCommandTimeout = 120;
        builder.Database = HeadOfficeSchema;
        var ho = Quote(HeadOfficeSchema);

        await using var db = new MySqlConnection(builder.ConnectionString);
        await db.OpenAsync(ct);
        await using (var lockCmd = new MySqlCommand("SELECT GET_LOCK(@name,0)", db))
        {
            lockCmd.Parameters.AddWithValue("@name", LockName);
            if (Convert.ToInt32(await lockCmd.ExecuteScalarAsync(ct)) != 1)
                return new(0, 0, 0, new[] { "Another sync worker currently owns the lock." });
        }

        var transferred = 0;
        var failed = 0;
        var sourcesProcessed = 0;
        var errors = new List<string>();
        try
        {
            var sources = new List<(string Schema, string Store)>();
            await using (var cmd = new MySqlCommand($"SELECT source_schema,store FROM {ho}.tblhosyncsources WHERE enabled=1 ORDER BY id", db))
            await using (var rows = await cmd.ExecuteReaderAsync(ct))
                while (await rows.ReadAsync(ct)) sources.Add((rows.GetString(0), rows.IsDBNull(1) ? "" : rows.GetString(1).Trim()));

            foreach (var source in sources)
            {
                var schema = source.Schema;
                var targetStore = source.Store;
                ct.ThrowIfCancellationRequested();
                if (!SchemaPattern.IsMatch(schema) || string.Equals(schema, HeadOfficeSchema, StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add("Invalid or self-referencing source entry in registry.");
                    failed++;
                    continue;
                }
                if (string.IsNullOrWhiteSpace(targetStore) || targetStore.Length > 45)
                {
                    logger.LogWarning("HO sync skipped source {Schema} because tblhosyncsources.store is missing or invalid.", schema);
                    errors.Add($"{schema}: tblhosyncsources.store must contain the target HO store code.");
                    failed++;
                    continue;
                }
                // The administrator-maintained HO allowlist is authoritative.
                // No Works Admin company-registration or licence-status lookup is performed.
                // All cross-schema reads use the same approved MySQL connection.
                sourcesProcessed++;
                var src = Quote(schema);
                List<long> pending = new();
                var perSource = Math.Clamp(configuration.GetValue<int?>("HeadOfficeSync:BatchSize") ?? 50, 1, 500);
                await using (var list = new MySqlCommand($"""
                    SELECT ID FROM {src}.tblsalesheader
                    WHERE ho_sales=0 AND import_status=2 AND doc_type IN (1,2,5,6)
                    ORDER BY ID LIMIT @limit
                    """, db))
                {
                    list.Parameters.AddWithValue("@limit", perSource);
                    await using var rows = await list.ExecuteReaderAsync(ct);
                    while (await rows.ReadAsync(ct)) pending.Add(rows.GetInt64(0));
                }
                foreach (var headerId in pending)
                {
                    try
                    {
                        if (await TransferAsync(db, schema, targetStore, headerId, ct)) transferred++;
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        failed++;
                        logger.LogError(ex, "HO sync failed for {Schema} document ID {HeaderId}", schema, headerId);
                        errors.Add($"{schema}: header ID {headerId} failed. Check the server logs.");
                    }
                }
            }
        }
        finally
        {
            try
            {
                await using var release = new MySqlCommand("SELECT RELEASE_LOCK(@name)", db);
                release.Parameters.AddWithValue("@name", LockName);
                await release.ExecuteScalarAsync(CancellationToken.None);
            }
            catch (Exception ex) { logger.LogWarning(ex, "HO sync lock release failed; MySQL will release it on disconnect."); }
        }
        return new(sourcesProcessed, transferred, failed, errors.Take(20).ToArray());
    }

    private static async Task<bool> TransferAsync(MySqlConnection db, string schema, string targetStore, long id, CancellationToken ct)
    {
        var src = Quote(schema);
        // The current selected database is HO, all INSERT/UPDATE commands share this same connection and transaction.
        var ho = Quote(db.Database);
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        try
        {
            string docNumber;
            int docType;
            int hoSales;
            await using (var cmd = new MySqlCommand($"""
                SELECT doc_number,doc_type,COALESCE(ho_sales,0),COALESCE(import_status,0) FROM {src}.tblsalesheader
                WHERE ID=@id FOR UPDATE
                """, db, tx))
            {
                cmd.Parameters.AddWithValue("@id", id);
                await using var r = await cmd.ExecuteReaderAsync(ct);
                if (!await r.ReadAsync(ct)) return false;
                docNumber = r.IsDBNull(0) ? "" : r.GetString(0);
                docType = r.GetInt32(1);
                hoSales = r.GetInt32(2);
                if (r.GetInt32(3) != 2) return false; // Never copy an unfinished local posting.
            }
            if (hoSales != 0 || docType is not (1 or 2 or 5 or 6)) return false;
            if (string.IsNullOrWhiteSpace(docNumber))
                throw new InvalidOperationException("Source document number is missing.");

            // The HEADER is the only source-of-truth for selection.  Copy ALL rows with
            // this doc_number, even if individual lines were previously flagged ho_sales=1.
            int lineCount;
            await using (var check = new MySqlCommand($"""
                SELECT ID FROM {src}.tblsaleslines WHERE doc_number=@doc ORDER BY ID FOR UPDATE
                """, db, tx))
            {
                check.Parameters.AddWithValue("@doc", docNumber);
                lineCount = 0;
                await using var rows = await check.ExecuteReaderAsync(ct);
                while (await rows.ReadAsync(ct))
                    checked { lineCount++; }
            }
            if (lineCount == 0)
                throw new InvalidOperationException("Source document has no lines. Refusing header-only transfer.");

            // Preserve the source document number, but override the destination store on BOTH
            // HO header and HO lines using fuse_demo.tblhosyncsources.store (the registry mapping).
            // This is intentionally independent of the store value recorded on source transactions.
            // Preserve the store's original document number in both HO tables and the audit manifest.
            // Duplicates are not renamed or silently overwritten: a target constraint failure rolls
            // back the document and leaves source ho_sales=0 for the administrator to resolve.
            var hoDoc = docNumber;

            await using (var lookup = new MySqlCommand($"""
                SELECT ho_document_number,source_line_count FROM {ho}.tblhosyncdocuments
                WHERE source_schema=@schema AND source_header_id=@id FOR UPDATE
                """, db, tx))
            {
                lookup.Parameters.AddWithValue("@schema", schema);
                lookup.Parameters.AddWithValue("@id", id);
                await using var r = await lookup.ExecuteReaderAsync(ct);
                if (await r.ReadAsync(ct))
                {
                    if (r.GetString(0) != hoDoc || r.GetInt32(1) != lineCount)
                        throw new InvalidOperationException("Existing HO transfer manifest has a different destination document number or line count; historical transfers are not automatically renamed.");
                    // This should never be needed in normal operation because source flag and manifest are atomic.
                    await r.DisposeAsync();
                    await VerifyTargetAsync(db, tx, ho, hoDoc, targetStore, lineCount, ct);
                    await MarkSourceAsync(db, tx, src, id, docNumber, lineCount, ct);
                    await VerifyTargetAsync(db, tx, ho, hoDoc, targetStore, lineCount, ct);
                    await tx.CommitAsync(ct);
                    return true;
                }
            }

            // Never overwrite an existing HO transaction with the same original number.
            // The operator is responsible for resolving duplicate document numbers across stores.
            await using (var duplicate = new MySqlCommand($"SELECT COUNT(*) FROM {ho}.tblsalesheader WHERE doc_number=@doc", db, tx))
            {
                duplicate.Parameters.AddWithValue("@doc", hoDoc);
                if (Convert.ToInt64(await duplicate.ExecuteScalarAsync(ct)) > 0)
                    throw new InvalidOperationException($"HO already contains document '{hoDoc}'. Resolve the duplicate number manually; source ho_sales remains 0.");
            }

            var headerColumns = await SharedColumns(db, tx, schema, db.Database, "tblsalesheader", ct);
            var lineColumns = await SharedColumns(db, tx, schema, db.Database, "tblsaleslines", ct);
            // A missing column is an explicit failure, never a silently dropped accounting field.
            await InsertFromSourceAsync(db, tx, src, ho, "tblsalesheader", headerColumns,
                "ID=@id", "@id", id, hoDoc, targetStore, ct);
            if (lineCount != 0)
                await InsertFromSourceAsync(db, tx, src, ho, "tblsaleslines", lineColumns,
                    "doc_number=@doc", "@doc", docNumber, hoDoc, targetStore, ct);

            await VerifyTargetAsync(db, tx, ho, hoDoc, targetStore, lineCount, ct);
            await using (var audit = new MySqlCommand($"""
                INSERT INTO {ho}.tblhosyncdocuments
                (source_schema,source_header_id,source_document_number,ho_document_number,doc_type,source_line_count)
                VALUES(@schema,@id,@source,@ho,@type,@lines)
                """, db, tx))
            {
                audit.Parameters.AddWithValue("@schema", schema);
                audit.Parameters.AddWithValue("@id", id);
                audit.Parameters.AddWithValue("@source", docNumber);
                audit.Parameters.AddWithValue("@ho", hoDoc);
                audit.Parameters.AddWithValue("@type", docType);
                audit.Parameters.AddWithValue("@lines", lineCount);
                await audit.ExecuteNonQueryAsync(ct);
            }
            await MarkSourceAsync(db, tx, src, id, docNumber, lineCount, ct);
            await VerifyTargetAsync(db, tx, ho, hoDoc, targetStore, lineCount, ct);
            await tx.CommitAsync(ct);
            return true;
        }
        catch
        {
            // None of the destination inserts, manifest rows, or source ho_sales updates
            // may survive a failed invoice. InnoDB rolls all changes back together.
            // Use CancellationToken.None so cancellation does not prevent rollback.
            try
            {
                await tx.RollbackAsync(CancellationToken.None);
            }
            catch (Exception rollbackError)
            {
                // The connection will be disposed if rollback fails. The caller will
                // see an error and the invoice must be reconciled before retrying.
                throw new InvalidOperationException(
                    "HO invoice transfer failed and rollback could not be confirmed. " +
                    "Check both databases before retrying.", rollbackError);
            }
            throw;
        }
    }

    private static async Task<List<string>> SharedColumns(MySqlConnection db, MySqlTransaction tx,
        string sourceSchema, string hoSchema, string table, CancellationToken ct)
    {
        var schemas = new[] { sourceSchema, hoSchema };
        var sets = new List<List<string>>();
        foreach (var schema in schemas)
        {
            var cols = new List<string>();
            await using var query = new MySqlCommand("""
                SELECT COLUMN_NAME FROM INFORMATION_SCHEMA.COLUMNS
                WHERE TABLE_SCHEMA=@schema AND TABLE_NAME=@table
                  AND COLUMN_NAME <> 'ID' AND EXTRA NOT LIKE '%GENERATED%'
                ORDER BY ORDINAL_POSITION
                """, db, tx);
            query.Parameters.AddWithValue("@schema", schema);
            query.Parameters.AddWithValue("@table", table);
            await using var rows = await query.ExecuteReaderAsync(ct);
            while (await rows.ReadAsync(ct)) cols.Add(rows.GetString(0));
            sets.Add(cols);
        }
        if (sets[0].Count == 0 || !sets[0].Contains("doc_number") || !sets[0].Contains("ho_sales") ||
            !sets[1].Contains("doc_number") || !sets[1].Contains("ho_sales") ||
            sets[0].Except(sets[1], StringComparer.OrdinalIgnoreCase).Any())
            throw new InvalidOperationException($"{table} schema mismatch. Synchronize schema migrations first.");
        if (!sets[0].Contains("store") || !sets[1].Contains("store"))
            throw new InvalidOperationException($"{table} requires store on both source and HO.");
        if (table == "tblsalesheader" && !sets[1].Contains("import_status"))
            throw new InvalidOperationException("HO sales header requires import_status for duplicate-posting protection.");
        return sets[0];
    }

    private static async Task InsertFromSourceAsync(MySqlConnection db, MySqlTransaction tx,
        string src, string ho, string table, List<string> columns, string condition, string conditionParam,
        object conditionValue, string hoDoc, string targetStore, CancellationToken ct)
    {
        var targetColumns = string.Join(",", columns.Select(x => "`" + x + "`"));
        var expressions = string.Join(",", columns.Select(x => x.Equals("doc_number", StringComparison.OrdinalIgnoreCase)
            ? "@hoDoc" : x.Equals("store", StringComparison.OrdinalIgnoreCase) ? "@targetStore" :
            x.Equals("ho_sales", StringComparison.OrdinalIgnoreCase) ? "1" :
            x.Equals("import_status", StringComparison.OrdinalIgnoreCase) && table == "tblsalesheader"
                ? "2" : "src.`" + x + "`"));
        await using var copy = new MySqlCommand($"""
            INSERT INTO {ho}.`{table}` ({targetColumns})
            SELECT {expressions} FROM {src}.`{table}` src WHERE {condition}
            """, db, tx);
        copy.Parameters.AddWithValue(conditionParam, conditionValue);
        copy.Parameters.AddWithValue("@hoDoc", hoDoc);
        copy.Parameters.AddWithValue("@targetStore", targetStore);
        var inserted = await copy.ExecuteNonQueryAsync(ct);
        if (inserted <= 0) throw new InvalidOperationException($"No {table} records inserted.");
    }

    private static async Task VerifyTargetAsync(MySqlConnection db, MySqlTransaction tx,
        string ho, string hoDoc, string targetStore, int count, CancellationToken ct)
    {
        await using var check = new MySqlCommand($"""
            SELECT (SELECT COUNT(*) FROM {ho}.tblsalesheader WHERE doc_number=@doc AND store=@store),
                   (SELECT COUNT(*) FROM {ho}.tblsaleslines WHERE doc_number=@doc AND store=@store),
                   (SELECT COUNT(*) FROM {ho}.tblsalesheader WHERE doc_number=@doc),
                   (SELECT COUNT(*) FROM {ho}.tblsaleslines WHERE doc_number=@doc)
            """, db, tx);
        check.Parameters.AddWithValue("@doc", hoDoc);
        check.Parameters.AddWithValue("@store", targetStore);
        await using var rows = await check.ExecuteReaderAsync(ct);
        await rows.ReadAsync(ct);
        if (rows.GetInt64(0) != 1 || rows.GetInt64(1) != count ||
            rows.GetInt64(2) != 1 || rows.GetInt64(3) != count)
            throw new InvalidOperationException("HO header/line/store verification failed; source remains pending. Existing imports are not silently remapped.");
    }

    private static async Task MarkSourceAsync(MySqlConnection db, MySqlTransaction tx,
        string src, long id, string doc, int lineCount, CancellationToken ct)
    {
        // Set the status on ALL lines belonging to the selected header, including
        // ones already flagged 1.  The changed-row count is NOT the invoice line count.
        await using (var lines = new MySqlCommand($"""
            UPDATE {src}.tblsaleslines SET ho_sales=1 WHERE doc_number=@doc
            """, db, tx))
        {
            lines.Parameters.AddWithValue("@doc", doc);
            await lines.ExecuteNonQueryAsync(ct);
        }
        // Verify the same number of lines is present and every line is flagged.
        // This prevents committing a header as transferred if a line is missing.
        await using (var verify = new MySqlCommand($"""
            SELECT COUNT(*), COALESCE(SUM(CASE WHEN ho_sales=1 THEN 1 ELSE 0 END),0)
            FROM {src}.tblsaleslines WHERE doc_number=@doc
            """, db, tx))
        {
            verify.Parameters.AddWithValue("@doc", doc);
            await using var reader = await verify.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct) || reader.GetInt64(0) != lineCount ||
                reader.GetInt64(1) != lineCount)
                throw new InvalidOperationException("Source line count or transfer flags changed. Rolling back.");
        }
        await using (var header = new MySqlCommand($"""
            UPDATE {src}.tblsalesheader SET ho_sales=1 WHERE ID=@id AND COALESCE(ho_sales,0)=0
            """, db, tx))
        {
            header.Parameters.AddWithValue("@id", id);
            if (await header.ExecuteNonQueryAsync(ct) != 1)
                throw new InvalidOperationException("Source header transfer state changed. Rolling back.");
        }
    }
}
