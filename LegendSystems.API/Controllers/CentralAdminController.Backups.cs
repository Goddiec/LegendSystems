using LegendSystems.API.Authentication;
using LegendSystems.API.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using MySqlConnector;

namespace LegendSystems.API.Controllers;

public sealed partial class CentralAdminController
{
    private static readonly SemaphoreSlim CompanyBackupSlot = new(1, 1);

    [Authorize(Policy = CentralPlatformSecurity.Owner)]
    [EnableRateLimiting(CentralRegistrationSetup.VerificationLimit)]
    [HttpPost("companies/{companyId:long}/backup")]
    public Task<IActionResult> BackupCompany(long companyId, CancellationToken ct) => Run(async _ =>
    {
        if (!HasRecentFactor(CurrentActor))
            return StatusCode(403, new { message = "Sign in again with your configured second factor before exporting company data." });
        if (companyId <= 0 || HttpContext.RequestServices.GetService<CompanyRegistry>() is not { UsesPrimaryAccount: true } registry ||
            await registry.GetAsync((ulong)companyId, ct) is not { Status: "Active" } company ||
            !await registry.IsActiveTargetAsync(new AssignmentCompany(company.Id, company.Name, company.Status,
                company.Server, company.Port, company.Database, company.Username, company.Reference), ct))
            return NotFound(new { message = "An active company on the installation MySQL endpoint is required." });

        var configuration = HttpContext.RequestServices.GetRequiredService<IConfiguration>();
        if (configuration["CompanyBackup:MySqlDumpPath"] is not { Length: > 0 } executable)
            return StatusCode(503, new { message = "The company backup client has not been configured." });
        if (!await CompanyBackupSlot.WaitAsync(0, ct))
            return Conflict(new { message = "A company backup is already running." });

        var store = HttpContext.RequestServices.GetRequiredService<CentralAuthStore>();
        var log = HttpContext.RequestServices.GetRequiredService<ILogger<CentralAdminController>>();
        var actorId = CurrentActor.UserId;
        bool started = false;
        bool deliveryOwnsSlot = false;
        FileStream? archive = null;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromHours(1));
        try
        {
            await WriteBackupAuditAsync(store, actorId, company.Id, "Started", deadline.Token);
            started = true;

            var settings = CentralAuthStore.ReadInstallationConnection(configuration);
            if (!MySqlEndpoint.SameHost(settings.Server, company.Server) || settings.Port != company.Port)
                throw new CompanyBackupException("The selected company does not match the installation MySQL endpoint.");

            // A transactional snapshot is only consistent for transactional company tables.
            settings.Database = company.Database;
            await using (var check = new MySqlConnection(settings.ConnectionString))
            {
                await check.OpenAsync(deadline.Token);
                await using var command = new MySqlCommand("""
                    SELECT COUNT(*) FROM information_schema.TABLES
                    WHERE TABLE_SCHEMA = DATABASE() AND TABLE_TYPE = 'BASE TABLE'
                      AND (ENGINE IS NULL OR ENGINE <> 'InnoDB')
                    """, check);
                if (Convert.ToInt64(await command.ExecuteScalarAsync(deadline.Token)) != 0)
                    throw new CompanyBackupException("A consistent backup requires all company base tables to use InnoDB.");
            }

            var result = await CompanyBackupExport.CreateAsync(executable, settings, company.Database,
                configuration.GetValue("CompanyBackup:MaximumSqlBytes", CompanyBackupExport.DefaultMaximumBytes), deadline.Token);
            archive = result.Archive;
            await WriteBackupAuditAsync(store, actorId, company.Id, "Completed", deadline.Token);
            Response.Headers["X-Backup-SHA256"] = result.Sha256;
            var file = File(archive, "application/gzip", $"company-{company.Id}-{DateTime.UtcNow:yyyyMMdd-HHmmss}.sql.gz");
            Response.RegisterForDisposeAsync(archive);
            Response.OnCompleted(() => { CompanyBackupSlot.Release(); return Task.CompletedTask; });
            deliveryOwnsSlot = true;
            archive = null;
            return file;
        }
        catch (Exception error) when (error is CompanyBackupException or IOException or UnauthorizedAccessException
            or System.ComponentModel.Win32Exception or MySqlException or OperationCanceledException or CentralAuthSetupException)
        {
            log.LogWarning("Company backup failed for company {CompanyId}, actor {ActorId}, request {TraceId}. Cause {ErrorType}, MySQL {MySqlError}.",
                company.Id, actorId, HttpContext.TraceIdentifier, error.GetType().Name, (error as MySqlException)?.Number);
            if (started)
            {
                using var auditTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                try { await WriteBackupAuditAsync(store, actorId, company.Id, "Failed", auditTimeout.Token); }
                catch (Exception auditError) when (auditError is MySqlException or OperationCanceledException or CentralAuthSetupException)
                {
                    log.LogError("Company backup failure could not be recorded for company {CompanyId}, request {TraceId}.",
                        company.Id, HttpContext.TraceIdentifier);
                }
            }
            if (ct.IsCancellationRequested) throw;
            return StatusCode(error is OperationCanceledException ? 504 : 503, new
            {
                message = error is CompanyBackupException ? error.Message : "The company backup could not be completed.",
                traceId = HttpContext.TraceIdentifier
            });
        }
        finally
        {
            if (archive is not null) await archive.DisposeAsync();
            if (!deliveryOwnsSlot) CompanyBackupSlot.Release();
        }
    });

    private static async Task WriteBackupAuditAsync(CentralAuthStore store, ulong actor, ulong company, string outcome, CancellationToken ct, string eventName = "CompanyBackupExport")
    {
        await using var db = store.CreateConnection();
        await db.OpenAsync(ct);
        await using var command = new MySqlCommand("""
            INSERT INTO tblauthenticationaudit(actor_user_id, event_type, outcome, reason)
            VALUES(@actor, @event, @outcome, @target)
            """, db);
        command.Parameters.AddWithValue("@actor", actor);
        command.Parameters.AddWithValue("@event", eventName);
        command.Parameters.AddWithValue("@outcome", outcome);
        command.Parameters.AddWithValue("@target", $"Company:{company}");
        await command.ExecuteNonQueryAsync(ct);
    }
}
