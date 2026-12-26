using LegendSystems.API.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace LegendSystems.API.Controllers;

public sealed record CompanyActivationInput(bool? Active);

public sealed partial class CentralAdminController
{
    [Authorize(Policy = CentralPlatformSecurity.Owner)]
    [HttpGet("companies")]
    public Task<IActionResult> Companies(string? search, string? status, int page, CancellationToken ct) =>
        ManageCompanies(false, async registry =>
            search?.Length > 120 || status is not (null or "Active" or "Inactive") ? BadRequest() :
                Ok(await registry.ListAsync(search, status, Math.Clamp(page, 1, 10_000), ct)));

    [Authorize(Policy = CentralPlatformSecurity.Owner)]
    [HttpGet("companies/{id:long}")]
    public Task<IActionResult> Company(long id, CancellationToken ct) =>
        ManageCompanies(false, async registry =>
            id > 0 && await registry.GetAsync((ulong)id, ct) is { } item ? Ok(item) : NotFound());

    [Authorize(Policy = CentralPlatformSecurity.Owner)]
    [HttpPost("companies/test")]
    [EnableRateLimiting(CentralRegistrationSetup.VerificationLimit)]
    public Task<IActionResult> TestCompanyDraft(CompanyRegistryInput input, CancellationToken ct) =>
        ManageCompanies(true, async registry => CompanyResult(await registry.TestAsync(CurrentActor.UserId, null, input, ct)));

    [Authorize(Policy = CentralPlatformSecurity.Owner)]
    [HttpPost("companies/{id:long}/test")]
    [EnableRateLimiting(CentralRegistrationSetup.VerificationLimit)]
    public Task<IActionResult> TestCompany(long id, CancellationToken ct) =>
        ManageCompanies(true, async registry => id > 0
            ? CompanyResult(await registry.TestAsync(CurrentActor.UserId, (ulong)id, null, ct)) : NotFound());

    [Authorize(Policy = CentralPlatformSecurity.Owner)]
    [HttpPost("companies/{id:long}/test-edit")]
    [EnableRateLimiting(CentralRegistrationSetup.VerificationLimit)]
    public Task<IActionResult> TestCompanyEdit(long id, CompanyRegistryInput input, CancellationToken ct) =>
        ManageCompanies(true, async registry => id > 0
            ? CompanyResult(await registry.TestAsync(CurrentActor.UserId, (ulong)id, input, ct)) : NotFound());

    [Authorize(Policy = CentralPlatformSecurity.Owner)]
    [HttpPost("companies/register")]
    [EnableRateLimiting(CentralRegistrationSetup.VerificationLimit)]
    public Task<IActionResult> RegisterCompany(CompanyRegistryInput input, CancellationToken ct) =>
        ManageCompanies(true, async registry => CompanyResult(await registry.SaveAsync(CurrentActor.UserId, null, input, ct)));

    [Authorize(Policy = CentralPlatformSecurity.Owner)]
    [HttpPost("companies/{id:long}/update")]
    [EnableRateLimiting(CentralRegistrationSetup.VerificationLimit)]
    public Task<IActionResult> UpdateCompany(long id, CompanyRegistryInput input, CancellationToken ct) =>
        ManageCompanies(true, async registry => id > 0
            ? CompanyResult(await registry.SaveAsync(CurrentActor.UserId, (ulong)id, input, ct)) : NotFound());

    [Authorize(Policy = CentralPlatformSecurity.Owner)]
    [HttpPost("companies/{id:long}/status")]
    [EnableRateLimiting(CentralRegistrationSetup.VerificationLimit)]
    public Task<IActionResult> CompanyStatus(long id, CompanyActivationInput input, CancellationToken ct) =>
        ManageCompanies(true, async registry => id <= 0 ? NotFound() : input.Active is not { } active
            ? BadRequest() : CompanyResult(await registry.SetActiveAsync(CurrentActor.UserId, (ulong)id, active, ct)));

    [Authorize(Policy = CentralPlatformSecurity.Owner)]
    [HttpGet("companies/{id:long}/migration-credentials")]
    public Task<IActionResult> MigrationCredentialStatus(long id, CancellationToken ct) =>
        ManageCompanies(false, async registry =>
        {
            if (!HttpContext.RequestServices.GetRequiredService<IWebHostEnvironment>().IsDevelopment()) return NotFound();
            if (id <= 0 || await registry.GetAsync((ulong)id, ct) is not { } item) return NotFound();
            if (CentralAuthStore.UsesDefaultConnection(HttpContext.RequestServices.GetRequiredService<IConfiguration>()))
                return Ok(new { configured = true, source = "DefaultConnection" });
            try
            {
                CompanyDatabaseCredentials.ResolveMigrationConnection(MigrationCompany(item));
                return Ok(new { configured = true });
            }
            catch (CompanyMigrationCredentialException) { return Ok(new { configured = false }); }
        });

