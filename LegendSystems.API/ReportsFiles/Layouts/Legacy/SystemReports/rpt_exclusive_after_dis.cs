using System.Data;
using DevExpress.XtraReports.UI;
using DevExpress.XtraPrinting.Drawing;
namespace LegendSystems.API.ReportsFiles.Layouts.Legacy.SystemReports;
public partial class rpt_exclusive_after_dis : XtraReport
{
    public rpt_exclusive_after_dis() => InitializeComponent();
    internal void Bind(DataTable data, string from, string to, string company, string user, string branches, ImageSource? logo)
    {
        DataSource = data; DataMember = string.Empty;
        DisplayName = "Exclusive Sales After Discount Report";
        label1.Text = $"Exclusive Sales After Discount Report from {from} to {to}";
        lblStoreName.Text = "Company: " + company;
        lblPreparedBy.Text = "Prepared by: " + user;
        lblBranches.Text = branches;
        lblVersion.Text = "Version: " + GetType().Assembly.GetName().Version;
        xrPictureBox1.ImageSource = logo;
        if (data.Rows.Count == 0) { PrintOnEmptyDataSource = true; GroupHeader1.Visible = false; GroupHeader2.Visible = false; Detail.Visible = false; GroupFooter1.Visible = false; ReportFooter.Visible = false; ReportHeader.HeightF += 25; ReportHeader.Controls.Add(new XRLabel { Text = "No sales found.", LocationFloat = new DevExpress.Utils.PointFloat(0, ReportHeader.HeightF - 25), SizeF = new System.Drawing.SizeF(500,25) }); }
    }
}
