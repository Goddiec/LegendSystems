namespace LegendSystems.API.ReportsFiles.Layouts.Legacy.GeneralLedger
	{
	partial class rptaccounlistedgrouped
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
			this.DetailReport = new DevExpress.XtraReports.UI.DetailReportBand();
			this.Detail1 = new DevExpress.XtraReports.UI.DetailBand();
			this.xrCheckBox1 = new DevExpress.XtraReports.UI.XRCheckBox();
			this.xrTable1 = new DevExpress.XtraReports.UI.XRTable();
			this.xrTableRow1 = new DevExpress.XtraReports.UI.XRTableRow();
			this.xrTableCell1 = new DevExpress.XtraReports.UI.XRTableCell();
			this.xrTableCell2 = new DevExpress.XtraReports.UI.XRTableCell();
			this.xrTableCell3 = new DevExpress.XtraReports.UI.XRTableCell();
			((System.ComponentModel.ISupportInitialize)(this.xrTable1)).BeginInit();
			((System.ComponentModel.ISupportInitialize)(this)).BeginInit();
			//
			// TopMargin
			//
			this.TopMargin.Dpi = 254F;
			this.TopMargin.HeightF = 60F;
			this.TopMargin.Name = "TopMargin";
			//
			// BottomMargin
			//
			this.BottomMargin.Dpi = 254F;
			this.BottomMargin.HeightF = 60F;
			this.BottomMargin.Name = "BottomMargin";
			//
			// Detail
			//
			this.Detail.Dpi = 254F;
			this.Detail.HeightF = 0F;
			this.Detail.HierarchyPrintOptions.Indent = 50.8F;
			this.Detail.Name = "Detail";
			//
			// DetailReport
			//
			this.DetailReport.Bands.AddRange(new DevExpress.XtraReports.UI.Band[] {
            this.Detail1});
			this.DetailReport.DataMember = "Query";
			this.DataSourceDemanded += (_, _) => this.DetailReport.DataSource = this.DataSource;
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
			this.Detail1.DrillDownControl = this.xrCheckBox1;
			this.Detail1.HeightF = 63.5F;
			this.Detail1.HierarchyPrintOptions.Indent = 50.8F;
			this.Detail1.HierarchyPrintOptions.KeyFieldName = "Number";
			this.Detail1.HierarchyPrintOptions.ParentFieldName = "MainAccountNumber";
			this.Detail1.Name = "Detail1";
			//

			// xrCheckBox1
			//
			this.xrCheckBox1.Dpi = 254F;
			this.xrCheckBox1.LocationFloat = new DevExpress.Utils.PointFloat(0F, 0F);
			this.xrCheckBox1.Name = "xrCheckBox1";
			this.xrCheckBox1.Padding = new DevExpress.XtraPrinting.PaddingInfo(2, 2, 0, 0, 96F);
			this.xrCheckBox1.SizeF = new System.Drawing.SizeF(60.85417F, 58.42F);
			//
			// xrTable1
			//
			this.xrTable1.Dpi = 254F;
			this.xrTable1.LocationFloat = new DevExpress.Utils.PointFloat(60.85417F, 0F);
			this.xrTable1.Name = "xrTable1";
			this.xrTable1.Padding = new DevExpress.XtraPrinting.PaddingInfo(2, 2, 0, 0, 96F);
			this.xrTable1.Rows.AddRange(new DevExpress.XtraReports.UI.XRTableRow[] {
            this.xrTableRow1});
			this.xrTable1.SizeF = new System.Drawing.SizeF(1978.146F, 63.5F);
			//
			// xrTableRow1
			//
			this.xrTableRow1.Cells.AddRange(new DevExpress.XtraReports.UI.XRTableCell[] {
            this.xrTableCell1,
            this.xrTableCell2,
            this.xrTableCell3});
			this.xrTableRow1.Dpi = 254F;
			this.xrTableRow1.Name = "xrTableRow1";
			this.xrTableRow1.Weight = 1D;
			//
			// xrTableCell1
			//
			this.xrTableCell1.Dpi = 254F;
			this.xrTableCell1.ExpressionBindings.AddRange(new DevExpress.XtraReports.UI.ExpressionBinding[] {
            new DevExpress.XtraReports.UI.ExpressionBinding("BeforePrint", "Text", "[Number]")});
			this.xrTableCell1.Multiline = true;
			this.xrTableCell1.Name = "xrTableCell1";
			this.xrTableCell1.Text = "xrTableCell1";
			this.xrTableCell1.Weight = 1D;
			//
			// xrTableCell2
			//
			this.xrTableCell2.Dpi = 254F;
			this.xrTableCell2.ExpressionBindings.AddRange(new DevExpress.XtraReports.UI.ExpressionBinding[] {
            new DevExpress.XtraReports.UI.ExpressionBinding("BeforePrint", "Text", "[Description]")});
			this.xrTableCell2.Multiline = true;
			this.xrTableCell2.Name = "xrTableCell2";
			this.xrTableCell2.Text = "xrTableCell2";
			this.xrTableCell2.Weight = 1D;
			//
			// xrTableCell3
			//
			this.xrTableCell3.Dpi = 254F;
			this.xrTableCell3.ExpressionBindings.AddRange(new DevExpress.XtraReports.UI.ExpressionBinding[] {
            new DevExpress.XtraReports.UI.ExpressionBinding("BeforePrint", "Text", "[Store]")});
			this.xrTableCell3.Multiline = true;
			this.xrTableCell3.Name = "xrTableCell3";
			this.xrTableCell3.Text = "xrTableCell3";
			this.xrTableCell3.Weight = 1D;
			//
			// rptaccounlistedgrouped
			//
			this.Bands.AddRange(new DevExpress.XtraReports.UI.Band[] {
            this.TopMargin,
            this.BottomMargin,
            this.Detail,
            this.DetailReport});
			this.DataMember = "Query";
			this.Dpi = 254F;
			this.Font = new System.Drawing.Font("Arial", 9.75F);
			this.Margins = new System.Drawing.Printing.Margins(60, 60, 60, 60);
			this.PageHeight = 2794;
			this.PageWidth = 2159;
			this.ReportUnit = DevExpress.XtraReports.UI.ReportUnit.TenthsOfAMillimeter;
			this.SnapGridSize = 25F;
			this.Version = "22.1";
			((System.ComponentModel.ISupportInitialize)(this.xrTable1)).EndInit();
			((System.ComponentModel.ISupportInitialize)(this)).EndInit();

			}

		#endregion

		private DevExpress.XtraReports.UI.TopMarginBand TopMargin;
		private DevExpress.XtraReports.UI.BottomMarginBand BottomMargin;
		private DevExpress.XtraReports.UI.DetailBand Detail;
		private DevExpress.XtraReports.UI.DetailReportBand DetailReport;
		private DevExpress.XtraReports.UI.DetailBand Detail1;
		private DevExpress.XtraReports.UI.XRTable xrTable1;
		private DevExpress.XtraReports.UI.XRTableRow xrTableRow1;
		private DevExpress.XtraReports.UI.XRTableCell xrTableCell1;
		private DevExpress.XtraReports.UI.XRTableCell xrTableCell2;
		private DevExpress.XtraReports.UI.XRTableCell xrTableCell3;
		private DevExpress.XtraReports.UI.XRCheckBox xrCheckBox1;
		}
	}