    [Authorize(Policy = CentralPlatformSecurity.Owner)]
    [HttpPost("companies/{id:long}/migration-credentials")]
    [EnableRateLimiting(CentralRegistrationSetup.VerificationLimit)]
    public Task<IActionResult> ConfigureMigrationCredential(long id, MigrationCredentialInput input, CancellationToken ct) =>
        ManageCompanies(true, async registry =>
        {
            if (!HttpContext.RequestServices.GetRequiredService<IWebHostEnvironment>().IsDevelopment()) return NotFound();
            if (id <= 0 || await registry.GetAsync((ulong)id, ct) is not { } item) return NotFound();
            if (CentralAuthStore.UsesDefaultConnection(HttpContext.RequestServices.GetRequiredService<IConfiguration>()))
                return Conflict(new { message = "Company migrations use the configured MySQL account in DefaultConnection." });
            if (string.IsNullOrWhiteSpace(input.Username) || string.IsNullOrEmpty(input.Password) || input.Password.Length > 1024) return BadRequest(new { message = "Enter migration credentials." });
            try
            {
                await CompanyDatabaseCredentials.ConfigureMigrationAsync(MigrationCompany(item), input.Username.Trim(), input.Password, input.Save, ct);
                return Ok(new { message = input.Save ? "Migration credentials saved. Restart the API and open this company." : "Database connection successful. Migration privileges have not been verified." });
            }
            catch (CompanyMigrationCredentialException e) { return BadRequest(new { message = e.Message }); }
            catch (MySqlConnector.MySqlException e) { return BadRequest(new { message = $"Migration connection failed (MySQL error {e.Number})." }); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException) { return BadRequest(new { message = "Unable to save protected credentials." }); }
        });

    private static AssignmentCompany MigrationCompany(CompanyItem item) => new(item.Id, item.Name, item.Status, item.Server, item.Port, item.Database, item.Username, item.Reference);

    private Task<IActionResult> ManageCompanies(bool write, Func<CompanyRegistry, Task<IActionResult>> action) =>
        Run(async _ =>
        {
            if (write && !HasRecentFactor(CurrentActor))
                return StatusCode(403, new { message = "Sign in again with your configured second factor before managing companies." });
            return HttpContext.RequestServices.GetService<CompanyRegistry>() is { } registry
                ? await action(registry)
                : StatusCode(503, new { message = "Company management requires the approved central V006 or later configuration." });
        });

    private IActionResult CompanyResult(string status)
    {
        var message = status switch
        {
            "Saved" => "Company registry changes saved.",
            "Connected" => "Connection, ERP schema and scoped database permissions verified.",
            "DuplicateCode" => "That company code is already registered.",
            "DuplicateDatabase" => "That database endpoint and schema are already registered.",
            "DuplicateCompany" => "The company code or database is already registered.",
            "InvalidCredentials" => "The supplied credentials do not match the approved database account.",
            "UnapprovedEndpoint" => "That server, port or schema is outside the approved company configuration.",
            "MissingDatabase" => "The approved company database does not exist.",
            "IncompatibleSchema" => "The database is missing required Legend Systems tables or columns.",
            "UnexpectedGrants" => "The database account does not have the required scoped ERP permissions.",
            "Unavailable" => "The approved company database is temporarily unavailable.",
            "NotFound" => "The company record was not found.",
            _ => "Review the required company and connection details."
        };
        var response = new { status, message };
        return status switch
        {
            "Saved" or "Connected" => Ok(response),
            "DuplicateCode" or "DuplicateDatabase" or "DuplicateCompany" => Conflict(response),
            "NotFound" => NotFound(response),
            _ => BadRequest(response)
        };
    }

    [Authorize(Policy = CentralPlatformSecurity.Owner)]
    [HttpGet("companies/provisioning/options")]
    public Task<IActionResult> ProvisioningOptions() => Provisioning(false,
        service => Task.FromResult<IActionResult>(Ok(service.Options)));

    [Authorize(Policy = CentralPlatformSecurity.Owner)]
    [HttpPost("companies/provisioning/check")]
    [EnableRateLimiting(CentralRegistrationSetup.VerificationLimit)]
    public Task<IActionResult> ProvisioningAvailability(ProvisioningAvailabilityInput input, CancellationToken ct) =>
        Provisioning(true, async service => ProvisioningResult(await service.CheckAsync(input.Database, ct, input.Company, input.ProvisioningUsername, input.ProvisioningPassword)));

    [Authorize(Policy = CentralPlatformSecurity.Owner)]
    [HttpPost("companies/provisioning")]
    [RequestSizeLimit(100_000)]
    [EnableRateLimiting(CentralRegistrationSetup.VerificationLimit)]
    public Task<IActionResult> StartProvisioning(CompanyProvisionRequest input, CancellationToken ct) =>
        Provisioning(true, async service =>
        {
            var result = await service.EnqueueAsync(CurrentActor.UserId, input, ct);
            return result.Job is { } job ? Accepted(new { job }) : ProvisioningResult(result.Status);
        });

