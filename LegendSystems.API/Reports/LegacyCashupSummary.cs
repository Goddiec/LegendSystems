using System.Data;
using System.Text.Json;
using LegendSystems.API.Authentication;
using LegendSystems.API.ReportsFiles.Layouts.Legacy.POS;
using DevExpress.XtraReports.UI;
using DevExpress.XtraPrinting.Drawing;
using MySqlConnector;
namespace LegendSystems.API.Reports;
internal static class LegacyCashupSummary
{
    internal const string Prefix = "CashupSummaryReport~";
    internal sealed record Criteria(string StoreFrom,string StoreTo,DateTime DateFrom,DateTime DateTo);
    internal static void Authorize(CompanyScope scope)
    {
        if(scope.Permissions.GetValueOrDefault("ERPReports") != 1 || scope.Permissions.GetValueOrDefault("ERPReportsCashupSummary") != 1) throw new UnauthorizedAccessException("Report access denied.");
    }
    internal static XtraReport Open(string id,HttpContext request,CompanyScope scope)
    {
        Authorize(scope);
        var token=id[Prefix.Length..];
        if(token.Length is <4 or >16384) throw new InvalidOperationException("Invalid criteria.");
        var f=JsonSerializer.Deserialize<Criteria>(Convert.FromBase64String(token.Replace('-','+').Replace('_','/').PadRight((token.Length+3)/4*4,'=')),new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? throw new InvalidOperationException("Missing criteria.");
        if(f.DateFrom.Date>f.DateTo.Date || f.DateFrom.Year<1000 || f.DateTo.Date==DateTime.MaxValue.Date || new[]{f.StoreFrom,f.StoreTo}.Any(string.IsNullOrWhiteSpace) || string.CompareOrdinal(f.StoreFrom,f.StoreTo)>0) throw new InvalidOperationException("Invalid cashup report filters.");
        if(!CompanyAssignedStores.Allows(scope,f.StoreFrom)||!CompanyAssignedStores.Allows(scope,f.StoreTo)) throw new UnauthorizedAccessException("Store access denied.");
        using var db=CompanyOperationalConnection.OpenAsync(request,()=>throw new InvalidOperationException("Company session required."),request.RequestAborted).GetAwaiter().GetResult();
        var rows=new DataTable();
        using(var cmd=new MySqlCommand("SELECT * FROM view_cashup_tills WHERE store BETWEEN @From AND @To AND `Date`>=@Start AND `Date`<@End AND ShiftStatus=1"+CompanyAssignedStores.Filter(scope,"store")+" ORDER BY store, `Date`, CashupNum",db))
        {
            cmd.Parameters.AddWithValue("@Start",f.DateFrom.Date);cmd.Parameters.AddWithValue("@End",f.DateTo.Date.AddDays(1));cmd.Parameters.AddWithValue("@From",f.StoreFrom);cmd.Parameters.AddWithValue("@To",f.StoreTo);CompanyAssignedStores.Bind(cmd,scope);
            using var reader=cmd.ExecuteReader();for(int i=0;i<reader.FieldCount;i++) rows.Columns.Add(reader.GetName(i),reader.GetFieldType(i));while(reader.Read()){var values=new object[reader.FieldCount];reader.GetValues(values);rows.Rows.Add(values);}
        }
        ImageSource? logo=null;try{using var cmd=new MySqlCommand("SELECT com_logo FROM tblparameters LIMIT 1",db);if(cmd.ExecuteScalar() is byte[] {Length:>0} bytes){using var ms=new MemoryStream(bytes);using var image=System.Drawing.Image.FromStream(ms);logo=new ImageSource(new System.Drawing.Bitmap(image),true);}}catch(Exception ex) when(ex is ArgumentException or System.Runtime.InteropServices.ExternalException or MySqlException){request.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(LegacyCashupSummary)).LogWarning(ex,"Optional cashup logo unavailable.");}
        var report=new cashup_reporting();report.Bind(rows,logo);return report;
    }
}
