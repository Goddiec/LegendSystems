using System.Data;
using System.Text.Json;
using LegendSystems.API.Authentication;
using LegendSystems.API.Controllers;
using LegendSystems.API.ReportsFiles.Layouts.Legacy.Suppliers;
using DevExpress.XtraReports.UI;
using DevExpress.XtraPrinting.Drawing;
using MySqlConnector;
namespace LegendSystems.API.Reports;
internal static class LegacySupplierDetailedLedger
{
    internal const string Prefix = "SupplierDetailedLedgerReport~";
    internal sealed record Criteria(int PeriodFrom,int PeriodTo,string StoreFrom,string StoreTo,string? SupplierFrom,string? SupplierTo,bool LastYearTransactions,bool ExcludeZeroBalances);
    internal static XtraReport Open(string id,HttpContext request,CompanyScope scope)
    {
        if(scope.Permissions.GetValueOrDefault("ERPReports") != 1 || scope.Permissions.GetValueOrDefault("ERPReportsSuppliers") != 1) throw new UnauthorizedAccessException("Report access denied.");
        var token=id[Prefix.Length..];
        if(token.Length is <4 or >16384) throw new InvalidOperationException("Invalid criteria.");
        var f=JsonSerializer.Deserialize<Criteria>(Convert.FromBase64String(token.Replace('-','+').Replace('_','/').PadRight((token.Length+3)/4*4,'=')),new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? throw new InvalidOperationException("Missing criteria.");
        if(f.PeriodFrom<1 || f.PeriodTo>13 || f.PeriodFrom>f.PeriodTo || string.IsNullOrWhiteSpace(f.StoreFrom) || string.IsNullOrWhiteSpace(f.StoreTo) || string.CompareOrdinal(f.StoreFrom,f.StoreTo)>0 || (f.SupplierFrom?.Length??0)>100 || (f.SupplierTo?.Length??0)>100) throw new InvalidOperationException("Invalid ledger filters.");
        if(!CompanyAssignedStores.Allows(scope,f.StoreFrom)||!CompanyAssignedStores.Allows(scope,f.StoreTo)) throw new UnauthorizedAccessException("Store access denied.");
        using var db=CompanyOperationalConnection.OpenAsync(request,()=>throw new InvalidOperationException("Company session required."),request.RequestAborted).GetAwaiter().GetResult();
        var periods=PeriodController.ReadConfiguredPeriodsAsync(db,f.LastYearTransactions,request.RequestAborted).GetAwaiter().GetResult().Where(x=>x.PeriodNumber>=f.PeriodFrom && x.PeriodNumber<=f.PeriodTo).OrderBy(x=>x.PeriodNumber).ToList();
        if(periods.Count!=f.PeriodTo-f.PeriodFrom+1) throw new InvalidOperationException("Selected financial periods are not configured.");
        var start=periods.Min(x=>DateTime.ParseExact(x.StartDate,"yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture));
        var end=periods.Max(x=>DateTime.ParseExact(x.EndDate,"yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture));
        var opening="COALESCE(c.balance,0)";
        if(!f.LastYearTransactions) for(int i=1;i<=13;i++) opening+=$"+COALESCE(c.LastBalance{i:00},0)";
        for(int i=1;i<f.PeriodFrom;i++) opening+=$"+COALESCE(c.{(f.LastYearTransactions?"LastBalance":"Balance")}{i:00},0)";
        string filter=" WHERE c.Store BETWEEN @StoreFrom AND @StoreTo AND (@Low='' OR c.Code>=@Low) AND (@High='' OR c.Code<=@High)"+CompanyAssignedStores.Filter(scope,"c.Store");
        void Bind(MySqlCommand cmd){cmd.Parameters.AddWithValue("@StoreFrom",f.StoreFrom);cmd.Parameters.AddWithValue("@StoreTo",f.StoreTo);cmd.Parameters.AddWithValue("@Low",f.SupplierFrom??"");cmd.Parameters.AddWithValue("@High",f.SupplierTo??"");CompanyAssignedStores.Bind(cmd,scope);}
        var suppliers=new DataTable(); var transactions=new DataTable();
        using(var tx=db.BeginTransaction(IsolationLevel.RepeatableRead))
        {
            using(var cmd=new MySqlCommand("SELECT c.Code,c.Store,COALESCE(c.Description,'') AS SupplierName,"+opening+" AS OpeningBalance FROM tblsuppliers c"+filter+" ORDER BY c.Store,c.Code",db,tx)){Bind(cmd);using var r=cmd.ExecuteReader();for(int i=0;i<r.FieldCount;i++) suppliers.Columns.Add(r.GetName(i),r.GetFieldType(i)); while(r.Read()){var values=new object[r.FieldCount];r.GetValues(values);suppliers.Rows.Add(values);}}
            using(var cmd=new MySqlCommand("SELECT t.ID,t.Acc,t.Store,t.Date,t.Per,t.Type,t.Reference,t.LinkAcc,CONCAT_WS(' - ',t.Description,NULLIF(t.POSReference,'')) AS Description,COALESCE(t.Amount,0) AS Amount FROM tblledgertrn t JOIN tblsuppliers c ON c.Code=t.Acc AND c.Store=t.Store"+filter+" AND t.GDC='S' AND t.Date BETWEEN @Start AND @End ORDER BY t.Date,t.ID",db,tx)){Bind(cmd);cmd.Parameters.AddWithValue("@Start",start);cmd.Parameters.AddWithValue("@End",end);using var r=cmd.ExecuteReader();for(int i=0;i<r.FieldCount;i++) transactions.Columns.Add(r.GetName(i),r.GetFieldType(i)); while(r.Read()){var values=new object[r.FieldCount];r.GetValues(values);transactions.Rows.Add(values);}}
            tx.Commit();
        }
        string Key(DataRow r,string col)=>Convert.ToString(r["Store"])!.Trim().ToUpperInvariant()+"\u001f"+Convert.ToString(r[col])!.Trim().ToUpperInvariant();
        if(suppliers.AsEnumerable().GroupBy(r=>Key(r,"Code")).Any(g=>g.Count()>1)) throw new InvalidOperationException("Duplicate supplier/store records must be corrected before reporting.");
        var lookup=transactions.AsEnumerable().ToLookup(r=>Key(r,"Acc"));
        var rows=new DataTable("SupplierLedger");
        foreach(var n in new[]{"Store","Acc","SupplierName","EntryType","Reference","LinkAcc","Description"}) rows.Columns.Add(n,typeof(string));
        foreach(var n in new[]{"Date","Period_Start","Period_End"}) rows.Columns.Add(n,typeof(DateTime));
        foreach(var n in new[]{"Debit","Credit","RunningBalance","OpeningBalance","PeriodDebit","PeriodCredit","ClosingBalance"}) rows.Columns.Add(n,typeof(decimal));
        foreach(var n in new[]{"FirstSupplier","FirstPeriod","LastPeriod","HasTransaction"}) rows.Columns.Add(n,typeof(bool));
        rows.Columns.Add("PeriodNumber",typeof(int)); rows.Columns.Add("RowOrder",typeof(int));
        decimal grandDebit=0,grandCredit=0,grandClosing=0; int order=0;
        foreach(DataRow c in suppliers.Rows)
        {
            decimal running=Convert.ToDecimal(c["OpeningBalance"]); var all=lookup[Key(c,"Code")].ToList();
            var selected=all.Where(r=>int.TryParse(Convert.ToString(r["Per"]),out int per)&&per>=f.PeriodFrom&&per<=f.PeriodTo).ToList();
            foreach(var t in selected) if(!periods.Any(p=>p.PeriodNumber==int.Parse(Convert.ToString(t["Per"])!) && (DateTime)t["Date"]>=DateTime.Parse(p.StartDate) && (DateTime)t["Date"]<=DateTime.Parse(p.EndDate))) throw new InvalidOperationException("Transaction date does not match its financial period.");
            if(running==0 && !selected.Any(r=>!f.ExcludeZeroBalances || Convert.ToDecimal(r["Amount"])!=0)) continue;
            bool firstSupplier=true;
            foreach(var period in periods)
            {
                var ps=DateTime.ParseExact(period.StartDate,"yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture);var pe=DateTime.ParseExact(period.EndDate,"yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture);
                var list=selected.Where(r=>int.Parse(Convert.ToString(r["Per"])!)==period.PeriodNumber && (DateTime)r["Date"]>=ps && (DateTime)r["Date"]<=pe && (!f.ExcludeZeroBalances || Convert.ToDecimal(r["Amount"])!=0)).ToList();
                var op=running; decimal debit=list.Sum(r=>Math.Max(0,Convert.ToDecimal(r["Amount"]))),credit=list.Sum(r=>Math.Max(0,-Convert.ToDecimal(r["Amount"]))); var closing=op+debit-credit;
                // Suppress empty zero-balance periods without changing ledger totals.
                if(list.Count==0 && op==0m && closing==0m) continue;
                for(int i=0;i<Math.Max(1,list.Count);i++)
                {
                    var t=list.Count==0?null:list[i]; var row=rows.NewRow(); decimal amount=t==null?0:Convert.ToDecimal(t["Amount"]); running+=amount;
                    row["Store"]=c["Store"];row["Acc"]=c["Code"];row["SupplierName"]=c["SupplierName"];row["PeriodNumber"]=period.PeriodNumber;row["RowOrder"]=++order;
                    row["Period_Start"]=ps;row["Period_End"]=pe;row["OpeningBalance"]=op;row["PeriodDebit"]=debit;row["PeriodCredit"]=credit;row["ClosingBalance"]=closing;row["RunningBalance"]=running;row["Debit"]=Math.Max(0,amount);row["Credit"]=Math.Max(0,-amount);
                    row["FirstSupplier"]=firstSupplier;firstSupplier=false;row["FirstPeriod"]=i==0;row["LastPeriod"]=i==Math.Max(1,list.Count)-1;row["HasTransaction"]=t!=null;
                    if(t!=null){row["Date"]=t["Date"];foreach(var n in new[]{"Reference","LinkAcc","Description"})row[n]=Convert.ToString(t[n])??"";var type=Convert.ToString(t["Type"]);row["EntryType"]=type switch{"200"=>"Purchases","210"=>"Return Debit","21"=>"Payments","300"=>"Cashbook","J20" or "J21" or "J22" or "J23" or "J24" or "J25" or "J26" or "J27"=>"Journal Entry",_=>type??""};}
                    rows.Rows.Add(row);
                }
                grandDebit+=debit;grandCredit+=credit;
            }
            grandClosing+=running;
        }
        ImageSource? logo=null;try{using var cmd=new MySqlCommand("SELECT com_logo FROM tblparameters LIMIT 1",db);if(cmd.ExecuteScalar() is byte[] {Length:>0} bytes){using var ms=new MemoryStream(bytes);using var image=System.Drawing.Image.FromStream(ms);logo=new ImageSource(new System.Drawing.Bitmap(image),true);}}catch(Exception ex) when(ex is ArgumentException or System.Runtime.InteropServices.ExternalException or MySqlException){request.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(LegacySupplierDetailedLedger)).LogWarning(ex,"Optional ledger logo unavailable.");}
        var report=new rpt_supplier_detailed_ledger();report.Bind(rows,$"Detailed Ledger by Supplier: {start:yyyy-MM-dd} to {end:yyyy-MM-dd}",scope.Company.Name,scope.Username,$"Branch: {f.StoreFrom} to {f.StoreTo}",logo,grandDebit,grandCredit,grandClosing);return report;
    }
}
