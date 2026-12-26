using System.Data;
using DevExpress.XtraReports.UI;
using DevExpress.XtraPrinting.Drawing;
namespace LegendSystems.API.ReportsFiles.Layouts.Legacy.Sales;
public partial class rpt_sales_by_sales_code_report_gp : XtraReport
{
    public rpt_sales_by_sales_code_report_gp() { InitializeComponent(); }
    internal void Bind(DataTable data, string title, string company, string username, bool hide, ImageSource? logo)
    {
        DataSource = data; DataMember = null;
        label1.Text = title; lblPreparedBy.Text = "Prepared by: " + username;
        lblStoreName.Text = "Company: " + company;
        lblVersion.Text = typeof(rpt_sales_by_sales_code_report_gp).Assembly.GetName().Version?.ToString() ?? "";
        if (logo != null) xrPictureBox1.ImageSource = logo;
        Set(lbl_doc_no, "[doc_number]");
        Set(lbl_date, "[sale_date]");
        Set(lbl_customer, "[customer]");
        Set(lbl_qty, "[Quantity]");
        Set(lbl_unit_cost, "[CurrencySymbol] + FormatString('{0:N2}', [cost_price])");
        Set(lbl_total_cost, "[CurrencySymbol] + FormatString('{0:N2}', [totalcostNew])");
        Set(lbl_selling, "[CurrencySymbol] + FormatString('{0:N2}', [ExclusiveTotal])");
        Set(lbl_gp_amnt, "[CurrencySymbol] + FormatString('{0:N2}', [ExclusiveTotal]-[totalcostNew])");
        Set(lbl_gp_per, "Iif([ExclusiveTotal] = 0, 0, ([ExclusiveTotal]-[totalcostNew])/Iif([ExclusiveTotal]=0,1,[ExclusiveTotal])*100)");
        Set(xrTableCell27, "Iif(sumSum([ExclusiveTotal])=0,0,(sumSum([ExclusiveTotal])-sumSum([totalcostNew]))/Iif(sumSum([ExclusiveTotal])=0,1,sumSum([ExclusiveTotal]))*100)");
        Set(xrTableCell32, "Iif(sumSum([ExclusiveTotal])=0,0,(sumSum([ExclusiveTotal])-sumSum([totalcostNew]))/Iif(sumSum([ExclusiveTotal])=0,1,sumSum([ExclusiveTotal]))*100)");
        Set(xrTableCell39, "Iif(sumSum([ExclusiveTotal])=0,0,(sumSum([ExclusiveTotal])-sumSum([totalcostNew]))/Iif(sumSum([ExclusiveTotal])=0,1,sumSum([ExclusiveTotal]))*100)");
        if (hide) foreach (var cell in new XRTableCell[] { lbl_unit_cost, lbl_total_cost, lbl_gp_amnt, lbl_gp_per, xrTableCell23, xrTableCell24, xrTableCell26, xrTableCell27, xrTableCell28, xrTableCell29, xrTableCell31, xrTableCell32, xrTableCell35, xrTableCell36, xrTableCell38, xrTableCell39 }) { cell.ExpressionBindings.Clear(); cell.Summary = new XRSummary(); cell.Text = ""; cell.Visible = false; }
    }
    private static void Set(XRTableCell cell, string expression)
    { cell.ExpressionBindings.Clear(); cell.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", expression)); }
}
