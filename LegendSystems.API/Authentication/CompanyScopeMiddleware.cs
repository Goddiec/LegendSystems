using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;
using MySqlConnector;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace LegendSystems.API.Authentication;

internal static class CompanyScopeMiddleware
{
    internal static async Task RestrictAsync(HttpContext context, RequestDelegate next)
    {
        if (!context.User.HasClaim(OperationalCompanySessions.PurposeClaim, OperationalCompanySessions.Purpose))
        {
            await next(context);
            return;
        }

        var request = context.Request;
        var path = request.Path;
        var query = request.Query;
        string? storeKey = null;
        var permissionName = path.Value?.ToLowerInvariant() switch
        {
            "/api/customer-categories" => "ERPCustomerCategory",
            "/api/supplier-categories" => "ERPSupplierCategory",
            _ => ""
        };
        var operation = context.GetEndpoint()?.Metadata.GetMetadata<CompanyOperationAttribute>();
        var isReportViewer = path == "/DXXRDV" &&
            context.GetEndpoint()?.Metadata.GetMetadata<Microsoft.AspNetCore.Mvc.Controllers.ControllerActionDescriptor>()
                ?.ControllerTypeInfo.AsType() == typeof(LegendSystems.API.Controllers.CustomWebDocumentViewerController);
        var isTurnoverPreparation = path == "/api/reports/turnover-comparison/prepare" &&
            context.GetEndpoint()?.Metadata.GetMetadata<Microsoft.AspNetCore.Mvc.Controllers.ControllerActionDescriptor>()
                ?.ControllerTypeInfo.AsType() == typeof(LegendSystems.API.Controllers.TurnoverComparisonPreparationController);
        const long turnoverBodyLimit = 4096;
        bool auditedRoute;
        if (isReportViewer)
        {
            permissionName = "ERPReports";
            auditedRoute = true;
        }
        else if (isTurnoverPreparation)
        {
            permissionName = "ERPReports";
            auditedRoute = HttpMethods.IsPost(request.Method) && query.Count == 0;
        }
        else if (operation is not null)
        {
            permissionName = operation.Permission;
            storeKey = operation.StoreQuery;
            if (operation.AllowOmittedStore && storeKey is not null && !query.ContainsKey(storeKey))
                storeKey = null;
            auditedRoute = string.Equals(request.Method, operation.Method, StringComparison.OrdinalIgnoreCase) &&
                permissionName.Length != 0 && QueryMatches(query, operation.QueryKeys);
        }
        else if (path == "/api/companydetail")
        {
            storeKey = "storeCode";
            auditedRoute = QueryMatches(query, storeKey);
        }
        else if (path == "/api/company-session/context" || path == "/api/stores" || permissionName.Length > 0)
        {
            auditedRoute = query.Count == 0;
        }
        else if (AccountReadRoutes.TryGetValue(path.Value ?? "", out var rule))
        {
            permissionName = rule.Permission;
            storeKey = rule.StoreKey;
            if ((path.StartsWithSegments("/api/generalledger") || path == "/api/financialstatements/report") &&
                !query.ContainsKey("store"))
                storeKey = null;
            if (AssignedStoreIdReads.Contains(path.Value ?? "") && storeKey is not null &&
                !query.ContainsKey(storeKey) && query.Count == 1 && int.TryParse(query["id"], out var id) && id > 0)
                storeKey = null;
            auditedRoute = QueryMatches(query, rule.QueryKeys);
        }
        else if (MatchDocumentRead(context) is { } document)
        {
            permissionName = document.Permission;
            storeKey = document.StoreKey;
            auditedRoute = permissionName.Length > 0 && QueryMatches(query, document.QueryKeys);
        }
        else if (TryUserDirectoryRead(context, out var directoryPermission))
        {
            permissionName = directoryPermission;
            auditedRoute = path == "/api/useraccounts/list" ? QueryMatches(query, "search") : query.Count == 0;
        }
        else
        {
            auditedRoute = IsProductRead(path, query, out storeKey);
            permissionName = path == "/api/items/lookup" ? "item-lookup" : "ERPEditItem";
        }
        var validRequestShape = isReportViewer
            ? (HttpMethods.IsGet(request.Method) && QueryMatches(query, "actionKey", "arg", "unifier") &&
                request.ContentLength is not > 0 && !request.Headers.ContainsKey("Transfer-Encoding")) ||
              (HttpMethods.IsPost(request.Method) && query.Count == 0 && request.ContentLength is > 0 and <= 131072 &&
                request.ContentType?.StartsWith("application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase) == true)
            : isTurnoverPreparation
            ? request.HasJsonContentType() && request.ContentLength is > 0 and <= turnoverBodyLimit &&
                !request.Headers.ContainsKey("Transfer-Encoding")
            : operation is { MaxBodyBytes: > 0 } bodyRule
            ? ((path == "/api/employee-self-service/details" || path == "/api/employee-self-service/expenses" || path == "/api/employee-self-service/leave" || path == "/api/employee-self-service/travel") && HttpMethods.IsPost(request.Method) && bodyRule.Permission == "employee-self-profile"
                || (path == "/api/learning/resources/upload" && HttpMethods.IsPost(request.Method) && bodyRule.Permission == "learning-administration")
                || bodyRule.Permission == "hr-management" && HttpMethods.IsPost(request.Method) && System.Text.RegularExpressions.Regex.IsMatch(path.Value ?? "", @"^/api/hr/employees/[0-9]+/documents$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
                ? request.HasFormContentType && request.ContentType!.StartsWith("multipart/form-data;", StringComparison.OrdinalIgnoreCase)
                : request.HasJsonContentType()) && !(request.ContentLength > bodyRule.MaxBodyBytes)
            : (operation is not null || HttpMethods.IsGet(request.Method)) &&
                context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpRequestBodyDetectionFeature>()?.CanHaveBody != true &&
                request.ContentLength is not > 0 && !request.Headers.ContainsKey("Transfer-Encoding");
        if (!auditedRoute || !request.IsHttps || !validRequestShape)
        {
            Deny(context, auditedRoute ? "Invalid request shape" : "Route outside operational scope");
            return;
        }
        if (!request.Headers.TryGetValue("X-Company", out var header) || header.Count != 1)
        {
            Deny(context, "Company header missing or repeated");
            return;
        }

        var service = context.RequestServices.GetService<OperationalCompanySessions>();
        try
        {
            var scope = service is null ? null : await service.ValidateAsync(context.User, header.ToString(), context.RequestAborted);
            if (scope is null)
            {
                Deny(context, "Company session or assignment invalid");
                return;
            }
            if (permissionName.Length > 0 && !HasPermission(scope, permissionName))
            {
                Deny(context, "Mapped ERP permission denied");
                return;
            }
            if ((isReportViewer || isTurnoverPreparation) && !await CompanyLicensingPolicy.CheckAsync(context, scope))
                return;
            if (storeKey is not null && (!query.TryGetValue(storeKey, out var store) || store.Count != 1 ||
                    string.IsNullOrWhiteSpace(store[0]) || ((storeKey == "store" || path == "/api/ledger-details/list") &&
                    store.ToString().Trim().Length > 3) || !scope.Stores.Contains(store.ToString().Trim(), StringComparer.Ordinal)))
            {
                Deny(context, "Assigned store required");
                return;
            }
            context.Items[OperationalCompanySessions.ScopeItem] = scope;
            context.User = CompanyRequestIdentity.WithErpAliases(context.User, scope);
            request.Headers["X-Company"] = scope.Company.Database;
            context.Response.Headers.CacheControl = "no-store";
        }
        catch (MySqlException)
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            return;
        }
        if (operation is { MaxBodyBytes: > 0 } limited &&
            context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } bodyLimit &&
            (bodyLimit.MaxRequestBodySize is null || bodyLimit.MaxRequestBodySize > limited.MaxBodyBytes))
            bodyLimit.MaxRequestBodySize = limited.MaxBodyBytes;

        if (isTurnoverPreparation &&
            context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } turnoverLimit &&
            (turnoverLimit.MaxRequestBodySize is null || turnoverLimit.MaxRequestBodySize > turnoverBodyLimit))
            turnoverLimit.MaxRequestBodySize = turnoverBodyLimit;

        await next(context);
    }

