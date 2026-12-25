namespace LegendSystems.API.ReportsFiles.Layouts.Legacy.Sales
	{
	partial class rptSalestoCost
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
			DevExpress.XtraCharts.XYDiagram xyDiagram1 = new DevExpress.XtraCharts.XYDiagram();
			DevExpress.XtraCharts.Series series1 = new DevExpress.XtraCharts.Series();
			DevExpress.XtraCharts.LineSeriesView lineSeriesView1 = new DevExpress.XtraCharts.LineSeriesView();
			DevExpress.XtraCharts.Series series2 = new DevExpress.XtraCharts.Series();
			DevExpress.XtraCharts.LineSeriesView lineSeriesView2 = new DevExpress.XtraCharts.LineSeriesView();
			DevExpress.XtraCharts.Series series3 = new DevExpress.XtraCharts.Series();
			DevExpress.XtraCharts.LineSeriesView lineSeriesView3 = new DevExpress.XtraCharts.LineSeriesView();
			DevExpress.XtraCharts.LineSeriesView lineSeriesView4 = new DevExpress.XtraCharts.LineSeriesView();
			this.TopMargin = new DevExpress.XtraReports.UI.TopMarginBand();
			this.BottomMargin = new DevExpress.XtraReports.UI.BottomMarginBand();
			this.Detail = new DevExpress.XtraReports.UI.DetailBand();
			this.xrChart1 = new DevExpress.XtraReports.UI.XRChart();
			this.ReportFooter = new DevExpress.XtraReports.UI.ReportFooterBand();
			((System.ComponentModel.ISupportInitialize)(this.xrChart1)).BeginInit();
			((System.ComponentModel.ISupportInitialize)(xyDiagram1)).BeginInit();
			((System.ComponentModel.ISupportInitialize)(series1)).BeginInit();
			((System.ComponentModel.ISupportInitialize)(lineSeriesView1)).BeginInit();
			((System.ComponentModel.ISupportInitialize)(series2)).BeginInit();
			((System.ComponentModel.ISupportInitialize)(lineSeriesView2)).BeginInit();
			((System.ComponentModel.ISupportInitialize)(series3)).BeginInit();
			((System.ComponentModel.ISupportInitialize)(lineSeriesView3)).BeginInit();
			((System.ComponentModel.ISupportInitialize)(lineSeriesView4)).BeginInit();
			((System.ComponentModel.ISupportInitialize)(this)).BeginInit();
			//
			// TopMargin
			//
			this.TopMargin.HeightF = 26F;
			this.TopMargin.Name = "TopMargin";
			//
			// BottomMargin
			//
			this.BottomMargin.HeightF = 26F;
			this.BottomMargin.Name = "BottomMargin";
			//
			// Detail
			//
			this.Detail.HeightF = 0F;
			this.Detail.Name = "Detail";
			//

			// xrChart1
			//
			this.xrChart1.BorderColor = System.Drawing.Color.Black;
			this.xrChart1.Borders = DevExpress.XtraPrinting.BorderSide.None;
			this.DataSourceDemanded += (_, _) => this.xrChart1.DataSource = this.DataSource;
			xyDiagram1.AxisX.VisibleInPanesSerializable = "-1";
			xyDiagram1.AxisY.VisibleInPanesSerializable = "-1";
			xyDiagram1.DefaultPane.EnableAxisXScrolling = DevExpress.Utils.DefaultBoolean.False;
			xyDiagram1.DefaultPane.EnableAxisXZooming = DevExpress.Utils.DefaultBoolean.False;
			xyDiagram1.DefaultPane.EnableAxisYScrolling = DevExpress.Utils.DefaultBoolean.False;
			xyDiagram1.DefaultPane.EnableAxisYZooming = DevExpress.Utils.DefaultBoolean.False;
			this.xrChart1.Diagram = xyDiagram1;
			this.xrChart1.Legend.AlignmentHorizontal = DevExpress.XtraCharts.LegendAlignmentHorizontal.Left;
			this.xrChart1.Legend.Visibility = DevExpress.Utils.DefaultBoolean.True;
			this.xrChart1.LocationFloat = new DevExpress.Utils.PointFloat(0F, 0F);
			this.xrChart1.Name = "xrChart1";
			series1.ArgumentDataMember = "Query.month";
			series1.Name = "Sales";
			series1.ValueDataMembersSerializable = "Query.sales_total";
			lineSeriesView1.LineMarkerOptions.Size = 8;
			series1.View = lineSeriesView1;
			series2.ArgumentDataMember = "Query.month";
			series2.Name = "Avg COS";
			series2.ValueDataMembersSerializable = "Query.cos_total";
			lineSeriesView2.LineMarkerOptions.Size = 8;
			series2.View = lineSeriesView2;
			series3.ArgumentDataMember = "Query.month";
			series3.Name = "Actual Purchases";
			series3.ValueDataMembersSerializable = "Query.actual_purchases";
			lineSeriesView3.LineMarkerOptions.Size = 8;
			series3.View = lineSeriesView3;
			this.xrChart1.SeriesSerializable = new DevExpress.XtraCharts.Series[] {
        series1,
        series2,
        series3};
			lineSeriesView4.LineMarkerOptions.Size = 8;
			this.xrChart1.SeriesTemplate.View = lineSeriesView4;
			this.xrChart1.SizeF = new System.Drawing.SizeF(1117F, 521.9583F);
			//
			// ReportFooter
			//
			this.ReportFooter.Controls.AddRange(new DevExpress.XtraReports.UI.XRControl[] {
            this.xrChart1});
			this.ReportFooter.HeightF = 521.9583F;
			this.ReportFooter.Name = "ReportFooter";
			//
			// rptSalestoCost
			//
			this.Bands.AddRange(new DevExpress.XtraReports.UI.Band[] {
            this.TopMargin,
            this.BottomMargin,
            this.Detail,
            this.ReportFooter});
			this.DataMember = "Query";
			this.Font = new System.Drawing.Font("Arial", 9.75F);
			this.Landscape = true;
			this.Margins = new System.Drawing.Printing.Margins(26, 26, 26, 26);
			this.PageHeight = 827;
			this.PageWidth = 1169;
			this.PaperKind = System.Drawing.Printing.PaperKind.A4;
			this.Version = "22.1";
			((System.ComponentModel.ISupportInitialize)(xyDiagram1)).EndInit();
			((System.ComponentModel.ISupportInitialize)(lineSeriesView1)).EndInit();
			((System.ComponentModel.ISupportInitialize)(series1)).EndInit();
			((System.ComponentModel.ISupportInitialize)(lineSeriesView2)).EndInit();
			((System.ComponentModel.ISupportInitialize)(series2)).EndInit();
			((System.ComponentModel.ISupportInitialize)(lineSeriesView3)).EndInit();
			((System.ComponentModel.ISupportInitialize)(series3)).EndInit();
			((System.ComponentModel.ISupportInitialize)(lineSeriesView4)).EndInit();
			((System.ComponentModel.ISupportInitialize)(this.xrChart1)).EndInit();
			((System.ComponentModel.ISupportInitialize)(this)).EndInit();

			}

		#endregion

		private DevExpress.XtraReports.UI.TopMarginBand TopMargin;
		private DevExpress.XtraReports.UI.BottomMarginBand BottomMargin;
		private DevExpress.XtraReports.UI.DetailBand Detail;
		private DevExpress.XtraReports.UI.XRChart xrChart1;
		private DevExpress.XtraReports.UI.ReportFooterBand ReportFooter;
		}
	}
