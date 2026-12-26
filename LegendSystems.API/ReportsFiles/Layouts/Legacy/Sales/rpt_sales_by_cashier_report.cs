using System.Data;
using DevExpress.XtraReports.UI;
using DevExpress.XtraPrinting.Drawing;

namespace LegendSystems.API.ReportsFiles.Layouts.Legacy.Sales;

public partial class rpt_sales_by_cashier_report : XtraReport
{
    public rpt_sales_by_cashier_report() { InitializeComponent(); }
    public void Bind(DataTable data, string title, string company, string username, ImageSource? logo)
    {
        DataSource = data;
        DataMember = null;
        ComponentStorage.Remove(sqlDataSource1);
        label1.Text = title;
        lblPreparedBy.Text = "Prepared by: " + username;
        lblStoreName.Text = "Company: " + company;
        lblVersion.Text = typeof(rpt_sales_by_cashier_report).Assembly.GetName().Version?.ToString();
        xrPictureBox1.ImageSource = logo;
        BindText(tableCell1, "Concat('CASHIER: ', [user_id], ' - ', [cashier_name])");
        BindText(tableCell3, "Concat('STORE: ', [store], ' - ', [store_name])");
        GroupFooter2.Level = GroupHeader1.Level;
        BindText(xrTableCell1, "[doc_number]");
        BindText(xrTableCell2, "[doc_desc]");
        BindText(xrTableCell3, "[sale_date]");
        BindText(xrTableCell12, "[sale_time]");
        BindText(xrTableCell13, "[CurrencySymbol] + FormatString('{0:N2}', [total_excl])");
        BindText(xrTableCell15, "[CurrencySymbol] + FormatString('{0:N2}', [total_incl])");
        BindText(xrTableCell14, "[CurrencySymbol] + FormatString('{0:N2}', [total_tax])");
        BindText(xrTableCell16, "[CurrencySymbol] + FormatString('{0:N2}', [discount])");
        xrTableCell3.TextFormatString = "{0:yyyy-MM-dd}";
    }
    private static void BindText(XRTableCell cell, string expression)
    {
        cell.ExpressionBindings.Clear();
        cell.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", expression));
    }
}
