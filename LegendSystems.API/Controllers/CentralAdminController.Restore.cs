using System.Collections.Concurrent;
using LegendSystems.API.Authentication;
using LegendSystems.API.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using MySqlConnector;

namespace LegendSystems.API.Controllers;

public sealed partial class CentralAdminController
{
    private sealed record RestoreStatus(string Stage, string? Message = null, string? Checkpoint = null);
    private static readonly ConcurrentDictionary<ulong, RestoreStatus> RestoreStatuses = new();
    private static readonly SemaphoreSlim RestoreSlot = new(1, 1);

    [Authorize(Policy = CentralPlatformSecurity.Owner)]
    [EnableRateLimiting(CentralRegistrationSetup.VerificationLimit)]
    [HttpPost("companies/{companyId:long}/restore-archive")]
    public Task<IActionResult> ExportRestoreArchive(long companyId, CancellationToken ct) => Run(async _ =>
    {
        if (!HasRecentFactor(CurrentActor))
            return StatusCode(403, new { message = "Sign in again with your configured second factor." });
        if (await ResolveRestoreCompanyAsync(companyId, ct) is not { } company)
            return NotFound(new { message = "An active company on the installation endpoint is required." });
        if (!await RestoreSlot.WaitAsync(0, ct))
            return Conflict(new { message = "Another restore or restore-archive export is running." });
        var store = HttpContext.RequestServices.GetRequiredService<CentralAuthStore>();
        var log = HttpContext.RequestServices.GetRequiredService<ILogger<CentralAdminController>>();
        bool started = false;
        try
        {
            var configuration = HttpContext.RequestServices.GetRequiredService<IConfiguration>();
            var key = CompanyRestore.ReadSigningKey(configuration);
            try
            {
                await WriteBackupAuditAsync(store, CurrentActor.UserId, company.Id, "Started", ct, "CompanyRestoreArchive");
                started = true;
                var data = await CompanyRestore.ExportAsync(CentralAuthStore.ReadInstallationConnection(configuration), company, key, ct);
                await WriteBackupAuditAsync(store, CurrentActor.UserId, company.Id, "Completed", ct, "CompanyRestoreArchive");
                return File(data, "application/octet-stream", $"company-{company.Id}-restore.bor");
            }
            finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(key); }
        }
        catch (Exception error) when (error is CompanyRestoreException or MySqlException or OperationCanceledException or CentralAuthSetupException)
        {
            if (started)
            {
                using var auditTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                try { await WriteBackupAuditAsync(store, CurrentActor.UserId, company.Id, "Failed", auditTimeout.Token, "CompanyRestoreArchive"); }
                catch (Exception auditError) when (auditError is MySqlException or OperationCanceledException or CentralAuthSetupException)
                { log.LogError("Restore archive failure audit unavailable for company {CompanyId}.", company.Id); }
            }
            log.LogWarning("Restore archive export failed for company {CompanyId}, request {TraceId}, MySQL {ErrorNumber}.",
                company.Id, HttpContext.TraceIdentifier, (error as MySqlException)?.Number);
            return StatusCode(error is CompanyRestoreException ? 400 : 503,
                new { message = error is CompanyRestoreException ? error.Message : "The restore archive could not be generated.",
                    traceId = HttpContext.TraceIdentifier });
        }
        finally { RestoreSlot.Release(); }
    });

    [Authorize(Policy = CentralPlatformSecurity.Owner)]
    [HttpGet("companies/{companyId:long}/restore-status")]
    public Task<IActionResult> CompanyRestoreStatus(long companyId) => Run(_ => Task.FromResult<IActionResult>(
        Ok(companyId > 0 && RestoreStatuses.TryGetValue((ulong)companyId, out var restore)
            ? restore : new RestoreStatus("Idle"))));

    [Authorize(Policy = CentralPlatformSecurity.Owner)]
    [EnableRateLimiting(CentralRegistrationSetup.VerificationLimit)]
    [RequestSizeLimit(CompanyRestore.MaximumArchiveBytes)]
    [HttpPost("companies/{companyId:long}/restore")]
    public Task<IActionResult> RestoreCompany(long companyId, CancellationToken ct) => Run(async _ =>
    {
        var actor = CurrentActor;
        if (!HasRecentFactor(actor))
            return StatusCode(403, new { message = "Sign in again with your configured second factor before restoring." });
        if (await ResolveRestoreCompanyAsync(companyId, ct) is not { } company)
            return NotFound(new { message = "An active company on the installation endpoint is required." });
        if (CompanyRestoreMaintenance.IsRestoring(company.Database))
            return Conflict(new { message = "Review the current company restore or its unresolved commit first." });
        if (!Request.Headers.TryGetValue("X-BackOffice-Restore-Confirm", out var confirmation) ||
            confirmation.Count != 1 || confirmation[0] != $"RESTORE {company.Database}")
            return BadRequest(new { message = "Confirm the exact destination by typing RESTORE followed by its database name." });
        if (Request.ContentLength is not > 36 or > CompanyRestore.MaximumArchiveBytes ||
            !string.Equals(Request.ContentType, "application/octet-stream", StringComparison.OrdinalIgnoreCase))
            return BadRequest(new { message = "Select a bounded BackOffice restore archive." });
        if (!await RestoreSlot.WaitAsync(0, ct))
            return Conflict(new { message = "Another restore or restore-archive export is running." });

        var store = HttpContext.RequestServices.GetRequiredService<CentralAuthStore>();
        var log = HttpContext.RequestServices.GetRequiredService<ILogger<CentralAdminController>>();
        bool maintenance = false;
        bool commitUnknown = false;
        string? checkpoint = null;
        string phase = "Receiving";
        bool audited = false;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromMinutes(15));
        RestoreStatuses[company.Id] = new(phase);
        try
        {
            var configuration = HttpContext.RequestServices.GetRequiredService<IConfiguration>();
            var key = CompanyRestore.ReadSigningKey(configuration);
            try
            {
                await WriteBackupAuditAsync(store, actor.UserId, company.Id, "Started", deadline.Token, "CompanyRestore");
                audited = true;
                byte[] input = new byte[(int)Request.ContentLength!.Value];
                await Request.Body.ReadExactlyAsync(input, deadline.Token);
                if (await ResolveRestoreCompanyAsync(companyId, deadline.Token) != company)
                    throw new CompanyRestoreException("Company registration changed while the archive was uploaded.");

                await using var registryConnection = store.CreateConnection();
                await registryConnection.OpenAsync(deadline.Token);
                await using var registryTransaction = await registryConnection.BeginTransactionAsync(deadline.Token);
                await using (var registryLock = new MySqlCommand("""
                    SELECT id FROM tblcompanies
                    WHERE id=@id AND status='Active' AND BINARY database_name=BINARY @database
                      AND BINARY database_server=BINARY @server AND database_port=@port
                    FOR UPDATE
                    """, registryConnection, registryTransaction))
                {
                    registryLock.Parameters.AddWithValue("@id", company.Id);
                    registryLock.Parameters.AddWithValue("@database", company.Database);
                    registryLock.Parameters.AddWithValue("@server", company.Server);
                    registryLock.Parameters.AddWithValue("@port", company.Port);
                    if (await registryLock.ExecuteScalarAsync(deadline.Token) is null)
                        throw new CompanyRestoreException("Company registration changed before restore.");
                }

                var result = await CompanyRestore.RestoreAsync(CentralAuthStore.ReadInstallationConnection(configuration),
                    company, key, input, configuration["CompanyBackup:CheckpointDirectory"] ?? "", deadline.Token, async (stage, checkpointName) =>
                    {
                        phase = stage;
                        checkpoint = checkpointName ?? checkpoint;
                        if (stage == "Applying")
                            log.LogInformation("Company {CompanyId} restore checkpoint {Checkpoint} recorded for request {TraceId}.",
                                company.Id, checkpoint, HttpContext.TraceIdentifier);
                        if (stage == "WaitingForExclusiveAccess")
                        {
                            if (!HasRecentFactor(actor))
                                throw new CompanyRestoreException("Recent MFA expired during staging. Sign in again before restoring.");
                            if (!CompanyRestoreMaintenance.Enter(company.Database))
                                throw new CompanyRestoreException("The company is already in restore maintenance.");
                            maintenance = true;
                        }
                        RestoreStatuses[company.Id] = new(stage, Checkpoint: checkpoint);
                        await WriteBackupAuditAsync(store, actor.UserId, company.Id, stage switch
                        {
                            "WaitingForExclusiveAccess" => "WaitingForLock",
                            _ => stage
                        }, deadline.Token, "CompanyRestore");
                    });
                var completed = new RestoreStatus("Completed", "Company data restored.", result);
                RestoreStatuses[company.Id] = completed;
                try { await WriteBackupAuditAsync(store, actor.UserId, company.Id, "Completed", deadline.Token, "CompanyRestore"); }
                catch (Exception error) when (error is MySqlException or OperationCanceledException or CentralAuthSetupException)
                {
                    log.LogError("Committed restore completion audit failed for company {CompanyId}, request {TraceId}.",
                        company.Id, HttpContext.TraceIdentifier);
                }
                return Ok(completed);
            }
            finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(key); }
        }
        catch (Exception error) when (error is CompanyRestoreException or MySqlException or IOException
            or UnauthorizedAccessException or OperationCanceledException or CentralAuthSetupException)
        {
            var message = error is CompanyRestoreException ? error.Message : phase == "Committing"
                ? "The commit result is unknown. Review the destination and its retained recovery checkpoint before retrying."
                : "Restore did not complete. Any uncommitted company changes were rolled back. Check the server log.";
            commitUnknown = phase == "Committing";
            RestoreStatuses[company.Id] = new(commitUnknown ? "CommitUnknown" : "Failed", message, checkpoint);
            log.LogWarning("Company restore stopped for company {CompanyId}, actor {ActorId}, phase {Phase}, request {TraceId}, MySQL {ErrorNumber}.",
                company.Id, actor.UserId, phase, HttpContext.TraceIdentifier, (error as MySqlException)?.Number);
            if (audited)
            {
                using var auditTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                try { await WriteBackupAuditAsync(store, actor.UserId, company.Id, phase == "Committing" ? "CommitUnknown" : "Failed",
                    auditTimeout.Token, "CompanyRestore"); }
                catch (Exception auditError) when (auditError is MySqlException or OperationCanceledException or CentralAuthSetupException)
                { log.LogError("Restore failure audit unavailable for company {CompanyId}.", company.Id); }
            }
            return StatusCode(error is CompanyRestoreException ? 400 : 503, new { message, checkpoint, traceId = HttpContext.TraceIdentifier });
        }
        finally
        {
            if (maintenance && !commitUnknown) CompanyRestoreMaintenance.Exit(company.Database);
            RestoreSlot.Release();
        }
    });

    [Authorize(Policy = CentralPlatformSecurity.Owner)]
    [EnableRateLimiting(CentralRegistrationSetup.VerificationLimit)]
    [HttpPost("companies/{companyId:long}/restore-acknowledge")]
    public Task<IActionResult> AcknowledgeRestore(long companyId, CancellationToken ct) => Run(async _ =>
    {
        if (!HasRecentFactor(CurrentActor))
            return StatusCode(403, new { message = "Sign in again with your configured second factor." });
        if (await ResolveRestoreCompanyAsync(companyId, ct) is not { } company)
            return NotFound();
        if (!Request.Headers.TryGetValue("X-BackOffice-Restore-Confirm", out var confirmation) ||
            confirmation.Count != 1 || confirmation[0] != $"ACKNOWLEDGE {company.Database}")
            return BadRequest(new { message = "Confirm the exact company after verifying the database and its checkpoint." });
        if (!await RestoreSlot.WaitAsync(0, ct))
            return Conflict(new { message = "A restore operation is still running." });
        try
        {
            if (!RestoreStatuses.TryGetValue(company.Id, out var status) || status.Stage != "CommitUnknown")
                return Conflict(new { message = "This company has no unresolved restore commit." });
            await WriteBackupAuditAsync(HttpContext.RequestServices.GetRequiredService<CentralAuthStore>(),
                CurrentActor.UserId, company.Id, "Acknowledged", ct, "CompanyRestore");
            RestoreStatuses[company.Id] = status with { Stage = "Acknowledged", Message = "The owner acknowledged the restore outcome." };
            CompanyRestoreMaintenance.Exit(company.Database);
            return Ok(RestoreStatuses[company.Id]);
        }
        finally { RestoreSlot.Release(); }
    });

    private async Task<AssignmentCompany?> ResolveRestoreCompanyAsync(long companyId, CancellationToken ct)
    {
        if (companyId <= 0 || HttpContext.RequestServices.GetService<CompanyRegistry>() is not { UsesPrimaryAccount: true } registry ||
            await registry.GetAsync((ulong)companyId, ct) is not { Status: "Active" } item)
            return null;
        var company = new AssignmentCompany(item.Id, item.Name, item.Status, item.Server, item.Port, item.Database, item.Username, item.Reference);
        return await registry.IsActiveTargetAsync(company, ct) ? company : null;
    }
}
