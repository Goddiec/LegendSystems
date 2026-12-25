using System.Data;
using DevExpress.XtraPrinting.Drawing;
using DevExpress.XtraReports.UI;

namespace LegendSystems.API.ReportsFiles.Layouts.Legacy.Sales;

public partial class sales_by_inventory_category : XtraReport
{
    public sales_by_inventory_category() => InitializeComponent();

    internal void Bind(DataTable data, string title, string company, string stores, string username,
        bool hideCost, ImageSource? logo)
    {
        DataSource = data;
        DataMember = string.Empty;
        PrintOnEmptyDataSource = true;
        DisplayName = "Sales by Item – Detailed Summary";
        label1.Text = data.Rows.Count == 0 ? title + " (no data found)" : title;
        lblStoreName.Text = $"Company: {company}";
        lblBranches.Text = $"Stores: {stores}";
        lblPreparedBy.Text = $"Prepared by: {username}";
        xrPictureBox1.ImageSource = logo;

        // The imported item footer is at level 0 while the item header groups at level 1.
        Bands.Remove(GroupFooter2);
        GroupFooter1.Level = GroupHeader1.Level;
        xrTableCell8.BeforePrint += (_, _) =>
        {
            var document = GetCurrentColumnValue("doc_number") as string;
            var store = GetCurrentColumnValue("store") as string;
            xrTableCell8.NavigateUrl = !string.IsNullOrEmpty(document) && !string.IsNullOrEmpty(store) &&
                GetCurrentColumnValue("sale_date") is DateTime date
                ? $"#backoffice-invoice?doc={Uri.EscapeDataString(document)}&type={GetCurrentColumnValue("doc_type")}&store={Uri.EscapeDataString(store)}&date={date:yyyy-MM-dd}"
                : string.Empty;
        };
        SalesByItemBindings.Text(xrTableCell12, "[CurrencySymbol] + FormatString('{0:N2}', [cost_price])");
        SalesByItemBindings.Text(xrTableCell13, "[CurrencySymbol] + FormatString('{0:N2}', [total_cost])");
        SalesByItemBindings.Text(xrTableCell17, "[CurrencySymbol] + FormatString('{0:N2}', [gp_amnt])");
        SalesByItemBindings.Text(xrTableCell18, "[gp_per]");
        SalesByItemBindings.Apply(this, hideCost);
    }
}

internal static class SalesByItemBindings
{
    internal static void Text(XRControl control, string expression)
    {
        control.ExpressionBindings.Clear();
        control.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", expression));
    }

    internal static void Apply(XtraReport report, bool hideCost)
    {
        foreach (var cell in report.AllControls<XRTableCell>())
        {
            var binding = cell.ExpressionBindings.FirstOrDefault(expression => expression.PropertyName == "Text");
            if (binding is null) continue;
            var expression = binding.Expression;
            if (hideCost && (expression.Contains("[cost_price]") || expression.Contains("[total_cost]") ||
                expression.Contains("[gp_amnt]") || expression.Contains("[gp_per]")))
            {
                cell.Summary = new XRSummary { Running = SummaryRunning.None };
                cell.TextFormatString = string.Empty;
                cell.Text = string.Empty;
                Text(cell, "''");
            }
            else if (expression.Contains('/') && expression.Contains("sumSum([ExclusiveTotal])"))
            {
                const string sales = "sumSum([ExclusiveTotal])";
                Text(cell, $"Iif({sales} == 0, 0, ({sales} - sumSum([total_cost])) / Iif({sales} == 0, 1, {sales}) * 100)");
            }
            else if (expression.Contains("FormatString", StringComparison.Ordinal))
            {
                // The expression already supplies the company currency and formats the value.
                cell.TextFormatString = string.Empty;
            }
        }
    }
}
