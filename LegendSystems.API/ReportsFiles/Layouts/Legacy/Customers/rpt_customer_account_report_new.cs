using System.Data;
using DevExpress.XtraReports.UI;
using DevExpress.XtraPrinting.Drawing;
namespace LegendSystems.API.ReportsFiles.Layouts.Legacy.Customers;
public partial class rpt_customer_account_report_new : XtraReport
{
    public rpt_customer_account_report_new() { InitializeComponent(); }
    internal void Bind(DataTable data, string company, string user, string branches, ImageSource? logo)
    {
        DataSource = data; DataMember = null;
        label1.Text = "Customer Account Listing";
        lblPreparedBy.Text = "Prepared by: " + user;
        lblStoreName.Text = "Company: " + company;
        lblStoreName.Text += " | " + branches;
        lblVersion.Text = "Version: " + typeof(rpt_customer_account_report_new).Assembly.GetName().Version;
        xrPictureBox1.ImageSource = logo;
    }
}
