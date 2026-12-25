using System.Data;
using LegendSystems.API.Authentication;
using LegendSystems.API.ReportsFiles.Layouts.Legacy.SystemReports;
using DevExpress.XtraReports.UI;
using DevExpress.XtraPrinting.Drawing;
using MySqlConnector;

namespace LegendSystems.API.Reports;

internal static class LegacyUserListing
{
    internal const string Identifier = "UsersReport";

    internal static XtraReport Open(HttpContext request)
    {
        var scope = CompanyAssignedStores.Resolve(request);
        if (scope is null ||
            scope.Permissions.GetValueOrDefault("ERPReports") != 1 ||
            scope.Permissions.GetValueOrDefault("ERPReportsUserListing") != 1)
            throw new UnauthorizedAccessException("User Listing report access denied.");

        // Company-wide report, not a branch listing. Use the authorized company database,
        // never a browser-provided database or the old designer's connection.
        using var db = CompanyOperationalConnection.OpenAsync(request,
            () => throw new InvalidOperationException("A validated company session is required."),
            request.RequestAborted).GetAwaiter().GetResult();

        var data = new DataTable("Users");
        data.Columns.Add("code", typeof(string));
        data.Columns.Add("username", typeof(string));
        using (var cmd = new MySqlCommand(@"
            SELECT code, username
            FROM tblusers
            WHERE username <> ''
            ORDER BY code, username", db))
        using (var reader = cmd.ExecuteReader())
        {
            while (reader.Read())
            {
                request.RequestAborted.ThrowIfCancellationRequested();
                data.Rows.Add(Convert.ToString(reader["code"]) ?? "",
                    Convert.ToString(reader["username"]) ?? "");
            }
        }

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
                .CreateLogger(nameof(LegacyUserListing))
                .LogWarning(ex, "Optional User Listing logo unavailable.");
        }

        var report = new rpt_user_list_reporting();
        report.Bind(data, scope.Company.Name, scope.Username, logo);
        return report;
    }
}
