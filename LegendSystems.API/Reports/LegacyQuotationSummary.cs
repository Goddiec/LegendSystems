using System.Data;
using System.Text.Json;
using LegendSystems.API.Authentication;
using LegendSystems.API.Controllers;
using LegendSystems.API.ReportsFiles.Layouts.Legacy.Customers;
using DevExpress.XtraReports.UI;
using DevExpress.XtraPrinting.Drawing;
using MySqlConnector;
namespace LegendSystems.API.Reports;
internal static class LegacyQuotationSummary
{
    internal const string Prefix = "QuotationSummaryReport~";
    internal sealed record Criteria(string StoreFrom,string StoreTo,string? CustomerFrom,string? CustomerTo,DateOnly DateFrom,DateOnly DateTo,bool SearchByDocumentNumber,string Sequence);
    internal static XtraReport Open(string id,HttpContext request,CompanyScope scope)
    {
        if(scope.Permissions.GetValueOrDefault("ERPReports") != 1 || scope.Permissions.GetValueOrDefault("ERPReportsCustomers") != 1) throw new UnauthorizedAccessException("Report access denied.");
        var token=id[Prefix.Length..];
        if(token.Length is <4 or >16384) throw new InvalidOperationException("Invalid criteria.");
        var f=JsonSerializer.Deserialize<Criteria>(Convert.FromBase64String(token.Replace('-','+').Replace('_','/').PadRight((token.Length+3)/4*4,'=')),new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? throw new InvalidOperationException("Missing criteria.");
        if(string.IsNullOrWhiteSpace(f.StoreFrom)||string.IsNullOrWhiteSpace(f.StoreTo)||f.StoreFrom.Length>3||f.StoreTo.Length>3||string.CompareOrdinal(f.StoreFrom,f.StoreTo)>0||(f.CustomerFrom?.Length??0)>100||(f.CustomerTo?.Length??0)>100) throw new InvalidOperationException("Invalid filters.");
        if(!CompanyAssignedStores.Allows(scope,f.StoreFrom)||!CompanyAssignedStores.Allows(scope,f.StoreTo)) throw new UnauthorizedAccessException("Store access denied.");
        if(f.DateFrom==default || f.DateTo<f.DateFrom || f.DateTo==DateOnly.MaxValue || f.Sequence is not ("both" or "uninvoiced" or "invoiced")) throw new InvalidOperationException("Invalid date or sequence.");
        bool hide=scope.Permissions.GetValueOrDefault("ERPHideCostPrice")==1;
        string range=f.SearchByDocumentNumber?"doc_number":"customer";
        string costs=hide?"0 AS total_cost,0 AS gp_amnt,0 AS gp_per":"total_cost,gp_amnt,gp_per";
        using var db=CompanyOperationalConnection.OpenAsync(request,()=>throw new InvalidOperationException("Company session required."),request.RequestAborted).GetAwaiter().GetResult();
        var data=new DataTable();
        using(var cmd=new MySqlCommand($"SELECT CurrencySymbol,QuoteInvoiced,doc_number,sale_date,delivery_date,customer,customer_name,saleman_name,total_incl,store,storename,{costs} FROM view_summary_quotes WHERE doc_type=3 AND sale_date>=@DateFrom AND sale_date<@Until AND store BETWEEN @From AND @To AND (@Low='' OR {range}>=@Low) AND (@High='' OR {range}<=@High) AND (@Status='' OR QuoteInvoiced=@Status)"+CompanyAssignedStores.Filter(scope,"store")+" ORDER BY store,QuoteInvoiced,sale_date,doc_number",db)) {
            cmd.Parameters.AddWithValue("@DateFrom",f.DateFrom.ToDateTime(TimeOnly.MinValue));cmd.Parameters.AddWithValue("@Until",f.DateTo.AddDays(1).ToDateTime(TimeOnly.MinValue));
            cmd.Parameters.AddWithValue("@Status",f.Sequence=="both"?"":f.Sequence=="invoiced"?"True":"False");
            cmd.Parameters.AddWithValue("@From",f.StoreFrom);cmd.Parameters.AddWithValue("@To",f.StoreTo);cmd.Parameters.AddWithValue("@Low",f.CustomerFrom?.Trim()??"");cmd.Parameters.AddWithValue("@High",f.CustomerTo?.Trim()??"");CompanyAssignedStores.Bind(cmd,scope);
            using var reader=cmd.ExecuteReader();data.Load(reader);
        }
        ImageSource? logo=null;
        try { using var cmd=new MySqlCommand("SELECT com_logo FROM tblparameters LIMIT 1",db); if(cmd.ExecuteScalar() is byte[] {Length:>0} bytes) {using var ms=new MemoryStream(bytes);using var image=System.Drawing.Image.FromStream(ms);logo=new ImageSource(new System.Drawing.Bitmap(image),true);} }
        catch(Exception ex) when(ex is ArgumentException or System.Runtime.InteropServices.ExternalException or MySqlException) {request.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(LegacyQuotationSummary)).LogWarning(ex,"Optional quotation logo unavailable.");}
        var report=new summary_quotes_details_reporting();report.Bind(data,$"Quotation Summary ({f.Sequence}) {f.DateFrom:yyyy-MM-dd} to {f.DateTo:yyyy-MM-dd}",scope.Company.Name,scope.Username,$"Branches: {f.StoreFrom} to {f.StoreTo}",logo,hide);return report;
    }
}
