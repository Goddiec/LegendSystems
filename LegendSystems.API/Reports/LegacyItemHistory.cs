using System.Data;
using System.Text.Json;
using LegendSystems.API.Authentication;
using LegendSystems.API.ReportsFiles.Layouts.Legacy.SystemReports;
using DevExpress.XtraPrinting.Drawing;
using DevExpress.XtraReports.UI;
using MySqlConnector;
namespace LegendSystems.API.Reports;
internal static class LegacyItemHistory
{
    internal const string Prefix = "ItemHistoryReport~";
    internal sealed record Criteria(string ItemCode,string StoreCode,int PeriodNumber,string DrillType);
    internal static XtraReport Open(string id,HttpContext request)
    {
        var scope=CompanyAssignedStores.Resolve(request);
        if(scope is null || scope.Permissions.GetValueOrDefault("ERPReports")!=1 || scope.Permissions.GetValueOrDefault("ERPEditItem")!=1) throw new UnauthorizedAccessException("Inventory history access denied.");
        var token=id[Prefix.Length..];
        if(token.Length is <4 or >16384) throw new ArgumentException("Invalid criteria.");
        var c=JsonSerializer.Deserialize<Criteria>(Convert.FromBase64String(token.Replace('-','+').Replace('_','/').PadRight((token.Length+3)/4*4,'=')),new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? throw new ArgumentException("Missing criteria.");
        if(string.IsNullOrWhiteSpace(c.ItemCode)||c.ItemCode.Length>100||string.IsNullOrWhiteSpace(c.StoreCode)||c.PeriodNumber is <1 or >13) throw new ArgumentException("Invalid item, store or period.");
        if(!CompanyAssignedStores.Allows(scope,c.StoreCode)) throw new UnauthorizedAccessException("Store access denied.");
        var types=c.DrillType switch { "purchase"=>"11,13", "adjust"=>"20,21,23", "sales"=>"1,2", "onhand"=>"20,21,23,11,13,1,2", _=>throw new ArgumentException("Invalid drill type.") };
        bool hideCosts=!scope.Permissions.TryGetValue("ERPHideCostPrice",out var hide)||hide!=0;
        using var db=CompanyOperationalConnection.OpenAsync(request,()=>throw new InvalidOperationException("Company session required."),request.RequestAborted).GetAwaiter().GetResult();
        DateTime from,to;
        using(var cmd=new MySqlCommand($"SELECT PeriodStart{c.PeriodNumber:00}This,PeriodEnd{c.PeriodNumber:00}This FROM tblledgerparameters ORDER BY ID LIMIT 1",db))
        using(var r=cmd.ExecuteReader()) { if(!r.Read()||r.IsDBNull(0)||r.IsDBNull(1)) throw new InvalidOperationException("Financial period unavailable."); from=r.GetDateTime(0).Date; to=r.GetDateTime(1).Date; }
        if(to<from||to==DateTime.MaxValue.Date) throw new InvalidOperationException("Invalid financial period dates.");
        var data=new DataTable("ItemHistory");
        var unit=hideCosts?"0.00":"COALESCE(v.unit_cost,0)"; var cost=hideCosts?"0.00":"COALESCE(v.total_cost,0)";
        var sql=$@"SELECT COALESCE(v.TypeGroup,'') AS TypeGroup,v.store AS StoreCode,COALESCE(v.store_name,'') AS StoreName,v.item_code AS ItemCode,COALESCE(v.description,'') AS ItemDescription,v.sale_date AS SaleDate,COALESCE(v.doc_number,'') AS DocNumber,COALESCE(v.customer,'') AS Customer,COALESCE(v.typename,'') AS TypeName,COALESCE(v.quantity,0) AS Quantity,{unit} AS UnitCost,{cost} AS TotalCost,COALESCE(v.incl_line_total,0) AS InclLineTotal FROM view_inventory_history_trans v WHERE v.item_code=@item AND v.store=@store AND v.sale_date>=@from AND v.sale_date<@until AND v.doc_type IN ({types}) ORDER BY v.sale_date,v.doc_number";
        using(var cmd=new MySqlCommand(sql,db)) { cmd.CommandTimeout=180; cmd.Parameters.AddWithValue("@item",c.ItemCode);cmd.Parameters.AddWithValue("@store",c.StoreCode);cmd.Parameters.AddWithValue("@from",from);cmd.Parameters.AddWithValue("@until",to.AddDays(1));using var r=cmd.ExecuteReader(); for(int i=0;i<r.FieldCount;i++)data.Columns.Add(r.GetName(i),r.GetFieldType(i));while(r.Read()){request.RequestAborted.ThrowIfCancellationRequested();var values=new object[r.FieldCount];r.GetValues(values);data.Rows.Add(values);} }
        ImageSource? logo=null;
        try { using var cmd=new MySqlCommand("SELECT com_logo FROM tblparameters LIMIT 1",db);if(cmd.ExecuteScalar() is byte[] {Length:>0} bytes){using var ms=new MemoryStream(bytes);using var image=System.Drawing.Image.FromStream(ms);logo=new ImageSource(new System.Drawing.Bitmap(image),true);} } catch(Exception ex) when(ex is ArgumentException or System.Runtime.InteropServices.ExternalException or MySqlException){request.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(LegacyItemHistory)).LogWarning(ex,"Optional history logo unavailable.");}
        var report=new item_history_report();report.Bind(data,from,to,logo,hideCosts);report.DisplayName = c.DrillType switch { "adjust" => "Inventory Adjustment History", "onhand" => "Inventory Stock Movement History", _ => "Inventory History" };return report;
    }
}
