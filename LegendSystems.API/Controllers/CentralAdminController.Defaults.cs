using LegendSystems.API.Authentication;
using LegendSystems.API.Database;
using LegendSystems.API.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using MySqlConnector;

namespace LegendSystems.API.Controllers;

public sealed record CompanyDefaultsConfirmation(string? Confirmation);

public sealed partial class CentralAdminController
{
    [Authorize(Policy = CentralPlatformSecurity.Owner)]
    [HttpGet("companies/{id:long}/default-data")]
    public Task<IActionResult> PreviewCompanyDefaults(long id, CancellationToken ct) =>
        RepairCompanyDefaultsAsync(id, null, false, ct);

    [Authorize(Policy = CentralPlatformSecurity.Owner)]
    [EnableRateLimiting(CentralRegistrationSetup.VerificationLimit)]
    [HttpPost("companies/{id:long}/default-data")]
    public Task<IActionResult> ApplyCompanyDefaults(long id, CompanyDefaultsConfirmation input, CancellationToken ct) =>
        RepairCompanyDefaultsAsync(id, input.Confirmation, true, ct);

    private Task<IActionResult> RepairCompanyDefaultsAsync(long id, string? confirmation, bool apply, CancellationToken ct) =>
        Run(async _ =>
        {
            if (apply && !HasRecentFactor(CurrentActor))
                return StatusCode(403, new { message = "Sign in again with your configured second factor before repairing defaults." });
            if (id <= 0 || HttpContext.RequestServices.GetService<CompanyRegistry>() is not { UsesPrimaryAccount: true } registry)
                return NotFound();
            var services = HttpContext.RequestServices;
            var store = services.GetRequiredService<CentralAuthStore>();
            var configuration = services.GetRequiredService<IConfiguration>();
            var settings = CentralAuthStore.ReadInstallationConnection(configuration);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromHours(1));
            var token = deadline.Token;
            bool ownsSlot = false;
            try
            {
                await using var db = store.CreateConnection();
                await db.OpenAsync(token);
                await using var tx = await db.BeginTransactionAsync(token);
                // Lock the registry row for writes so a company cannot be reactivated or repointed during backup and repair.
                var targetSql = """
                    SELECT c.database_server,c.database_port,c.database_name,c.country_code,c.currency_code,a.local_username,a.local_user_id
                    FROM tblcompanies c
                    JOIN tblcompanyprovisioning j ON j.company_id=c.id AND j.status='Succeeded'
                    LEFT JOIN tblusercompanies a ON a.company_id=c.id AND a.user_id=j.administrator_user_id AND a.is_active
                    WHERE c.id=@id AND c.status='Suspended' AND c.credential_reference=@reference
                    ORDER BY j.id DESC LIMIT 1
                    """;
                await using var target = new MySqlCommand(targetSql + (apply ? " FOR UPDATE" : ""), db, tx);
                target.Parameters.AddWithValue("@id", id);
                target.Parameters.AddWithValue("@reference", CompanyRegistry.CredentialReference);
                string schema, country, currency;
                string? administrator;
                ulong? localId;
                await using (var row = await target.ExecuteReaderAsync(token))
                {
                    if (!await row.ReadAsync(token) || row.IsDBNull(3) || row.IsDBNull(4) ||
                        !registry.AllowsConfiguredTarget(row.GetString(0), row.GetInt32(1), row.GetString(2)) ||
                        !MySqlEndpoint.SameHost(settings.Server, row.GetString(0)) || settings.Port != row.GetInt32(1))
                        return NotFound(new { message = "Repair requires an inactive company previously provisioned on the installation endpoint." });
                    schema = row.GetString(2);
                    country = row.GetString(3);
                    currency = row.GetString(4);
                    administrator = row.IsDBNull(5) ? null : row.GetString(5);
                    localId = row.IsDBNull(6) ? null : row.GetUInt64(6);
                }
                if (CompanyRestoreMaintenance.IsRestoring(schema))
                    return Conflict(new { message = "Resolve the existing restore before repairing defaults." });
                if (administrator is not null)
                {
                    await using var verifyUser = new MySqlCommand($"""
                        SELECT COUNT(*) FROM `{schema}`.tblusers
                        WHERE idx=@local AND BINARY username=BINARY @username AND admin=1 AND blocked=0
                        """, db, tx);
                    verifyUser.Parameters.AddWithValue("@local", localId);
                    verifyUser.Parameters.AddWithValue("@username", administrator);
                    if (Convert.ToInt32(await verifyUser.ExecuteScalarAsync(token)) != 1)
                        return Conflict(new { message = "Review the initial administrator mapping before repairing defaults." });
                }

                var missing = await CompanyDefaultDataSeeder.SeedAsync(db, tx, schema, country, currency, administrator, apply: false, token);
                if (!apply)
                    return Ok(new { database = schema, country, missing, administratorMapped = administrator is not null });
                if (!string.Equals(confirmation, $"REPAIR {schema}", StringComparison.Ordinal))
                    return BadRequest(new { message = "Type REPAIR followed by the exact database name to confirm." });
                if (missing.Count == 0)
                    return Ok(new { message = "All default keys already exist. No changes were made." });

                var directory = configuration["CompanyBackup:CheckpointDirectory"];
                var executable = configuration["CompanyBackup:MySqlDumpPath"];
                if (string.IsNullOrWhiteSpace(directory) || !Path.IsPathFullyQualified(directory) ||
                    !System.IO.Directory.Exists(directory) || string.IsNullOrWhiteSpace(executable))
                    return StatusCode(503, new { message = "Configure mysqldump and a protected checkpoint directory before repairing defaults." });
                if (!await CompanyBackupSlot.WaitAsync(0, token))
                    return Conflict(new { message = "Another company backup is already running." });
                ownsSlot = true;
                await using (var engines = new MySqlCommand("""
                    SELECT COUNT(*) FROM information_schema.TABLES WHERE TABLE_SCHEMA=@schema
                        AND TABLE_TYPE='BASE TABLE' AND (ENGINE IS NULL OR ENGINE <> 'InnoDB')
                    """, db, tx))
                {
                    engines.Parameters.AddWithValue("@schema", schema);
                    if (Convert.ToInt64(await engines.ExecuteScalarAsync(token)) != 0)
                        return Conflict(new { message = "A consistent repair backup requires InnoDB company tables." });
                }

                var result = await CompanyBackupExport.CreateAsync(executable, settings, schema,
                    configuration.GetValue("CompanyBackup:MaximumSqlBytes", CompanyBackupExport.DefaultMaximumBytes), token);
                var backup = $"company-{id}-defaults-{Guid.NewGuid():N}.sql.gz";
                var backupPath = Path.Combine(directory, backup);
                var partialPath = backupPath + ".partial";
                try
                {
                    await using (result.Archive)
                    await using (var copy = new FileStream(partialPath, FileMode.CreateNew, FileAccess.Write,
                        FileShare.None, 65536, FileOptions.Asynchronous | FileOptions.WriteThrough))
                    {
                        await result.Archive.CopyToAsync(copy, token);
                        await copy.FlushAsync(token);
                        copy.Flush(flushToDisk: true);
                    }
                    System.IO.File.Move(partialPath, backupPath);
                }
                finally
                {
                    if (System.IO.File.Exists(partialPath)) System.IO.File.Delete(partialPath);
                }
                var inserted = await CompanyDefaultDataSeeder.SeedAsync(db, tx, schema, country, currency, administrator, apply: true, token);
                await using var audit = new MySqlCommand("""
                    INSERT INTO tblauthenticationaudit(actor_user_id,event_type,outcome,reason)
                    VALUES(@actor,'CompanyDefaultsRepair','Success',@reason)
                    """, db, tx);
                audit.Parameters.AddWithValue("@actor", CurrentActor.UserId);
                audit.Parameters.AddWithValue("@reason", $"c:{id}");
                await audit.ExecuteNonQueryAsync(token);
                await tx.CommitAsync(token);
                return Ok(new { message = "Missing defaults were added and verified.", inserted, backup, sha256 = result.Sha256 });
            }
            catch (CompanyDefaultDataException error)
            {
                return Conflict(new { message = error.Message });
            }
            catch (Exception error) when (error is MySqlException or IOException or UnauthorizedAccessException
                or CompanyBackupException or System.ComponentModel.Win32Exception or OperationCanceledException)
            {
                if (ct.IsCancellationRequested) throw;
                services.GetRequiredService<ILogger<CentralAdminController>>().LogWarning(
                    "Company default repair could not complete for company {CompanyId}, trace {TraceId}, error {Type}, SQL {Number}.",
                    id, HttpContext.TraceIdentifier, error.GetType().Name, (error as MySqlException)?.Number);
                return StatusCode(error is OperationCanceledException ? 504 : 503,
                    new { message = "Company default repair could not complete. Review the backup and company setup.", traceId = HttpContext.TraceIdentifier });
            }
            finally { if (ownsSlot) CompanyBackupSlot.Release(); }
        });
}
