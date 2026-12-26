namespace LegendSystems.API.ReportsFiles.Layouts.Legacy.FinancialStatements
    {
    partial class rptConsIncomeStatement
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
			this.components = new System.ComponentModel.Container();
			this.TopMargin = new DevExpress.XtraReports.UI.TopMarginBand();
			this.BottomMargin = new DevExpress.XtraReports.UI.BottomMarginBand();
			this.Detail = new DevExpress.XtraReports.UI.DetailBand();
			this.ReportHeader = new DevExpress.XtraReports.UI.ReportHeaderBand();
			this.xrLabel1 = new DevExpress.XtraReports.UI.XRLabel();
			this.xrLabel2 = new DevExpress.XtraReports.UI.XRLabel();
			this.xrLabel3 = new DevExpress.XtraReports.UI.XRLabel();
			this.xrLabel4 = new DevExpress.XtraReports.UI.XRLabel();
			this.ReportFooter = new DevExpress.XtraReports.UI.ReportFooterBand();
			this.DetailReport = new DevExpress.XtraReports.UI.DetailReportBand();
			this.Detail1 = new DevExpress.XtraReports.UI.DetailBand();
			((System.ComponentModel.ISupportInitialize)(this)).BeginInit();
			//
			// TopMargin
			//
			this.TopMargin.Dpi = 96F;
			this.TopMargin.HeightF = 0F;
			this.TopMargin.Name = "TopMargin";
			//
			// BottomMargin
			//
			this.BottomMargin.Dpi = 96F;
			this.BottomMargin.HeightF = 0F;
			this.BottomMargin.Name = "BottomMargin";
			//
			// Detail
			//
			this.Detail.Dpi = 96F;
			this.Detail.HeightF = 0F;
			this.Detail.HierarchyPrintOptions.Indent = 19.2F;
			this.Detail.KeepTogether = true;
			this.Detail.Name = "Detail";
			//
			// ReportHeader
			//
			this.ReportHeader.Dpi = 96F;
			this.ReportHeader.HeightF = 0F;
			this.ReportHeader.KeepTogether = true;
			this.ReportHeader.Name = "ReportHeader";
			//

			// xrLabel1
			//
			this.xrLabel1.Dpi = 96F;
			this.xrLabel1.LocationFloat = new DevExpress.Utils.PointFloat(0F, 0F);
			this.xrLabel1.Multiline = true;
			this.xrLabel1.Name = "xrLabel1";
			this.xrLabel1.Padding = new DevExpress.XtraPrinting.PaddingInfo(2, 2, 0, 0, 96F);
			this.xrLabel1.SizeF = new System.Drawing.SizeF(65F, 22.08F);
			this.xrLabel1.Text = "xrLabel1";
			//
			// xrLabel2
			//
			this.xrLabel2.Dpi = 96F;
			this.xrLabel2.LocationFloat = new DevExpress.Utils.PointFloat(65F, 0F);
			this.xrLabel2.Multiline = true;
			this.xrLabel2.Name = "xrLabel2";
			this.xrLabel2.Padding = new DevExpress.XtraPrinting.PaddingInfo(2, 2, 0, 0, 96F);
			this.xrLabel2.SizeF = new System.Drawing.SizeF(384F, 22.08F);
			this.xrLabel2.Text = "xrLabel2";
			//
			// xrLabel3
			//
			this.xrLabel3.Dpi = 96F;
			this.xrLabel3.LocationFloat = new DevExpress.Utils.PointFloat(449F, 0F);
			this.xrLabel3.Multiline = true;
			this.xrLabel3.Name = "xrLabel3";
			this.xrLabel3.Padding = new DevExpress.XtraPrinting.PaddingInfo(2, 2, 0, 0, 96F);
			this.xrLabel3.SizeF = new System.Drawing.SizeF(96F, 22.08F);
			this.xrLabel3.Text = "xrLabel3";
			this.xrLabel3.TextAlignment = DevExpress.XtraPrinting.TextAlignment.TopRight;
			//
			// xrLabel4
			//
			this.xrLabel4.Dpi = 96F;
			this.xrLabel4.LocationFloat = new DevExpress.Utils.PointFloat(545F, 0F);
			this.xrLabel4.Multiline = true;
			this.xrLabel4.Name = "xrLabel4";
			this.xrLabel4.Padding = new DevExpress.XtraPrinting.PaddingInfo(2, 2, 0, 0, 96F);
			this.xrLabel4.SizeF = new System.Drawing.SizeF(96F, 22.08F);
			this.xrLabel4.Text = "xrLabel4";
			this.xrLabel4.TextAlignment = DevExpress.XtraPrinting.TextAlignment.TopRight;
			//
			// ReportFooter
			//
			this.ReportFooter.Dpi = 96F;
			this.ReportFooter.HeightF = 0F;
			this.ReportFooter.Name = "ReportFooter";
			//
			// DetailReport
			//
			this.DetailReport.Bands.AddRange(new DevExpress.XtraReports.UI.Band[] {
            this.Detail1});
			this.DetailReport.DataMember = "Query";
			this.DataSourceDemanded += (_, _) => this.DetailReport.DataSource = this.DataSource;
			this.DetailReport.Dpi = 96F;
			this.DetailReport.Level = 0;
			this.DetailReport.Name = "DetailReport";
			//
			// Detail1
			//
			this.Detail1.Controls.AddRange(new DevExpress.XtraReports.UI.XRControl[] {
            this.xrLabel1,
            this.xrLabel3,
            this.xrLabel2,
            this.xrLabel4});
			this.Detail1.Dpi = 96F;
			this.Detail1.DrillDownExpanded = false;
			this.Detail1.HeightF = 22.08F;
			this.Detail1.HierarchyPrintOptions.Indent = 0F;
			this.Detail1.HierarchyPrintOptions.KeyFieldName = "Number";
			this.Detail1.HierarchyPrintOptions.ParentFieldName = "parentid";
			this.Detail1.Name = "Detail1";
			//
			// rptConsIncomeStatement
			//
			this.Bands.AddRange(new DevExpress.XtraReports.UI.Band[] {
            this.TopMargin,
            this.BottomMargin,
            this.Detail,
            this.ReportHeader,
            this.ReportFooter,
            this.DetailReport});
			this.Dpi = 96F;
			this.Font = new System.Drawing.Font("Arial", 9.75F);
			this.Landscape = true;
			this.Margins = new System.Drawing.Printing.Margins(0, 0, 0, 0);
			this.PageHeight = 794;
			this.PageWidth = 642;
			this.PaperKind = System.Drawing.Printing.PaperKind.Custom;
			this.ReportUnit = DevExpress.XtraReports.UI.ReportUnit.Pixels;
			this.SnapGridSize = 12.5F;
			this.Version = "22.1";
			((System.ComponentModel.ISupportInitialize)(this)).EndInit();

            }

        #endregion
        private DevExpress.XtraReports.UI.TopMarginBand TopMargin;
        private DevExpress.XtraReports.UI.BottomMarginBand BottomMargin;
        public DevExpress.XtraReports.UI.DetailBand Detail;
        public DevExpress.XtraReports.UI.ReportHeaderBand ReportHeader;
		private DevExpress.XtraReports.UI.ReportFooterBand ReportFooter;
		public DevExpress.XtraReports.UI.XRLabel xrLabel4;
		public DevExpress.XtraReports.UI.XRLabel xrLabel3;
		public DevExpress.XtraReports.UI.XRLabel xrLabel2;
		public DevExpress.XtraReports.UI.XRLabel xrLabel1;
		public DevExpress.XtraReports.UI.DetailReportBand DetailReport;
		public DevExpress.XtraReports.UI.DetailBand Detail1;
		}
    }
