using System.Data;
using System.Text.Json;
using LegendSystems.API.Authentication;
using LegendSystems.API.Controllers;
using LegendSystems.API.ReportsFiles.Layouts.Legacy.Suppliers;
using DevExpress.XtraReports.UI;
using DevExpress.XtraPrinting.Drawing;
using MySqlConnector;
namespace LegendSystems.API.Reports;
internal static class LegacySupplierAge
{
    internal const string Prefix = "SupplierAgeReport~";
    internal sealed record Criteria(int Period,string StoreFrom,string StoreTo,string? SupplierFrom,string? SupplierTo,bool LastYearBalances,bool ExcludeZeroBalances,string Mode);
    internal static XtraReport Open(string id,HttpContext request,CompanyScope scope)
    {
        if(scope.Permissions.GetValueOrDefault("ERPReports") != 1 || scope.Permissions.GetValueOrDefault("ERPReportsSuppliers") != 1) throw new UnauthorizedAccessException("Report access denied.");
        var token=id[Prefix.Length..];
        if(token.Length is <4 or >16384) throw new InvalidOperationException("Invalid criteria.");
        var f=JsonSerializer.Deserialize<Criteria>(Convert.FromBase64String(token.Replace('-','+').Replace('_','/').PadRight((token.Length+3)/4*4,'=')),new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? throw new InvalidOperationException("Missing criteria.");
        if(f.Period<1 || f.Period>13 || string.IsNullOrWhiteSpace(f.StoreFrom) || string.IsNullOrWhiteSpace(f.StoreTo) || string.CompareOrdinal(f.StoreFrom,f.StoreTo)>0 || (f.SupplierFrom?.Length??0)>100 || (f.SupplierTo?.Length??0)>100) throw new InvalidOperationException("Invalid ledger filters.");
        if(!CompanyAssignedStores.Allows(scope,f.StoreFrom)||!CompanyAssignedStores.Allows(scope,f.StoreTo)) throw new UnauthorizedAccessException("Store access denied.");
        using var db=CompanyOperationalConnection.OpenAsync(request,()=>throw new InvalidOperationException("Company session required."),request.RequestAborted).GetAwaiter().GetResult();
        var period=PeriodController.ReadConfiguredPeriodsAsync(db,f.LastYearBalances,request.RequestAborted).GetAwaiter().GetResult().SingleOrDefault(x=>x.PeriodNumber==f.Period) ?? throw new InvalidOperationException("Financial period not configured.");
        var start=DateTime.ParseExact(period.StartDate,"yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture);
        var end=DateTime.ParseExact(period.EndDate,"yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture);
        
        if(f.Mode is not ("date" or "balance")) throw new InvalidOperationException("Invalid ageing filters.");
        string filter=" WHERE c.Store BETWEEN @From AND @To AND (@Low='' OR c.Code>=@Low) AND (@High='' OR c.Code<=@High)"+CompanyAssignedStores.Filter(scope,"c.Store");
        string metadata="m.CurrencySymbol,c.Code,c.Description,c.Category,x.sup_cat_description,c.Store,COALESCE(NULLIF(TRIM(m.alias),''),m.description) AS storename";
        string joins=" FROM tblsuppliers c JOIN tblsuppliercategories x ON c.Category=x.sup_cat_code JOIN tblmultistore m ON c.Store=m.code";
        string inner;
        if(f.Mode=="date") {
            inner="SELECT "+metadata+",COALESCE(v.Current,0) AS Current,COALESCE(v.`30Days`,0) AS `30Days`,COALESCE(v.`60Days`,0) AS `60Days`,COALESCE(v.`90Days`,0) AS `90Days`,COALESCE(v.`120DayP`,0) AS `120DayP`,COALESCE(v.Total,0) AS Total"+joins+@" JOIN (SELECT supplier,store,
 SUM(CASE WHEN sale_date>=@Start THEN COALESCE(total,0)-COALESCE(amount_paid,0) ELSE 0 END) AS Current,
 SUM(CASE WHEN sale_date>=@M1 AND sale_date<@Start THEN COALESCE(total,0)-COALESCE(amount_paid,0) ELSE 0 END) AS `30Days`,
 SUM(CASE WHEN sale_date>=@M2 AND sale_date<@M1 THEN COALESCE(total,0)-COALESCE(amount_paid,0) ELSE 0 END) AS `60Days`,
 SUM(CASE WHEN sale_date>=@M3 AND sale_date<@M2 THEN COALESCE(total,0)-COALESCE(amount_paid,0) ELSE 0 END) AS `90Days`,
 SUM(CASE WHEN sale_date<@M3 THEN COALESCE(total,0)-COALESCE(amount_paid,0) ELSE 0 END) AS `120DayP`,
 SUM(COALESCE(total,0)-COALESCE(amount_paid,0)) AS Total FROM view_open_item_statement WHERE doc_type IN ('10','J24','300') AND sale_date<@Until AND store BETWEEN @From AND @To GROUP BY supplier,store) v ON v.supplier=c.Code AND v.store=c.Store"+filter;
        } else {
            var movements=new List<string>();
            if(!f.LastYearBalances) for(int i=1;i<=13;i++) movements.Add($"(-COALESCE(c.LastBalance{i:00},0))");
            for(int i=1;i<=f.Period;i++) movements.Add($"(-COALESCE(c.{(f.LastYearBalances?"LastBalance":"Balance")}{i:00},0))");
            string Bucket(int offset)=>movements.Count>offset?movements[^(offset+1)]:"0";
            string older="-COALESCE(c.balance,0)"+string.Concat(movements.Take(Math.Max(0,movements.Count-4)).Select(x=>"+"+x));
            inner="SELECT "+metadata+", "+Bucket(0)+" AS Current,"+Bucket(1)+" AS `30Days`,"+Bucket(2)+" AS `60Days`,"+Bucket(3)+" AS `90Days`,"+older+" AS `120DayP`,-COALESCE(c.balance,0)"+string.Concat(movements.Select(x=>"+"+x))+" AS Total"+joins+filter;
        }
        var data=new DataTable();
        using(var cmd=new MySqlCommand("SELECT * FROM ("+inner+") v WHERE 1=1"+(f.ExcludeZeroBalances?" AND Total<>0":"")+" ORDER BY Store,Category,Code",db)) {
            cmd.Parameters.AddWithValue("@From",f.StoreFrom);cmd.Parameters.AddWithValue("@To",f.StoreTo);cmd.Parameters.AddWithValue("@Low",f.SupplierFrom??"");cmd.Parameters.AddWithValue("@High",f.SupplierTo??"");CompanyAssignedStores.Bind(cmd,scope);
            if(f.Mode=="date"){cmd.Parameters.AddWithValue("@Start",start);cmd.Parameters.AddWithValue("@Until",end.AddDays(1));for(int i=1;i<=3;i++)cmd.Parameters.AddWithValue("@M"+i,start.AddMonths(-i));}
            using var reader=cmd.ExecuteReader();for(int i=0;i<reader.FieldCount;i++) data.Columns.Add(reader.GetName(i),reader.GetFieldType(i)); while(reader.Read()){var values=new object[reader.FieldCount];reader.GetValues(values);data.Rows.Add(values);}
        }
        if(data.AsEnumerable().Select(r=>Convert.ToString(r["CurrencySymbol"])).Distinct().Count()>1) throw new InvalidOperationException("Select stores with the same currency for age analysis totals.");
        ImageSource? logo=null;
        try {using var cmd=new MySqlCommand("SELECT com_logo FROM tblparameters LIMIT 1",db);if(cmd.ExecuteScalar() is byte[] {Length:>0} bytes){using var ms=new MemoryStream(bytes);using var image=System.Drawing.Image.FromStream(ms);logo=new ImageSource(new System.Drawing.Bitmap(image),true);}}
        catch(Exception ex) when(ex is ArgumentException or System.Runtime.InteropServices.ExternalException or MySqlException){request.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(LegacySupplierAge)).LogWarning(ex,"Optional age analysis logo unavailable.");}
        var report=new rpt_suppliers_age();report.Bind(data,$"Supplier Age Analysis as at {end:yyyy-MM-dd} ({f.Mode})",scope.Company.Name,scope.Username,$"Branches: {f.StoreFrom} to {f.StoreTo}",logo);return report;
    }
}
