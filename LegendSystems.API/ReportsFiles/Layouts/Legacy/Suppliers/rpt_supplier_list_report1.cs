using System.Data;
using DevExpress.XtraReports.UI;
using DevExpress.XtraPrinting.Drawing;

namespace LegendSystems.API.ReportsFiles.Layouts.Legacy.Suppliers;

public partial class rpt_supplier_list_report1 : XtraReport
{
    public rpt_supplier_list_report1() => InitializeComponent();

    internal void Bind(DataTable data, string company, string user, string branches, ImageSource? logo)
    {
        DataSource = data;
        DataMember = null;
        label1.Text = "Supplier Accounts Listing Report";
        lblStoreName.Text = "Company: " + company;
        lblPreparedBy.Text = "Prepared by: " + user;
        lblBranches.Text = branches;
        lblVersion.Text = "Version: " + typeof(rpt_supplier_list_report1).Assembly.GetName().Version;
        xrPictureBox1.ImageSource = logo;
        GroupHeader1.GroupFields.Clear();
        GroupHeader1.GroupFields.Add(new GroupField("Store"));
        GroupHeader1.GroupFields.Add(new GroupField("Code"));
        GroupFooter1.Level = GroupHeader1.Level;
        tableCell1.ExpressionBindings.Clear();
        tableCell1.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text",
            "Concat('SUPPLIER: ', [Code], ' - ', [Description], '   |   Store: ', [Store])"));
        // The end marker in the original footer can force a nearly empty last page.
        ReportFooter.Visible = false;
        if (data.Rows.Count == 0)
        {
            ReportHeader.Controls.Add(new XRLabel
            {
                Text = "No suppliers found for the selected filters.",
                LocationFloat = new DevExpress.Utils.PointFloat(0, ReportHeader.HeightF),
                SizeF = new System.Drawing.SizeF(750, 24)
            });
            ReportHeader.HeightF += 24;
            PrintOnEmptyDataSource = true;
        }
    }
}
