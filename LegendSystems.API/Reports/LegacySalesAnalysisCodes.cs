using System.Data;
using System.Text.Json;
using LegendSystems.API.Authentication;
using LegendSystems.API.ReportsFiles.Layouts.Legacy.Customers;
using DevExpress.XtraReports.UI;
using DevExpress.XtraPrinting.Drawing;
using MySqlConnector;
namespace LegendSystems.API.Reports;
internal static class LegacySalesAnalysisCodes
{
    internal const string Prefix = "SalesAnalysisCodesReport~";
    internal sealed record Criteria(string StoreFrom, string StoreTo, string? SalesCodeFrom, string? SalesCodeTo);
    internal static XtraReport Open(string id, HttpContext request, CompanyScope scope)
    {
        if (scope.Permissions.GetValueOrDefault("ERPReports") != 1 || scope.Permissions.GetValueOrDefault("ERPReportsCustomers") != 1)
            throw new UnauthorizedAccessException("Report access denied.");
        var token = id[Prefix.Length..];
        if (token.Length is <4 or >16384) throw new InvalidOperationException("Invalid criteria.");
        var f = JsonSerializer.Deserialize<Criteria>(Convert.FromBase64String(token.Replace('-','+').Replace('_','/').PadRight((token.Length+3)/4*4,'=')), new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? throw new InvalidOperationException("Missing criteria.");
        if (string.IsNullOrWhiteSpace(f.StoreFrom) || string.IsNullOrWhiteSpace(f.StoreTo) || string.CompareOrdinal(f.StoreFrom,f.StoreTo)>0 || (f.SalesCodeFrom?.Length??0)>100 || (f.SalesCodeTo?.Length??0)>100) throw new InvalidOperationException("Invalid filters.");
        if (!CompanyAssignedStores.Allows(scope,f.StoreFrom) || !CompanyAssignedStores.Allows(scope,f.StoreTo)) throw new UnauthorizedAccessException("Store access denied.");
        using var db = CompanyOperationalConnection.OpenAsync(request,()=>throw new InvalidOperationException("Company session required."),request.RequestAborted).GetAwaiter().GetResult();
        var data = new DataTable();
        using (var cmd = new MySqlCommand("SELECT Code, Description FROM tblsalesman WHERE (@Low='' OR Code>=@Low) AND (@High='' OR Code<=@High) ORDER BY Code",db))
        {
            cmd.Parameters.AddWithValue("@Low",f.SalesCodeFrom?.Trim()??"");
            cmd.Parameters.AddWithValue("@High",f.SalesCodeTo?.Trim()??"");
            using var reader=cmd.ExecuteReader(); data.Load(reader);
        }
        string Branch(string code)
        {
            using var cmd = new MySqlCommand("SELECT description FROM tblmultistore WHERE code=@Code LIMIT 1",db);
            cmd.Parameters.AddWithValue("@Code",code);
            var name=Convert.ToString(cmd.ExecuteScalar());
            return string.IsNullOrWhiteSpace(name)?code:code+" - "+name;
        }
        var branches=f.StoreFrom==f.StoreTo?"Branch: "+Branch(f.StoreFrom):"Branch: "+Branch(f.StoreFrom)+" To "+Branch(f.StoreTo);
        ImageSource? logo=null;
        try { using var cmd=new MySqlCommand("SELECT com_logo FROM tblparameters LIMIT 1",db); if(cmd.ExecuteScalar() is byte[] {Length:>0} bytes){using var ms=new MemoryStream(bytes);using var image=System.Drawing.Image.FromStream(ms);logo=new ImageSource(new System.Drawing.Bitmap(image),true);} }
        catch(Exception ex) when(ex is ArgumentException or System.Runtime.InteropServices.ExternalException or MySqlException){request.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(LegacySalesAnalysisCodes)).LogWarning(ex,"Optional sales code logo unavailable.");}
        var report=new rpt_sales_code_report();report.Bind(data,scope.Company.Name,scope.Username,branches,logo);return report;
    }
}
