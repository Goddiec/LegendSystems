using System.Data;
using System.Globalization;
using System.Text.Json;
using LegendSystems.API.Authentication;
using LegendSystems.API.ReportsFiles.Layouts.Legacy.Customers;
using DevExpress.XtraPrinting.Drawing;
using DevExpress.XtraReports.UI;
using MySqlConnector;

namespace LegendSystems.API.Reports;

internal static class LegacyTransactionSummary
{
    internal const string Prefix = "TransactionSummaryReport~";
    internal sealed record Criteria(string StoreFrom, string StoreTo, string DateFrom, string DateTo,
        string TransactionType, bool ShowGp);

    internal static XtraReport Open(string id, HttpContext request)
    {
        var scope = CompanyAssignedStores.Resolve(request);
        if (scope is null || scope.Permissions.GetValueOrDefault("ERPReports") != 1 ||
            scope.Permissions.GetValueOrDefault("ERPReportsPOS") != 1)
            throw new UnauthorizedAccessException("Transaction Summary access denied.");

        var token = id[Prefix.Length..];
        if (token.Length is < 4 or > 16384) throw new ArgumentException("Invalid transaction summary criteria.");
        var criteria = JsonSerializer.Deserialize<Criteria>(
            Convert.FromBase64String(token.Replace('-', '+').Replace('_', '/')
                .PadRight((token.Length + 3) / 4 * 4, '=')),
            new JsonSerializerOptions(JsonSerializerDefaults.Web))
            ?? throw new ArgumentException("Missing transaction summary criteria.");

        var fromStore = criteria.StoreFrom?.Trim() ?? "";
        var toStore = criteria.StoreTo?.Trim() ?? "";
        if (fromStore.Length is < 1 or > 45 || toStore.Length is < 1 or > 45 ||
            string.CompareOrdinal(fromStore, toStore) > 0)
            throw new ArgumentException("Invalid store range.");
        if (!CompanyAssignedStores.Allows(scope, fromStore) || !CompanyAssignedStores.Allows(scope, toStore))
            throw new UnauthorizedAccessException("Store access denied.");

        if (!DateOnly.TryParseExact(criteria.DateFrom, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var fromDate) ||
            !DateOnly.TryParseExact(criteria.DateTo, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var toDate) ||
            fromDate > toDate || toDate == DateOnly.MaxValue || fromDate.Year < 1000)
            throw new ArgumentException("Invalid transaction summary dates.");

        // The supplied desktop all-mode endpoint includes types 1, 2 and 7.
        // Normal-mode endpoint was not supplied: restrict that mode to 1 and 2.
        var allowProforma = scope.Permissions.GetValueOrDefault("ERPBTMode") == 1;
        var transactionType = criteria.TransactionType?.Trim().ToLowerInvariant() ?? "all";
        int docType = transactionType switch
        {
            "all" => 0,
            "invoices" => 1,
            "credit-notes" => 2,
            "proformas" when allowProforma => 7,
            "proformas" => throw new UnauthorizedAccessException("Proforma transaction access denied."),
            _ => throw new ArgumentException("Invalid transaction type.")
        };
        var showGp = criteria.ShowGp &&
            scope.Permissions.TryGetValue("ERPHideCostPrice", out var hideCosts) && hideCosts == 0;

        using var db = CompanyOperationalConnection.OpenAsync(request,
            () => throw new InvalidOperationException("A validated company session is required."),
            request.RequestAborted).GetAwaiter().GetResult();

        var data = new DataTable("TransactionSummary");
        // No cost/GP data is fetched at all when not requested or not authorized.
        var gpColumns = showGp
            ? "COALESCE(v.total_cost,0) AS total_cost, COALESCE(v.gp_amnt,0) AS gp_amnt, COALESCE(v.gp_per,0) AS gp_per"
            : "CAST(0 AS DECIMAL(18,2)) AS total_cost, CAST(0 AS DECIMAL(18,2)) AS gp_amnt, CAST(0 AS DECIMAL(18,2)) AS gp_per";
        using (var cmd = new MySqlCommand(@"
            SELECT v.store, v.storename, v.doc_number, v.doc_type, v.doc_desc,
                   v.sale_date, v.sale_time, COALESCE(v.total_incl,0) AS total_incl,
                   COALESCE(v.total_tax,0) AS total_tax, COALESCE(v.discount,0) AS discount,
                   COALESCE(v.cash,0) AS cash, COALESCE(v.credit_card,0) AS credit_card,
                   COALESCE(v.debit_card,0) AS debit_card, COALESCE(v.account,0) AS account,
                   COALESCE(v.CurrencySymbol,'') AS CurrencySymbol, " + gpColumns + @"
            FROM view_transaction_summary v
            WHERE v.sale_date >= @DateFrom AND v.sale_date < @DateToExclusive
              AND (v.doc_type IN (1,2) OR (@AllowProforma = 1 AND v.doc_type = 7))
              AND (@DocType = 0 OR v.doc_type = @DocType)
              AND v.store BETWEEN @StoreFrom AND @StoreTo" +
            CompanyAssignedStores.Filter(scope, "v.store") +
            " ORDER BY v.store, v.sale_date, v.sale_time, v.doc_number", db))
        {
            cmd.Parameters.AddWithValue("@DateFrom", fromDate.ToDateTime(TimeOnly.MinValue));
            cmd.Parameters.AddWithValue("@DateToExclusive", toDate.AddDays(1).ToDateTime(TimeOnly.MinValue));
            cmd.Parameters.AddWithValue("@StoreFrom", fromStore);
            cmd.Parameters.AddWithValue("@StoreTo", toStore);
            cmd.Parameters.AddWithValue("@AllowProforma", allowProforma ? 1 : 0);
            cmd.Parameters.AddWithValue("@DocType", docType);
            CompanyAssignedStores.Bind(cmd, scope);
            using var reader = cmd.ExecuteReader();
            for (var i = 0; i < reader.FieldCount; i++)
                data.Columns.Add(reader.GetName(i), reader.GetFieldType(i));
            while (reader.Read())
            {
                request.RequestAborted.ThrowIfCancellationRequested();
                var values = new object[reader.FieldCount];
                reader.GetValues(values);
                data.Rows.Add(values);
            }
        }
        // Do not add visibly different currency symbols into a single grand total.
        if (data.Rows.Cast<DataRow>().Select(r => Convert.ToString(r["CurrencySymbol"])).Distinct().Take(2).Count() > 1)
            throw new InvalidOperationException("The selected stores have different currency symbols. Run the report separately for each currency.");

        var branches = "Branch: " + Branch(db, fromStore);
        if (fromStore != toStore) branches += " To " + Branch(db, toStore);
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
            request.RequestServices.GetRequiredService<ILoggerFactory>()
                .CreateLogger(nameof(LegacyTransactionSummary)).LogWarning(ex, "Optional transaction summary logo unavailable.");
        }

        var report = new rpt_transtion_summary();
        report.Bind(data, fromDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            toDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), scope.Company.Name,
            scope.Username, branches, logo, showGp, transactionType,
            scope.Permissions.GetValueOrDefault("ERPReportsCustomers") == 1);
        return report;
    }

    private static string Branch(MySqlConnection db, string code)
    {
        using var cmd = new MySqlCommand(
            "SELECT COALESCE(NULLIF(alias,''),description) FROM tblmultistore WHERE code=@Code ORDER BY id LIMIT 1", db);
        cmd.Parameters.AddWithValue("@Code", code);
        var name = Convert.ToString(cmd.ExecuteScalar());
        return string.IsNullOrWhiteSpace(name) ? code : code + " - " + name;
    }
}
