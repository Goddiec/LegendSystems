using System.Data;
using DevExpress.XtraReports.UI;
using DevExpress.XtraPrinting.Drawing;
namespace LegendSystems.API.ReportsFiles.Layouts.Legacy.Sales;
public partial class rpt_sales_by_sales_code_report_gp_sum1 : XtraReport
{
    public rpt_sales_by_sales_code_report_gp_sum1() { InitializeComponent(); }
    internal void Bind(DataTable data, string title, string company, string username, bool hide, ImageSource? logo)
    {
        DataSource = data; DataMember = null;
        label1.Text = title; lblPreparedBy.Text = "Prepared by: " + username;
        lblStoreName.Text = "Company: " + company;
        lblVersion.Text = typeof(rpt_sales_by_sales_code_report_gp_sum1).Assembly.GetName().Version?.ToString() ?? "";
        if (logo != null) xrPictureBox1.ImageSource = logo;
        Set(xrTableCell1, "[sales_code]");
        Set(xrTableCell2, "[salesman_name]");
        Set(xrTableCell3, "[CurrencySymbol] + FormatString('{0:N2}', [InclLineTotal])");
        Set(xrTableCell14, "[CurrencySymbol] + FormatString('{0:N2}', [ExclusiveTotal])");
        Set(xrTableCell4, "[CurrencySymbol] + FormatString('{0:N2}', [total_cost])");
        Set(xrTableCell5, "[CurrencySymbol] + FormatString('{0:N2}', [gp_amnt])");
        Set(xrTableCell6, "[gp_per]");
        Set(xrTableCell21, "Iif(sumSum([ExclusiveTotal])=0,0,(sumSum([ExclusiveTotal])-sumSum([total_cost]))/Iif(sumSum([ExclusiveTotal])=0,1,sumSum([ExclusiveTotal]))*100)");
        Set(xrTableCell12, "Iif(sumSum([ExclusiveTotal])=0,0,(sumSum([ExclusiveTotal])-sumSum([total_cost]))/Iif(sumSum([ExclusiveTotal])=0,1,sumSum([ExclusiveTotal]))*100)");
        if (hide) foreach (var cell in new XRTableCell[] { xrTableCell4, xrTableCell5, xrTableCell6, xrTableCell19, xrTableCell20, xrTableCell21, xrTableCell10, xrTableCell11, xrTableCell12 }) { cell.ExpressionBindings.Clear(); cell.Summary = new XRSummary(); cell.Text = ""; cell.Visible = false; }
    }
    private static void Set(XRTableCell cell, string expression)
    { cell.ExpressionBindings.Clear(); cell.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", expression)); }
}
