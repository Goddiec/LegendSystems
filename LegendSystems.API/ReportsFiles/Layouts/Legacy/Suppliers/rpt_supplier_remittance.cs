using System.Data;
using System.Drawing;
using DevExpress.Utils;
using DevExpress.XtraPrinting;
using DevExpress.XtraPrinting.Drawing;
using DevExpress.XtraReports.UI;

namespace LegendSystems.API.ReportsFiles.Layouts.Legacy.Suppliers;

// Code-defined A4 report: no legacy designer database connection or duplicate partial.
public sealed class rpt_supplier_remittance : XtraReport
{
    private const float PrintableWidth = 767F;
    private static readonly Color Ink = Color.FromArgb(23, 47, 85);
    private static readonly Color Rule = Color.FromArgb(203, 216, 231);
    private static readonly Color HeaderFill = Color.FromArgb(239, 243, 249);
    private static readonly float[] Columns = { 84, 150, 102, 91, 112, 114, 114 };
    private static readonly string[] Captions = { "Invoice date", "Invoice / reference", "Linked document", "Status",
        "Invoice amount", "Allocated to date", "Outstanding" };
    private static readonly string[] Fields = { "InvoiceDate", "DocumentNumber", "LinkedDocument", "SettlementStatus",
        "InvoiceAmount", "AllocatedAmount", "Outstanding" };
    private const string AmountFormat = "{0:#,##0.00#;(#,##0.00#);0.00}";

    public rpt_supplier_remittance(DataTable data, string company, string user, DateTime from,
        DateTime to, string range, bool excludeZero, ImageSource? logo)
    {
        DisplayName = "Supplier Remittance";
        DataSource = data;
        DataMember = string.Empty;
        PaperKind = System.Drawing.Printing.PaperKind.A4;
        Margins = new System.Drawing.Printing.Margins(30,30,28,28);
        Font = new Font("Arial", 9F);
        PrintOnEmptyDataSource = true;
        var top = new TopMarginBand { HeightF = 28 };
        var bottom = new BottomMarginBand { HeightF = 28 };
        var footer = new PageFooterBand { HeightF = 26F };
        var page = new XRPageInfo
        {
            LocationFloat = new PointFloat(560, 3), SizeF = new SizeF(207, 20),
            PageInfo = PageInfo.NumberOfTotal, TextFormatString = "Page {0} of {1}",
            TextAlignment = TextAlignment.MiddleRight, Font = new Font("Arial", 8F)
        };
        footer.Controls.Add(page);
        footer.Controls.Add(Label(0, 3, 550, 20, "Version: " + typeof(rpt_supplier_remittance).Assembly.GetName().Version, 8));
        Bands.AddRange(new Band[] { top, bottom, footer });
        string selected = range == "paid" ? "Paid / settled invoices" : range == "unpaid" ? "Unpaid / part-paid invoices" : "All invoice statuses";
        if (excludeZero) selected += " | Exclude zero balances";

        void CompanyHeader(Band band)
        {
            band.Controls.Add(Label(0, 0, 585, 27, company, 16, true));
            band.Controls.Add(Label(0, 30, 585, 27, "SUPPLIER REMITTANCE", 14, true));
            band.Controls.Add(Label(0, 58, 585, 18, "Invoice settlement summary", 10));
            band.Controls.Add(Label(0, 78, 585, 19, $"Invoice period: {from:yyyy-MM-dd} to {to:yyyy-MM-dd}", 10));
            band.Controls.Add(Label(0, 98, 585, 18, "Prepared by: " + user, 9));
            band.Controls.Add(Label(0, 117, PrintableWidth, 20, selected, 9));
            if (logo != null)
                band.Controls.Add(new XRPictureBox { LocationFloat = new PointFloat(600, 2),
                    SizeF = new SizeF(167, 85), ImageSource = logo, Sizing = ImageSizeMode.ZoomImage });
        }

        if (data.Rows.Count == 0)
        {
            var empty = new ReportHeaderBand { HeightF = 175 };
            CompanyHeader(empty);
            empty.Controls.Add(Label(0,140,PrintableWidth,28,"No supplier invoices found for the selected criteria.",10,true));
            Bands.Add(empty);
            Bands.Add(new DetailBand { HeightF = 0, Visible = false });
            return;
        }

        // One supplier & branch per section; repeat identification and headings on continuation pages.
        var group = new GroupHeaderBand
        {
            HeightF = 252, RepeatEveryPage = true, GroupUnion = GroupUnion.WithFirstDetail,
            PageBreak = PageBreak.BeforeBandExceptFirstEntry
        };
        group.GroupFields.Add(new GroupField("Store", XRColumnSortOrder.Ascending));
        group.GroupFields.Add(new GroupField("SupplierCode", XRColumnSortOrder.Ascending));
        CompanyHeader(group);
        var account = Label(0, 141, PrintableWidth, 24, "", 11, true);
        account.BackColor = HeaderFill;
        Bind(account, "Concat('Supplier: ',[SupplierCode],' - ',[SupplierName])");
        group.Controls.Add(account);
        var branch = Label(0, 168, PrintableWidth, 19, "", 9);
        Bind(branch, "Concat('Branch: ',[Store],' - ',[StoreName],'    Currency: ',[Currency])");
        group.Controls.Add(branch);
        var address = Label(0,189,PrintableWidth,21,"",9);
        Bind(address, "Trim(Concat([Address1], ' ', [Address2], ' ', [Address3]))");
        group.Controls.Add(address);
        group.Controls.Add(Label(0,211,PrintableWidth,18,"Settlement values are cumulative as currently recorded, not payments made in the period.",8));
        group.Controls.Add(Table(229, true));
        Bands.Add(group);

        var detail = new DetailBand { HeightF = 24 };
        detail.Controls.Add(Table(0, false));
        Bands.Add(detail);

        var subtotal = new GroupFooterBand { HeightF = 54, Level = 0, GroupUnion = GroupFooterUnion.WithLastDetail };
        subtotal.Controls.Add(Label(0,0,427,26,"Supplier totals (selected invoices)",10,true));
        float x = 427;
        for (int i = 4; i < Fields.Length; i++)
        {
            var value = Label(x, 0, Columns[i], 26, "", 10, true);
            value.Borders = BorderSide.Top | BorderSide.Bottom;
            value.BorderColor = Rule;
            value.TextAlignment = TextAlignment.MiddleRight;
            value.TextFormatString = AmountFormat;
            value.Summary = new XRSummary { Running = SummaryRunning.Group };
            Bind(value, "sumSum([" + Fields[i] + "])");
            subtotal.Controls.Add(value);
            x += Columns[i];
        }
        subtotal.Controls.Add(Label(0, 28, PrintableWidth, 19,
            "Linked document is the stored reference where available; settled does not establish that a payment occurred.", 8));
        Bands.Add(subtotal);
    }

