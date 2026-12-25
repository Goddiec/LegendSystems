using System.Data;
using DevExpress.XtraReports.UI;
using DevExpress.XtraPrinting.Drawing;
namespace LegendSystems.API.ReportsFiles.Layouts.Legacy.GeneralLedger;
public partial class rpt_detailed_ledger_by_gl_report : XtraReport
{
    public rpt_detailed_ledger_by_gl_report() { InitializeComponent(); }
    internal void Bind(DataTable rows, string title, string company, string username, string branches, ImageSource? logo, decimal debit, decimal credit, decimal closing,bool showGrand)
    {
        DataSource = rows; DataMember = "";
        label1.Text = title; lblStoreName.Text = "Company: " + company; lblPreparedBy.Text = "Prepared by: " + username; lblBranches.Text = branches;
        lblVersion.Text = "Legend Systems"; if (logo != null) xrPictureBox1.ImageSource = logo;
        GroupHeader1.GroupFields.Clear(); GroupHeader2.GroupFields.Clear();
        GroupHeader1.GroupFields.Add(new GroupField("Store", XRColumnSortOrder.Ascending)); GroupHeader1.GroupFields.Add(new GroupField("Acc", XRColumnSortOrder.Ascending));
        GroupHeader2.GroupFields.Add(new GroupField("PeriodNumber", XRColumnSortOrder.Ascending));
        Detail.SortFields.Clear(); Detail.SortFields.Add(new GroupField("RowOrder", XRColumnSortOrder.Ascending));
        // The original subbands are printed only on their designated rows.
        subheader.BeforePrint += (_, e) => e.Cancel = !Convert.ToBoolean(GetCurrentColumnValue("FirstCustomer"));
        subheader2.BeforePrint += (_, e) => e.Cancel = !Convert.ToBoolean(GetCurrentColumnValue("FirstPeriod"));
        subdetail.BeforePrint += (_, e) => e.Cancel = !Convert.ToBoolean(GetCurrentColumnValue("HasTransaction"));
        subfooter.BeforePrint += (_, e) => e.Cancel = !Convert.ToBoolean(GetCurrentColumnValue("LastPeriod"));
        Detail.SubBands.Clear(); Detail.SubBands.AddRange(new SubBand[] {subheader, subheader2, subdetail, subfooter});
        Set(tableCell1, "[Store] + ' - ' + [Acc] + ' - ' + [CustomerName]");
        Set(lbl_date,"[Date]","{0:yyyy/MM/dd}"); Set(lbl_entry,"[EntryType]"); Set(lbl_ref,"[Reference]"); Set(lbl_contra,"[LinkAcc]"); Set(lbl_description,"[Description]");
        Set(lbl_debit,"[Debit]","{0:N2}"); Set(lbl_credit,"[Credit]","{0:N2}"); Set(lbl_cumulative,"[RunningBalance]","{0:N2}");
        Set(xrTableCell9,"[Period_Start]","Opening Balance as at: {0:yyyy/MM/dd}"); Set(xrTableCell12,"[OpeningBalance]","{0:N2}");
        Set(xrTableCell4,"[Period_End]","Closing Balance as at: {0:yyyy/MM/dd}"); Set(xrTableCell1,"[PeriodDebit]","{0:N2}"); Set(xrTableCell2,"[PeriodCredit]","{0:N2}"); Set(xrTableCell3,"[ClosingBalance]","{0:N2}");
        Fixed(xrTableCell8,"Grand Total"); Fixed(xrTableCell5,debit.ToString("N2")); Fixed(xrTableCell6,credit.ToString("N2")); Fixed(xrTableCell7,closing.ToString("N2")); xrTable3.Visible=showGrand;
    }
    private static void Set(XRTableCell cell,string expression,string format="") { cell.ExpressionBindings.Clear(); cell.Summary = new XRSummary(); cell.TextFormatString = format; cell.ExpressionBindings.Add(new ExpressionBinding("BeforePrint","Text",expression)); }
    private static void Fixed(XRTableCell cell,string text) { cell.ExpressionBindings.Clear(); cell.Summary = new XRSummary(); cell.TextFormatString = ""; cell.Text = text; }
}
