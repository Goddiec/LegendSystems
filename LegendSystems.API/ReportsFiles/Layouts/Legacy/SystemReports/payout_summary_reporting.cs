using System.Data;
using System.Drawing;
using DevExpress.Utils;
using DevExpress.XtraPrinting;
using DevExpress.XtraPrinting.Drawing;
using DevExpress.XtraReports.UI;

namespace LegendSystems.API.ReportsFiles.Layouts.Legacy.SystemReports;

public partial class payout_summary_reporting : XtraReport
{
    public payout_summary_reporting()
    {
        InitializeComponent();
    }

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
        DisplayName = "Payout Summary Listing Report";
        label1.Text = $"Payout Summary Listing Report from {dateFrom} to {dateTo}";
        lblVersion.Text = "Version: " + typeof(payout_summary_reporting).Assembly.GetName().Version;
        lblPreparedBy.Text = "Prepared by: " + user;
        lblStoreName.Text = "Company: " + company;
        lblBranches.Text = branches;
        xrPictureBox1.ImageSource = logo;

        BindText(tableCell1, "Concat('USER: ', [user_id], ' - ', IsNull([username], ''))");
        BindText(tableCell3, "Concat('STORE: ', [store], ' - ', IsNull([store_name], ''))");
        BindText(lbl_account_name, "Concat(IsNull([gl_name], ''), IsNull([supplier_name], ''))");
        BindText(xrTableCell9, "Concat('Total for user: ', [user_id], ' - ', IsNull([username], ''))");

        // The original ReportFooter totals the whole report, not the last store.
        xrTableCell8.Text = "Grand Total";
        xrLabel1.Visible = false;
        ReportFooter.HeightF = 18F;

        // Add an actual subtotal for each store (outer group, level 1).
        var storeFooter = new GroupFooterBand { Level = 1, HeightF = 18F };
        var storeLabel = new XRLabel
        {
            Font = new Font("Arial", 8.25F, FontStyle.Bold),
            SizeF = new SizeF(665F, 18F),
            LocationFloat = new PointFloat(0F, 0F),
            Borders = BorderSide.Top,
            TextAlignment = TextAlignment.MiddleLeft
        };
        BindText(storeLabel, "Concat('Total for store: ', [store], ' - ', IsNull([store_name], ''))");
        var storeTotal = new XRLabel
        {
            Font = new Font("Arial", 8.25F, FontStyle.Bold),
            LocationFloat = new PointFloat(665F, 0F),
            SizeF = new SizeF(122F, 18F),
            Borders = BorderSide.Top,
            TextAlignment = TextAlignment.MiddleRight,
            TextFormatString = "{0:C2}",
            Summary = new XRSummary { Running = SummaryRunning.Group }
        };
        BindText(storeTotal, "sumSum([total_incl])");
        storeFooter.Controls.AddRange(new XRControl[] { storeLabel, storeTotal });
        Bands.Add(storeFooter);
        GroupHeader1.RepeatEveryPage = true;
        GroupHeader2.RepeatEveryPage = true;

        if (data.Rows.Count == 0)
        {
            PrintOnEmptyDataSource = true;
            Detail.Visible = false;
            GroupHeader1.Visible = false;
            GroupHeader2.Visible = false;
            GroupFooter1.Visible = false;
            storeFooter.Visible = false;
            ReportFooter.Visible = false;
            xrTable1.Visible = false;
            ReportHeader.Controls.Add(new XRLabel
            {
                Text = "No payouts found for the selected stores and dates.",
                LocationFloat = new PointFloat(0F, 127.9443F),
                SizeF = new SizeF(787F, 25F)
            });
        }
    }
}
