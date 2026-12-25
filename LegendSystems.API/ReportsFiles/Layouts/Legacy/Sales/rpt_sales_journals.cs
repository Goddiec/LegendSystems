using System.Data;
using DevExpress.XtraPrinting.Drawing;
using DevExpress.XtraReports.UI;

namespace LegendSystems.API.ReportsFiles.Layouts.Legacy.Sales;

public partial class rpt_sales_journals : XtraReport
{
    public rpt_sales_journals()
    {
        InitializeComponent();
    }

    internal void BindJournal(DataTable rows, string company, string username, DateOnly from, DateOnly to,
        bool hideCost, ImageSource? logo)
    {
        DataSource = rows;
        DataMember = string.Empty;
        DisplayName = "Sales Journals";
        PrintOnEmptyDataSource = true;
        label1.Text = rows.Rows.Count == 0
            ? $"Sales Journal for period {from:yyyy-MM-dd} to {to:yyyy-MM-dd} (no data found)"
            : $"Sales Journal for period {from:yyyy-MM-dd} to {to:yyyy-MM-dd}";
        lblStoreName.Text = company;
        lblPreparedBy.Text = $"Prepared by: {username}";
        xrPictureBox1.ImageSource = logo;
        Bind(lblCustomer, "[customer]");
        Bind(lbl_item_code, "[item_code]");
        Bind(lbl_description, "[description]");
        Bind(lbl_qty, "[quantity]");
        Bind(lbl_unit_selling, "[CurrencySymbol] + FormatString('{0:N2}', [excl_price])");
        Bind(lbl_tax, "[CurrencySymbol] + FormatString('{0:N2}', [tax])");
        Bind(lbl_exclusive, "[CurrencySymbol] + FormatString('{0:N2}', [exclusive_total])");
        Bind(lbl_inclusive, "[CurrencySymbol] + FormatString('{0:N2}', [incl_line_total])");
        Bind(xrTableCell18, "'Total Stock Movement for Customer: ' + [customer_name]");
        if (hideCost)
        {
            foreach (var cell in new[] { lbl_unit_cost, xrTableCell17, xrTableCell21 })
            {
                cell.ExpressionBindings.Clear();
                cell.Text = string.Empty;
            }
        }
        else
        {
            Bind(lbl_unit_cost, "[CurrencySymbol] + FormatString('{0:N2}', [cost_price])");
        }

        static void Bind(XRControl control, string expression)
        {
            control.ExpressionBindings.Clear();
            control.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", expression));
        }
    }
}
