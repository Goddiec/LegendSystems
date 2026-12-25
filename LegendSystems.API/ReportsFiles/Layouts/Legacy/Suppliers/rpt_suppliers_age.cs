using System.Data;
using DevExpress.XtraReports.UI;
using DevExpress.XtraPrinting.Drawing;
namespace LegendSystems.API.ReportsFiles.Layouts.Legacy.Suppliers;
public partial class rpt_suppliers_age : XtraReport {
 public rpt_suppliers_age(){InitializeComponent();}
 internal void Bind(DataTable data,string title,string company,string user,string branches,ImageSource? logo){
 DataSource=data;DataMember=null;label1.Text=title;lblStoreName.Text="Company: "+company;lblPreparedBy.Text="Prepared by: "+user;lblBranches.Text=branches;lblVersion.Text="Version: "+typeof(rpt_suppliers_age).Assembly.GetName().Version;xrPictureBox1.ImageSource=logo;
 GroupHeader2.GroupFields.Clear();GroupHeader2.GroupFields.Add(new GroupField("Store"));GroupHeader2.GroupFields.Add(new GroupField("Category"));GroupFooter1.Level=GroupHeader2.Level;
 xrLabel2.ExpressionBindings.Clear();xrLabel2.ExpressionBindings.Add(new ExpressionBinding("BeforePrint","Text","[Store] + ' - ' + [sup_cat_description]"));
 }
}
