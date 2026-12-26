namespace LegendSystems.API.ReportsFiles.Layouts.Legacy.FinancialStatements
    {
    partial class rptBalanceSheetSubReport
        {
        /// <summary>
        /// Required designer variable.
        /// </summary>
        private System.ComponentModel.IContainer components = null;

        /// <summary>
        /// Clean up any resources being used.
        /// </summary>
        /// <param name="disposing">true if managed resources should be disposed; otherwise, false.</param>
        protected override void Dispose(bool disposing)
            {
            if (disposing && (components != null))
                {
                components.Dispose();
                }
            base.Dispose(disposing);
            }

        #region Designer generated code

        /// <summary>
        /// Required method for Designer support - do not modify
        /// the contents of this method with the code editor.
        /// </summary>
        private void InitializeComponent()
            {
			this.TopMargin = new DevExpress.XtraReports.UI.TopMarginBand();
			this.BottomMargin = new DevExpress.XtraReports.UI.BottomMarginBand();
			this.Detail = new DevExpress.XtraReports.UI.DetailBand();
			this.DetailReport = new DevExpress.XtraReports.UI.DetailReportBand();
			this.Detail1 = new DevExpress.XtraReports.UI.DetailBand();
			this.xrTable1 = new DevExpress.XtraReports.UI.XRTable();
			this.xrTableRow1 = new DevExpress.XtraReports.UI.XRTableRow();
			this.lblAccount = new DevExpress.XtraReports.UI.XRTableCell();
			this.lblDebit = new DevExpress.XtraReports.UI.XRTableCell();
			this.xrCheckBox1 = new DevExpress.XtraReports.UI.XRCheckBox();
			this.GroupHeader1 = new DevExpress.XtraReports.UI.GroupHeaderBand();
			this.xrLabel2 = new DevExpress.XtraReports.UI.XRLabel();
			this.GroupFooter1 = new DevExpress.XtraReports.UI.GroupFooterBand();
			this.xrLine2 = new DevExpress.XtraReports.UI.XRLine();
			this.xrLine1 = new DevExpress.XtraReports.UI.XRLine();
			this.xrTable3 = new DevExpress.XtraReports.UI.XRTable();
			this.xrTableRow3 = new DevExpress.XtraReports.UI.XRTableRow();
			this.xrTableCell7 = new DevExpress.XtraReports.UI.XRTableCell();
			this.lblDebitTotal = new DevExpress.XtraReports.UI.XRTableCell();
			this.xrControlStyle1 = new DevExpress.XtraReports.UI.XRControlStyle();
			((System.ComponentModel.ISupportInitialize)(this.xrTable1)).BeginInit();
			((System.ComponentModel.ISupportInitialize)(this.xrTable3)).BeginInit();
			((System.ComponentModel.ISupportInitialize)(this)).BeginInit();
			//
			// TopMargin
			//
			this.TopMargin.Dpi = 254F;
			this.TopMargin.Name = "TopMargin";
			//
			// BottomMargin
			//
			this.BottomMargin.Dpi = 254F;
			this.BottomMargin.Name = "BottomMargin";
			//
			// Detail
			//
			this.Detail.Dpi = 254F;
			this.Detail.HierarchyPrintOptions.Indent = 50.8F;
			this.Detail.Name = "Detail";
			//
			// DetailReport
			//
			this.DetailReport.Bands.AddRange(new DevExpress.XtraReports.UI.Band[] {
            this.Detail1,
            this.GroupHeader1,
            this.GroupFooter1});
			this.DetailReport.Dpi = 254F;
			this.DetailReport.Level = 0;
			this.DetailReport.Name = "DetailReport";
			//
			// Detail1
			//
			this.Detail1.Controls.AddRange(new DevExpress.XtraReports.UI.XRControl[] {
            this.xrTable1,
            this.xrCheckBox1});
			this.Detail1.Dpi = 254F;
			this.Detail1.DrillDownExpanded = false;
			this.Detail1.EvenStyleName = "xrControlStyle1";
			this.Detail1.HierarchyPrintOptions.Indent = 50.8F;
			this.Detail1.Name = "Detail1";
			//
			// xrTable1
			//
			this.xrTable1.Dpi = 254F;
			this.xrTable1.Name = "xrTable1";
			this.xrTable1.Padding = new DevExpress.XtraPrinting.PaddingInfo(2, 2, 0, 0, 96F);
			this.xrTable1.Rows.AddRange(new DevExpress.XtraReports.UI.XRTableRow[] {
            this.xrTableRow1});
			//
			// xrTableRow1
			//
			this.xrTableRow1.Cells.AddRange(new DevExpress.XtraReports.UI.XRTableCell[] {
            this.lblAccount,
            this.lblDebit});
			this.xrTableRow1.Dpi = 254F;
			this.xrTableRow1.Name = "xrTableRow1";
			//
			// lblAccount
			//
			this.lblAccount.Dpi = 254F;
			this.lblAccount.Multiline = true;
			this.lblAccount.Name = "lblAccount";
			this.lblAccount.StylePriority.UseTextAlignment = false;
			this.lblAccount.TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleLeft;
			//
			// lblDebit
			//
			this.lblDebit.Dpi = 254F;
			this.lblDebit.Multiline = true;
			this.lblDebit.Name = "lblDebit";
			this.lblDebit.StylePriority.UseTextAlignment = false;
			this.lblDebit.TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleRight;
			//
			// xrCheckBox1
			//
			this.xrCheckBox1.Dpi = 254F;
			this.xrCheckBox1.ExpressionBindings.AddRange(new DevExpress.XtraReports.UI.ExpressionBinding[] {
            new DevExpress.XtraReports.UI.ExpressionBinding("BeforePrint", "CheckBoxState", "[ReportItems].[Detail1].[DrillDownExpanded]")});
			this.xrCheckBox1.GlyphOptions.Alignment = DevExpress.Utils.HorzAlignment.Center;
			this.xrCheckBox1.GlyphOptions.CustomGlyphs.Checked = new DevExpress.XtraPrinting.Drawing.ImageSource("svg", "77u/PD94bWwgdmVyc2lvbj0nMS4wJyBlbmNvZGluZz0nVVRGLTgnPz4NCjxzdmcgeD0iMHB4IiB5PSIwcHgiIHZpZXdCb3g9IjAgMCAzMiAzMiIgdmVyc2lvbj0iMS4xIiB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHhtbG5zOnhsaW5rPSJodHRwOi8vd3d3LnczLm9yZy8xOTk5L3hsaW5rIiB4bWw6c3BhY2U9InByZXNlcnZlIiBpZD0iTGF5ZXJfMSIgc3R5bGU9ImVuYWJsZS1iYWNrZ3JvdW5kOm5ldyAwIDAgMzIgMzIiPg0KICA8c3R5bGUgdHlwZT0idGV4dC9jc3MiPgoJLkJsdWV7ZmlsbDojMTE3N0Q3O30KCS5ZZWxsb3d7ZmlsbDojRkZCMTE1O30KCS5CbGFja3tmaWxsOiM3MjcyNzI7fQoJLkdyZWVue2ZpbGw6IzAzOUMyMzt9CgkuUmVke2ZpbGw6I0QxMUMxQzt9Cgkuc3Qwe29wYWNpdHk6MC43NTt9Cgkuc3Qxe29wYWNpdHk6MC41O30KPC9zdHlsZT4NCiAgPGcgaWQ9IkFycm93M0Rvd24iPg0KICAgIDxwb2x5Z29uIHBvaW50cz0iMjksMTEgMjYsOCAxNiwxOCA2LDggMywxMSAxNiwyNCAgIiBjbGFzcz0iWWVsbG93IiAvPg0KICA8L2c+DQo8L3N2Zz4=");
			this.xrCheckBox1.GlyphOptions.CustomGlyphs.Unchecked = new DevExpress.XtraPrinting.Drawing.ImageSource("svg", "77u/PD94bWwgdmVyc2lvbj0nMS4wJyBlbmNvZGluZz0nVVRGLTgnPz4NCjxzdmcgeD0iMHB4IiB5PSIwcHgiIHZpZXdCb3g9IjAgMCAzMiAzMiIgdmVyc2lvbj0iMS4xIiB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHhtbG5zOnhsaW5rPSJodHRwOi8vd3d3LnczLm9yZy8xOTk5L3hsaW5rIiB4bWw6c3BhY2U9InByZXNlcnZlIiBpZD0iTGF5ZXJfMSIgc3R5bGU9ImVuYWJsZS1iYWNrZ3JvdW5kOm5ldyAwIDAgMzIgMzIiPg0KICA8c3R5bGUgdHlwZT0idGV4dC9jc3MiPgoJLkJsdWV7ZmlsbDojMTE3N0Q3O30KCS5ZZWxsb3d7ZmlsbDojRkZCMTE1O30KCS5CbGFja3tmaWxsOiM3MjcyNzI7fQoJLkdyZWVue2ZpbGw6IzAzOUMyMzt9CgkuUmVke2ZpbGw6I0QxMUMxQzt9Cgkuc3Qwe29wYWNpdHk6MC43NTt9Cgkuc3Qxe29wYWNpdHk6MC41O30KPC9zdHlsZT4NCiAgPGcgaWQ9IkFycm93M1JpZ2h0Ij4NCiAgICA8Zz4NCiAgICAgIDxwb2x5Z29uIHBvaW50cz0iMTEsMyA4LDYgMTgsMTYgOCwyNiAxMSwyOSAyNCwxNiAgICIgY2xhc3M9IlllbGxvdyIgLz4NCiAgICA8L2c+DQogICAgPGc+DQogICAgICA8cG9seWdvbiBwb2ludHM9IjExLDMgOCw2IDE4LDE2IDgsMjYgMTEsMjkgMjQsMTYgICAiIGNsYXNzPSJZZWxsb3ciIC8+DQogICAgPC9nPg0KICA8L2c+DQo8L3N2Zz4=");
			this.xrCheckBox1.Name = "xrCheckBox1";
			this.xrCheckBox1.Padding = new DevExpress.XtraPrinting.PaddingInfo(5, 5, 0, 0, 254F);
			//
			// GroupHeader1
			//
			this.GroupHeader1.Controls.AddRange(new DevExpress.XtraReports.UI.XRControl[] {
            this.xrLabel2});
			this.GroupHeader1.Dpi = 254F;
			this.GroupHeader1.Name = "GroupHeader1";
			//
			// xrLabel2
			//
			this.xrLabel2.Dpi = 254F;
			this.xrLabel2.Multiline = true;
			this.xrLabel2.Name = "xrLabel2";
			this.xrLabel2.Padding = new DevExpress.XtraPrinting.PaddingInfo(5, 5, 0, 0, 254F);
			this.xrLabel2.StylePriority.UseFont = false;
			//
			// GroupFooter1
			//
			this.GroupFooter1.Controls.AddRange(new DevExpress.XtraReports.UI.XRControl[] {
            this.xrLine2,
            this.xrLine1,
            this.xrTable3});
			this.GroupFooter1.Dpi = 254F;
			this.GroupFooter1.Name = "GroupFooter1";
			//
			// xrLine2
			//
			this.xrLine2.Dpi = 254F;
			this.xrLine2.Name = "xrLine2";
			//
			// xrLine1
			//
			this.xrLine1.Dpi = 254F;
			this.xrLine1.Name = "xrLine1";
			//
			// xrTable3
			//
			this.xrTable3.AnchorHorizontal = DevExpress.XtraReports.UI.HorizontalAnchorStyles.Right;
			this.xrTable3.Dpi = 254F;
			this.xrTable3.Name = "xrTable3";
			this.xrTable3.Padding = new DevExpress.XtraPrinting.PaddingInfo(2, 2, 0, 0, 96F);
			this.xrTable3.Rows.AddRange(new DevExpress.XtraReports.UI.XRTableRow[] {
            this.xrTableRow3});
			//
			// xrTableRow3
			//
			this.xrTableRow3.Cells.AddRange(new DevExpress.XtraReports.UI.XRTableCell[] {
            this.xrTableCell7,
            this.lblDebitTotal});
			this.xrTableRow3.Dpi = 254F;
			this.xrTableRow3.Name = "xrTableRow3";
			//
			// xrTableCell7
			//
			this.xrTableCell7.Dpi = 254F;
			this.xrTableCell7.Multiline = true;
			this.xrTableCell7.Name = "xrTableCell7";
			this.xrTableCell7.StylePriority.UseTextAlignment = false;
			this.xrTableCell7.TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleLeft;
			//
			// lblDebitTotal
			//
			this.lblDebitTotal.Dpi = 254F;
			this.lblDebitTotal.Multiline = true;
			this.lblDebitTotal.Name = "lblDebitTotal";
			this.lblDebitTotal.StylePriority.UseTextAlignment = false;
			this.lblDebitTotal.TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleRight;
			//
			// xrControlStyle1
			//
			this.xrControlStyle1.BackColor = System.Drawing.Color.FromArgb(((int)(((byte)(240)))), ((int)(((byte)(240)))), ((int)(((byte)(240)))));
			this.xrControlStyle1.Name = "xrControlStyle1";
			this.xrControlStyle1.Padding = new DevExpress.XtraPrinting.PaddingInfo(0, 0, 0, 0, 254F);
			//
			// rptBalanceSheetSubReport
			//
			this.Bands.AddRange(new DevExpress.XtraReports.UI.Band[] {
            this.TopMargin,
            this.BottomMargin,
            this.Detail,
            this.DetailReport});
			this.Dpi = 254F;
			this.LocalizationItems.AddRange(new DevExpress.XtraReports.Localization.LocalizationItem[] {
            new DevExpress.XtraReports.Localization.LocalizationItem(this.BottomMargin, "Default", "HeightF", 0F),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.Detail, "Default", "HeightF", 0F),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.Detail1, "Default", "HeightF", 63.50003F),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.GroupFooter1, "Default", "HeightF", 73.79166F),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.GroupHeader1, "Default", "HeightF", 75.75345F),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.lblAccount, "Default", "Text", "lblAccount"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.lblAccount, "pt-BR", "Text", "lblConta"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.lblAccount, "Default", "Weight", 1.5696412367841965D),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.lblDebit, "Default", "Text", "lblDebit"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.lblDebit, "pt-BR", "Text", "lblDébito"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.lblDebit, "Default", "TextFormatString", "{0:#,# ;(#,#);0}"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.lblDebit, "pt-BR", "TextFormatString", "{0:#,# ;(#,#);0}"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.lblDebit, "Default", "Weight", 0.43035876321580335D),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.lblDebitTotal, "Default", "Text", "Debit"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.lblDebitTotal, "pt-BR", "Text", "Débito"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.lblDebitTotal, "Default", "TextFormatString", "{0:#,# ;(#,#);0}"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.lblDebitTotal, "pt-BR", "TextFormatString", "{0:#,# ;(#,#);0}"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.lblDebitTotal, "Default", "Weight", 0.43035905962287535D),
            new DevExpress.XtraReports.Localization.LocalizationItem(this, "Default", "Font", new System.Drawing.Font("Arial", 9.75F)),
            new DevExpress.XtraReports.Localization.LocalizationItem(this, "Default", "Margins", new System.Drawing.Printing.Margins(0, 0, 0, 0)),
            new DevExpress.XtraReports.Localization.LocalizationItem(this, "Default", "PaperKind", System.Drawing.Printing.PaperKind.Custom),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.TopMargin, "Default", "HeightF", 0F),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrCheckBox1, "Default", "LocationFloat", new DevExpress.Utils.PointFloat(0F, 0F)),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrCheckBox1, "Default", "SizeF", new System.Drawing.SizeF(63.5F, 63.50003F)),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrLabel2, "Default", "Font", new System.Drawing.Font("Arial", 16.2F, System.Drawing.FontStyle.Bold)),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrLabel2, "Default", "LocationFloat", new DevExpress.Utils.PointFloat(0F, 0F)),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrLabel2, "Default", "SizeF", new System.Drawing.SizeF(1900F, 75.75345F)),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrLabel2, "Default", "Text", "Current Assets"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrLabel2, "pt-BR", "Text", "Ativo Circulante"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrLine1, "Default", "LocationFloat", new DevExpress.Utils.PointFloat(63.5F, 0F)),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrLine1, "Default", "SizeF", new System.Drawing.SizeF(1836.5F, 5.291664F)),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrLine2, "Default", "LocationFloat", new DevExpress.Utils.PointFloat(63.49999F, 68.79163F)),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrLine2, "Default", "SizeF", new System.Drawing.SizeF(1836.5F, 5F)),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrTable1, "Default", "LocationFloat", new DevExpress.Utils.PointFloat(63.5F, 0F)),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrTable1, "Default", "SizeF", new System.Drawing.SizeF(1836.5F, 63.5F)),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrTable3, "Default", "LocationFloat", new DevExpress.Utils.PointFloat(63.5F, 5.291667F)),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrTable3, "Default", "SizeF", new System.Drawing.SizeF(1836.5F, 63.5F)),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrTableCell7, "Default", "Text", "Sub Total:"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrTableCell7, "pt-BR", "Text", "Subtotal:"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrTableCell7, "Default", "Weight", 1.5696409403771248D),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrTableRow1, "Default", "Weight", 1D),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrTableRow3, "Default", "Weight", 1D)});
			this.PageHeight = 2794;
			this.PageWidth = 1900;
			this.ReportUnit = DevExpress.XtraReports.UI.ReportUnit.TenthsOfAMillimeter;
			this.SnapGridSize = 25F;
			this.StyleSheet.AddRange(new DevExpress.XtraReports.UI.XRControlStyle[] {
            this.xrControlStyle1});
			this.Version = "22.1";
			((System.ComponentModel.ISupportInitialize)(this.xrTable1)).EndInit();
			((System.ComponentModel.ISupportInitialize)(this.xrTable3)).EndInit();
			((System.ComponentModel.ISupportInitialize)(this)).EndInit();

            }

        #endregion
        private DevExpress.XtraReports.UI.TopMarginBand TopMargin;
        private DevExpress.XtraReports.UI.BottomMarginBand BottomMargin;
        public DevExpress.XtraReports.UI.DetailBand Detail;
        public DevExpress.XtraReports.UI.DetailReportBand DetailReport;
        public DevExpress.XtraReports.UI.DetailBand Detail1;
        public DevExpress.XtraReports.UI.GroupHeaderBand GroupHeader1;
        public DevExpress.XtraReports.UI.GroupFooterBand GroupFooter1;
        public DevExpress.XtraReports.UI.XRCheckBox xrCheckBox1;
        private DevExpress.XtraReports.UI.XRTable xrTable1;
        private DevExpress.XtraReports.UI.XRTableRow xrTableRow1;
        public DevExpress.XtraReports.UI.XRTableCell lblAccount;
        public DevExpress.XtraReports.UI.XRTableCell lblDebit;
        private DevExpress.XtraReports.UI.XRTable xrTable3;
        private DevExpress.XtraReports.UI.XRTableRow xrTableRow3;
        private DevExpress.XtraReports.UI.XRTableCell xrTableCell7;
        public DevExpress.XtraReports.UI.XRTableCell lblDebitTotal;
        public DevExpress.XtraReports.UI.XRLabel xrLabel2;
		private DevExpress.XtraReports.UI.XRControlStyle xrControlStyle1;
		private DevExpress.XtraReports.UI.XRLine xrLine2;
		private DevExpress.XtraReports.UI.XRLine xrLine1;
		}
    }
