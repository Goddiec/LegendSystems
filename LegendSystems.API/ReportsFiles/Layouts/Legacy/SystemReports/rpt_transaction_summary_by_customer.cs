using System.Data;
using DevExpress.XtraReports.UI;
using DevExpress.XtraPrinting.Drawing;
namespace LegendSystems.API.ReportsFiles.Layouts.Legacy.SystemReports;
public partial class rpt_transaction_summary_by_customer : XtraReport
{
    public rpt_transaction_summary_by_customer() { InitializeComponent(); }
    public void Bind(DataTable data, string customer, string from, string to, string company, string user, string branches, ImageSource? logo, bool hideCosts)
    {
        DataSource = data; DataMember = string.Empty;
        label1.Text = $"Transaction Summary Report for {customer} from {from} to {to}";
        lblVersion.Text = "Version: " + GetType().Assembly.GetName().Version;
        lblPreparedBy.Text = "Prepared by: " + user;
        lblStoreName.Text = "Company: " + company;
        lblBranches.Text = branches;
        if (logo != null) xrPictureBox1.ImageSource = logo;
        tableCell1.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", "Concat('STORE: ', [store], ' - ', [storename])"));
        lbldocnumber.ExpressionBindings.Clear(); lbldocnumber.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", "[doc_number]"));
        lbldate.ExpressionBindings.Clear(); lbldate.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", "[sale_date]"));
        lbltime.ExpressionBindings.Clear(); lbltime.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", "[sale_time]"));
        lbldoctype.ExpressionBindings.Clear(); lbldoctype.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", "[doc_desc]"));
        lbltotal.ExpressionBindings.Clear(); lbltotal.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", "[total_incl]"));
        lbltax.ExpressionBindings.Clear(); lbltax.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", "[total_tax]"));
        lblcash.ExpressionBindings.Clear(); lblcash.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", "[cash]"));
        lblcredtcard.ExpressionBindings.Clear(); lblcredtcard.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", "[credit_card]"));
        lbleft.ExpressionBindings.Clear(); lbleft.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", "[debit_card]"));
        lbl_gp.ExpressionBindings.Clear(); lbl_gp.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", "[gp_amnt]"));
        lbl_gp_per.ExpressionBindings.Clear(); lbl_gp_per.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", "[gp_per]"));
        lblaccount.ExpressionBindings.Clear(); lblaccount.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", "[account]"));
        lbl_discount.ExpressionBindings.Clear(); lbl_discount.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", "[discount]"));
        if (hideCosts)
        {
            foreach (var cell in new[] { lbl_gp, lbl_gp_per, xrTableCell28, xrTableCell29, xrTableCell42, xrTableCell43, xrTableCell60, xrTableCell61 })
            { cell.ExpressionBindings.Clear(); cell.Text = string.Empty; }
        }
        if (data.Rows.Count == 0) { GroupHeader1.Visible = false; GroupFooter1.Visible = false; ReportFooter.Visible = false; Detail.Visible = false; label1.Text += " — No transactions found"; }
    }
}