    [Authorize(Policy = CentralPlatformSecurity.Owner)]
    [HttpPost("companies/{id:long}/initialize-administrator")]
    [EnableRateLimiting(CentralRegistrationSetup.VerificationLimit)]
    public Task<IActionResult> InitializeCompanyAdministrator(long id, InitialErpAdministrator input, CancellationToken ct) =>
        Provisioning(true, async service => id <= 0 ? NotFound() :
            ProvisioningResult(await service.RepairAdministratorAsync(CurrentActor.UserId, (ulong)id, input, ct)));

    [Authorize(Policy = CentralPlatformSecurity.Owner)]
    [HttpGet("companies/provisioning/{id:guid}")]
    public Task<IActionResult> ProvisioningProgress(Guid id, CancellationToken ct) => Provisioning(false,
        async service => await service.GetAsync(id, ct) is { } status ? Ok(status) : NotFound());

    private Task<IActionResult> Provisioning(bool write, Func<CentralCompanyProvisioning, Task<IActionResult>> action) =>
        Run(async _ =>
        {
            if (write && !HasRecentFactor(CurrentActor))
                return StatusCode(403, new { message = "Sign in again with your configured second factor before provisioning." });
            if (HttpContext.RequestServices.GetService<CentralCompanyProvisioning>() is { } service)
                return await action(service);

            var configuredAccount = CentralAuthStore.UsesDefaultConnection(
                HttpContext.RequestServices.GetRequiredService<IConfiguration>());
            return StatusCode(503, new
            {
                status = configuredAccount ? "ConfiguredProvisioningUnavailable" : "LegacyProvisioningUnavailable",
                message = configuredAccount
                    ? "Configured-account provisioning is unavailable. In Production, enable CompanyProvisioning:Enabled after checking the installation account and Works Admin diagnostics."
                    : "The legacy provisioning worker is unavailable."
            });
        });

    private IActionResult ProvisioningResult(string status)
    {
        var message = status switch
        {
            "Available" => "The approved connection and database name are available.",
            "InvalidAdministrator" => "Enter a valid administrator username and matching password of 12–128 characters.",
            "AdministratorProtectionUnavailable" => "Administrator password protection is unavailable. Check the installation encryption configuration.",
            "AdministratorRepaired" => "The missing administrator setup was created and verified.",
            "AdministratorUnchanged" => "The administrator setup already exists. No changes were made.",
            "AdministratorRepairUnavailable" => "Repair requires an inactive company provisioned here with an active, verified initial central administrator.",
            "AdministratorGroupConflict" => "The administrator group code or name conflicts with existing permissions. Review the company before retrying.",
            "AdministratorUserConflict" => "An existing administrator or code 001 conflicts with the requested setup. No user, password or permissions were overwritten.",
            "AdministratorMappingConflict" => "The existing central assignment does not match the requested administrator.",
            "AdministratorSchemaUnsupported" => "Apply the supported company migrations before initializing the administrator.",
            "AdministratorVerificationFailed" => "The administrator and its central assignment could not be verified. No changes were committed.",
            "DefaultDataVerificationFailed" => "The default store assignment could not be verified. Review the company defaults before retrying.",
            "DuplicateJob" => "This database already has a provisioning job. Review the original job before making changes.",
            "DatabaseExists" => "A database with this name already exists. No changes were made.",
            "InvalidDatabaseName" => "Enter 1–64 letters, numbers or underscores; system database names are reserved.",
            "MissingConnectionDetails" => "Enter the MySQL connection details and database name.",
            "DatabaseNameMismatch" => "The requested database name does not match the submitted connection details.",
            "MissingCredentials" => "Enter both MySQL account usernames and passwords.",
            "SeparateAccountsRequired" => "Use different MySQL accounts for provisioning and normal ERP operations.",
            "UnapprovedDatabase" => "Select the database name approved in the local provisioning configuration.",
            "ProvisioningConnectionFailed" => "MySQL connection failed. Verify the server, port, credentials and TLS configuration.",
            "ProvisioningGrantsRejected" => "MySQL accounts must have the required privileges scoped to the entered database. Do not use root as the operational account.",
            "RegistryConflictOrAdministratorUnavailable" => "The code or database is already registered, or the administrator is not an active verified central user.",
            _ => "Check the company information, approved database and accounting period settings."
        };
        return status switch
        {
            "Available" or "AdministratorRepaired" or "AdministratorUnchanged" => Ok(new { status, message }),
            "DuplicateJob" or "DatabaseExists" or "RegistryConflictOrAdministratorUnavailable" => Conflict(new { status, message }),
            _ => BadRequest(new { status, message })
        };
    }
}

public sealed record ProvisioningAvailabilityInput(string? Database, CompanyRegistryInput? Company = null, string? ProvisioningUsername = null, string? ProvisioningPassword = null);

public sealed record MigrationCredentialInput(string? Username, string? Password, bool Save)
{
    public override string ToString() => nameof(MigrationCredentialInput);
}
