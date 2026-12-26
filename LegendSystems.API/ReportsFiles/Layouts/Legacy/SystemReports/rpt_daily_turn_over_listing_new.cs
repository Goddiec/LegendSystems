using System.Data;
using DevExpress.XtraReports.UI;
using DevExpress.XtraPrinting.Drawing;
namespace LegendSystems.API.ReportsFiles.Layouts.Legacy.SystemReports;
public partial class rpt_daily_turn_over_listing_new : XtraReport
{
    public rpt_daily_turn_over_listing_new() { InitializeComponent(); }
    // Compatibility with the existing Daily Turnover provider.
    public void Bind(DataTable data, string from, string to, string company, string month)
    {
        Bind(data, from, to, company, string.Empty, string.Empty, null);
        xrLabel12.Text = $"MONTH ({month})";
    }

    public void Bind(DataTable data, string from, string to, string company, string user, string branches, ImageSource? logo)
    {
        DataSource = data; DataMember = string.Empty;
        lblVersion.Text = "Version: " + GetType().Assembly.GetName().Version;
        xrLabel1.Text = $"Daily Turnover Report {from} to {to}";
        xrLabel12.Text = "MONTH (" + DateTime.ParseExact(from,"yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture).ToString("MMMM").ToUpperInvariant() + ")";
        xrLabel3.Text = company;
        xrPictureBox1.ExpressionBindings.Clear();
        GroupFooter1.Level = GroupHeader1.Level;
        tableCell1.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", "Concat('STORE: ', [store], ' - ', [store_name])"));
        xrTableCell8.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", "Concat('Total for Store: ', [store], ' - ', [store_name])"));
        GroupHeader2.RepeatEveryPage = true;
        if (logo != null) xrPictureBox1.ImageSource = logo;
        if (data.Rows.Count == 0) { GroupHeader1.Visible = false; GroupHeader2.Visible = false; GroupFooter1.Visible = false; ReportFooter.Visible = false; Detail.Visible = false; xrLabel1.Text += " — No transactions found"; }
    }
}
