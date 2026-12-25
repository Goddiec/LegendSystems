using System;
using System.Data;
using System.Drawing;
using DevExpress.XtraReports.UI;

namespace LegendSystems.API.Reports.InvoiceReports
{
    /// <summary>
    /// Shared design for invoices, credit notes, quotations and sales orders.
    /// Use this layout from every report workflow that needs to display a sales document.
    /// </summary>
    public static class InvoiceReportLayout
    {
        public static XtraReport Create(DataTable data, int docType)
        {
            string documentType = docType switch
            {
                1 => "TAX INVOICE",
                2 => "CREDIT NOTE",
                3 => "QUOTATION",
                4 => "SALES ORDER",
                _ => "CUSTOMER DOCUMENT"
            };

            // A4 portrait printable width with 35-unit left/right margins.
            const float reportWidth = 757f;
            const float left = 0f;
            var navy = Color.FromArgb(30, 43, 58);
            var green = Color.FromArgb(0, 190, 130);
            var grey = Color.FromArgb(95, 101, 108);
            var lightGrey = Color.FromArgb(242, 245, 247);
            var line = Color.FromArgb(55, 55, 55);

            var report = new XtraReport
            {
                PaperKind = System.Drawing.Printing.PaperKind.A4,
                Landscape = false,
                Margins = new System.Drawing.Printing.Margins(35, 35, 25, 25),
                DataSource = data,
                DisplayName = documentType,
                Font = new Font("Arial", 8f)
            };

            var documentHeader = new GroupHeaderBand
            {
                HeightF = 419f,
                RepeatEveryPage = false,
                PageBreak = PageBreak.BeforeBandExceptFirstEntry,
                KeepTogether = true
            };
            var detail = new DetailBand { HeightF = 19f, KeepTogether = true };
            var documentFooter = new GroupFooterBand
            {
                HeightF = 145f,
                KeepTogether = true,
                PrintAtBottom = true
            };
            var pageFooter = new PageFooterBand { HeightF = 24f };
            report.Bands.AddRange(new Band[] { documentHeader, detail, documentFooter, pageFooter });
            documentHeader.GroupFields.Add(new GroupField("DocumentNumber"));

            XRLabel AddLabel(Band band, string text, string? field,
                float x, float y, float w, float h,
                float size = 7.5f, bool bold = false,
                DevExpress.XtraPrinting.TextAlignment align = DevExpress.XtraPrinting.TextAlignment.MiddleLeft,
                Color? fore = null, Color? back = null,
                DevExpress.XtraPrinting.BorderSide borders = DevExpress.XtraPrinting.BorderSide.None,
                bool grow = false, string? format = null)
            {
                var label = new XRLabel
                {
                    Text = text,
                    BoundsF = new RectangleF(x, y, w, h),
                    Font = new Font("Arial", size, bold ? FontStyle.Bold : FontStyle.Regular),
                    Padding = new DevExpress.XtraPrinting.PaddingInfo(3, 3, 0, 0),
                    TextAlignment = align,
                    ForeColor = fore ?? Color.Black,
                    BackColor = back ?? Color.Transparent,
                    Borders = borders,
                    BorderColor = line,
                    CanGrow = grow
                };
                if (!string.IsNullOrWhiteSpace(field))
                {
                    label.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", $"[{field}]"));
                    if (!string.IsNullOrWhiteSpace(format))
                        label.TextFormatString = format;
                }
                band.Controls.Add(label);
                return label;
            }

            void AddBox(Band band, float x, float y, float w, float h)
            {
                band.Controls.Add(new XRPanel
                {
                    BoundsF = new RectangleF(x, y, w, h),
                    Borders = DevExpress.XtraPrinting.BorderSide.All,
                    BorderWidth = 1.4f,
                    BorderColor = Color.FromArgb(45, 45, 45),
                    BackColor = Color.Transparent
                });
            }

            void AddPair(Band band, string caption, string field,
                float x, float y, float captionWidth, float valueWidth,
                bool boldValue = false, string? format = null)
            {
                AddLabel(band, caption, null, x, y, captionWidth, 14, 7f, false, fore: grey);
                AddLabel(band, "", field, x + captionWidth, y, valueWidth, 14,
                    7.2f, boldValue, DevExpress.XtraPrinting.TextAlignment.MiddleLeft,
                    format: format);
            }

            // Modern invoice heading: strong document title, company logo and a slim brand accent.
            AddLabel(documentHeader, documentType, null, left, 4, 430, 42,
                21f, true, fore: navy);
            AddLabel(documentHeader, "CUSTOMER DOCUMENT", null, left + 2, 43, 300, 14,
                7f, true, fore: grey);

            var logo = new XRPictureBox
            {
                BoundsF = new RectangleF(500, 0, 257, 58),
                Sizing = DevExpress.XtraPrinting.ImageSizeMode.ZoomImage,
                ImageAlignment = DevExpress.XtraPrinting.ImageAlignment.MiddleRight,
                BackColor = Color.Transparent
            };
            logo.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "ImageSource", "[CompanyLogo]"));
            documentHeader.Controls.Add(logo);

