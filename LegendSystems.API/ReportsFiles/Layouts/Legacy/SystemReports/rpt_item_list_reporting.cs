using System.Data;
using DevExpress.XtraReports.UI;
using DevExpress.XtraPrinting.Drawing;
namespace LegendSystems.API.ReportsFiles.Layouts.Legacy.SystemReports;
public partial class rpt_item_list_reporting : XtraReport
{
 public rpt_item_list_reporting() { InitializeComponent(); }
 public void Bind(DataTable data,string company,string user,string branches,ImageSource? logo,int priceLevel)
 {
 DataSource=data; DataMember=string.Empty;
 label1.Text="Inventory Item by Category, Price, GP — Price " + priceLevel;
 lblVersion.Text="Version: " + GetType().Assembly.GetName().Version;
 lblPreparedBy.Text="Prepared by: " + user; lblStoreName.Text="Company: " + company; lblBranches.Text=branches;
 if(logo != null) xrPictureBox1.ImageSource=logo;
 tableCell1.ExpressionBindings.Add(new ExpressionBinding("BeforePrint","Text","Concat('Category: ',[category_main],' - ',[cat_name])"));
 tableCell3.ExpressionBindings.Add(new ExpressionBinding("BeforePrint","Text","Concat('Store: ',[store_code],' - ',[storename])"));
 xrTableCell1.ExpressionBindings.Add(new ExpressionBinding("BeforePrint","Text","[item_code]"));
 xrTableCell2.ExpressionBindings.Add(new ExpressionBinding("BeforePrint","Text","[description_1]"));
 xrTableCell3.ExpressionBindings.Add(new ExpressionBinding("BeforePrint","Text","[selling_excl_1]"));
 xrTableCell11.ExpressionBindings.Add(new ExpressionBinding("BeforePrint","Text","[selling_incl_1]"));
 xrTableCell12.ExpressionBindings.Add(new ExpressionBinding("BeforePrint","Text","[cost_this_13]"));
 xrTableCell13.ExpressionBindings.Add(new ExpressionBinding("BeforePrint","Text","[GP1]"));
 xrTableCell14.ExpressionBindings.Add(new ExpressionBinding("BeforePrint","Text","[GPP1]"));
 if(data.Rows.Count==0) { Detail.Visible=false; GroupHeader1.Visible=false; GroupHeader2.Visible=false; GroupHeader3.Visible=false; GroupFooter1.Visible=false; ReportFooter.Visible=false; label1.Text += " — No items found"; }
 }
}
