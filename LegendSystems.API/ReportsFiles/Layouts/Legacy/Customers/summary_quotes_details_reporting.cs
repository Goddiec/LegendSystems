using System.Data;
using DevExpress.XtraReports.UI;
using DevExpress.XtraPrinting.Drawing;
namespace LegendSystems.API.ReportsFiles.Layouts.Legacy.Customers;
public partial class summary_quotes_details_reporting : XtraReport
{
    public summary_quotes_details_reporting() { InitializeComponent(); }
    private static void Set(XRControl cell,string expression) { cell.ExpressionBindings.Clear(); cell.ExpressionBindings.Add(new ExpressionBinding("BeforePrint","Text",expression)); cell.TextFormatString=""; }
    internal void Bind(DataTable data,string title,string company,string user,string branches,ImageSource? logo,bool hide)
    {
        DataSource=data; DataMember=null; ComponentStorage.Remove(sqlDataSource1);
        label1.Text=title; lblPreparedBy.Text=$"Prepared by: {user} | {company}"; lblBranches.Text=branches; lblVersion.Text="Legend Systems"; xrPictureBox1.ImageSource=logo;
        GroupFooter1.Level=GroupHeader1.Level;
        Set(xrTableCell1,"Concat('Store: ',[store],' - ',[storename])"); Set(xrTableCell2,"Concat('Converted Quotes: ',[QuoteInvoiced])");
        Set(lbl_doc_num,"[doc_number]"); Set(lbl_tran_date,"[sale_date]"); lbl_tran_date.TextFormatString="{0:yyyy-MM-dd}"; Set(lbl_exp_date,"[delivery_date]"); lbl_exp_date.TextFormatString="{0:yyyy-MM-dd}";
        Set(lbl_customer,"[customer_name]"); Set(lbl_sales_rep,"[saleman_name]"); Set(lbl_invoiced,"[QuoteInvoiced]");
        Set(lbl_total_cost,"Concat([CurrencySymbol],FormatString('{0:N2}',[total_cost]))"); Set(lbl_total_selling,"Concat([CurrencySymbol],FormatString('{0:N2}',[total_incl]))"); Set(lbl_gp,"Concat([CurrencySymbol],FormatString('{0:N2}',[gp_amnt]))"); Set(lbl_gp_perc,"[gp_per]"); lbl_gp_perc.TextFormatString="{0:N2}";
        xrTableCell6.ExpressionBindings.Clear(); xrTableCell6.Text="Total"; xrTableCell6.TextFormatString="";
        Set(xrTableCell21,"Iif(sumSum([total_incl]) = 0, 0, (sumSum([total_incl])-sumSum([total_cost])) / sumSum([total_incl]) * 100)"); xrTableCell21.TextFormatString="{0:N2}";
        if(hide) foreach(var cell in new[]{lbl_total_cost,lbl_gp,lbl_gp_perc,xrTableCell8,xrTableCell18,xrTableCell21}) {cell.ExpressionBindings.Clear();cell.Summary=new XRSummary();cell.Text="";}
    }
}
