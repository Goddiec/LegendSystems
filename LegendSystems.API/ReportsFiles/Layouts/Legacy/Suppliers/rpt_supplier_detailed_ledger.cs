using System.Data;
using DevExpress.XtraReports.UI;
using DevExpress.XtraPrinting.Drawing;
namespace LegendSystems.API.ReportsFiles.Layouts.Legacy.Suppliers;
public partial class rpt_supplier_detailed_ledger : XtraReport
{
    public rpt_supplier_detailed_ledger() { InitializeComponent(); }
    internal void Bind(DataTable rows, string title, string company, string username, string branches, ImageSource? logo, decimal debit, decimal credit, decimal closing)
    {
        DataSource = rows; DataMember = "";
        label1.Text = title; lblStoreName.Text = "Company: " + company; lblPreparedBy.Text = "Prepared by: " + username; lblBranches.Text = branches;
        lblVersion.Text = "Legend Systems"; if (logo != null) xrPictureBox1.ImageSource = logo;
        GroupHeader1.GroupFields.Clear(); GroupHeader2.GroupFields.Clear();
        GroupHeader1.GroupFields.Add(new GroupField("Store", XRColumnSortOrder.Ascending)); GroupHeader1.GroupFields.Add(new GroupField("Acc", XRColumnSortOrder.Ascending));
        GroupHeader2.GroupFields.Add(new GroupField("PeriodNumber", XRColumnSortOrder.Ascending));
        Detail.SortFields.Clear(); Detail.SortFields.Add(new GroupField("RowOrder", XRColumnSortOrder.Ascending));
        // The original subbands are printed only on their designated rows.
        subheader.BeforePrint += (_, e) => e.Cancel = !Convert.ToBoolean(GetCurrentColumnValue("FirstSupplier"));
        subheader2.BeforePrint += (_, e) => e.Cancel = !Convert.ToBoolean(GetCurrentColumnValue("FirstPeriod"));
        subdetail.BeforePrint += (_, e) => e.Cancel = !Convert.ToBoolean(GetCurrentColumnValue("HasTransaction"));
        subfooter.BeforePrint += (_, e) => e.Cancel = !Convert.ToBoolean(GetCurrentColumnValue("LastPeriod"));
        GroupHeader1.Level = 1; GroupHeader2.Level = 0;
        // Keep the legacy zero-height grouping bands from forcing page breaks.
        GroupHeader1.GroupUnion = GroupUnion.None; GroupHeader2.GroupUnion = GroupUnion.None;
        GroupHeader1.HeightF = 0; GroupHeader2.HeightF = 0; GroupFooter2.HeightF = 0;
        GroupHeader1.PageBreak = PageBreak.None; GroupHeader2.PageBreak = PageBreak.None; GroupFooter2.PageBreak = PageBreak.None;
        if (rows.AsEnumerable().Select(r => Convert.ToString(r["Store"])).Distinct().Count() == 1)
        {
            var footer = new ReportFooterBand { Dpi = Dpi, HeightF = 45F, KeepTogether = true, PageBreak = PageBreak.None };
            var total = new XRLabel { Dpi = Dpi, Text = $"Grand totals: Debit {debit:N2}   Credit {credit:N2}   Closing {closing:N2}", WidthF = PageWidth - Margins.Left - Margins.Right - 5F, HeightF = 40F, CanGrow = false, WordWrap = false, TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleRight };
            footer.Controls.Add(total); Bands.Add(footer);
        }
        Set(tableCell1, "[Store] + ' - ' + [Acc] + ' - ' + [SupplierName]");
        Set(lbl_date,"[Date]","{0:yyyy/MM/dd}"); Set(lbl_entry,"[EntryType]"); Set(lbl_reference,"[Reference]"); Set(lbl_contra,"[LinkAcc]"); Set(lbl_description,"[Description]");
        Set(lbl_debit,"[Debit]","{0:N2}"); Set(lbl_credit,"[Credit]","{0:N2}"); Set(lbl_cumulative,"[RunningBalance]","{0:N2}");
        Set(xrTableCell5,"[Period_Start]","Opening Balance as at: {0:yyyy/MM/dd}"); Set(xrTableCell8,"[OpeningBalance]","{0:N2}");
        Set(xrTableCell4,"[Period_End]","Closing Balance as at: {0:yyyy/MM/dd}"); Set(xrTableCell1,"[PeriodDebit]","{0:N2}"); Set(xrTableCell2,"[PeriodCredit]","{0:N2}"); Set(xrTableCell3,"[ClosingBalance]","{0:N2}");
    }
    private static void Set(XRTableCell cell,string expression,string format="") { cell.ExpressionBindings.Clear(); cell.Summary = new XRSummary(); cell.TextFormatString = format; cell.ExpressionBindings.Add(new ExpressionBinding("BeforePrint","Text",expression)); }
    private static void Fixed(XRTableCell cell,string text) { cell.ExpressionBindings.Clear(); cell.Summary = new XRSummary(); cell.TextFormatString = ""; cell.Text = text; }
}
