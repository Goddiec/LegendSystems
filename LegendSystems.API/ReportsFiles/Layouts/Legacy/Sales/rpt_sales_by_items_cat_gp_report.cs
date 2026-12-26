using System.Data;
using DevExpress.XtraReports.UI;
using DevExpress.XtraPrinting.Drawing;

namespace LegendSystems.API.ReportsFiles.Layouts.Legacy.Sales;

public partial class rpt_sales_by_items_cat_gp_report : XtraReport
{
    public rpt_sales_by_items_cat_gp_report() => InitializeComponent();

    internal void Bind(DataTable data, string title, string company, string username, bool hideCost, ImageSource? logo)
    {
        DataSource = data;
        DataMember = string.Empty;
        PrintOnEmptyDataSource = true;
        DisplayName = "Sales by Category GP";
        label1.Text = data.Rows.Count == 0 ? title + " (no data found)" : title;
        lblStoreName.Text = "Company: " + company;
        lblPreparedBy.Text = "Prepared by: " + username;
        lblVersion.Text = typeof(rpt_sales_by_items_cat_gp_report).Assembly.GetName().Version?.ToString() ?? "";
        xrPictureBox1.ImageSource = logo;
        GroupFooter2.Level = GroupHeader1.Level;
        Set(tableCell1, "'CATEGORY: ' + [category]");
        Set(tableCell3, "'STORE: ' + [store] + ' - ' + [StoreDesc]");
        Set(xrLabel9, "'Total for Category: ' + [category]");
        Set(lbl_code, "[item_code]"); Set(lbl_description, "[Description]"); Set(lbl_qty, "[Quantity]", "{0:N2}");
        Set(lbl_exclusive, "[CurrencySymbol] + FormatString('{0:N2}', [ExclusiveTotal])");
        Set(lbl_inclusive, "[CurrencySymbol] + FormatString('{0:N2}', [InclLineTotal])");
        Set(lbl_cost, "[CurrencySymbol] + FormatString('{0:N2}', [TotalCost])");
        Set(lbl_gp_amnt, "[CurrencySymbol] + FormatString('{0:N2}', [gp_amnt])");
        Set(lbl_gp_per, "[gp_per]", "{0:N2}");
        Totals(xrTableCell20, xrTableCell4, xrTableCell9, SummaryRunning.Group);
        Totals(xrTableCell21, xrTableCell8, xrTableCell10, SummaryRunning.Report);
        if (hideCost)
            foreach (var cell in new[] { lbl_cost, lbl_gp_amnt, lbl_gp_per, xrTableCell20, xrTableCell4, xrTableCell9, xrTableCell21, xrTableCell8, xrTableCell10 })
            {
                cell.ExpressionBindings.Clear(); cell.DataBindings.Clear(); cell.Summary = new XRSummary(); cell.Text = ""; cell.TextFormatString = "";
            }
    }
    private static void Set(XRControl control, string expression, string format = "")
    {
        control.ExpressionBindings.Clear(); control.DataBindings.Clear(); control.TextFormatString = format;
        control.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", expression));
    }
    private static void Totals(XRTableCell cost, XRTableCell gp, XRTableCell percent, SummaryRunning running)
    {
        Set(cost, "sumSum([TotalCost])", "{0:N2}");
        Set(gp, "sumSum([gp_amnt])", "{0:N2}");
        Set(percent, "Iif(sumSum([ExclusiveTotal]) = 0, 0, sumSum([gp_amnt]) / Iif(sumSum([ExclusiveTotal]) = 0, 1, sumSum([ExclusiveTotal])) * 100)", "{0:N2}");
        foreach (var cell in new[] { cost, gp, percent }) cell.Summary = new XRSummary { Running = running };
    }
}
