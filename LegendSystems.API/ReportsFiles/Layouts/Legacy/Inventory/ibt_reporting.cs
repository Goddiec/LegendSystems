using System.Data;
using DevExpress.XtraPrinting.Drawing;
using DevExpress.XtraReports.UI;

namespace LegendSystems.API.ReportsFiles.Layouts.Legacy.Inventory;

public partial class ibt_reporting : XtraReport
{
    public ibt_reporting()
    {
        InitializeComponent();
    }

    public void Bind(DataTable data, string dateFrom, string dateTo,
        string sourceBranch, string destinationBranch, ImageSource? logo)
    {
        DataSource = data;
        DataMember = string.Empty;
        DisplayName = "Inventory IBT Report";
        label1.Text = $"INVENTORY IBT REPORT ({dateFrom} TO {dateTo})";
        xrLabel4.Text = "Source Branch: " + sourceBranch.ToUpperInvariant();
        xrLabel5.Text = "Destination Branch: " + destinationBranch.ToUpperInvariant();
        if (logo != null) xrPictureBox1.ImageSource = logo;

        SetField(xrTableCell3, "[ItemCode]");
        SetField(xrTableCell11, "[Description]");
        SetField(xrTableCell7, "[UnitSize]");
        SetField(xrTableCell12, "[Qty]");
        xrTableCell12.TextFormatString = "{0:N2}";
        SetField(xrTableCell13, "[Date]");
        xrTableCell13.TextFormatString = "{0:yyyy/MM/dd}";
        SetField(xrTableCell10, "[NetMass]");

        if (data.Rows.Count == 0)
        {
            label1.Text = "INVENTORY IBT REPORT — NO DATA FOUND";
            Detail.Visible = false;
            GroupHeader2.Visible = false;
            xrLabel3.Text = "No IBT data found for the selected branches and dates.";
        }
    }

    private static void SetField(XRTableCell cell, string expression)
    {
        cell.ExpressionBindings.Clear();
        cell.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", expression));
    }
}
