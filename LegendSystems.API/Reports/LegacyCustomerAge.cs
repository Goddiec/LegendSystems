using System.Data;
using System.Text.Json;
using LegendSystems.API.Authentication;
using LegendSystems.API.Controllers;
using LegendSystems.API.ReportsFiles.Layouts.Legacy.Customers;
using DevExpress.XtraReports.UI;
using DevExpress.XtraPrinting.Drawing;
using MySqlConnector;
namespace LegendSystems.API.Reports;
internal static class LegacyCustomerAge
{
    internal const string Prefix = "CustomerAgeReport~";
    internal sealed record Criteria(int Period,string StoreFrom,string StoreTo,string? CustomerFrom,string? CustomerTo,bool LastYearBalances,bool ExcludeZeroBalances,string Mode,string Range,string SortBy,bool HideDescription);
    internal static XtraReport Open(string id,HttpContext request,CompanyScope scope)
    {
        if(scope.Permissions.GetValueOrDefault("ERPReports") != 1 || scope.Permissions.GetValueOrDefault("ERPReportsCustomers") != 1) throw new UnauthorizedAccessException("Report access denied.");
        var token=id[Prefix.Length..];
        if(token.Length is <4 or >16384) throw new InvalidOperationException("Invalid criteria.");
        var f=JsonSerializer.Deserialize<Criteria>(Convert.FromBase64String(token.Replace('-','+').Replace('_','/').PadRight((token.Length+3)/4*4,'=')),new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? throw new InvalidOperationException("Missing criteria.");
        if(f.Period<1 || f.Period>13 || string.IsNullOrWhiteSpace(f.StoreFrom) || string.IsNullOrWhiteSpace(f.StoreTo) || string.CompareOrdinal(f.StoreFrom,f.StoreTo)>0 || (f.CustomerFrom?.Length??0)>100 || (f.CustomerTo?.Length??0)>100) throw new InvalidOperationException("Invalid ledger filters.");
        if(!CompanyAssignedStores.Allows(scope,f.StoreFrom)||!CompanyAssignedStores.Allows(scope,f.StoreTo)) throw new UnauthorizedAccessException("Store access denied.");
        using var db=CompanyOperationalConnection.OpenAsync(request,()=>throw new InvalidOperationException("Company session required."),request.RequestAborted).GetAwaiter().GetResult();
        var period=PeriodController.ReadConfiguredPeriodsAsync(db,f.LastYearBalances,request.RequestAborted).GetAwaiter().GetResult().SingleOrDefault(x=>x.PeriodNumber==f.Period) ?? throw new InvalidOperationException("Financial period not configured.");
        var start=DateTime.ParseExact(period.StartDate,"yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture);
        var end=DateTime.ParseExact(period.EndDate,"yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture);
        string sort=f.SortBy switch {"description"=>"Description","customerCode"=>"Code","balance"=>"Total",_=>throw new InvalidOperationException("Invalid sort.")};
        if(f.Range is not ("both" or "debtors" or "creditors") || f.Mode is not ("date" or "balance")) throw new InvalidOperationException("Invalid ageing filters.");
        string filter=" WHERE c.Store BETWEEN @From AND @To AND (@Low='' OR c.Code>=@Low) AND (@High='' OR c.Code<=@High)"+CompanyAssignedStores.Filter(scope,"c.Store");
        string metadata="m.CurrencySymbol,c.Code,c.Description,c.Category,x.cust_cat_description,c.Store,COALESCE(NULLIF(TRIM(m.alias),''),m.description) AS storename";
        string joins=" FROM tblcustomers c JOIN tblcustomercategories x ON c.Category=x.cust_cat_code JOIN tblmultistore m ON c.Store=m.code";
        string inner;
        if(f.Mode=="date") {
            inner="SELECT "+metadata+",COALESCE(v.Current,0) AS Current,COALESCE(v.Days30,0) AS Days30,COALESCE(v.Days60,0) AS Days60,COALESCE(v.Days90,0) AS Days90,COALESCE(v.Days120,0) AS Days120,COALESCE(v.Total,0) AS Total"+joins+@" LEFT JOIN (SELECT customer,store,
 SUM(CASE WHEN sale_date>=@Start THEN COALESCE(total,0)-COALESCE(amount_paid,0) ELSE 0 END) AS Current,
 SUM(CASE WHEN sale_date>=@M1 AND sale_date<@Start THEN COALESCE(total,0)-COALESCE(amount_paid,0) ELSE 0 END) AS Days30,
 SUM(CASE WHEN sale_date>=@M2 AND sale_date<@M1 THEN COALESCE(total,0)-COALESCE(amount_paid,0) ELSE 0 END) AS Days60,
 SUM(CASE WHEN sale_date>=@M3 AND sale_date<@M2 THEN COALESCE(total,0)-COALESCE(amount_paid,0) ELSE 0 END) AS Days90,
 SUM(CASE WHEN sale_date<@M3 THEN COALESCE(total,0)-COALESCE(amount_paid,0) ELSE 0 END) AS Days120,
 SUM(COALESCE(total,0)-COALESCE(amount_paid,0)) AS Total FROM view_open_item_statement WHERE doc_type IN ('1','J32','300') AND sale_date<@Until AND store BETWEEN @From AND @To GROUP BY customer,store) v ON v.customer=c.Code AND v.store=c.Store"+filter;
        } else {
            var movements=new List<string>();
            if(!f.LastYearBalances) for(int i=1;i<=13;i++) movements.Add($"COALESCE(c.LastBal{i:00},0)");
            for(int i=1;i<=f.Period;i++) movements.Add($"COALESCE(c.{(f.LastYearBalances?"LastBal":"Balance")}{i:00},0)");
            string Bucket(int offset)=>movements.Count>offset?movements[^(offset+1)]:"0";
            string older="COALESCE(c.balance,0)"+string.Concat(movements.Take(Math.Max(0,movements.Count-4)).Select(x=>"+"+x));
            inner="SELECT "+metadata+", "+Bucket(0)+" AS Current,"+Bucket(1)+" AS Days30,"+Bucket(2)+" AS Days60,"+Bucket(3)+" AS Days90,"+older+" AS Days120,COALESCE(c.balance,0)"+string.Concat(movements.Select(x=>"+"+x))+" AS Total"+joins+filter;
        }
        var data=new DataTable();
        using(var cmd=new MySqlCommand("SELECT * FROM ("+inner+") v WHERE 1=1"+(f.ExcludeZeroBalances?" AND Total<>0":"")+(f.Range=="debtors"?" AND Total>0":f.Range=="creditors"?" AND Total<0":"")+" ORDER BY Store,Category,"+sort+",Code",db)) {
            cmd.Parameters.AddWithValue("@From",f.StoreFrom);cmd.Parameters.AddWithValue("@To",f.StoreTo);cmd.Parameters.AddWithValue("@Low",f.CustomerFrom??"");cmd.Parameters.AddWithValue("@High",f.CustomerTo??"");CompanyAssignedStores.Bind(cmd,scope);
            if(f.Mode=="date"){cmd.Parameters.AddWithValue("@Start",start);cmd.Parameters.AddWithValue("@Until",end.AddDays(1));for(int i=1;i<=3;i++)cmd.Parameters.AddWithValue("@M"+i,start.AddMonths(-i));}
            using var reader=cmd.ExecuteReader();data.Load(reader);
        }
        if(data.AsEnumerable().Select(r=>Convert.ToString(r["CurrencySymbol"])).Distinct().Count()>1) throw new InvalidOperationException("Select stores with the same currency for age analysis totals.");
        ImageSource? logo=null;
        try {using var cmd=new MySqlCommand("SELECT com_logo FROM tblparameters LIMIT 1",db);if(cmd.ExecuteScalar() is byte[] {Length:>0} bytes){using var ms=new MemoryStream(bytes);using var image=System.Drawing.Image.FromStream(ms);logo=new ImageSource(new System.Drawing.Bitmap(image),true);}}
        catch(Exception ex) when(ex is ArgumentException or System.Runtime.InteropServices.ExternalException or MySqlException){request.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(LegacyCustomerAge)).LogWarning(ex,"Optional age analysis logo unavailable.");}
        var report=new rpt_customer_age_reporting();report.Bind(data,$"Customer Age Analysis as at {end:yyyy-MM-dd} ({f.Mode})",scope.Company.Name,scope.Username,$"Branches: {f.StoreFrom} to {f.StoreTo}",logo,f.HideDescription,sort);return report;
    }
}
