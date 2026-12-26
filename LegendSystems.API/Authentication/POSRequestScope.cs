using Microsoft.AspNetCore.Mvc.Controllers;
using System.Security.Claims;
using System.IdentityModel.Tokens.Jwt;
using System.Text.Json;
using MySqlConnector;

namespace LegendSystems.API.Authentication;

// This boundary applies only to the dedicated POS routes. Never synthesise ERP permissions.
internal static class POSRequestScope
{
    internal static bool CanTrade(CompanyScope scope) => new[] { "POSCashSales", "POSCardSales", "POSAccountSales", "POSCreditNote" }.Any(p => Allowed(scope,p));
    private static bool Allowed(CompanyScope scope, string p) => scope.Permissions.TryGetValue(p, out var v) && v == 1;
    private static readonly HashSet<string> Routes = new(StringComparer.OrdinalIgnoreCase)
    {
        "GET api/pos/auth/test-company-connection", "POST api/pos/auth/login", "POST api/pos/auth/manager-authorise",
        "GET api/pos/customers", "GET api/pos/customers/details", "GET api/pos/plu/categories", "GET api/pos/plu/items", "GET api/pos/plu/lookup",
        "GET api/pos/items/lookup", "GET api/pos/items/pricing", "GET api/pos/parameters", "PUT api/pos/parameters/use-smart-invoice", "GET api/pos/vat", "GET api/pos/sales-reps",
        "GET api/pos/sales-documents/a4-pdf", "POST api/pos/sales-documents/save", "GET api/pos/sales-documents/original-invoice/{documentNumber}", "GET api/pos/sales-documents/print/{documentNumber}",
        "POST api/pos/savesale/save", "GET api/pos/savesale/list", "GET api/pos/savesale/{id:long}", "DELETE api/pos/savesale/{id:long}", "POST api/pos/savesale/{id:long}/complete",
        "GET api/pos/recalltransaction/{documentNumber}", "GET api/pos/recalltransaction/print/{documentNumber}", "GET api/pos/transactionlist", "GET api/pos/transactionlist/quotations", "GET api/pos/transactionlist/quotation/{documentNumber}", "POST api/pos/transactionlist/quotation/{documentNumber}/mark-used",
        "GET api/pos/cashup/denominators", "GET api/pos/cashup/cashup-init", "POST api/pos/cashup/issue-float", "POST api/pos/cashup/finalise", "POST api/pos/payout",
        "GET api/pos/account-payment/customer/{customerCode}/transactions", "POST api/pos/account-payment/receipt", "GET api/pos/documents/next-number", "GET api/pos/ledger-accounts/lookup", "GET api/pos/suppliers", "GET api/pos/smartcall/networks"
    };
    internal static async Task<bool> ValidateAsync(HttpContext context)
    {
        var r = context.Request;
        var action = context.GetEndpoint()?.Metadata.GetMetadata<ControllerActionDescriptor>();
        var template = action?.AttributeRouteInfo?.Template?.Trim('/');
        async Task<bool> Deny(string message, int status = 403)
        {
            context.Response.StatusCode = status;
            await context.Response.WriteAsJsonAsync(new { success = false, message });
            return false;
        }
        if (!r.IsHttps || action is null || !action.ControllerName.StartsWith("POS", StringComparison.Ordinal) || template is null || !Routes.Contains(r.Method + " " + template))
            return await Deny("POS route is not permitted.");
        if (!r.Headers.TryGetValue("X-Company", out var header) || header.Count != 1 || !System.Text.RegularExpressions.Regex.IsMatch(header.ToString(), @"\A[A-Za-z0-9_]{1,64}\z"))
            return await Deny("A valid terminal company is required.");
        if (template.Equals("api/pos/auth/login", StringComparison.OrdinalIgnoreCase) || template.Equals("api/pos/auth/test-company-connection", StringComparison.OrdinalIgnoreCase)) return true;
        var user = context.User;
        if (user.Identity?.IsAuthenticated != true || !user.HasClaim("bo_pos_terminal", "1") || user.HasClaim(OperationalCompanySessions.PurposeClaim, OperationalCompanySessions.Purpose) ||
            !ulong.TryParse(user.FindFirst(CompanyLicensingPolicy.PosCompanyClaim)?.Value, out var companyId) ||
            !ulong.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier) ?? user.FindFirstValue(JwtRegisteredClaimNames.Sub), out var localId) ||
            user.Identity.Name is not { } username || user.FindFirstValue("bo_pos_store") is not { } storeCode || user.FindFirstValue("bo_pos_till") is not { } till)
            return await Deny("Sign in again using the dedicated POS login.");
        try
        {
            var services = context.RequestServices;
            var config = services.GetRequiredService<IConfiguration>();
            var target = CentralAuthStore.ReadInstallationConnection(config);
            var registry = services.GetRequiredService<CompanyRegistry>();
            var company = await registry.FindActiveTargetAsync(target.Server, checked((int)target.Port), header.ToString(), context.RequestAborted);
            if (company?.Id != companyId) return await Deny("Terminal company does not match the authenticated session.");
            var licensing = services.GetRequiredService<CompanyLicensingStore>();
            if (CompanyLicensingPolicy.Enforced(config))
            {
                var licence = await licensing.GetAsync(companyId, context.RequestAborted);
                if (licence?.CanWrite(licensing.Now) != true || !licence.Modules.Contains("pos", StringComparer.Ordinal)) return await Deny("No active POS entitlement.");
            }
            var scope = await services.GetRequiredService<OperationalCompanySessions>().ValidatePosAsync(company, username, localId, storeCode, context.RequestAborted);
            if (scope is null) return await Deny("Cashier or assigned store is no longer active.");
            foreach (var pair in r.Query)
            {
                if (pair.Key.Equals("store", StringComparison.OrdinalIgnoreCase) || pair.Key.Equals("storeCode", StringComparison.OrdinalIgnoreCase))
                { if (pair.Value.Count != 1 || pair.Value.ToString() != storeCode) return await Deny("Store does not match this terminal."); }
                if (pair.Key.Equals("till", StringComparison.OrdinalIgnoreCase) || pair.Key.Equals("tillNum", StringComparison.OrdinalIgnoreCase))
                { if (pair.Value.Count != 1 || pair.Value.ToString() != till) return await Deny("Till does not match this terminal."); }
            }
            var operation = context.GetEndpoint()?.Metadata.GetMetadata<CompanyOperationAttribute>();
            // Keep the existing action-level checks; only POS lookup permissions differ from ERP maintenance.
            if ((action.ControllerName is "POSCustomers" or "POSItems" or "POSPLU") && !CanTrade(scope)) return await Deny("Cashier sales permission required.");
            if (operation is { StoreQuery: { } key } && (!r.Query.TryGetValue(key, out var value) || value.Count != 1 || value.ToString() != storeCode)) return await Deny("Assigned terminal store is required.");
            if (r.ContentLength is > 0 || r.Headers.ContainsKey("Transfer-Encoding"))
            {
                var limit = operation?.MaxBodyBytes > 0 ? operation.MaxBodyBytes : 65536;
                if (!r.HasJsonContentType() || r.ContentLength is null || r.ContentLength > limit) return await Deny("Invalid POS request body.", 400);
                r.EnableBuffering();
                using var json = await JsonDocument.ParseAsync(r.Body, cancellationToken: context.RequestAborted);
                r.Body.Position = 0;
                if (json.RootElement.ValueKind != JsonValueKind.Object) return await Deny("Invalid POS request body.", 400);
                foreach (var prop in json.RootElement.EnumerateObject())
                {
                    if (prop.Name.Equals("store", StringComparison.OrdinalIgnoreCase) || prop.Name.Equals("storeCode", StringComparison.OrdinalIgnoreCase))
                    { if (prop.Value.ToString() != storeCode) return await Deny("Store does not match this terminal."); }
                    if (prop.Name.Equals("till", StringComparison.OrdinalIgnoreCase) || prop.Name.Equals("tillNum", StringComparison.OrdinalIgnoreCase) || prop.Name.Equals("tillNumber", StringComparison.OrdinalIgnoreCase))
                    { if (prop.Value.ToString() != till) return await Deny("Till does not match this terminal."); }
                }
            }
            context.Items[OperationalCompanySessions.ScopeItem] = scope;
            context.User = CompanyRequestIdentity.WithErpAliases(user, scope);
            r.Headers["X-Company"] = company.Database;
            context.Response.Headers.CacheControl = "no-store";
            return true;
        }
        catch (JsonException) { return await Deny("Invalid POS JSON.", 400); }
        catch (Exception e) when (e is MySqlException or InvalidOperationException) { return await Deny("POS company session is unavailable.", 503); }
    }
}
