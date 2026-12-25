using System.Data;
using DevExpress.XtraReports.UI;
using DevExpress.XtraPrinting.Drawing;
namespace LegendSystems.API.ReportsFiles.Layouts.Legacy.SystemReports;
public partial class rpt_stock_on_hand_reporting_new : XtraReport
{
    public rpt_stock_on_hand_reporting_new() { InitializeComponent(); }
    public void Bind(DataTable data, string company, string user, string branches, ImageSource? logo)
    {
        DataSource = data; DataMember = string.Empty;
        label1.Text = "Stock On Hand Report As At " + DateTime.Now.ToString("yyyy-MM-dd");
        lblVersion.Text = "Version: " + GetType().Assembly.GetName().Version;
        lblPreparedBy.Text = "Prepared by: " + user;
        lblStoreName.Text = "Company: " + company;
        lblBranches.Text = branches;
        if (logo != null) xrPictureBox1.ImageSource = logo;
        tableCell3.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", "Concat('Store: ', [store_code], ' - ', [store_name])"));
        tableCell1.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", "Concat('Category: ', [category_main], ' - ', [category_name])"));
        if (data.Rows.Count == 0) { Detail.Visible = false; GroupHeader1.Visible = false; GroupHeader2.Visible = false; GroupHeader3.Visible = false; GroupFooter1.Visible = false; ReportFooter.Visible = false; label1.Text += " — No stock records found"; }
    }
}
