using System.Data;
using DevExpress.XtraPrinting.Drawing;
using DevExpress.XtraReports.UI;

namespace LegendSystems.API.ReportsFiles.Layouts.Legacy.Sales;

public partial class rpt_sales_by_items_report : XtraReport
{
    public rpt_sales_by_items_report() => InitializeComponent();

    internal void Bind(DataTable data, string title, string company, string stores, string username,
        bool hideCost, bool groupByStore, ImageSource? logo)
    {
        DataSource = data;
        DataMember = string.Empty;
        PrintOnEmptyDataSource = true;
        DisplayName = "Sales by Item";
        label1.Text = data.Rows.Count == 0 ? title + " (no data found)" : title;
        lblStoreName.Text = $"Company: {company}   |   Stores: {stores}";
        lblPreparedBy.Text = $"Prepared by: {username}";
        xrPictureBox1.ImageSource = logo;

        SalesByItemBindings.Text(lbl_item_code, "[item_code]");
        SalesByItemBindings.Text(lbl_description, "[Description]");
        SalesByItemBindings.Text(lbl_qty, "[Quantity]");
        SalesByItemBindings.Text(lbl_exclusive, "[CurrencySymbol] + FormatString('{0:N2}', [ExclusiveTotal])");
        SalesByItemBindings.Text(lbl_inclusive, "[CurrencySymbol] + FormatString('{0:N2}', [total_cost])");
        SalesByItemBindings.Text(lbl_gp, "[CurrencySymbol] + FormatString('{0:N2}', [gp_amnt])");
        SalesByItemBindings.Text(lbl_gp_per, "[gp_per]");
        if (groupByStore)
        {
            GroupHeader1.Visible = false;
            GroupHeader1.GroupFields.Clear();
            GroupFooter2.Level = GroupHeader2.Level;
        }
        SalesByItemBindings.Text(xrTableCell12, groupByStore ? "'Total for Store: ' + [StoreDesc]" : "'Total for Category: ' + [category]");
        SalesByItemBindings.Apply(this, hideCost);
    }
}
