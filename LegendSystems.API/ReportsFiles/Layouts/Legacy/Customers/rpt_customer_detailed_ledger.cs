using System.Data;
using DevExpress.XtraReports.UI;
using DevExpress.XtraPrinting.Drawing;
namespace LegendSystems.API.ReportsFiles.Layouts.Legacy.Customers;
public partial class rpt_customer_detailed_ledger : XtraReport
{
    public rpt_customer_detailed_ledger() { InitializeComponent(); }
    internal void Bind(DataTable rows, string title, string company, string username, string branches, ImageSource? logo, decimal debit, decimal credit, decimal closing)
    {
        DataSource = rows; DataMember = "";
        label1.Text = title; lblStoreName.Text = "Company: " + company; lblPreparedBy.Text = "Prepared by: " + username; lblBranches.Text = branches;
        lblVersion.Text = "Legend Systems"; if (logo != null) xrPictureBox1.ImageSource = logo;
        GroupHeader1.GroupFields.Clear(); GroupHeader2.GroupFields.Clear();
        GroupHeader1.GroupFields.Add(new GroupField("Store")); GroupHeader1.GroupFields.Add(new GroupField("Acc"));
        GroupHeader2.GroupFields.Add(new GroupField("PeriodNumber"));
        Detail.SortFields.Clear(); Detail.SortFields.Add(new GroupField("RowOrder"));
        // The original subbands are printed only on their designated rows.
        subheader.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Visible", "[FirstCustomer]"));
        subheader2.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Visible", "[FirstPeriod]"));
        subdetail.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Visible", "[HasTransaction]"));
        subfooter.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Visible", "[LastPeriod]"));
        Detail.SubBands.Clear(); Detail.SubBands.AddRange(new SubBand[] {subheader, subheader2, subdetail, subfooter});
        Set(lblCustomer, "[Store] + ' - ' + [Acc] + ' - ' + [CustomerName]");
        Set(lbl_date,"[Date]","{0:yyyy/MM/dd}"); Set(lbl_entry_type,"[EntryType]"); Set(lbl_ref,"[Reference]"); Set(lbl_contra,"[LinkAcc]"); Set(lbl_description,"[Description]");
        Set(lbl_debit,"[Debit]","{0:N2}"); Set(lbl_credit,"[Credit]","{0:N2}"); Set(lbl_cumulative,"[RunningBalance]","{0:N2}");
        Set(xrTableCell8,"[Period_Start]","Opening Balance as at: {0:yyyy/MM/dd}"); Set(xrTableCell11,"[OpeningBalance]","{0:N2}");
        Set(xrLabel9,"[Period_End]","Closing Balance as at: {0:yyyy/MM/dd}"); Set(lblDebitTotal,"[PeriodDebit]","{0:N2}"); Set(lblCreditTotal,"[PeriodCredit]","{0:N2}"); Set(xrTableCell3,"[ClosingBalance]","{0:N2}");
        Fixed(xrTableCell7,"Grand Total"); Fixed(xrTableCell4,debit.ToString("N2")); Fixed(xrTableCell5,credit.ToString("N2")); Fixed(xrTableCell6,closing.ToString("N2"));
    }
    private static void Set(XRLabel cell,string expression,string format="") { cell.ExpressionBindings.Clear(); cell.Summary = new XRSummary(); cell.TextFormatString = format; cell.ExpressionBindings.Add(new ExpressionBinding("BeforePrint","Text",expression)); }
    private static void Fixed(XRLabel cell,string text) { cell.ExpressionBindings.Clear(); cell.Summary = new XRSummary(); cell.TextFormatString = ""; cell.Text = text; }
}
