using System.Data;
using DevExpress.XtraReports.UI;
using DevExpress.XtraPrinting.Drawing;
namespace LegendSystems.API.ReportsFiles.Layouts.Legacy.Customers;
public partial class rpt_customer_balance : XtraReport
{
    public rpt_customer_balance() { InitializeComponent(); }
    internal void Bind(DataTable data, string[] periods, string company, string username, string branches, ImageSource? logo)
    {
        DataSource = data; DataMember = null; ComponentStorage.Remove(sqlDataSource1);
        label1.Text = "Customer Balances Report";
        lblVersion.Text = "Version: " + typeof(rpt_customer_balance).Assembly.GetName().Version;
        lblPreparedBy.Text = "Prepared by: " + username;
        lblStoreName.Text = company; lblBranches.Text = branches;
        xrPictureBox1.ImageSource = logo;
        GroupHeader1.GroupFields.Clear();
        GroupHeader1.GroupFields.Add(new GroupField("Store"));
        GroupHeader1.GroupFields.Add(new GroupField("Code"));
        GroupFooter2.Level = GroupHeader1.Level;
        tableCell1.ExpressionBindings.Clear();
        tableCell1.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", "Concat('STORE: ', [Store], '   CUSTOMER: ', [Code], ' - ', [Description])"));
        void Money(XRLabel label, string field) {
            label.ExpressionBindings.Clear();
            label.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", "Concat([CurrencySymbol], FormatString('{0:N2}', [" + field + "]))"));
        }
        for (int i=1;i<=13;i++) {
            ((XRLabel)FindControl("lbl_p"+i,true)).Text = $"{i:00} - {periods[i-1]}";
            foreach(var pair in new[]{("txt_bl_","Balance"),("txt_bl_last_","LastBal"),("txt_sale_","SalesBal"),("txt_sale_last_","LastSalesBal")})
                Money((XRLabel)FindControl(pair.Item1+i,true),pair.Item2+$"{i:00}");
        }
        Money(txt_bl_total,"total_this_balance"); Money(txt_bl_last_total,"last_balance_total");
        Money(txt_sale_total,"sales_this_total"); Money(txt_sale_last_total,"last_sales_total");
    }
}
