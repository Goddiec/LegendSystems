using System.Data;
using DevExpress.XtraReports.UI;
using DevExpress.XtraPrinting.Drawing;
using DevExpress.Utils;
namespace LegendSystems.API.ReportsFiles.Layouts.Legacy.SystemReports;
public partial class DayEndReportTill : XtraReport
{
    public DayEndReportTill() => InitializeComponent();
    private static void Set(XRControl c, string expression) { c.ExpressionBindings.Clear(); c.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", expression)); }
    internal void Bind(DataTable data, string from, string to, string company, string user, string branches, ImageSource? logo)
    {
        DataSource = data; DataMember = string.Empty;
        DisplayName = "Day End Report - Till Breakdown";
        label1.Text = $"Day End Report from {from} to {to}";
        lblStoreName.Text = "Company: " + company;
        lblPreparedBy.Text = "Prepared by: " + user;
        lblBranches.Text = branches;
        lblVersion.Text = "Version: " + typeof(DayEndReportTill).Assembly.GetName().Version;
        xrPictureBox1.ImageSource = logo;
        Set(lbl_cash, "[cash]");
        Set(lbl_credit_card, "[credit_card]");
        Set(lbl_eft, "[eft]");
        Set(lbl_cheque, "[cheque]");
        Set(lbl_voucher, "[voucher]");
        Set(lbl_snap_scan, "[snap_scan]");
        Set(lbl_zapper, "[zapper]");
        Set(lbl_etra, "[extra]");
        Set(lbl_offline_card, "[offline_card]");
        Set(lbl_fnb, "[fnb_qr]");
        Set(lbl_account, "[account]");
        Set(lbl_total, "[total_incl]");
        Set(lbl_payout, "[payouts]");
        Set(lbl_credit_note, "[credit_notes]");
        Set(lbl_receipts, "[receipts]");
        Set(lbl_total_trn, "[num]");
        Set(xrTableCell1, "Concat('Till No. ', [till_num])");
        Set(xrLabel21, "Concat('Store: ', [store])");
        if (data.Rows.Count == 0) { PrintOnEmptyDataSource = true; GroupHeader1.Visible = GroupHeader2.Visible = false; Detail.Visible = false; ReportHeader.HeightF += 28; ReportHeader.Controls.Add(new XRLabel { Text = "No transactions found for selected dates and stores.", LocationFloat = new PointFloat(0, ReportHeader.HeightF - 25), SizeF = new System.Drawing.SizeF(760,25) }); }
    }
}
