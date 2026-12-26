using System.Data;
using DevExpress.XtraReports.UI;
using DevExpress.XtraPrinting.Drawing;
namespace LegendSystems.API.ReportsFiles.Layouts.Legacy.SystemReports;
public partial class reorder_report : XtraReport
{
    public reorder_report() { InitializeComponent(); }
    public void Bind(DataTable data, string company, string user, string branches, ImageSource? logo)
    {
        DataSource = data; DataMember = string.Empty;
        label1.Text = "Reorder Report";
        lblVersion.Text = "Version: " + GetType().Assembly.GetName().Version;
        lblPreparedBy.Text = "Prepared by: " + user;
        lblStoreName.Text = "Company: " + company;
        lblBranches.Text = branches;
        if (logo != null) xrPictureBox1.ImageSource = logo;
        tableCell1.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", "Concat('CATEGORY: ', [category_main], ' - ', [cat_desc])"));
        tableCell3.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", "Concat('STORE: ', [store_code], ' - ', [store_name])"));
        GroupHeader1.RepeatEveryPage = true;
        GroupHeader2.RepeatEveryPage = true;
        GroupHeader3.RepeatEveryPage = true;
        if (data.Rows.Count == 0) { Detail.Visible = false; GroupHeader1.Visible = false; GroupHeader2.Visible = false; GroupHeader3.Visible = false; GroupFooter1.Visible = false; label1.Text += " — No reorder items found"; }
    }
}
