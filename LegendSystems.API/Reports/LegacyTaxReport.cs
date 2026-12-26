using System.Data;
using System.Text.Json;
using LegendSystems.API.Authentication;
using LegendSystems.API.ReportsFiles.Layouts.Legacy.GeneralLedger;
using DevExpress.XtraReports.UI;
using DevExpress.XtraPrinting.Drawing;
using MySqlConnector;
namespace LegendSystems.API.Reports;
internal static class LegacyTaxReport
{
    internal const string Prefix = "TaxReport~";
    internal sealed record Criteria(string StoreFrom,string StoreTo,string TaxFrom,string TaxTo,int TaxPeriodId);
    internal static void Authorize(CompanyScope scope)
    {
        if(scope.Permissions.GetValueOrDefault("ERPReports") != 1 || scope.Permissions.GetValueOrDefault("ERPReportsGeneralLedger") != 1) throw new UnauthorizedAccessException("Report access denied.");
    }
    internal static XtraReport Open(string id,HttpContext request,CompanyScope scope)
    {
        Authorize(scope);
        var token=id[Prefix.Length..];
        if(token.Length is <4 or >16384) throw new InvalidOperationException("Invalid criteria.");
        var f=JsonSerializer.Deserialize<Criteria>(Convert.FromBase64String(token.Replace('-','+').Replace('_','/').PadRight((token.Length+3)/4*4,'=')),new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? throw new InvalidOperationException("Missing criteria.");
        if(f.TaxPeriodId<=0 || new[]{f.StoreFrom,f.StoreTo,f.TaxFrom,f.TaxTo}.Any(string.IsNullOrWhiteSpace) || string.CompareOrdinal(f.StoreFrom,f.StoreTo)>0 || string.CompareOrdinal(f.TaxFrom,f.TaxTo)>0) throw new InvalidOperationException("Invalid tax report filters.");
        if(!CompanyAssignedStores.Allows(scope,f.StoreFrom)||!CompanyAssignedStores.Allows(scope,f.StoreTo)) throw new UnauthorizedAccessException("Store access denied.");
        using var db=CompanyOperationalConnection.OpenAsync(request,()=>throw new InvalidOperationException("Company session required."),request.RequestAborted).GetAwaiter().GetResult();
        DateTime start,end; bool closed; string code;
        using(var cmd=new MySqlCommand("SELECT PeriodCode,StartDate,EndDate,COALESCE(Closed,0) FROM tbltaxperiods WHERE ID=@ID",db))
        {
            cmd.Parameters.AddWithValue("@ID",f.TaxPeriodId);using var r=cmd.ExecuteReader();
            if(!r.Read() || r.IsDBNull(1)||r.IsDBNull(2)) throw new InvalidOperationException("Tax period not found.");
            code=Convert.ToString(r.GetValue(0))??"";start=r.GetDateTime(1);end=r.GetDateTime(2);closed=r.GetInt32(3)==1;
        }
        if(end<start) throw new InvalidOperationException("Invalid tax period dates.");
        var rows=new DataTable();
        using(var cmd=new MySqlCommand("SELECT sale_date,store,store_name,tax_type,tax_description,trans_type,trans_type_name,account,reference,description,exclusive_amnt,inclusive_amnt,tax_amnt FROM view_tax_box WHERE sale_date>=@Start AND sale_date<@End AND tax_type BETWEEN @TaxFrom AND @TaxTo AND store BETWEEN @From AND @To"+CompanyAssignedStores.Filter(scope,"store")+" ORDER BY store,tax_type,trans_type,sale_date,reference",db))
        {
            cmd.Parameters.AddWithValue("@Start",start.Date);cmd.Parameters.AddWithValue("@End",end.Date.AddDays(1));cmd.Parameters.AddWithValue("@TaxFrom",f.TaxFrom);cmd.Parameters.AddWithValue("@TaxTo",f.TaxTo);cmd.Parameters.AddWithValue("@From",f.StoreFrom);cmd.Parameters.AddWithValue("@To",f.StoreTo);CompanyAssignedStores.Bind(cmd,scope);
            using var reader=cmd.ExecuteReader();for(int i=0;i<reader.FieldCount;i++) rows.Columns.Add(reader.GetName(i),reader.GetFieldType(i));while(reader.Read()){var values=new object[reader.FieldCount];reader.GetValues(values);rows.Rows.Add(values);}
        }
        string Branch(string store){using var cmd=new MySqlCommand("SELECT COALESCE(NULLIF(TRIM(alias),''),description) FROM tblmultistore WHERE code=@Code LIMIT 1",db);cmd.Parameters.AddWithValue("@Code",store);return store+" - "+(Convert.ToString(cmd.ExecuteScalar())??"");}
        var branches="Branch: "+Branch(f.StoreFrom)+(f.StoreFrom==f.StoreTo?"":" To "+Branch(f.StoreTo));
        ImageSource? logo=null;try{using var cmd=new MySqlCommand("SELECT com_logo FROM tblparameters LIMIT 1",db);if(cmd.ExecuteScalar() is byte[] {Length:>0} bytes){using var ms=new MemoryStream(bytes);using var image=System.Drawing.Image.FromStream(ms);logo=new ImageSource(new System.Drawing.Bitmap(image),true);}}catch(Exception ex) when(ex is ArgumentException or System.Runtime.InteropServices.ExternalException or MySqlException){request.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(LegacyTaxReport)).LogWarning(ex,"Optional tax logo unavailable.");}
        var report=new tax_report();report.Bind(rows,$"Tax Type Report for the Tax Period {code} ({start:yyyy-MM-dd} - {end:yyyy-MM-dd}) ({(closed?"CLOSED PERIOD":"OPEN PERIOD")})",scope.Company.Name,scope.Username,branches,logo);return report;
    }
}
