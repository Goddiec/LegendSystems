using System.Data;
using System.Globalization;
using System.Text.Json;
using LegendSystems.API.Authentication;
using LegendSystems.API.ReportsFiles.Layouts.Legacy.SystemReports;
using DevExpress.XtraPrinting.Drawing;
using DevExpress.XtraReports.UI;
using MySqlConnector;

namespace LegendSystems.API.Reports;

internal static class LegacyTransactionAuditTrail
{
    internal const string Prefix = "TransactionAuditTrailReport~";
    internal sealed record Criteria(string StoreFrom, string StoreTo, string DateFrom, string DateTo, string CashierFrom, string CashierTo, string TillFrom, string TillTo, string TransTypeFrom, string TransTypeTo);

    internal static XtraReport Open(string id, HttpContext request)
    {
        var scope = CompanyAssignedStores.Resolve(request);
        if (scope is null || scope.Permissions.GetValueOrDefault("ERPReports") != 1)
            throw new UnauthorizedAccessException("Transaction audit trail report access denied.");

        var token = id[Prefix.Length..];
        if (token.Length is < 4 or > 16384)
            throw new ArgumentException("Invalid transaction audit trail report criteria.");
        var criteria = JsonSerializer.Deserialize<Criteria>(
            Convert.FromBase64String(token.Replace('-', '+').Replace('_', '/')
                .PadRight((token.Length + 3) / 4 * 4, '=')),
            new JsonSerializerOptions(JsonSerializerDefaults.Web))
            ?? throw new ArgumentException("Missing transaction audit trail report criteria.");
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
            throw new ArgumentException("Invalid transaction audit trail report dates.");

        using var db = CompanyOperationalConnection.OpenAsync(request,
            () => throw new InvalidOperationException("A validated company session is required."),
            request.RequestAborted).GetAwaiter().GetResult();

        var data = new DataTable("AuditTrail");
        if (string.IsNullOrWhiteSpace(criteria.CashierFrom) || string.IsNullOrWhiteSpace(criteria.CashierTo) || string.CompareOrdinal(criteria.CashierFrom, criteria.CashierTo) > 0 || criteria.CashierFrom.Length > 100 || criteria.CashierTo.Length > 100)
            throw new ArgumentException("Invalid cashier range.");
        if (!int.TryParse(criteria.TillFrom, out var tillFrom) || !int.TryParse(criteria.TillTo, out var tillTo) || tillFrom < 0 || tillFrom > tillTo || !int.TryParse(criteria.TransTypeFrom, out var typeFrom) || !int.TryParse(criteria.TransTypeTo, out var typeTo) || typeFrom < 0 || typeFrom > typeTo)
            throw new ArgumentException("Invalid till or transaction type range.");
        var sql = @"SELECT p.* FROM view_detailed_transaction_audit_trail p
            WHERE p.sale_date >= @DateFrom AND p.sale_date < @DateToExclusive
              AND p.store BETWEEN @StoreFrom AND @StoreTo
              AND p.user_id BETWEEN @CashierFrom AND @CashierTo
              AND p.till_num BETWEEN @TillFrom AND @TillTo
              AND p.doc_type BETWEEN @TypeFrom AND @TypeTo" + CompanyAssignedStores.Filter(scope,"p.store") + " ORDER BY p.store,p.doc_number";
        using (var cmd = new MySqlCommand(sql, db))
        {
            cmd.Parameters.AddWithValue("@DateFrom", fromDate.ToDateTime(TimeOnly.MinValue));
            cmd.Parameters.AddWithValue("@DateToExclusive", toDate.AddDays(1).ToDateTime(TimeOnly.MinValue));
            cmd.Parameters.AddWithValue("@StoreFrom", fromStore);
            cmd.Parameters.AddWithValue("@StoreTo", toStore);
            cmd.Parameters.AddWithValue("@CashierFrom", criteria.CashierFrom.Trim());
            cmd.Parameters.AddWithValue("@CashierTo", criteria.CashierTo.Trim());
            cmd.Parameters.AddWithValue("@TillFrom", tillFrom);
            cmd.Parameters.AddWithValue("@TillTo", tillTo);
            cmd.Parameters.AddWithValue("@TypeFrom", typeFrom);
            cmd.Parameters.AddWithValue("@TypeTo", typeTo);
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
                .CreateLogger(nameof(LegacyTransactionAuditTrail)).LogWarning(ex, "Optional transaction audit trail report logo unavailable.");
        }

        var from = fromDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var to = toDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var report = new rpt_trans_audit_trail();
        report.Bind(data, from, to, scope.Company.Name, scope.Username, branches, logo);
        return report;
    }

    private static string Branch(MySqlConnection db, string code)
    {
        using var cmd = new MySqlCommand("SELECT COALESCE(NULLIF(TRIM(alias), ''), description) FROM tblmultistore WHERE code=@Code ORDER BY id LIMIT 1", db);
        cmd.Parameters.AddWithValue("@Code", code);
        var name = Convert.ToString(cmd.ExecuteScalar());
        return string.IsNullOrWhiteSpace(name) ? code : code + " - " + name;
    }
}
