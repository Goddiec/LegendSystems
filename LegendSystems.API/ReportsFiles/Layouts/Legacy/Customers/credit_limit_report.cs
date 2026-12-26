using System.Data;
using DevExpress.XtraReports.UI;
using DevExpress.XtraPrinting.Drawing;
namespace LegendSystems.API.ReportsFiles.Layouts.Legacy.Customers;
public partial class credit_limit_report : XtraReport
{
    public credit_limit_report() { InitializeComponent(); }
    public void Bind(DataTable data, string company, string user, string branches, ImageSource? logo)
    {
        DataSource=data; DataMember=null;
        label1.Text="CUSTOMER CREDIT LIMIT REPORT";
        lblStoreName.Text="Company: "+company;
        lblPreparedBy.Text="Prepared by: "+user;
        lblVersion.Text="Version: "+typeof(credit_limit_report).Assembly.GetName().Version;
        lblBranches.Text=branches; xrPictureBox1.ImageSource=logo;
        GroupHeader1.Level=0; GroupHeader2.Level=1; GroupFooter1.Level=0;
        tableCell1.ExpressionBindings.Add(new ExpressionBinding("BeforePrint","Text","Concat('CATEGORY: ', [Category], ' - ', [cust_cat_description])"));
        tableCell3.ExpressionBindings.Add(new ExpressionBinding("BeforePrint","Text","Concat('STORE: ', [Store], ' - ', [store_name])"));
        // Do not combine balances from different branches into a potentially mixed-currency grand total.
        if (data.AsEnumerable().Select(r=>Convert.ToString(r["Store"])).Distinct().Skip(1).Any()) xrTable4.Visible=false;
    }
}
