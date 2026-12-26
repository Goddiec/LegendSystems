using System.Data;
using DevExpress.XtraReports.UI;
using DevExpress.XtraPrinting.Drawing;
namespace LegendSystems.API.ReportsFiles.Layouts.Legacy.Customers;
public partial class customer_by_category_reporting : XtraReport
{
    public customer_by_category_reporting() { InitializeComponent(); }
    internal void Bind(DataTable data, string company, string user, string branches, ImageSource? logo)
    {
        DataSource = data; DataMember = null;
        label1.Text = "Customer Account Listing by Category";
        xrPictureBox2.ImageSource = logo;
        tableCell1.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", "Concat('CATEGORY: ', [Category], ' - ', [cat_name])"));
        tableCell3.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", "Concat('STORE: ', [Store], ' - ', [store_name])"));
        GroupFooter1.Level = GroupHeader1.Level;
    }
}
