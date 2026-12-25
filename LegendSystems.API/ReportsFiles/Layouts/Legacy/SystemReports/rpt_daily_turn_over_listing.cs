using System.Data;
using DevExpress.XtraReports.UI;
using DevExpress.XtraPrinting.Drawing;
namespace LegendSystems.API.ReportsFiles.Layouts.Legacy.SystemReports;
public partial class rpt_daily_turn_over_listing : XtraReport
{
    public rpt_daily_turn_over_listing() { InitializeComponent(); }
    public void Bind(DataTable data, string from, string to, string company, string user, string branches, ImageSource? logo, bool hideCosts)
    {
        DataSource = data;
        DataMember = string.Empty;
        lblVersion.Text = "Version: " + GetType().Assembly.GetName().Version;
        label1.Text = $"Daily Turnover Listing Report from {from} to {to}";
        lblPreparedBy.Text = "Prepared by: " + user;
        lblStoreName.Text = "Company: " + company;
        lblBranches.Text = branches;
        if (logo != null) xrPictureBox1.ImageSource = logo;
        tableCell1.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", "Concat('STORE: ', [Store], ' - ', [Description])"));
        if (hideCosts)
        {
            foreach (var cell in new[] { xrTableCell26, xrTableCell27, xrTableCell28, xrTableCell41, xrTableCell42, xrTableCell43, xrTableCell56, xrTableCell57, xrTableCell58, xrTableCell71, xrTableCell72, xrTableCell73 })
            { cell.ExpressionBindings.Clear(); cell.Text = string.Empty; }
        }
        if (data.Rows.Count == 0) { GroupHeader1.Visible = false; GroupFooter1.Visible = false; ReportFooter.Visible = false; Detail.Visible = false; label1.Text += " — No transactions found"; }
    }
}
