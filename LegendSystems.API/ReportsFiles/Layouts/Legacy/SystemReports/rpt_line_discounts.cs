using System.Data;
using DevExpress.XtraReports.UI;
using DevExpress.XtraPrinting.Drawing;
namespace LegendSystems.API.ReportsFiles.Layouts.Legacy.SystemReports;
public partial class rpt_line_discounts : XtraReport
{
    public rpt_line_discounts() { InitializeComponent(); }
    public void Bind(DataTable data, string from, string to, string company, string user, string branches, ImageSource? logo)
    {
        DataSource = data; DataMember = string.Empty;
        label1.Text = $"Line Discount Report from {from} to {to}";
        lblVersion.Text = "Version: " + GetType().Assembly.GetName().Version;
        lblPreparedBy.Text = "Prepared by: " + user;
        lblStoreName.Text = "Company: " + company;
        lblBranches.Text = branches;
        if (logo != null) xrPictureBox1.ImageSource = logo;
        GroupHeader1.RepeatEveryPage = true;
        if (data.Rows.Count == 0) { Detail.Visible = false; GroupHeader1.Visible = false; label1.Text += " — No discounted lines found"; }
    }
}
