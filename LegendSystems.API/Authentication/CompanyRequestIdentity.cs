using System.Globalization;
using System.Security.Claims;

namespace LegendSystems.API.Authentication;

internal static class CompanyRequestIdentity
{
    private static readonly HashSet<string> AliasTypes = new(StringComparer.Ordinal)
    {
        "username", "preferred_username", "groupId", "admin", "explorer"
    };

    internal static ClaimsPrincipal WithErpAliases(ClaimsPrincipal authenticatedPrincipal, CompanyScope scope)
    {
        // These aliases are request-local and are derived only from the freshly verified ERP row.
        // They preserve the company JWT's purpose, audience, session identifiers and mapped subject.
        var aliases = new ClaimsIdentity([
            new Claim("username", scope.Username),
            new Claim("preferred_username", scope.Username),
            new Claim("groupId", scope.ErpGroupId.ToString(CultureInfo.InvariantCulture)),
            new Claim("admin", scope.ErpAdministrator ? "1" : "0"),
            new Claim("explorer", scope.ErpExplorer ? "1" : "0")
        ]);
        var identities = authenticatedPrincipal.Identities.Select(identity => new ClaimsIdentity(
            identity.Claims.Where(claim => !AliasTypes.Contains(claim.Type)), identity.AuthenticationType,
            identity.NameClaimType, identity.RoleClaimType));
        return new ClaimsPrincipal(identities.Append(aliases));
    }
}
