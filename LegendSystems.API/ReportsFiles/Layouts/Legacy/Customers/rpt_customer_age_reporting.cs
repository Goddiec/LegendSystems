using System.Data;
using DevExpress.XtraReports.UI;
using DevExpress.XtraPrinting.Drawing;
namespace LegendSystems.API.ReportsFiles.Layouts.Legacy.Customers;
public partial class rpt_customer_age_reporting : XtraReport {
 public rpt_customer_age_reporting(){InitializeComponent();}
 internal void Bind(DataTable data,string title,string company,string user,string branches,ImageSource? logo,bool hide,string sort){
 DataSource=data;DataMember=null;label1.Text=title;lblStoreName.Text="Company: "+company;lblPreparedBy.Text="Prepared by: "+user;lblBranches.Text=branches;lblVersion.Text="Version: "+typeof(rpt_customer_age_reporting).Assembly.GetName().Version;xrPictureBox1.ImageSource=logo;
 GroupFooter1.Level=GroupHeader2.Level;GroupFooter2.Level=GroupHeader3.Level;
 Detail.SortFields.Clear();Detail.SortFields.Add(new GroupField(sort));Detail.SortFields.Add(new GroupField("Code"));
 if(hide){lbl_description.ExpressionBindings.Clear();lbl_description.Text="";xrTableCell32.Text="";}
 XRTableCell[] cells={lbl_120_days,lbl_90_days,lbl_60_days,lbl_30_days,lbl_current_value,lbl_total_due};string[] fields={"Days120","Days90","Days60","Days30","Current","Total"};
 for(int i=0;i<cells.Length;i++){cells[i].ExpressionBindings.Clear();cells[i].TextFormatString="";cells[i].ExpressionBindings.Add(new ExpressionBinding("BeforePrint","Text",$"[CurrencySymbol] + FormatString('{{0:N2}}', [{fields[i]}])"));}
 }
}
