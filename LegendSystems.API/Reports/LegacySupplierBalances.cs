using System.Data;
using System.Text.Json;
using LegendSystems.API.Authentication;
using LegendSystems.API.Controllers;
using LegendSystems.API.ReportsFiles.Layouts.Legacy.Suppliers;
using DevExpress.XtraReports.UI;
using DevExpress.XtraPrinting.Drawing;
using MySqlConnector;
namespace LegendSystems.API.Reports;
internal static class LegacySupplierBalances
{
    internal const string Prefix = "SupplierBalancesReport~";
    internal sealed record Criteria(string StoreFrom,string StoreTo,string? SupplierFrom,string? SupplierTo);
    internal static XtraReport Open(string id,HttpContext request,CompanyScope scope)
    {
        if(scope.Permissions.GetValueOrDefault("ERPReports") != 1 || scope.Permissions.GetValueOrDefault("ERPReportsSuppliers") != 1) throw new UnauthorizedAccessException("Report access denied.");
        var token=id[Prefix.Length..];
        if(token.Length is <4 or >16384) throw new InvalidOperationException("Invalid criteria.");
        var f=JsonSerializer.Deserialize<Criteria>(Convert.FromBase64String(token.Replace('-','+').Replace('_','/').PadRight((token.Length+3)/4*4,'=')),new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? throw new InvalidOperationException("Missing criteria.");
        if(string.IsNullOrWhiteSpace(f.StoreFrom)||string.IsNullOrWhiteSpace(f.StoreTo)||f.StoreFrom.Length>3||f.StoreTo.Length>3||string.CompareOrdinal(f.StoreFrom,f.StoreTo)>0||(f.SupplierFrom?.Length??0)>100||(f.SupplierTo?.Length??0)>100) throw new InvalidOperationException("Invalid filters.");
        if(!CompanyAssignedStores.Allows(scope,f.StoreFrom)||!CompanyAssignedStores.Allows(scope,f.StoreTo)) throw new UnauthorizedAccessException("Store access denied.");
        using var db=CompanyOperationalConnection.OpenAsync(request,()=>throw new InvalidOperationException("Company session required."),request.RequestAborted).GetAwaiter().GetResult();
        var data=new DataTable();
        using(var cmd=new MySqlCommand("SELECT * FROM view_supplier_accounts WHERE Store BETWEEN @From AND @To AND (@Low='' OR Code>=@Low) AND (@High='' OR Code<=@High)"+CompanyAssignedStores.Filter(scope,"Store")+" ORDER BY Store,Code",db)) {
            cmd.Parameters.AddWithValue("@From",f.StoreFrom);cmd.Parameters.AddWithValue("@To",f.StoreTo);cmd.Parameters.AddWithValue("@Low",f.SupplierFrom?.Trim()??"");cmd.Parameters.AddWithValue("@High",f.SupplierTo?.Trim()??"");CompanyAssignedStores.Bind(cmd,scope);
            using var reader=cmd.ExecuteReader();for(int i=0;i<reader.FieldCount;i++) data.Columns.Add(reader.GetName(i),reader.GetFieldType(i)); while(reader.Read()){var values=new object[reader.FieldCount];reader.GetValues(values);data.Rows.Add(values);}
        }
        if(data.AsEnumerable().GroupBy(r=>(Convert.ToString(r["Store"])?.ToUpperInvariant(),Convert.ToString(r["Code"])?.ToUpperInvariant())).Any(g=>g.Count()>1)) throw new InvalidOperationException("Duplicate supplier/store records in balance view.");
        var periods=new string[13];
        using(var cmd=new MySqlCommand("SELECT "+string.Join(",",Enumerable.Range(1,13).Select(i=>$"PeriodDesc{i:00}This"))+" FROM tblledgerparameters LIMIT 1",db)) {
            using var reader=cmd.ExecuteReader(); if(!reader.Read()) throw new InvalidOperationException("Financial periods are not configured.");
            for(int i=0;i<13;i++) periods[i]=Convert.ToString(reader.GetValue(i))??"";
        }
        ImageSource? logo=null;
        try { using var cmd=new MySqlCommand("SELECT com_logo FROM tblparameters LIMIT 1",db); if(cmd.ExecuteScalar() is byte[] {Length:>0} bytes) {using var ms=new MemoryStream(bytes);using var image=System.Drawing.Image.FromStream(ms);logo=new ImageSource(new System.Drawing.Bitmap(image),true);} }
        catch(Exception ex) when(ex is ArgumentException or System.Runtime.InteropServices.ExternalException or MySqlException) {request.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(LegacySupplierBalances)).LogWarning(ex,"Optional balance logo unavailable.");}
        var report=new rpt_supplier_balance_report();report.Bind(data,periods,scope.Company.Name,scope.Username,$"Branches: {f.StoreFrom} to {f.StoreTo}",logo);return report;
    }
}
