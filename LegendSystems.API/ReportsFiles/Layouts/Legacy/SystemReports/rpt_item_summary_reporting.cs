using System.Data;
using DevExpress.XtraReports.UI;
using DevExpress.XtraPrinting.Drawing;
namespace LegendSystems.API.ReportsFiles.Layouts.Legacy.SystemReports;
public partial class rpt_item_summary_reporting : XtraReport
{
    public rpt_item_summary_reporting() { InitializeComponent(); }
    public void Bind(DataTable data, string company, string user, string branches, ImageSource? logo)
    {
        DataSource = data; DataMember = string.Empty;
        label1.Text = "Inventory Activity Summary";
        lblVersion.Text = "Version: " + GetType().Assembly.GetName().Version;
        lblPreparedBy.Text = "Prepared by: " + user;
        lblStoreName.Text = "Company: " + company;
        lblBranches.Text = branches;
        if (logo != null) xrPictureBox1.ImageSource = logo;
        tableCell1.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", "Concat('INVENTORY ITEM: ', [item_code], ' - ', [description_1])"));
        tableCell3.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", "Concat('STORE: ', [store_code], ' - ', [store_name])"));
        GroupHeader1.RepeatEveryPage = true;
        GroupHeader2.RepeatEveryPage = true;
        if (data.Rows.Count == 0) { Detail.Visible = false; GroupHeader1.Visible = false; GroupHeader2.Visible = false; GroupFooter2.Visible = false; ReportFooter.Visible = false; label1.Text += " — No inventory activity found"; }
    }
}
