using System.Data;
using System.Drawing;
using DevExpress.Utils;
using DevExpress.XtraPrinting.Drawing;
using DevExpress.XtraReports.UI;

namespace LegendSystems.API.ReportsFiles.Layouts.Legacy.SystemReports;

public partial class rpt_returned_items_report : XtraReport
{
    public rpt_returned_items_report() => InitializeComponent();

    private static void BindText(XRControl control, string expression)
    {
        control.ExpressionBindings.Clear();
        control.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", expression));
    }

    internal void Bind(DataTable data, string dateFrom, string dateTo,
        string company, string user, string branches, ImageSource? logo)
    {
        DataSource = data;
        DataMember = string.Empty;
        DisplayName = "Returned Items Report";
        label1.Text = $"Returned Items Report from {dateFrom} to {dateTo}";
        lblVersion.Text = "Version: " + typeof(rpt_returned_items_report).Assembly.GetName().Version;
        lblPreparedBy.Text = "Prepared by: " + user;
        lblStoreName.Text = "Company: " + company;
        lblBranches.Text = branches;
        xrPictureBox1.ImageSource = logo;
        BindText(tableCell1, "Concat('SALE DATE: ', FormatString('{0:yyyy/MM/dd}', [sale_date]))");
        BindText(tableCell3, "Concat('STORE: ', [store], ' - ', IsNull([store_name], ''))");
        BindText(xrTableCell16, "Concat('Total for Date: ', FormatString('{0:yyyy/MM/dd}', [sale_date]))");
        GroupFooter1.Level = 0;
        GroupHeader1.RepeatEveryPage = true;
        GroupHeader2.RepeatEveryPage = true;
        GroupHeader3.RepeatEveryPage = true;
        if (data.Rows.Count == 0)
        {
            PrintOnEmptyDataSource = true;
            Detail.Visible = GroupHeader1.Visible = GroupHeader2.Visible = GroupHeader3.Visible = GroupFooter1.Visible = false;
            ReportFooter.Visible = false;
            ReportHeader.HeightF = 135F;
            ReportHeader.Controls.Add(new XRLabel {
                Text = "No returned items found for the selected stores and dates.",
                LocationFloat = new PointFloat(0F, 106F), SizeF = new SizeF(787F, 25F)
            });
        }
    }
}
