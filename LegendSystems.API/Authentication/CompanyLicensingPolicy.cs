using Microsoft.AspNetCore.Mvc.Controllers;
using MySqlConnector;

namespace LegendSystems.API.Authentication;

internal static class CompanyLicensingPolicy
{
    internal const string PosCompanyClaim = "bo_licensed_pos_company";
    private static readonly HashSet<string> PosControllers =
        ["AccountPayment", "Cashup", "SaveSale", "Payout", "RecallTransaction", "TransactionList", "Smartcall", "PLU",
         "Items", "Customers", "SalesReps", "SalesDocuments", "Parameters", "Vat"];

    internal const string LicenceItem = "BackOffice.CompanyLicence";
    internal static bool Enabled(IConfiguration configuration) =>
        Enforced(configuration) || configuration.GetValue<bool>("CompanyLicensing:Enabled");
    internal static bool Enforced(IConfiguration configuration) =>
        configuration.GetValue<bool>("CompanyLicensing:Enforce");

    private static readonly IReadOnlyDictionary<string, HashSet<string>> ModulesByController =
        new Dictionary<string, HashSet<string>>(StringComparer.Ordinal)
        {
            ["inventory"] = ["Products", "Items", "Categories", "ProductLinking", "Groups", "StockAdjustment", "Inventory", "Warehouses", "StockTake", "ItemList", "GlobalStockQty", "InventoryCategorySub", "ItemSalesDetails", "Ibt", "PLU", "StockTransfer", "ProductCategories", "StockEnquiry", "MaterialRequirements"],
            ["customers"] = ["CustomerDetails", "Customers", "CustomerCategories", "AccountsReceivable", "SalesDocuments", "SalesDocument", "PendingDocuments", "CustomerTransactions", "SalesOrders", "Quotations", "CustomerAccounts", "CustomerLookup", "SalesReps", "SalesRep", "Salesman", "SalesRepDetails", "CustomerPricing", "DocumentLinks", "TransactionList", "RecallTransaction"],
            ["suppliers"] = ["SuppliersDetails", "Suppliers", "SupplierCategories", "AccountsPayable", "SupplierInvoices", "SupplierTransactions", "PendingSupplierDocuments", "Purchases", "SupplierLookup", "Purchase", "SupplierCategory", "SupplierDocumentLinks"],
            ["accounting"] = ["GeneralLedger", "FinancialStatements", "Journals", "CashBook", "CashbookDescription", "LedgerDetailes", "Approvals", "YearEnd", "TaxReport", "LedgerAccounts", "JournalEntry", "ProcessTransactions", "Payroll"],
            ["pos"] = ["POS", "PosSales", "SaveSale", "Cashup", "AccountPayment", "Till", "TillSettings", "Payout", "PosReport", "Airtime"],
            ["stores"] = ["MultiStore", "StoreTargets", "DataTransfer"],
            ["manufacturing"] = ["Production", "BOM", "Manufacturing"],
            ["procurement"] = ["ProcurementDashboardReports", "Procurement", "PurchasePlanning"],
            ["treasury"] = ["Treasury", "TreasuryDashboard"],
            ["reporting"] = ["Reports", "Report", "Reporting", "Dashboard", "SalesDocumentPdf", "PrintInvoice", "ReportsCatalog", "CustomQueryBuilder", "CustomReportDesigner", "CustomWebDocumentViewer", "DashboardManagement", "TurnoverComparisonPreparation"],
            ["ai"] = ["AI", "AiAssistant", "AskAi"],
            ["bankfeeds"] = ["BankFeeds"],
            ["whatsapp"] = ["WhatsApp", "WhatsAppDocuments"]
        };