    private static XRLabel Label(float x,float y,float w,float h,string text,float size,bool bold=false) =>
        new XRLabel { LocationFloat = new PointFloat(x,y), SizeF = new SizeF(w,h), Text = text,
            Font = new Font("Arial",size,bold?FontStyle.Bold:FontStyle.Regular), ForeColor = Ink,
            Padding = new PaddingInfo(3,3,0,0), TextAlignment = TextAlignment.MiddleLeft, CanGrow = false };

    private static void Bind(XRControl control,string expression) =>
        control.ExpressionBindings.Add(new ExpressionBinding("BeforePrint","Text",expression));

    private static XRTable Table(float y, bool heading)
    {
        var table = new XRTable { LocationFloat = new PointFloat(0,y), SizeF = new SizeF(PrintableWidth,23),
            Font = new Font("Arial",8.25F, heading?FontStyle.Bold:FontStyle.Regular),
            ForeColor = Ink, Borders = BorderSide.Bottom, BorderColor = Rule };
        table.BeginInit();
        var row = new XRTableRow();
        for(int i=0;i<Columns.Length;i++)
        {
            var cell = new XRTableCell { Weight=Columns[i], Padding=new PaddingInfo(3,3,0,0),
                TextAlignment = i>=4 ? TextAlignment.MiddleRight : TextAlignment.MiddleLeft,
                CanGrow = !heading, Multiline = !heading };
            if(heading) {cell.Text=Captions[i];cell.BackColor=HeaderFill;}
            else {
                Bind(cell, i == 1 ? "Concat([DocumentNumber], Iif([SupplierReference]='', '', Concat(' / ',[SupplierReference])))" : "["+Fields[i]+"]");
                if(i==0)cell.TextFormatString="{0:yyyy-MM-dd}";
                if(i>=4)cell.TextFormatString=AmountFormat;
            }
            row.Cells.Add(cell);
        }
        table.Rows.Add(row);
        table.EndInit();
        return table;
    }
}
