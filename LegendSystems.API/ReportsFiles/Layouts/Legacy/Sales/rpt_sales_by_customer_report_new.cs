using System.Data;
using DevExpress.XtraReports.UI;
using DevExpress.XtraPrinting.Drawing;
namespace LegendSystems.API.ReportsFiles.Layouts.Legacy.Sales;
public partial class rpt_sales_by_customer_report_new : XtraReport
{
    public rpt_sales_by_customer_report_new() { InitializeComponent(); }
    public void Bind(DataTable data, string title, string company, string username, ImageSource? logo, bool hideCost)
    {
        DataSource = data; DataMember = null; ComponentStorage.Remove(sqlDataSource1);
        label1.Text = title; lblPreparedBy.Text = "Prepared by: " + username;
        lblStoreName.Text = "Company: " + company;
        lblVersion.Text = GetType().Assembly.GetName().Version?.ToString();
        xrPictureBox1.ImageSource = logo;
        GroupFooter1.Level = GroupHeader1.Level;
        BindText(tableCell1, "Concat('STORE: ', [store], ' - ', [store_name])");
        BindText(xrTableCell2, "Concat('Total for store: ', [store], ' - ', [store_name])");
        BindText(lbl_code, "[customer]"); BindText(lbl_description, "[customer_name]"); BindText(lbl_qty, "[quantity]");
        BindText(lbl_total_cost, Money("total_cost")); BindText(lbl_total_selling, Money("total_selling"));
        BindText(lbl_gp_amnt, Money("gp_amnt")); BindText(lbl_gppercent, "[gp_percent1]"); BindText(lbl_CreditLimit, Money("CreditLimit"));
        foreach (var cell in new[] { xrTableCell7, xrTableCell19 })
        {
            cell.ExpressionBindings.Clear();
            cell.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", "Iif(sumSum([total_selling]) = 0, 0, (sumSum([total_selling])-sumSum([total_cost])) / Iif(sumSum([total_selling]) = 0, 1, sumSum([total_selling])) * 100)"));
        }
        if (hideCost) foreach (var cell in new[] { lbl_total_cost, lbl_gp_amnt, lbl_gppercent, xrTableCell4, xrTableCell6, xrTableCell7, xrTableCell16, xrTableCell18, xrTableCell19 })
        { cell.ExpressionBindings.Clear(); cell.Summary = new XRSummary(); cell.Text = ""; cell.TextFormatString = ""; }
    }
    private static string Money(string field) => "[CurrencySymbol] + FormatString('{0:N2}', [" + field + "])";
    private static void BindText(XRTableCell cell, string expression) { cell.ExpressionBindings.Clear(); cell.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", expression)); }
}
