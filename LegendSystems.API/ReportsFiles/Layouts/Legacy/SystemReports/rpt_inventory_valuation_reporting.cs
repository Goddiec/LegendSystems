using System.Data;
using DevExpress.XtraReports.UI;
using DevExpress.XtraPrinting.Drawing;
namespace LegendSystems.API.ReportsFiles.Layouts.Legacy.SystemReports;
public partial class rpt_inventory_valuation_reporting : XtraReport
{
    public rpt_inventory_valuation_reporting() { InitializeComponent(); }
    public void Bind(DataTable data, string company, string user, string branches, ImageSource? logo, int period, bool useLastCost)
    {
        DataSource = data; DataMember = string.Empty;
        label1.Text = "Inventory Valuation — Period " + period.ToString("00") + (useLastCost ? " — Period 13 Cost" : " — Period Cost");
        lblVersion.Text = "Version: " + GetType().Assembly.GetName().Version;
        lblPreparedBy.Text = "Prepared by: " + user;
        lblStoreName.Text = "Company: " + company;
        lblBranches.Text = branches;
        if (logo != null) xrPictureBox1.ImageSource = logo;
        tableCell3.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", "Concat('Store: ', [store_code], ' - ', [storename])"));
        tableCell1.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", "Concat('Category: ', [category_main], ' - ', [category_name])"));
        lbl_item_code.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", "[item_code]"));
        lbl_description.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", "[description_1]"));
        lbl_group.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", "[group_num]"));
        lbl_unit.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", "[unit_size]"));
        lbl_on_hand.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", "[qty]"));
        lbl_cost.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", "[CurrencySymbol] + FormatString('{0:N2}', [cost])"));
        lbl_value.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", "[CurrencySymbol] + FormatString('{0:N2}', [total_cost])"));
        if (data.Rows.Count == 0) { Detail.Visible = false; GroupHeader1.Visible = false; GroupHeader2.Visible = false; GroupHeader3.Visible = false; GroupFooter1.Visible = false; ReportFooter.Visible = false; label1.Text += " — No valuation records found"; }
    }
}
