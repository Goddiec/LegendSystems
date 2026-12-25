using System.Data;
using DevExpress.XtraPrinting.Drawing;
using DevExpress.XtraReports.UI;

namespace LegendSystems.API.ReportsFiles.Layouts.Legacy.Inventory;

public partial class rpt_item_cate_reporting : XtraReport
{
    public rpt_item_cate_reporting()
    {
        InitializeComponent();
    }

    public void Bind(DataTable data, string company, string user, ImageSource? logo)
    {
        DataSource = data;
        DataMember = string.Empty;
        DisplayName = "Inventory Category Listing";
        label1.Text = DisplayName;
        lblVersion.Text = "Version: " + GetType().Assembly.GetName().Version;
        lblPreparedBy.Text = "Prepared by: " + user;
        lblStoreName.Text = "Company: " + company;
        // Categories are company-wide master data; no stale store range.
        lblBranches.Text = string.Empty;
        if (logo != null) xrPictureBox1.ImageSource = logo;
        xrTableCell3.ExpressionBindings.Clear();
        xrTableCell4.ExpressionBindings.Clear();
        xrTableCell3.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", "[Code]"));
        xrTableCell4.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", "[Description]"));
        if (data.Rows.Count == 0)
        {
            Detail.Visible = false;
            GroupHeader1.Visible = false;
            label1.Text = "Inventory Category Listing — No categories found";
        }
    }
}
