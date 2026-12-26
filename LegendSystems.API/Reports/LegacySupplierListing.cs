using System.Data;
using System.Text.Json;
using LegendSystems.API.Authentication;
using LegendSystems.API.ReportsFiles.Layouts.Legacy.Suppliers;
using DevExpress.XtraReports.UI;
using DevExpress.XtraPrinting.Drawing;
using MySqlConnector;

namespace LegendSystems.API.Reports;

internal static class LegacySupplierListing
{
    internal const string Prefix = "SupplierListingReport~";
    internal sealed record Criteria(string StoreFrom, string StoreTo, string? SupplierFrom, string? SupplierTo);

    internal static CompanyScope RequireScope(HttpContext request)
    {
        var scope = CompanyAssignedStores.Resolve(request);
        if (scope is null || scope.Permissions.GetValueOrDefault("ERPReports") != 1 ||
            scope.Permissions.GetValueOrDefault("ERPReportsSuppliers") != 1)
            throw new UnauthorizedAccessException("Supplier reports access denied.");
        return scope;
    }

    internal static Criteria Validate(Criteria f, CompanyScope scope)
    {
        f = new Criteria(f.StoreFrom?.Trim() ?? "", f.StoreTo?.Trim() ?? "",
            f.SupplierFrom?.Trim() ?? "", f.SupplierTo?.Trim() ?? "");
        if (f.StoreFrom.Length is < 1 or > 45 || f.StoreTo.Length is < 1 or > 45 ||
            string.CompareOrdinal(f.StoreFrom, f.StoreTo) > 0 ||
            f.SupplierFrom!.Length > 100 || f.SupplierTo!.Length > 100 ||
            (f.SupplierFrom.Length > 0 && f.SupplierTo.Length > 0 &&
             string.Compare(f.SupplierFrom, f.SupplierTo, StringComparison.OrdinalIgnoreCase) > 0))
            throw new ArgumentException("Invalid store or supplier range.");
        if (!CompanyAssignedStores.Allows(scope, f.StoreFrom) || !CompanyAssignedStores.Allows(scope, f.StoreTo))
            throw new UnauthorizedAccessException("Store access denied.");
        return f;
    }

    internal static Task<MySqlConnection> Connect(HttpContext request) =>
        CompanyOperationalConnection.OpenAsync(request,
            () => throw new InvalidOperationException("Company session required."), request.RequestAborted);

    internal static MySqlCommand FilteredCommand(MySqlConnection db, CompanyScope scope, Criteria f, string select, string suffix = "")
    {
        var cmd = new MySqlCommand(select + @"
            FROM tblsuppliers c
            WHERE c.Store BETWEEN @From AND @To
              AND (@Low = '' OR c.Code >= @Low)
              AND (@High = '' OR c.Code <= @High)" + CompanyAssignedStores.Filter(scope, "c.Store") + suffix, db);
        cmd.Parameters.AddWithValue("@From", f.StoreFrom);
        cmd.Parameters.AddWithValue("@To", f.StoreTo);
        cmd.Parameters.AddWithValue("@Low", f.SupplierFrom ?? "");
        cmd.Parameters.AddWithValue("@High", f.SupplierTo ?? "");
        CompanyAssignedStores.Bind(cmd, scope);
        return cmd;
    }

    internal static async Task<DataTable> ReadDataAsync(MySqlConnection db, CompanyScope scope, Criteria f, CancellationToken ct)
    {
        // Match the original master-file query, adding the two descriptions required by the designer.
        // Scalar lookups prevent duplicate supplier lines if old databases have duplicate lookup codes.
        const string select = @"SELECT c.Code,c.Description,c.Store,c.Contact,c.Email,c.Telephone,c.Cellphone,
            c.Fax,c.TaxNumber,c.Address1,c.Address2,c.Address3,c.Address4,c.Address5,c.Address6,c.Address7,c.Address8,
            c.Postal1,c.Postal2,c.Postal3,c.Postal4,c.Postal5,c.Postal6,c.Postal7,c.Postal8,
            c.CreditLimit,c.payment_terms,c.open_item,c.Blocked,
            COALESCE((SELECT t.tax_description FROM tbltaxtypes t WHERE t.tax_code=c.TaxCode ORDER BY t.ID LIMIT 1),c.TaxCode,'') AS tax_description,
            COALESCE((SELECT x.sup_cat_description FROM tblsuppliercategories x WHERE x.sup_cat_code=c.Category ORDER BY x.ID LIMIT 1),c.Category,'') AS sup_cat_description,
            COALESCE((SELECT m.description FROM tblmultistore m WHERE m.code=c.Store ORDER BY m.id LIMIT 1),'') AS store_name";
        using var cmd = FilteredCommand(db, scope, f, select, " ORDER BY c.Store,c.Code,c.ID");
        using var reader = await cmd.ExecuteReaderAsync(ct);
        var data = new DataTable();
        for (int i = 0; i < reader.FieldCount; i++)
            data.Columns.Add(reader.GetName(i), reader.GetFieldType(i));
        while (await reader.ReadAsync(ct))
        {
            var values = new object[reader.FieldCount];
            reader.GetValues(values);
            data.Rows.Add(values);
        }
        return data;
    }

    private static string Branch(MySqlConnection db, string code)
    {
        using var cmd = new MySqlCommand("SELECT description FROM tblmultistore WHERE code=@Code ORDER BY id LIMIT 1", db);
        cmd.Parameters.AddWithValue("@Code", code);
        var name = Convert.ToString(cmd.ExecuteScalar());
        return string.IsNullOrWhiteSpace(name) ? code : code + " - " + name;
    }

    internal static XtraReport Open(string id, HttpContext request, CompanyScope scope)
    {
        RequireScope(request);
        var token = id[Prefix.Length..];
        if (token.Length is < 4 or > 16384) throw new ArgumentException("Invalid criteria.");
        var f = JsonSerializer.Deserialize<Criteria>(
            Convert.FromBase64String(token.Replace('-', '+').Replace('_', '/').PadRight((token.Length + 3) / 4 * 4, '=')),
            new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? throw new ArgumentException("Missing criteria.");
        f = Validate(f, scope);
        using var db = Connect(request).GetAwaiter().GetResult();
        var data = ReadDataAsync(db, scope, f, request.RequestAborted).GetAwaiter().GetResult();
        var branches = "Branch: " + Branch(db, f.StoreFrom);
        if (f.StoreFrom != f.StoreTo) branches += " To " + Branch(db, f.StoreTo);

        ImageSource? logo = null;
        try
        {
            using var cmd = new MySqlCommand("SELECT com_logo FROM tblparameters LIMIT 1", db);
            if (cmd.ExecuteScalar() is byte[] { Length: > 0 } bytes)
            {
                using var ms = new MemoryStream(bytes);
                using var image = System.Drawing.Image.FromStream(ms);
                logo = new ImageSource(new System.Drawing.Bitmap(image), true);
            }
        }
        catch (Exception ex) when (ex is ArgumentException or System.Runtime.InteropServices.ExternalException or MySqlException)
        {
            request.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(LegacySupplierListing))
                .LogWarning(ex, "Optional supplier listing logo unavailable.");
        }
        var report = new rpt_supplier_list_report1();
        report.Bind(data, scope.Company.Name, scope.Username, branches, logo);
        return report;
    }
}
