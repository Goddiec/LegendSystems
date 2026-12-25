using System.Data;
using DevExpress.XtraReports.UI;
namespace LegendSystems.API.ReportsFiles.Layouts.Legacy.Customers;
public partial class rpt_customer_statement : XtraReport {
 public rpt_customer_statement(){InitializeComponent();}
 private static void Set(XRControl c,string field,string format=""){c.ExpressionBindings.Clear();c.ExpressionBindings.Add(new ExpressionBinding("BeforePrint","Text",field));c.TextFormatString=format;}
 internal void Bind(DataTable data){DataSource=data;DataMember=null;ComponentStorage.Remove(sqlDataSource1);
 GroupHeader1.GroupFields.Clear();GroupHeader1.GroupFields.Add(new GroupField("Store"));GroupHeader1.GroupFields.Add(new GroupField("CustomerId"));GroupHeader1.PageBreak=PageBreak.BeforeBandExceptFirstEntry;GroupFooter1.Level=GroupHeader1.Level;
 Detail.SortFields.Clear();Detail.SortFields.Add(new GroupField("RowOrder"));
 Set(lblCreditLimit,"[Creditlimit]","{0:N2}");Set(lblCreditUsed,"[CreditUsed]","{0:N2}");Set(lblCurrentBalance,"[BalanceDue]","{0:N2}");Set(lblAvailableBalance,"[AvailableBalance]","{0:N2}");
 xrPictureBox2.ExpressionBindings.Clear();xrPictureBox2.ExpressionBindings.Add(new ExpressionBinding("BeforePrint","ImageSource","[com_logo]"));
 Set(lbl_date,"[Date]","{0:yyyy-MM-dd}");
 Set(lbl_desc,"[Description]","");
 Set(lbl_debit,"[Debit]","{0:N2}");
 Set(lbl_credit,"[Credit]","{0:N2}");
 Set(lbl_date_2,"[Date]","{0:yyyy-MM-dd}");
 Set(lbl_ref_2,"[Reference]","");
 Set(lbl_amnt,"[Amount]","{0:N2}");
 Set(lbl_current,"[Current]","{0:N2}");
 Set(lbl_30,"[Days30]","{0:N2}");
 Set(lbl_60,"[Days60]","{0:N2}");
 Set(lbl_90,"[Days90]","{0:N2}");
 Set(lbl_120,"[Days120]","{0:N2}");
 Set(lbl_balance_due,"[BalanceDue]","{0:N2}");
 }
}
