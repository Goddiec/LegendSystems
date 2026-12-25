using System.Data;
using DevExpress.XtraReports.UI;
using DevExpress.XtraPrinting.Drawing;
namespace LegendSystems.API.ReportsFiles.Layouts.Legacy.SystemReports;
public partial class stock_on_hand_supplier : XtraReport
{
    public stock_on_hand_supplier() { InitializeComponent(); }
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
        xrTableCell1.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", "Concat('Supplier: ', [supplier_code], ' - ', [supplier_name])"));
        xrTableCell8.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", "Concat('Total for Supplier: ', [supplier_code], ' - ', [supplier_name])"));
        if (data.Rows.Count == 0) { Detail.Visible = false; GroupHeader1.Visible = false; GroupHeader2.Visible = false; GroupHeader3.Visible = false; GroupFooter1.Visible = false; ReportFooter.Visible = false; label1.Text += " — No stock records found"; }
    }
}