    private static readonly HashSet<string> CoreControllers =
        ["AuditTrail", "CompanySession", "CompanyDetail", "Stores", "UserGroups", "UserAccount", "UserAccounts",
         "CompanyParameters", "EmployeeSelfService", "HR", "LearningCentre", "JobCards", "RegionalSettings",
         "Profile", "Parameters", "DocumentNumber", "Period", "Periods", "Learning", "HrEmployees", "Employee", "ExpenseClaims", "LeaveRequests", "TravelRequests", "ServiceBooking", "ServiceBookingLookups", "ServiceBookingAvailability", "ServiceTypes", "Currency", "Currencies", "Vat", "Numbering"];

    // Every entry is a reviewed action. Company scope still validates the endpoint, ERP permission and assigned stores.
    private static readonly HashSet<(string Method, string Controller, string Action)> HistoricalOperations =
    [
        ("GET", "CompanySession", "Context"),
        ("GET", "CompanyDetail", "GetCompanyDetail"),
        ("GET", "ReportsCatalog", "GetCatalog"),
        ("GET", "FinancialStatements", "GetReport"),
        ("GET", "FinancialStatements", "GetPeriods"),
        ("GET", "GeneralLedger", "GetTrialBalance"),
        ("GET", "SalesDocuments", "GetOriginalInvoice"),
        ("GET", "SalesDocuments", "GetDocumentForPrint"),
        ("GET", "DataTransfer", "Export")
    ];

    internal static bool CanEnter(CompanyLicence? licence, DateTime now) => licence is null || licence.CanEnter(now);

    internal static bool Allows(CompanyLicence? licence, DateTime now, string controller, string action, string method, string path)
    {
        if (!CanEnter(licence, now)) return false;
        if (licence?.CanWrite(now) != true)
            return HistoricalOperations.Contains((method, controller, action));
        if (controller == "Stores" && !HttpMethods.IsGet(method)) return Has("stores");
        if (path.Contains("whatsapp", StringComparison.OrdinalIgnoreCase) ||
            action.Contains("WhatsApp", StringComparison.OrdinalIgnoreCase))
            return Has("whatsapp") && (!ModulesByController["customers"].Contains(controller) || Has("customers"));
        if (path.Contains("/ai/", StringComparison.OrdinalIgnoreCase) || action.Contains("AiAssistant", StringComparison.OrdinalIgnoreCase))
            return Has("ai");
        foreach (var (module, controllers) in ModulesByController)
            if (controllers.Contains(controller)) return Has(module);
        return CoreControllers.Contains(controller);

        bool Has(string module) => licence!.Modules.Contains(module, StringComparer.Ordinal);
    }

    internal static async Task RequireScopedSessionAsync(HttpContext context, RequestDelegate next)
    {
        var configuration = context.RequestServices.GetRequiredService<IConfiguration>();
        var path = context.Request.Path;
        if (path.StartsWithSegments("/api/pos"))
        {
            if (await POSRequestScope.ValidateAsync(context)) await next(context);
            return;
        }
        if (context.User.HasClaim("bo_pos_terminal", "1"))
        {
            context.Response.StatusCode = 403;
            return;
        }
        // Central identity/admin endpoints have their own policies. The only
        // ERP identity admitted when enforcing is a validated company token.
        if ((Enforced(configuration) || (CentralAuthStore.UsesDefaultConnection(configuration) && path.StartsWithSegments("/api"))) &&
            !path.StartsWithSegments("/api/central-auth") &&
            !path.StartsWithSegments("/api/central-admin") && path != "/health" &&
            !context.User.HasClaim(OperationalCompanySessions.PurposeClaim, OperationalCompanySessions.Purpose))
        {
            if (!await AllowsPosAsync(context, configuration))
            {
                context.Response.StatusCode = 403;
                await context.Response.WriteAsJsonAsync(new { message = "A licensed company session is required." });
                return;
            }
        }
        await next(context);
    }