    private static void Deny(HttpContext context, string reason)
    {
        var route = (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? "(unmatched)";
        context.RequestServices.GetService<ILoggerFactory>()?.CreateLogger(nameof(CompanyScopeMiddleware))
            .LogInformation("Company scope denied for {Route}. Reason: {Reason}. Trace: {TraceId}",
                route, reason, context.TraceIdentifier);
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
    }

    private static bool TryUserDirectoryRead(HttpContext context, out string permission)
    {
        var route = (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText?.ToLowerInvariant();
        permission = route switch
        {
            "api/useraccounts/groups" or "api/useraccounts/first" or "api/useraccounts/last" or
                "api/useraccounts/next-code" or "api/useraccounts/next/{currentcode}" or
                "api/useraccounts/previous/{currentcode}" or "api/useraccounts/{code}" or
                "api/useraccounts/list" => "ERPUserAccount",
            "api/usergroups/first" or "api/usergroups/last" or "api/usergroups/{id:int}" or
                "api/usergroups/list" or "api/usergroups/next/{id:int}" or
                "api/usergroups/previous/{id:int}" or "api/usergroups/user-groups" => "ERPUserGroups",
            _ => ""
        };
        return permission.Length > 0;
    }

    private const string Customer = "ERPEditCustomer";
    private const string Supplier = "ERPEditSupplier";
    private const string Ledger = "ERPEditGL";
    private const string Cashbook = "ERPProcessCashbook";
    private const string StockAdjustment = "ERPProcessInventoryJournal";

    private const string AccountLookups = "account-lookups";
    private const string VatAndPeriods = "vat-and-periods";

    private static bool HasPermission(CompanyScope scope, string permission) =>
        permission switch
        {
            "dashboard-self-configuration" or "personalization-self" => true,
            "employee-self-profile" => true,
            "hr-management" => scope.ErpAdministrator,
            "payroll-management" => scope.ErpAdministrator,
            "pending-document-lookup" => scope.Allowed("ERPTaxinvoice") || scope.Allowed("ERPCreditNote") || scope.Allowed("ERPQuotation") || scope.Allowed("ERPSalesOrder"),
            "job-card-management" => scope.ErpAdministrator,
            "service-booking-management" => scope.ErpAdministrator,
            "learning-access" => true,
            "company-parameters-read" => true,
            "financial-periods-read" => true,
            "ledger-account-lookup" => scope.Allowed(Ledger) ||
                LegendSystems.API.Reports.BackOfficeReportProvider.CanOpenCompanyFinancialReports(scope),
            "price-list-lookup" => true,
            "vat-lookup" => true,
            "sales-document-save" => scope.Allowed("ERPTaxinvoice") || scope.Allowed("ERPCreditNote") || scope.Allowed("ERPQuotation") || scope.Allowed("ERPSalesOrder"),
            "salesman-lookup" => scope.Allowed("ERPTaxinvoice") || scope.Allowed("ERPQuotation") || scope.Allowed("ERPSalesOrder") || scope.Allowed("ERPCreditNote") || scope.Allowed("POSCashSales") || scope.Allowed("POSCardSales") || scope.Allowed("POSAccountSales") || scope.Allowed("POSCreditNote") || scope.Allowed("ERPEditCustomer"),
            "production-management" => scope.ErpAdministrator,
            "sales-document-pdf" => scope.Allowed("ERPTaxinvoice") || scope.Allowed("ERPCopyInvoice") || scope.Allowed("POSReprintInvoice") || scope.Allowed("POSReprintDocument") || scope.Allowed("ERPCreditNote") || scope.Allowed("POSCreditNote") || scope.Allowed("ERPQuotation") || scope.Allowed("ERPSalesOrder"),
            "transaction-recall" => scope.Allowed("ERPCreditNote") || scope.Allowed("POSCreditNote"),
            "transaction-reprint" => scope.Allowed("ERPCopyInvoice") || scope.Allowed("POSCopyInvoice") || scope.Allowed("POSReprintInvoice") || scope.Allowed("POSReprintDocument") || scope.Allowed("ERPQuotation") || scope.Allowed("ERPSalesOrder") || scope.Allowed("ERPSupplierInvoice") || scope.Allowed("ERPReturnDebit") || scope.Allowed("ERPPurchaseOrder") || scope.Allowed("ERPGRN"),
            "purchase-document-read" => scope.Allowed("ERPSupplierInvoice") || scope.Allowed("ERPReturnDebit") || scope.Allowed("ERPPurchaseOrder") || scope.Allowed("ERPGRN"),
            "pos-plu-lookup" => scope.Allowed("POSCashSales") || scope.Allowed("POSCardSales") || scope.Allowed("POSAccountSales") || scope.Allowed("POSCreditNote"),
            "learning-administration" => scope.ErpAdministrator,
            "item-sales-details-lookup" => scope.Allowed("ERPTaxinvoice") || scope.Allowed("ERPQuotation") || scope.Allowed("ERPSalesOrder") || scope.Allowed("ERPCreditNote") || scope.Allowed("POSCashSales") || scope.Allowed("POSCardSales") || scope.Allowed("POSAccountSales") || scope.Allowed("POSCreditNote") || scope.Allowed("ERPPurchaseOrder") || scope.Allowed("ERPSupplierInvoice") || scope.Allowed("ERPGRN") || scope.Allowed("ERPReturnDebit"),
            "employee-account-assignment" => scope.ErpAdministrator,
            "document-number-lookup" => scope.Allowed("ERPQuotation") || scope.Allowed("ERPTaxinvoice") || scope.Allowed("POSCashSales") || scope.Allowed("POSCardSales") || scope.Allowed("POSAccountSales") || scope.Allowed("ERPCreditNote") || scope.Allowed("POSCreditNote") || scope.Allowed("ERPSalesOrder") || scope.Allowed("ERPProcessCashbook") || scope.Allowed("ERPPOS") || scope.Allowed("ERPPurchaseOrder") || scope.Allowed("ERPSupplierInvoice") || scope.Allowed("ERPReturnDebit") || scope.Allowed("ERPGRN") || scope.Allowed("POSPayout"),
            "document-link-lookup" => scope.Allowed("ERPTaxinvoice") || scope.Allowed("ERPSalesOrder") || scope.Allowed("ERPQuotation") || scope.Allowed("ERPCreditNote") || scope.Allowed("ERPCopyInvoice") || scope.Allowed("ERPEditTaxInvoice"),
            "item-lookup" => scope.Allowed("ERPEditItem") || scope.Allowed("ERPProcessIBT"),
            "cashbook-description-lookup" => scope.Allowed(Cashbook) || scope.Allowed("ERPJournalEntry"),
            AccountLookups => scope.Allowed(Customer) || scope.Allowed(Supplier),
            VatAndPeriods => scope.Allowed("ERPEditItem") || scope.Allowed(Customer) || scope.Allowed(Supplier) || scope.Allowed(Ledger) || scope.Allowed(Cashbook) || scope.Allowed(StockAdjustment) || scope.Allowed("ERPProcessIBT"),
            _ => scope.Allowed(permission)
        };

    private static bool Allowed(this CompanyScope scope, string permission) =>
        scope.Permissions.TryGetValue(permission, out var value) && value == 1;

    private static readonly HashSet<string> AssignedStoreIdReads = new(StringComparer.OrdinalIgnoreCase)
    {
        "/api/customer-details/details", "/api/suppliers-details/details", "/api/ledger-details/details"
    };

    private sealed record ReadRule(string Permission, string? StoreKey, params string[] QueryKeys);

    private static readonly Dictionary<string, ReadRule> AccountReadRoutes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["/api/customer-details/list"] = new(Customer, "storeCode", "storeCode", "search"),
        ["/api/customer-details/details"] = new(Customer, "storeCode", "storeCode", "id", "customerCode"),
        ["/api/customer-details/categories"] = new(Customer, null),
        ["/api/customers"] = new(Customer, "storeCode", "storeCode", "search", "page", "pageSize"),
        ["/api/customers/details"] = new(Customer, "storeCode", "storeCode", "customerCode"),
        ["/api/customers/balances"] = new(Customer, "storeCode", "storeCode", "customerCode"),
        ["/api/suppliers-details/list"] = new(Supplier, "storeCode", "storeCode", "search"),
        ["/api/suppliers-details/details"] = new(Supplier, "storeCode", "storeCode", "id", "supplierCode"),
        ["/api/suppliers-details/categories"] = new(Supplier, null),
        ["/api/suppliers"] = new(Supplier, "storeCode", "storeCode", "search", "page", "pageSize"),
        ["/api/suppliers/balances"] = new(Supplier, "storeCode", "storeCode", "supplierCode"),
        ["/api/ledger-details/ping"] = new(Ledger, null),
        ["/api/ledger-details/lookups"] = new(Ledger, null),
        ["/api/ledger-details/list"] = new(Ledger, "storeCode", "storeCode", "search"),
        ["/api/ledger-details/details"] = new(Ledger, "store", "store", "id", "number"),
        ["/api/ledger-details/balances"] = new(Ledger, "store", "store", "number"),
        ["/api/generalledger/accounts"] = new(Ledger, "store", "store", "search", "page", "pageSize"),
        ["/api/generalledger/activity"] = new(Ledger, "store", "store", "period", "account", "search", "page", "pageSize"),
        ["/api/generalledger/trial-balance"] = new(Ledger, "store", "store", "period", "search", "page", "pageSize"),
        ["/api/financialstatements/periods"] = new("ERPEnableDisableCust", null),
        ["/api/financialstatements/report"] = new("ERPEnableDisableCust", "store", "store", "fromDate", "toDate", "fromPeriod", "toPeriod"),
        ["/api/periods/last-year"] = new(VatAndPeriods, null),
        ["/api/price-list"] = new(AccountLookups, null),
        ["/api/salesman"] = new(Customer, null, "search"),
        ["/api/vat"] = new(VatAndPeriods, null),
        ["/api/periods/current-year"] = new(VatAndPeriods, null)
    };

    private static ReadRule? MatchDocumentRead(HttpContext context)
    {
        var route = (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText?.ToLowerInvariant();
        var query = context.Request.Query;
        var type = query.TryGetValue("docType", out var value) && value.Count == 1 &&
                   int.TryParse(value[0], out var parsed) ? parsed : 0;
        return route switch
        {
            "api/sales-documents/original-invoice/{documentnumber}" => new("ERPCreditNote", "storeCode", "storeCode"),
            "api/sales-documents/print/{documentnumber}" => new(type switch
            {
                1 => "ERPTaxinvoice",
                2 => "ERPCreditNote",
                3 => "ERPQuotation",
                4 => "ERPSalesOrder",
                _ => ""
            }, "storeCode", "storeCode", "docType"),
            "api/purchases/pending" => new(PurchasePermission(type),
                query.ContainsKey("storeCode") ? "storeCode" : null,
                "docType", "supplierCode", "storeCode", "search", "page", "pageSize"),
            "api/purchases/pending/{documentnumber}" =>
                new(PurchasePermission(type), "storeCode", "docType", "storeCode"),
            _ => null
        };
    }

    private static string PurchasePermission(int type) => type switch
    {
        10 => "ERPSupplierInvoice",
        11 => "ERPReturnDebit",
        12 => "ERPPurchaseOrder",
        13 => "ERPGRN",
        _ => ""
    };

    private static bool IsProductRead(PathString path, IQueryCollection query, out string? storeKey)
    {
        storeKey = null;
        switch (path.Value?.ToLowerInvariant())
        {
            case "/api/categories/main":
            case "/api/categories/fourth":
            case "/api/products/price-list":
                return query.Count == 0;
            case "/api/categories/sub": return QueryMatches(query, "main");
            case "/api/categories/last": return QueryMatches(query, "sub");
            case "/api/products":
                storeKey = "store";
                return QueryMatches(query, "store", "search", "limit");
            case "/api/productlinking/linkstore-list":
                return query.Count == 1 && QueryMatches(query, "itemCode");
            case "/api/items/lookup":
                storeKey = "storeCode";
                return QueryMatches(query, "storeCode", "search", "page", "pageSize", "priceRegime");
            case "/api/groups":
                storeKey = "store";
                return QueryMatches(query, "store");
        }
        if (!path.StartsWithSegments("/api/products", out var tail) || tail.Value is not { Length: > 1 } item ||
            item.AsSpan(1).Contains('/')) return false;
        storeKey = "store";
        return QueryMatches(query, "store");
    }

    private static bool QueryMatches(IQueryCollection query, params string[] names) =>
        query.All(pair => pair.Value.Count == 1 && names.Contains(pair.Key, StringComparer.OrdinalIgnoreCase));
}