            documentHeader.Controls.Add(new XRPanel
            {
                BoundsF = new RectangleF(left, 65, reportWidth, 7),
                Borders = DevExpress.XtraPrinting.BorderSide.None,
                BackColor = green
            });

            // Company details and document details panels.
            AddBox(documentHeader, 0, 80, 365, 150);
            AddBox(documentHeader, 373, 80, 384, 150);
            AddLabel(documentHeader, "Company Details", null, 7, 82, 345, 18, 9f, true);
            AddLabel(documentHeader, "Document Details", null, 380, 82, 365, 18, 9f, true);

            AddLabel(documentHeader, "", "CompanyName", 7, 101, 345, 15, 7.1f, true);
            AddLabel(documentHeader, "", "CompanyAddress1", 7, 116, 345, 13, 7f);
            AddLabel(documentHeader, "", "CompanyAddress2", 7, 129, 345, 13, 7f);
            AddLabel(documentHeader, "", "CompanyAddress3", 7, 142, 345, 13, 7f);
            AddLabel(documentHeader, "", "CompanyAddress4", 7, 155, 345, 13, 7f);
            AddLabel(documentHeader, "", "CompanyAddress5", 7, 168, 345, 13, 7f);
            AddLabel(documentHeader, "", "CompanyInfo1", 7, 181, 345, 11, 6.8f);
            AddLabel(documentHeader, "", "CompanyInfo2", 7, 192, 345, 11, 6.8f);
            AddLabel(documentHeader, "", "CompanyInfo3", 7, 203, 345, 11, 6.8f);
            AddLabel(documentHeader, "", "CompanyInfo4", 7, 214, 345, 11, 6.8f);
            AddLabel(documentHeader, "", "CompanyInfo5", 7, 225, 345, 11, 6.8f);

            AddPair(documentHeader, "Document No.", "DocumentNumber", 380, 102, 105, 260, true);
            AddPair(documentHeader, "Invoice by", "UserId", 380, 118, 105, 260);
            AddPair(documentHeader, "Invoice Date", "SaleDate", 380, 134, 105, 260, false, "{0:yyyy-MM-dd}");
            AddPair(documentHeader, "Till No.", "TillNumber", 380, 150, 105, 260);
            AddPair(documentHeader, "Credit Limit", "CustomerCreditLimit", 380, 166, 105, 260, true, "{0:n2}");
            AddPair(documentHeader, "Credit Used", "CustomerCurrentBalance", 380, 182, 105, 260, true, "{0:n2}");
            AddPair(documentHeader, "Credit Left", "CreditLeft", 380, 198, 105, 260, true, "{0:n2}");
            AddPair(documentHeader, "Current Balance", "CustomerCurrentBalance", 380, 214, 105, 260, true, "{0:n2}");

