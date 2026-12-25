using System.Data;
using System.Text.Json;
using LegendSystems.API.Authentication;
using LegendSystems.API.Controllers;
using LegendSystems.API.ReportsFiles.Layouts.Legacy.GeneralLedger;
using DevExpress.XtraReports.UI;
using DevExpress.XtraPrinting.Drawing;
using MySqlConnector;
namespace LegendSystems.API.Reports;
internal static class LegacyCashbookDetails
{
    internal const string Prefix = "CashMovementReport~";
    internal sealed record Criteria(DateOnly DateFrom, DateOnly DateTo, string StoreFrom, string StoreTo, string CashAccount);
    internal static XtraReport Open(string id,HttpContext request,CompanyScope scope)
    {
        if(scope.Permissions.GetValueOrDefault("ERPReports") != 1 || scope.Permissions.GetValueOrDefault("ERPReportsGeneralLedger") != 1) throw new UnauthorizedAccessException("Report access denied.");
        var token=id[Prefix.Length..];
        if(token.Length is <4 or >16384) throw new InvalidOperationException("Invalid criteria.");
        var f=JsonSerializer.Deserialize<Criteria>(Convert.FromBase64String(token.Replace('-','+').Replace('_','/').PadRight((token.Length+3)/4*4,'=')),new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? throw new InvalidOperationException("Missing criteria.");
        if(f.DateFrom==default || f.DateTo==default || f.DateFrom>f.DateTo || f.DateTo==DateOnly.MaxValue || string.IsNullOrWhiteSpace(f.CashAccount) || string.IsNullOrWhiteSpace(f.StoreFrom) || string.IsNullOrWhiteSpace(f.StoreTo) || string.CompareOrdinal(f.StoreFrom,f.StoreTo)>0) throw new InvalidOperationException("Invalid cashbook filters.");
        if(!CompanyAssignedStores.Allows(scope,f.StoreFrom)||!CompanyAssignedStores.Allows(scope,f.StoreTo)) throw new UnauthorizedAccessException("Store access denied.");
        using var db=CompanyOperationalConnection.OpenAsync(request,()=>throw new InvalidOperationException("Company session required."),request.RequestAborted).GetAwaiter().GetResult();
        var rows=new DataTable();
        using(var cmd=new MySqlCommand("SELECT * FROM view_cash_movement WHERE LinkAcc=@Account AND Date>=@Start AND Date<@End AND Store BETWEEN @From AND @To"+CompanyAssignedStores.Filter(scope,"Store")+" ORDER BY Date,Reference,Acc",db))
        {
            cmd.Parameters.AddWithValue("@Account",f.CashAccount);cmd.Parameters.AddWithValue("@Start",f.DateFrom.ToDateTime(TimeOnly.MinValue));cmd.Parameters.AddWithValue("@End",f.DateTo.AddDays(1).ToDateTime(TimeOnly.MinValue));cmd.Parameters.AddWithValue("@From",f.StoreFrom);cmd.Parameters.AddWithValue("@To",f.StoreTo);CompanyAssignedStores.Bind(cmd,scope);
            using var reader=cmd.ExecuteReader();rows.Load(reader);
        }
        string Branch(string code){using var cmd=new MySqlCommand("SELECT COALESCE(NULLIF(TRIM(alias),''),description) FROM tblmultistore WHERE code=@Code LIMIT 1",db);cmd.Parameters.AddWithValue("@Code",code);return code+" - "+(Convert.ToString(cmd.ExecuteScalar())??"");}
        var branches="Branch: "+Branch(f.StoreFrom)+(f.StoreFrom==f.StoreTo?"":" To "+Branch(f.StoreTo));
        ImageSource? logo=null;try{using var cmd=new MySqlCommand("SELECT com_logo FROM tblparameters LIMIT 1",db);if(cmd.ExecuteScalar() is byte[] {Length:>0} bytes){using var ms=new MemoryStream(bytes);using var image=System.Drawing.Image.FromStream(ms);logo=new ImageSource(new System.Drawing.Bitmap(image),true);}}catch(Exception ex) when(ex is ArgumentException or System.Runtime.InteropServices.ExternalException or MySqlException){request.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(LegacyCashbookDetails)).LogWarning(ex,"Optional ledger logo unavailable.");}
        var report=new rpt_cash_movement();report.Bind(rows,$"Cash Book Details - {f.DateFrom:yyyy-MM-dd} to {f.DateTo:yyyy-MM-dd}",scope.Company.Name,scope.Username,branches,logo);return report;
    }
}
