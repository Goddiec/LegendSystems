using LegendSystems.API.Authentication;

namespace LegendSystems.API.Services;

internal sealed record IntelligenceCapability(string Permission, bool RequiresCostVisibility = false)
{
    private static readonly IReadOnlyDictionary<string, IntelligenceCapability> Registered =
        new Dictionary<string, IntelligenceCapability>(StringComparer.Ordinal)
        {
            ["sales"] = new("ERPFinancialDash"),
            ["profit"] = new("ERPFinancialDash", RequiresCostVisibility: true),
            ["units"] = new("ERPEditItem"),
            ["stock"] = new("ERPEditItem"),
            ["stock-value"] = new("ERPEditItem", RequiresCostVisibility: true),
            ["customers"] = new("ERPEditCustomer"),
            ["suppliers"] = new("ERPEditSupplier"),
            ["tax-invoices"] = new("ERPTaxinvoice"),
            ["credit-notes"] = new("ERPCreditNote"),
            ["receivable"] = new("ERPReportsCustomers"),
            ["payable"] = new("ERPReportsSuppliers"),
            ["ledger"] = new("ERPEditGL"),
            ["users"] = new("ERPUserAccount")
        };

    internal static bool Allows(CompanyScope scope, string metric) =>
        Registered.TryGetValue(metric, out var capability) &&
        scope.Permissions.TryGetValue(capability.Permission, out var value) && value == 1 &&
        (!capability.RequiresCostVisibility ||
            scope.Permissions.TryGetValue("ERPHideCostPrice", out var hideCost) && hideCost == 0);
}
