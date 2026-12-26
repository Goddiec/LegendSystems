using System.Data;
using DevExpress.XtraReports.UI;
using DevExpress.XtraPrinting.Drawing;
namespace LegendSystems.API.ReportsFiles.Layouts.Legacy.SystemReports;
public partial class item_history_report : XtraReport
{
    public item_history_report() { InitializeComponent(); }
    public void Bind(DataTable data, DateTime from, DateTime to, ImageSource? logo, bool hideCosts)
    {
        DataSource = data; DataMember = "";
        label1.Text = $"Inventory History - Item Sequence: {from:yyyy-MM-dd} TO {to:yyyy-MM-dd}";
        xrPictureBox1.ImageSource = logo;
        GroupHeaderStore.GroupFields.Clear(); GroupHeaderStore.GroupFields.Add(new GroupField("StoreCode"));
        GroupHeaderItem.GroupFields.Clear(); GroupHeaderItem.GroupFields.Add(new GroupField("ItemCode"));
        void B(XRControl c, string expr) { c.ExpressionBindings.Clear(); c.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", expr)); }
        B(lblStore,"Concat('STORE: ',[StoreCode],' - ',[StoreName])");
        B(lblItem,"Concat('Inventory Item: ',[ItemCode],' - ',[ItemDescription])");
        B(lblReportTotalText,"Concat('Total movement for: ',[ItemCode],' - ',[ItemDescription])");
        B(lblGroup,"Concat('Total ',[TypeGroup])");
        B(txt_type,"[TypeName]"); B(txt_narration,"[Customer]"); B(txt_date,"[SaleDate]"); B(txt_reference,"[DocNumber]"); B(txt_qty,"[Quantity]"); B(txt_unit_cost,"[UnitCost]"); B(txt_total_cost,"[TotalCost]"); B(txt_total_selling,"[InclLineTotal]");
        void S(XRTableCell c,string field,SummaryRunning running) { c.Summary = new XRSummary { Running=running }; B(c,$"sumSum([{field}])"); }
        S(xrQtyTotal,"Quantity",SummaryRunning.Group); S(xrTotalCost,"TotalCost",SummaryRunning.Group); S(xrTotalSelling,"InclLineTotal",SummaryRunning.Group);
        S(xrQtyReportTotal,"Quantity",SummaryRunning.Report); S(xrTotalCostReport,"TotalCost",SummaryRunning.Report); S(xrTotalSellingReport,"InclLineTotal",SummaryRunning.Report);
        if(hideCosts) foreach(var c in new XRControl[]{txt_unit_cost,txt_total_cost,xrTotalCost,xrTotalCostReport}) { c.ExpressionBindings.Clear(); c.Text="---"; }
        if(data.Rows.Count==0) label1.Text += " - No data found";
    }
}