    private static async Task<bool> AllowsPosAsync(HttpContext context, IConfiguration configuration)
    {
        // Only these existing sign-in/preflight operations can run without a POS token.
        var path = context.Request.Path;
        if (path == "/api/auth/login" && HttpMethods.IsPost(context.Request.Method)) return context.Request.IsHttps;
        if (path == "/api/auth/test-company-connection" && HttpMethods.IsGet(context.Request.Method)) return context.Request.IsHttps;
        var action = context.GetEndpoint()?.Metadata.GetMetadata<ControllerActionDescriptor>();
        var approvedPosManager = CentralAuthStore.UsesDefaultConnection(configuration) && !Enforced(configuration) &&
            path == "/api/auth/manager-authorise" && HttpMethods.IsPost(context.Request.Method);
        if (context.User.Identity?.IsAuthenticated != true || !context.Request.IsHttps ||
            action is null || (!PosControllers.Contains(action.ControllerName) && !approvedPosManager) ||
            !ulong.TryParse(context.User.FindFirst(PosCompanyClaim)?.Value, out var companyId) ||
            !context.Request.Headers.TryGetValue("X-Company", out var header) || header.Count != 1) return false;
        var schema = header[0];
        if (schema is null || !System.Text.RegularExpressions.Regex.IsMatch(schema, @"\A[A-Za-z0-9_]{1,64}\z")) return false;
        if (!HttpMethods.IsGet(context.Request.Method) &&
            action.ControllerName is "Items" or "Customers" or "SalesReps" or "Parameters" or "Vat" or "RecallTransaction" or "TransactionList")
            return false;
        try
        {
            var target = new MySqlConnectionStringBuilder(configuration.GetConnectionString("DefaultConnection"));
            var store = context.RequestServices.GetRequiredService<CompanyLicensingStore>();
            if (CentralAuthStore.UsesDefaultConnection(configuration))
            {
                var registry = context.RequestServices.GetService<CompanyRegistry>();
                var registered = registry is { UsesPrimaryAccount: true } && target.Port <= 65535
                    ? await registry.FindActiveTargetAsync(target.Server, (int)target.Port, schema, context.RequestAborted)
                    : null;
                if (registered?.Id != companyId || context.User.Identity?.Name is not { } actor ||
                    !await store.HasActiveAssignmentAsync(companyId, actor, context.RequestAborted))
                    return false;
                if (!Enforced(configuration)) return true;
                var current = await store.GetAsync(companyId, context.RequestAborted);
                return current?.CanWrite(store.Now) == true && current.Modules.Contains("pos", StringComparer.Ordinal) &&
                    ((!path.Value!.Contains("whatsapp", StringComparison.OrdinalIgnoreCase) &&
                      !action.ActionName.Contains("WhatsApp", StringComparison.OrdinalIgnoreCase)) ||
                      current.Modules.Contains("whatsapp", StringComparer.Ordinal));
            }
            var licence = await store.FindByEndpointAsync(target.Server, target.Port, schema, context.RequestAborted);
            return licence?.CompanyId == companyId && licence.CanWrite(store.Now) &&
                context.User.Identity?.Name is { } username &&
                await store.HasActiveAssignmentAsync(companyId, username, context.RequestAborted) &&
                licence.Modules.Contains("pos", StringComparer.Ordinal) &&
                (!(path.Value?.Contains("whatsapp", StringComparison.OrdinalIgnoreCase) ?? false) &&
                    !action.ActionName.Contains("WhatsApp", StringComparison.OrdinalIgnoreCase) ||
                    licence.Modules.Contains("whatsapp", StringComparer.Ordinal));
        }
        catch (Exception error) when (error is MySqlException or CentralAuthSetupException or ArgumentException) { return false; }
    }

