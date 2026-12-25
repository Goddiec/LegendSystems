using System.Data;
using DevExpress.XtraReports.UI;
namespace LegendSystems.API.ReportsFiles.Layouts.Legacy.Customers;
public partial class rpt_open_item_customer_statement : XtraReport {
 public rpt_open_item_customer_statement(){InitializeComponent();}
 private static void Set(XRControl c,string field,string format=""){c.ExpressionBindings.Clear();c.ExpressionBindings.Add(new ExpressionBinding("BeforePrint","Text",field));c.TextFormatString=format;}
 internal void Bind(DataTable data){DataSource=data;DataMember=null;ComponentStorage.Remove(sqlDataSource1);
 GroupHeader1.GroupFields.Clear();GroupHeader1.GroupFields.Add(new GroupField("Store"));GroupHeader1.GroupFields.Add(new GroupField("CustomerId"));GroupHeader1.PageBreak=PageBreak.BeforeBandExceptFirstEntry;GroupFooter1.Level=GroupHeader1.Level;
 Detail.SortFields.Clear();Detail.SortFields.Add(new GroupField("RowOrder"));
 Set(lblCreditLimit,"[Creditlimit]","{0:N2}");Set(lblCreditUsed,"[CreditUsed]","{0:N2}");Set(lblCurrentBalance,"[BalanceDue]","{0:N2}");Set(lblAvailableBalance,"[AvailableBalance]","{0:N2}");
 xrPictureBox2.ExpressionBindings.Clear();xrPictureBox2.ExpressionBindings.Add(new ExpressionBinding("BeforePrint","ImageSource","[com_logo]"));
 GroupHeader2.GroupFields.Clear();GroupHeader2.GroupFields.Add(new GroupField("CustomerId"));
 }
}
