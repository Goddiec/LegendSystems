using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace LegendSystems.API.Authentication;

internal enum CentralAccountStatus
{
    PendingVerification,
    PendingApproval,
    Active,
    Suspended,
    Rejected,
    Disabled
}

internal sealed record CentralAccount(
    ulong Id, bool EmailVerified, CentralAccountStatus Status,
    DateTime? ApprovedAt, DateTime? LockedUntil)
{
    public bool CanAuthenticate(DateTime now) => Id != 0 && EmailVerified && ApprovedAt.HasValue &&
        ApprovedAt <= now && Status == CentralAccountStatus.Active && (LockedUntil is null || LockedUntil <= now);
}

internal sealed record CentralCompanyAssignment(
    ulong UserId, ulong CompanyId, ulong LocalUserId, bool IsActive, bool CompanyIsActive)
{
    public bool Allows(CentralAccount account, ulong companyId, DateTime now) =>
        account.CanAuthenticate(now) && UserId == account.Id && CompanyId == companyId &&
        CompanyId != 0 && LocalUserId != 0 && IsActive && CompanyIsActive;
}

internal sealed class CentralPasswordHasher
{
    public const int MaximumLength = 128;

    public static bool IsSupported([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? password) =>
        password is { Length: > 0 and <= MaximumLength };

    private readonly PasswordHasher<CentralPasswordHasher> _hasher = new(Options.Create(new PasswordHasherOptions
    {
        CompatibilityMode = PasswordHasherCompatibilityMode.IdentityV3,
        IterationCount = 220_000
    }));

    public string Hash(string password)
    {
        if (!IsSupported(password))
            throw new ArgumentException($"Enter a nonempty password of at most {MaximumLength} characters.", nameof(password));

        return _hasher.HashPassword(this, password);
    }

    public PasswordVerificationResult Verify(string hash, string password)
    {
        if (string.IsNullOrEmpty(hash) || !IsSupported(password))
            return PasswordVerificationResult.Failed;

        try
        {
            return _hasher.VerifyHashedPassword(this, hash, password);
        }
        catch (FormatException)
        {
            return PasswordVerificationResult.Failed;
        }
    }
}

internal static class CentralPlatformSecurity
{
    public const string Owner = "PlatformOwner";
    public const string Admin = "PlatformAdmin";

    // Reserved for a future verified central identity. Phase 1 issues no such identity.
    internal const string IdentityType = "BackOffice.CentralPlatform";

    public static void AddPolicies(AuthorizationOptions options)
    {
        options.AddPolicy(Owner, policy => policy.RequireAssertion(context => HasRole(context.User, ownerOnly: true)));
        options.AddPolicy(Admin, policy => policy.RequireAssertion(context => HasRole(context.User, ownerOnly: false)));
    }

    private static bool HasRole(ClaimsPrincipal user, bool ownerOnly) => user.Identities.Any(identity =>
        identity.IsAuthenticated && identity.AuthenticationType == IdentityType &&
        identity.HasClaim("amr", "mfa") &&
        (identity.HasClaim(identity.RoleClaimType, Owner) ||
         (!ownerOnly && identity.HasClaim(identity.RoleClaimType, Admin))));
}