    internal static async Task GuardStoreLimitAsync(HttpContext context, RequestDelegate next)
    {
        var services = context.RequestServices;
        if (!Enforced(services.GetRequiredService<IConfiguration>()) ||
            context.Items[OperationalCompanySessions.ScopeItem] is not CompanyScope scope ||
            context.GetEndpoint()?.Metadata.GetMetadata<ControllerActionDescriptor>() is not
            { ControllerName: "MultiStore", ActionName: "Create" })
        {
            await next(context);
            return;
        }

        var ct = context.RequestAborted;
        var licences = services.GetRequiredService<CompanyLicensingStore>();
        await using var central = licences.CreateConnection();
        await central.OpenAsync(ct);
        await using var tx = await central.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, ct);
        if (!await CompanyLicensingStore.LockCompanyAsync(central, tx, scope.Company.Id, ct))
        {
            context.Response.StatusCode = 403;
            return;
        }
        var licence = await CompanyLicensingStore.ReadAsync(central, tx, scope.Company.Id, ct);
        if (licence is null || !Allows(licence, licences.Now, "MultiStore", "Create", "POST", "/api/multistore/create"))
        {
            context.Response.StatusCode = 403;
            return;
        }
        await using var company = await services.GetRequiredService<CompanyRegistry>().OpenOperationalAsync(scope.Company, ct);
        if (company is null)
        {
            context.Response.StatusCode = 503;
            return;
        }
        await using var count = new MySqlCommand("SELECT COUNT(*) FROM tblmultistore", company);
        if (Convert.ToInt64(await count.ExecuteScalarAsync(ct)) >= licence.MaxStores)
        {
            context.Response.StatusCode = 409;
            await context.Response.WriteAsJsonAsync(new { message = "The company has reached its licensed store limit." });
            return;
        }
        await next(context);
        await tx.CommitAsync(ct);
    }

    internal static bool IsStorageFailure(Exception error) =>
        error is MySqlException or CentralAuthSetupException or InvalidCastException or FormatException or
            OverflowException or InvalidOperationException or System.Text.Json.JsonException;

    internal static void LogStorageFailure(ILogger logger, string operation, ulong? companyId, bool enforced, Exception error) =>
        logger.LogWarning("Company licensing storage failed for {Operation}, company {CompanyId}, enforcement {Enforced}, error {ErrorType}, MySQL number {MySqlNumber}.",
            operation, companyId, enforced, error.GetType().Name, (error as MySqlException)?.Number);

    internal static async Task<(bool Available, CompanyLicence? Licence)> ReadForAccessAsync(
        Func<Task<CompanyLicence?>> read, ILogger logger, string operation, ulong companyId, bool enforced)
    {
        try { return (true, await read()); }
        catch (Exception error) when (IsStorageFailure(error))
        {
            LogStorageFailure(logger, operation, companyId, enforced, error);
            return (false, null);
        }
    }

    internal static async Task<bool> CheckAsync(HttpContext context, CompanyScope scope)
    {
        var services = context.RequestServices;
        var configuration = services.GetRequiredService<IConfiguration>();
        if (!Enabled(configuration)) return true;
        var enforced = Enforced(configuration);
        var (available, licence) = await ReadForAccessAsync(
            () => services.GetRequiredService<CompanyLicensingStore>().GetAsync(scope.Company.Id, context.RequestAborted),
            services.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(CompanyLicensingPolicy)),
            "WorkspaceAccess", scope.Company.Id, enforced);
        if (!available)
        {
            if (!enforced) return true;
            context.Response.StatusCode = 503;
            await context.Response.WriteAsJsonAsync(new { message = "Company licensing is temporarily unavailable." });
            return false;
        }
        context.Items[LicenceItem] = licence;
        if (!enforced) return true;
        var now = services.GetRequiredService<CompanyLicensingStore>().Now;
        var action = context.GetEndpoint()?.Metadata.GetMetadata<ControllerActionDescriptor>();
        if (action is not null &&
            Allows(licence, now, action.ControllerName, action.ActionName, context.Request.Method, context.Request.Path.Value ?? ""))
            return true;
        context.Response.StatusCode = 403;
        await context.Response.WriteAsJsonAsync(new
        {
            message = licence is null || licence.Status(now) == "Expired" ? "This company has reports and export access only. Contact your administrator to renew." :
                "The company licence does not allow this operation."
        });
        return false;
    }
}
