using System.Data;
using System.Globalization;
using System.Drawing;
using DevExpress.Utils;
using DevExpress.XtraPrinting.Drawing;
using DevExpress.XtraReports.UI;

namespace LegendSystems.API.ReportsFiles.Layouts.Legacy.Customers;

public partial class rpt_transtion_summary : XtraReport
{
    public rpt_transtion_summary() => InitializeComponent();

    private static void BindText(XRTableCell control, string expression)
    {
        control.ExpressionBindings.Clear();
        control.TextFormatString = "";
        control.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", expression));
    }

    private static string Money(string expression) =>
        "[CurrencySymbol] + FormatString('{0:N2}', " + expression + ")";

    private static void RemoveGp(XRTableRow row, XRTableCell amount, XRTableCell percent)
    {
        amount.ExpressionBindings.Clear();
        percent.ExpressionBindings.Clear();
        row.Cells.Remove(amount);
        row.Cells.Remove(percent);
    }

    internal void Bind(DataTable data, string from, string to, string company, string user,
        string branches, ImageSource? logo, bool showGp, string transactionType, bool canOpenDocuments)
    {
        DataSource = data;
        DataMember = "";
        DisplayName = "Transaction Summary Report";
        label1.Text = $"Transaction Summary Report from {from} to {to}";
        lblVersion.Text = "Version: " + typeof(rpt_transtion_summary).Assembly.GetName().Version;
        lblPreparedBy.Text = "Prepared by: " + user;
        lblStoreName.Text = "Company: " + company;
        lblBranches.Text = branches + (transactionType == "all" ? "" : " | " +
            (transactionType == "credit-notes" ? "Credit Notes" :
            transactionType == "invoices" ? "Invoices" : "Proformas"));
        xrPictureBox1.ImageSource = logo;

        BindText(tableCell1, "Concat('STORE: ', [store], ' - ', IsNull([storename], ''))");
        BindText(xrTableCell18, "Concat('Total for store: ', [store], ' - ', IsNull([storename], ''))");
        xrTableCell19.Text = "Grand Total";
        xrTableCell58.Text = "Debit Card";

        BindText(lbldocnumber, "[doc_number]");
        BindText(lbldate, "FormatString('{0:yyyy-MM-dd}', [sale_date])");
        BindText(lbltime, "[sale_time]");
        BindText(lbldoctype, "[doc_desc]");
        BindText(lbltotal, Money("[total_incl]"));
        BindText(lbltax, Money("[total_tax]"));
        BindText(lbl_discount, Money("[discount]"));
        BindText(lblcash, Money("[cash]"));
        BindText(lblcredtcard, Money("[credit_card]"));
        BindText(lbleft, Money("[debit_card]"));
        BindText(lblaccount, Money("[account]"));

        // Retain the original store and report summaries; normalize formatting.
        var fields = new[] { "total_incl", "total_tax", "discount", "cash", "credit_card", "debit_card", "account" };
        var groupCells = new[] { xrTableCell22, xrTableCell23, xrTableCell20, xrTableCell24,
            xrTableCell25, xrTableCell26, xrTableCell27 };
        var totalCells = new[] { xrTableCell36, xrTableCell37, xrTableCell35, xrTableCell38,
            xrTableCell39, xrTableCell40, xrTableCell41 };
        for (int i = 0; i < fields.Length; i++)
        {
            var expression = Money("sumSum([" + fields[i] + "])");
            BindText(groupCells[i], expression);
            BindText(totalCells[i], expression);
        }
        if (showGp)
        {
            BindText(lbl_gp, Money("[gp_amnt]"));
            BindText(lbl_gp_per, "FormatString('{0:N2}', [gp_per])");
            const string net = "(sumSum([total_incl])-sumSum([total_tax]))";
            const string gp = "(" + net + "-sumSum([total_cost]))";
            var percent = "FormatString('{0:N2}', Iif(" + net + "=0, 0, 100*" + gp +
                "/Iif(" + net + "=0, 1, " + net + ")))";
            BindText(xrTableCell28, Money(gp));
            BindText(xrTableCell42, Money(gp));
            BindText(xrTableCell29, percent);
            BindText(xrTableCell43, percent);
        }
        else
        {
            RemoveGp(xrTableRow5, xrTableCell60, xrTableCell61);
            RemoveGp(xrTableRow2, lbl_gp, lbl_gp_per);
            RemoveGp(xrTableRow3, xrTableCell28, xrTableCell29);
            RemoveGp(xrTableRow4, xrTableCell42, xrTableCell43);
        }

        // Use identical column weights so header, detail and both totals line up.
        for (var i = 0; i < xrTableRow5.Cells.Count; i++)
            xrTableRow2.Cells[i].Weight = xrTableRow5.Cells[i].Weight;
        foreach (var subtotal in new[] { xrTableRow3, xrTableRow4 })
        {
            subtotal.Cells[0].Weight = xrTableRow5.Cells[0].Weight + xrTableRow5.Cells[1].Weight +
                xrTableRow5.Cells[2].Weight + xrTableRow5.Cells[3].Weight;
            for (var i = 1; i < subtotal.Cells.Count; i++)
                subtotal.Cells[i].Weight = xrTableRow5.Cells[i + 3].Weight;
        }

        // Replace the WinForms PreviewClick (which mutated shared report tables)
        // with the existing read-only web document viewer for supported invoice/credit notes.
        lbldocnumber.BeforePrint += (_, _) =>
        {
            lbldocnumber.NavigateUrl = "";
            lbldocnumber.ForeColor = Color.Black;
            if (!canOpenDocuments) return;
            var document = Convert.ToString(GetCurrentColumnValue("doc_number")) ?? "";
            var store = Convert.ToString(GetCurrentColumnValue("store")) ?? "";
            if (!int.TryParse(Convert.ToString(GetCurrentColumnValue("doc_type")), out var docType) ||
                docType is not (1 or 2) || document.Length == 0 || store.Length == 0 ||
                GetCurrentColumnValue("sale_date") is not DateTime date) return;
            lbldocnumber.NavigateUrl = "#backoffice-invoice?doc=" + Uri.EscapeDataString(document) +
                "&type=" + docType + "&store=" + Uri.EscapeDataString(store) +
                "&date=" + date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            lbldocnumber.Target = "_self";
            lbldocnumber.ForeColor = Color.Blue;
        };

        GroupHeader1.RepeatEveryPage = true;
        xrLabel1.Visible = false;
        ReportFooter.HeightF = 17F;
        if (data.Rows.Count == 0)
        {
            PrintOnEmptyDataSource = true;
            Detail.Visible = false;
            GroupHeader1.Visible = false;
            GroupFooter1.Visible = false;
            PageHeader.Visible = false;
            ReportFooter.Visible = false;
            ReportHeader.Controls.Add(new XRLabel
            {
                Text = "No transactions found for the selected stores and dates.",
                LocationFloat = new PointFloat(0F, 110F),
                SizeF = new SizeF(850F, 25F)
            });
            ReportHeader.HeightF = 138F;
        }
    }
}