            // Customer and delivery panels.
            AddBox(documentHeader, 0, 238, 365, 116);
            AddBox(documentHeader, 373, 238, 384, 116);
            AddLabel(documentHeader, "Customer Information", null, 7, 240, 345, 18, 9f, true);
            AddLabel(documentHeader, "Deliver To", null, 380, 240, 365, 18, 9f, true);
            AddLabel(documentHeader, "", "CustomerName", 7, 259, 345, 14, 7.2f, true);
            AddLabel(documentHeader, "", "CustomerAddress", 7, 273, 345, 35, 7f, false, grow: true);
            AddLabel(documentHeader, "VAT no.", null, 7, 309, 55, 13, 7f);
            AddLabel(documentHeader, "", "CustomerVatNumber", 62, 309, 140, 13, 7f);
            AddLabel(documentHeader, "Settlement Discount:", null, 7, 325, 115, 13, 6.8f);
            AddLabel(documentHeader, "", "DiscountPercent", 122, 325, 55, 13, 6.8f, format: "{0:n1}%");
            AddLabel(documentHeader, "Mobile No.", null, 380, 294, 75, 13, 7f);
            AddLabel(documentHeader, "", "CustomerMobile", 455, 294, 290, 13, 7f);
            AddLabel(documentHeader, "Tel No.", null, 380, 308, 75, 13, 7f);
            AddLabel(documentHeader, "", "CustomerTelephone", 455, 308, 290, 13, 7f);
            AddLabel(documentHeader, "Email:", null, 380, 322, 75, 13, 7f);
            AddLabel(documentHeader, "", "CustomerEmail", 455, 322, 290, 13, 7f);

            // Account/reference/salesperson/weight strip.
            float[] infoWidths = { 112f, 135f, 105f, 125f, 135f, 145f };
            string[] infoCaptions = { "Account", "Reference", "Sales Code", "Total Weight", "Tax Reference", "Reprinted By" };
            string[] infoFields = { "CustomerCode", "Reference1", "SalesCode", "WeightTotal", "CustomerVatRegistration", "ReprintedByName" };
            float infoX = 0;
            for (int i = 0; i < infoWidths.Length; i++)
            {
                AddLabel(documentHeader, infoCaptions[i], null, infoX + 3, 358, infoWidths[i] - 6, 14,
                    6.8f, true, fore: grey);
                AddLabel(documentHeader, "", infoFields[i], infoX + 3, 372, infoWidths[i] - 6, 16,
                    7.2f, true, format: i == 3 ? "{0:n2}" : null);
                infoX += infoWidths[i];
            }
            documentHeader.Controls.Add(new XRLine
            {
                BoundsF = new RectangleF(0, 390, reportWidth, 1),
                LineWidth = 1.2f,
                ForeColor = line
            });

            // Item column header row.
            string[] captions = { "#", "Item Code", "Description", "Weight", "Unit Size", "Quantity", "Unit Price", "Dis %", "Tax (%)", "Total Line Excl" };
            float[] widths = { 22f, 88f, 195f, 70f, 53f, 65f, 82f, 48f, 53f, 81f };
            float x = 0;
            for (int i = 0; i < captions.Length; i++)
            {
                AddLabel(documentHeader, captions[i], null, x, 396, widths[i], 23,
                    6.5f, true,
                    i == 2 || i == 1 || i == 4
                        ? DevExpress.XtraPrinting.TextAlignment.MiddleLeft
                        : DevExpress.XtraPrinting.TextAlignment.MiddleRight,
                    Color.White, navy,
                    DevExpress.XtraPrinting.BorderSide.All);
                x += widths[i];
            }

            // Item detail row, matching the reference's dense tabular layout.
            void AddDetail(string field, float dx, float dw,
                DevExpress.XtraPrinting.TextAlignment alignment,
                string? format = null, bool bold = false)
            {
                var cell = new XRLabel
                {
                    BoundsF = new RectangleF(dx, 0, dw, 19),
                    Font = new Font("Arial", 6.6f, bold ? FontStyle.Bold : FontStyle.Regular),
                    Padding = new DevExpress.XtraPrinting.PaddingInfo(3, 3, 0, 0),
                    TextAlignment = alignment,
                    Borders = DevExpress.XtraPrinting.BorderSide.Bottom,
                    BorderColor = Color.FromArgb(220, 220, 220),
                    CanGrow = false
                };
                cell.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", $"[{field}]"));
                if (!string.IsNullOrWhiteSpace(format)) cell.TextFormatString = format;
                detail.Controls.Add(cell);
            }

