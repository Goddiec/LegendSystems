using System.Data;
using DevExpress.XtraReports.UI;
using DevExpress.XtraPrinting.Drawing;

namespace LegendSystems.API.ReportsFiles.Layouts.Legacy.SystemReports;

public partial class rpt_user_list_reporting : XtraReport
{
    public rpt_user_list_reporting()
    {
        InitializeComponent();
    }

    internal void Bind(DataTable data, string company, string user, ImageSource? logo)
    {
        DataSource = data;
        DataMember = string.Empty;
        DisplayName = "User Listing Report";
        label1.Text = "User Listing Report";
        lblVersion.Text = "Version: " + typeof(rpt_user_list_reporting).Assembly.GetName().Version;
        lblPreparedBy.Text = "Prepared by: " + user;
        lblStoreName.Text = "Company: " + company;
        lblBranches.Text = string.Empty;
        xrPictureBox1.ImageSource = logo;

        xrTableCell3.ExpressionBindings.Clear();
        xrTableCell4.ExpressionBindings.Clear();
        xrTableCell3.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", "[code]"));
        xrTableCell4.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", "[username]"));

        // Preserve the original first-page appearance, but repeat column headings on subsequent pages.
        var headers = new PageHeaderBand { HeightF = 18.125F };
        ReportHeader.Controls.Remove(xrTable3);
        ReportHeader.Controls.Remove(xrLine1);
        xrTable3.LocationFloat = new DevExpress.Utils.PointFloat(0F, 0F);
        xrLine1.LocationFloat = new DevExpress.Utils.PointFloat(0F, 15F);
        headers.Controls.AddRange(new XRControl[] { xrTable3, xrLine1 });
        Bands.Add(headers);
        ReportHeader.HeightF = 117.5417F;

        // The old end-of-report marker can spill over onto a nearly empty page.
        ReportFooter.Visible = false;
        if (data.Rows.Count == 0)
        {
            PrintOnEmptyDataSource = true;
            Detail.Visible = false;
            headers.Visible = false;
            ReportHeader.Controls.Add(new XRLabel
            {
                Text = "No users found.",
                LocationFloat = new DevExpress.Utils.PointFloat(0F, ReportHeader.HeightF),
                SizeF = new System.Drawing.SizeF(763F, 23F)
            });
            ReportHeader.HeightF += 23F;
        }
    }
}
