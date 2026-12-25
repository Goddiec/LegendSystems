using System.Data;
using DevExpress.XtraReports.UI;
using DevExpress.XtraPrinting.Drawing;

namespace LegendSystems.API.ReportsFiles.Layouts.Legacy.SystemReports;

public partial class monthly_turnover_reporting_new : XtraReport
{
    public monthly_turnover_reporting_new() => InitializeComponent();
    public void Bind(DataTable data, string from, string to, ImageSource? logo)
    {
        DataSource = data;
        DataMember = string.Empty;
        label1.Text = $"Monthly Turnover Report From {from} To {to}";
        xrPictureBox1.ImageSource = logo;
        void Set(XRTableCell cell, string expression, string format = "")
        {
            cell.ExpressionBindings.Clear();
            cell.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", expression));
            cell.TextFormatString = format;
        }
        Set(lbl_month, "[monthname]");
        Set(lbl_total, "[CurrencySymbol] + FormatString('{0:N2}', [total_sales_value])");
        Set(lbl_prev_month, "[CurrencySymbol] + FormatString('{0:N2}', [prev_month_sales])");
        Set(lbl_avg_sales, "[CurrencySymbol] + FormatString('{0:N2}', [average_sale_value])");
        Set(lbl_sale_no, "[number_of_sales]", "{0:N0}");
        Set(lbl_growth, "[growth_percentage]", "{0:N2}%");
        Set(tableCell1, "Concat('YEAR: ', [year])");
        Set(tableCell3, "Concat('STORE: ', [store], ' - ', [storename])");
        Set(xrTableCell15, "Concat('Total Year ', [year])");
        GroupFooter1.Level = 1;
        GroupHeader3.RepeatEveryPage = true;
        Detail.SortFields.Add(new GroupField("month", XRColumnSortOrder.Ascending));
        if (data.Rows.Count == 0)
        {
            GroupHeader1.Visible = GroupHeader2.Visible = GroupHeader3.Visible = false;
            Detail.Visible = GroupFooter1.Visible = ReportFooter.Visible = false;
            label1.Text += " - No transactions found";
        }
    }
}