            float dx = 0;
            AddDetail("LineNumber", dx, widths[0], DevExpress.XtraPrinting.TextAlignment.MiddleRight); dx += widths[0];
            AddDetail("ItemCode", dx, widths[1], DevExpress.XtraPrinting.TextAlignment.MiddleLeft); dx += widths[1];
            AddDetail("ItemDescription", dx, widths[2], DevExpress.XtraPrinting.TextAlignment.MiddleLeft); dx += widths[2];
            AddDetail("NetMass", dx, widths[3], DevExpress.XtraPrinting.TextAlignment.MiddleRight, "{0:n2}"); dx += widths[3];
            AddDetail("Unit", dx, widths[4], DevExpress.XtraPrinting.TextAlignment.MiddleLeft); dx += widths[4];
            AddDetail("Quantity", dx, widths[5], DevExpress.XtraPrinting.TextAlignment.MiddleRight, "{0:n2}"); dx += widths[5];
            AddDetail("InclusivePrice", dx, widths[6], DevExpress.XtraPrinting.TextAlignment.MiddleRight, "{0:n2}"); dx += widths[6];
            AddDetail("DiscountPercent", dx, widths[7], DevExpress.XtraPrinting.TextAlignment.MiddleRight, "{0:n2}"); dx += widths[7];
            AddDetail("TaxPercent", dx, widths[8], DevExpress.XtraPrinting.TextAlignment.MiddleRight, "{0:n2}"); dx += widths[8];
            AddDetail("ExclusiveLineTotal", dx, widths[9], DevExpress.XtraPrinting.TextAlignment.MiddleRight, "{0:n2}");

            // Clean compact footer pinned to the bottom of the final page of each document.
            // Three balanced columns: banking details, terms/message and totals.
            AddLabel(documentFooter, "BANKING DETAILS", null, 0, 0, 245, 18,
                8.2f, true, fore: navy);
            documentFooter.Controls.Add(new XRPanel
            {
                BoundsF = new RectangleF(0, 19, 245, 1),
                Borders = DevExpress.XtraPrinting.BorderSide.None,
                BackColor = green
            });
            AddLabel(documentFooter, "", "BankDetails", 0, 25, 245, 100,
                7.1f, false, fore: grey, grow: true);

            AddLabel(documentFooter, "TERMS & CONDITIONS", null, 260, 0, 245, 18,
                8.2f, true, fore: navy);
            documentFooter.Controls.Add(new XRPanel
            {
                BoundsF = new RectangleF(260, 19, 245, 1),
                Borders = DevExpress.XtraPrinting.BorderSide.None,
                BackColor = green
            });
            AddLabel(documentFooter, "", "CompanyMessage1", 260, 25, 245, 100,
                7.1f, false, fore: grey, grow: true);

            AddLabel(documentFooter, "SUB TOTAL", null, 520, 0, 125, 17,
                7.4f, true, fore: grey);
            AddLabel(documentFooter, "", "TotalExclusive", 645, 0, 112, 17,
                7.4f, false, DevExpress.XtraPrinting.TextAlignment.MiddleRight,
                format: "{0:n2}");
            AddLabel(documentFooter, "DISCOUNT", null, 520, 19, 125, 17,
                7.4f, true, fore: grey);
            AddLabel(documentFooter, "", "Discount", 645, 19, 112, 17,
                7.4f, false, DevExpress.XtraPrinting.TextAlignment.MiddleRight,
                format: "{0:n2}");
            AddLabel(documentFooter, "VAT TOTAL", null, 520, 38, 125, 17,
                7.4f, true, fore: grey);
            AddLabel(documentFooter, "", "TotalTax", 645, 38, 112, 17,
                7.4f, false, DevExpress.XtraPrinting.TextAlignment.MiddleRight,
                format: "{0:n2}");
            documentFooter.Controls.Add(new XRPanel
            {
                BoundsF = new RectangleF(520, 59, 237, 2),
                Borders = DevExpress.XtraPrinting.BorderSide.None,
                BackColor = navy
            });
            AddLabel(documentFooter, "TOTAL", null, 520, 66, 125, 28,
                11f, true, fore: navy);
            AddLabel(documentFooter, "", "TotalInclusive", 645, 66, 112, 28,
                11f, true, DevExpress.XtraPrinting.TextAlignment.MiddleRight,
                fore: navy, format: "{0:n2}");

            pageFooter.Controls.Add(new XRPageInfo
            {
                PageInfo = DevExpress.XtraPrinting.PageInfo.Number,
                BoundsF = new RectangleF(reportWidth - 100, 0, 100, 18),
                Font = new Font("Arial", 7f),
                TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleRight,
                TextFormatString = "Page {0}"
            });

            return report;
        }
    }
}
