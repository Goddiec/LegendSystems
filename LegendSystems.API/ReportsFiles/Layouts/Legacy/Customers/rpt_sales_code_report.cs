using System.Data;
using DevExpress.XtraReports.UI;
using DevExpress.XtraPrinting.Drawing;
namespace LegendSystems.API.ReportsFiles.Layouts.Legacy.Customers;
public partial class rpt_sales_code_report : XtraReport
{
    public rpt_sales_code_report() { InitializeComponent(); }
    internal void Bind(DataTable data, string company, string user, string branches, ImageSource? logo)
    {
        DataSource = data; DataMember = null;
        label1.Text = "Sales Analysis Code Report";
        lblPreparedBy.Text = "Prepared by: " + user;
        lblStoreName.Text = "Company: " + company;
        lblBranches.Text = branches;
        lblVersion.Text = "Version: " + typeof(rpt_sales_code_report).Assembly.GetName().Version;
        xrPictureBox1.ImageSource = logo;
        xrTableCell1.ExpressionBindings.Clear();
        xrTableCell2.ExpressionBindings.Clear();
        xrTableCell1.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", "[Code]"));
        xrTableCell2.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", "[Description]"));
    }
}
