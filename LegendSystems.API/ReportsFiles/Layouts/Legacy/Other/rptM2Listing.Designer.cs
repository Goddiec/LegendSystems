namespace LegendSystems.API.ReportsFiles.Layouts.Legacy.Other
	{
	partial class rptM2Listing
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
			this.xrLabel7 = new DevExpress.XtraReports.UI.XRLabel();
			this.xrLabel6 = new DevExpress.XtraReports.UI.XRLabel();
			this.xrLabel5 = new DevExpress.XtraReports.UI.XRLabel();
			this.xrLabel4 = new DevExpress.XtraReports.UI.XRLabel();
			this.xrLabel3 = new DevExpress.XtraReports.UI.XRLabel();
			this.xrLabel2 = new DevExpress.XtraReports.UI.XRLabel();
			this.xrLabel1 = new DevExpress.XtraReports.UI.XRLabel();
			this.ReportHeader = new DevExpress.XtraReports.UI.ReportHeaderBand();
			this.label1 = new DevExpress.XtraReports.UI.XRLabel();
			this.xrPictureBox1 = new DevExpress.XtraReports.UI.XRPictureBox();
			this.lblStoreName = new DevExpress.XtraReports.UI.XRLabel();
			this.lblPreparedBy = new DevExpress.XtraReports.UI.XRLabel();
			this.lblBranches = new DevExpress.XtraReports.UI.XRLabel();
			this.xrTable1 = new DevExpress.XtraReports.UI.XRTable();
			this.xrTableRow1 = new DevExpress.XtraReports.UI.XRTableRow();
			this.xrTableCell1 = new DevExpress.XtraReports.UI.XRTableCell();
			this.xrTableCell2 = new DevExpress.XtraReports.UI.XRTableCell();
			this.xrTableCell3 = new DevExpress.XtraReports.UI.XRTableCell();
			this.xrTableCell4 = new DevExpress.XtraReports.UI.XRTableCell();
			this.xrControlStyle1 = new DevExpress.XtraReports.UI.XRControlStyle();
			((System.ComponentModel.ISupportInitialize)(this.xrTable1)).BeginInit();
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
			this.Detail.Controls.AddRange(new DevExpress.XtraReports.UI.XRControl[] {
            this.xrLabel7,
            this.xrLabel6,
            this.xrLabel5,
            this.xrLabel4,
            this.xrLabel3,
            this.xrLabel2,
            this.xrLabel1});
			this.Detail.HeightF = 29.33333F;
			this.Detail.Name = "Detail";
			//
			// xrLabel7
			//
			this.xrLabel7.EvenStyleName = "xrControlStyle1";
			this.xrLabel7.LocationFloat = new DevExpress.Utils.PointFloat(669.7917F, 14.66662F);
			this.xrLabel7.Multiline = true;
			this.xrLabel7.Name = "xrLabel7";
			this.xrLabel7.Padding = new DevExpress.XtraPrinting.PaddingInfo(2, 2, 0, 0, 100F);
			this.xrLabel7.SizeF = new System.Drawing.SizeF(105.2083F, 14.66667F);
			//
			// xrLabel6
			//
			this.xrLabel6.EvenStyleName = "xrControlStyle1";
			this.xrLabel6.LocationFloat = new DevExpress.Utils.PointFloat(0F, 14.66662F);
			this.xrLabel6.Multiline = true;
			this.xrLabel6.Name = "xrLabel6";
			this.xrLabel6.Padding = new DevExpress.XtraPrinting.PaddingInfo(2, 2, 0, 0, 100F);
			this.xrLabel6.SizeF = new System.Drawing.SizeF(118.75F, 14.66667F);
			//
			// xrLabel5
			//
			this.xrLabel5.EvenStyleName = "xrControlStyle1";
			this.xrLabel5.ExpressionBindings.AddRange(new DevExpress.XtraReports.UI.ExpressionBinding[] {
            new DevExpress.XtraReports.UI.ExpressionBinding("BeforePrint", "Text", "[tblmultistore_1].[AreaCostPSqm]")});
			this.xrLabel5.Font = new System.Drawing.Font("Arial", 8.25F, System.Drawing.FontStyle.Regular, System.Drawing.GraphicsUnit.Point, ((byte)(0)));
			this.xrLabel5.LocationFloat = new DevExpress.Utils.PointFloat(725F, 0F);
			this.xrLabel5.Multiline = true;
			this.xrLabel5.Name = "xrLabel5";
			this.xrLabel5.Padding = new DevExpress.XtraPrinting.PaddingInfo(2, 2, 0, 0, 100F);
			this.xrLabel5.SizeF = new System.Drawing.SizeF(50F, 14.66667F);
			this.xrLabel5.StylePriority.UseFont = false;
			this.xrLabel5.Text = "xrLabel5";
			this.xrLabel5.TextAlignment = DevExpress.XtraPrinting.TextAlignment.TopRight;
			//
			// xrLabel4
			//
			this.xrLabel4.EvenStyleName = "xrControlStyle1";
			this.xrLabel4.ExpressionBindings.AddRange(new DevExpress.XtraReports.UI.ExpressionBinding[] {
            new DevExpress.XtraReports.UI.ExpressionBinding("BeforePrint", "Text", "[tblmultistore_1].[TotalArea]")});
			this.xrLabel4.Font = new System.Drawing.Font("Arial", 8.25F, System.Drawing.FontStyle.Regular, System.Drawing.GraphicsUnit.Point, ((byte)(0)));
			this.xrLabel4.LocationFloat = new DevExpress.Utils.PointFloat(669.7917F, 0F);
			this.xrLabel4.Multiline = true;
			this.xrLabel4.Name = "xrLabel4";
			this.xrLabel4.Padding = new DevExpress.XtraPrinting.PaddingInfo(2, 2, 0, 0, 100F);
			this.xrLabel4.SizeF = new System.Drawing.SizeF(55.20825F, 14.66667F);
			this.xrLabel4.StylePriority.UseFont = false;
			this.xrLabel4.StylePriority.UseTextAlignment = false;
			this.xrLabel4.Text = "xrLabel4";
			this.xrLabel4.TextAlignment = DevExpress.XtraPrinting.TextAlignment.TopRight;
			//
			// xrLabel3
			//
			this.xrLabel3.EvenStyleName = "xrControlStyle1";
			this.xrLabel3.ExpressionBindings.AddRange(new DevExpress.XtraReports.UI.ExpressionBinding[] {
            new DevExpress.XtraReports.UI.ExpressionBinding("BeforePrint", "Text", "[tblmultistore_1].[Address2]")});
			this.xrLabel3.Font = new System.Drawing.Font("Arial", 8.25F, System.Drawing.FontStyle.Regular, System.Drawing.GraphicsUnit.Point, ((byte)(0)));
			this.xrLabel3.LocationFloat = new DevExpress.Utils.PointFloat(118.75F, 14.66667F);
			this.xrLabel3.Multiline = true;
			this.xrLabel3.Name = "xrLabel3";
			this.xrLabel3.Padding = new DevExpress.XtraPrinting.PaddingInfo(2, 2, 0, 0, 100F);
			this.xrLabel3.SizeF = new System.Drawing.SizeF(551.0418F, 14.66666F);
			this.xrLabel3.StylePriority.UseFont = false;
			this.xrLabel3.Text = "xrLabel3";
			//
			// xrLabel2
			//
			this.xrLabel2.EvenStyleName = "xrControlStyle1";
			this.xrLabel2.ExpressionBindings.AddRange(new DevExpress.XtraReports.UI.ExpressionBinding[] {
            new DevExpress.XtraReports.UI.ExpressionBinding("BeforePrint", "Text", "[tblmultistore_1].[Address1]")});
			this.xrLabel2.Font = new System.Drawing.Font("Arial", 8.25F, System.Drawing.FontStyle.Regular, System.Drawing.GraphicsUnit.Point, ((byte)(0)));
			this.xrLabel2.LocationFloat = new DevExpress.Utils.PointFloat(118.75F, 0F);
			this.xrLabel2.Multiline = true;
			this.xrLabel2.Name = "xrLabel2";
			this.xrLabel2.Padding = new DevExpress.XtraPrinting.PaddingInfo(2, 2, 0, 0, 100F);
			this.xrLabel2.SizeF = new System.Drawing.SizeF(551.0418F, 14.66667F);
			this.xrLabel2.StylePriority.UseFont = false;
			this.xrLabel2.Text = "xrLabel2";
			//
			// xrLabel1
			//
			this.xrLabel1.EvenStyleName = "xrControlStyle1";
			this.xrLabel1.ExpressionBindings.AddRange(new DevExpress.XtraReports.UI.ExpressionBinding[] {
            new DevExpress.XtraReports.UI.ExpressionBinding("BeforePrint", "Text", "[tblmultistore_1].[alias]")});
			this.xrLabel1.Font = new System.Drawing.Font("Arial", 8.25F, System.Drawing.FontStyle.Regular, System.Drawing.GraphicsUnit.Point, ((byte)(0)));
			this.xrLabel1.LocationFloat = new DevExpress.Utils.PointFloat(0F, 0F);
			this.xrLabel1.Multiline = true;
			this.xrLabel1.Name = "xrLabel1";
			this.xrLabel1.Padding = new DevExpress.XtraPrinting.PaddingInfo(2, 2, 0, 0, 100F);
			this.xrLabel1.SizeF = new System.Drawing.SizeF(118.75F, 14.66667F);
			this.xrLabel1.StylePriority.UseFont = false;
			this.xrLabel1.Text = "xrLabel1";
			//

			// ReportHeader
			//
			this.ReportHeader.Controls.AddRange(new DevExpress.XtraReports.UI.XRControl[] {
            this.label1,
            this.xrPictureBox1,
            this.lblStoreName,
            this.lblPreparedBy,
            this.lblBranches,
            this.xrTable1});
			this.ReportHeader.HeightF = 114.1667F;
			this.ReportHeader.Name = "ReportHeader";
			//
			// label1
			//
			this.label1.Font = new System.Drawing.Font("Arial", 11.25F, System.Drawing.FontStyle.Bold, System.Drawing.GraphicsUnit.Point, ((byte)(0)));
			this.label1.ForeColor = System.Drawing.Color.Black;
			this.label1.LocationFloat = new DevExpress.Utils.PointFloat(0F, 0F);
			this.label1.Name = "label1";
			this.label1.SizeF = new System.Drawing.SizeF(546.4166F, 30.49999F);
			this.label1.StylePriority.UseFont = false;
			this.label1.StylePriority.UseForeColor = false;
			this.label1.Text = "Store Square Meter Listing";
			//
			// xrPictureBox1
			//
			this.xrPictureBox1.ImageSource = global::LegendSystems.API.ReportsFiles.Layouts.LegacyReportImages.LoadDefaultLogo();
			this.xrPictureBox1.LocationFloat = new DevExpress.Utils.PointFloat(557.2916F, 1.333364F);
			this.xrPictureBox1.Name = "xrPictureBox1";
			this.xrPictureBox1.SizeF = new System.Drawing.SizeF(217.7084F, 98.16666F);
			this.xrPictureBox1.Sizing = DevExpress.XtraPrinting.ImageSizeMode.ZoomImage;
			//
			// lblStoreName
			//
			this.lblStoreName.Font = new System.Drawing.Font("Arial", 9.75F, System.Drawing.FontStyle.Bold);
			this.lblStoreName.LocationFloat = new DevExpress.Utils.PointFloat(0F, 30.50003F);
			this.lblStoreName.Multiline = true;
			this.lblStoreName.Name = "lblStoreName";
			this.lblStoreName.Padding = new DevExpress.XtraPrinting.PaddingInfo(2, 2, 0, 0, 100F);
			this.lblStoreName.SizeF = new System.Drawing.SizeF(548.1666F, 23F);
			this.lblStoreName.StylePriority.UseFont = false;
			this.lblStoreName.StylePriority.UseTextAlignment = false;
			this.lblStoreName.TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleLeft;
			//
			// lblPreparedBy
			//
			this.lblPreparedBy.Font = new System.Drawing.Font("Arial", 9.75F, System.Drawing.FontStyle.Bold);
			this.lblPreparedBy.LocationFloat = new DevExpress.Utils.PointFloat(0F, 53.50003F);
			this.lblPreparedBy.Multiline = true;
			this.lblPreparedBy.Name = "lblPreparedBy";
			this.lblPreparedBy.Padding = new DevExpress.XtraPrinting.PaddingInfo(2, 2, 0, 0, 100F);
			this.lblPreparedBy.SizeF = new System.Drawing.SizeF(548.1666F, 23F);
			this.lblPreparedBy.StylePriority.UseFont = false;
			this.lblPreparedBy.StylePriority.UseTextAlignment = false;
			this.lblPreparedBy.TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleLeft;
			//
			// lblBranches
			//
			this.lblBranches.Font = new System.Drawing.Font("Arial", 9.75F, System.Drawing.FontStyle.Bold);
			this.lblBranches.LocationFloat = new DevExpress.Utils.PointFloat(0F, 76.50003F);
			this.lblBranches.Multiline = true;
			this.lblBranches.Name = "lblBranches";
			this.lblBranches.Padding = new DevExpress.XtraPrinting.PaddingInfo(2, 2, 0, 0, 100F);
			this.lblBranches.SizeF = new System.Drawing.SizeF(548.1666F, 23F);
			this.lblBranches.StylePriority.UseFont = false;
			this.lblBranches.StylePriority.UseTextAlignment = false;
			this.lblBranches.TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleLeft;
			//
			// xrTable1
			//
			this.xrTable1.LocationFloat = new DevExpress.Utils.PointFloat(0F, 99.50003F);
			this.xrTable1.Name = "xrTable1";
			this.xrTable1.Rows.AddRange(new DevExpress.XtraReports.UI.XRTableRow[] {
            this.xrTableRow1});
			this.xrTable1.SizeF = new System.Drawing.SizeF(775F, 14.66668F);
			//
			// xrTableRow1
			//
			this.xrTableRow1.Cells.AddRange(new DevExpress.XtraReports.UI.XRTableCell[] {
            this.xrTableCell1,
            this.xrTableCell2,
            this.xrTableCell3,
            this.xrTableCell4});
			this.xrTableRow1.Name = "xrTableRow1";
			this.xrTableRow1.Weight = 1.5681804586059755D;
			//
			// xrTableCell1
			//
			this.xrTableCell1.Borders = DevExpress.XtraPrinting.BorderSide.Bottom;
			this.xrTableCell1.BorderWidth = 2F;
			this.xrTableCell1.Font = new System.Drawing.Font("Arial", 9F, System.Drawing.FontStyle.Bold, System.Drawing.GraphicsUnit.Point, ((byte)(0)));
			this.xrTableCell1.Multiline = true;
			this.xrTableCell1.Name = "xrTableCell1";
			this.xrTableCell1.Padding = new DevExpress.XtraPrinting.PaddingInfo(2, 2, 0, 0, 96F);
			this.xrTableCell1.StylePriority.UseBorders = false;
			this.xrTableCell1.StylePriority.UseBorderWidth = false;
			this.xrTableCell1.StylePriority.UseFont = false;
			this.xrTableCell1.StylePriority.UseTextAlignment = false;
			this.xrTableCell1.Text = "Store";
			this.xrTableCell1.TextAlignment = DevExpress.XtraPrinting.TextAlignment.BottomLeft;
			this.xrTableCell1.Weight = 118.74999237060547D;
			//
			// xrTableCell2
			//
			this.xrTableCell2.Borders = DevExpress.XtraPrinting.BorderSide.Bottom;
			this.xrTableCell2.BorderWidth = 2F;
			this.xrTableCell2.Font = new System.Drawing.Font("Arial", 9F, System.Drawing.FontStyle.Bold, System.Drawing.GraphicsUnit.Point, ((byte)(0)));
			this.xrTableCell2.Multiline = true;
			this.xrTableCell2.Name = "xrTableCell2";
			this.xrTableCell2.Padding = new DevExpress.XtraPrinting.PaddingInfo(2, 2, 0, 0, 100F);
			this.xrTableCell2.StylePriority.UseBorders = false;
			this.xrTableCell2.StylePriority.UseBorderWidth = false;
			this.xrTableCell2.StylePriority.UseFont = false;
			this.xrTableCell2.StylePriority.UseTextAlignment = false;
			this.xrTableCell2.Text = "Address";
			this.xrTableCell2.TextAlignment = DevExpress.XtraPrinting.TextAlignment.BottomLeft;
			this.xrTableCell2.Weight = 551.041748046875D;
			//
			// xrTableCell3
			//
			this.xrTableCell3.Borders = DevExpress.XtraPrinting.BorderSide.Bottom;
			this.xrTableCell3.BorderWidth = 2F;
			this.xrTableCell3.Font = new System.Drawing.Font("Arial", 9F, System.Drawing.FontStyle.Bold, System.Drawing.GraphicsUnit.Point, ((byte)(0)));
			this.xrTableCell3.Multiline = true;
			this.xrTableCell3.Name = "xrTableCell3";
			this.xrTableCell3.Padding = new DevExpress.XtraPrinting.PaddingInfo(2, 2, 0, 0, 100F);
			this.xrTableCell3.StylePriority.UseBorders = false;
			this.xrTableCell3.StylePriority.UseBorderWidth = false;
			this.xrTableCell3.StylePriority.UseFont = false;
			this.xrTableCell3.StylePriority.UseTextAlignment = false;
			this.xrTableCell3.Text = "M2";
			this.xrTableCell3.TextAlignment = DevExpress.XtraPrinting.TextAlignment.BottomRight;
			this.xrTableCell3.Weight = 55.208251953125D;
			//
			// xrTableCell4
			//
			this.xrTableCell4.Borders = DevExpress.XtraPrinting.BorderSide.Bottom;
			this.xrTableCell4.BorderWidth = 2F;
			this.xrTableCell4.Font = new System.Drawing.Font("Arial", 9F, System.Drawing.FontStyle.Bold, System.Drawing.GraphicsUnit.Point, ((byte)(0)));
			this.xrTableCell4.Multiline = true;
			this.xrTableCell4.Name = "xrTableCell4";
			this.xrTableCell4.Padding = new DevExpress.XtraPrinting.PaddingInfo(2, 2, 0, 0, 100F);
			this.xrTableCell4.StylePriority.UseBorders = false;
			this.xrTableCell4.StylePriority.UseBorderWidth = false;
			this.xrTableCell4.StylePriority.UseFont = false;
			this.xrTableCell4.StylePriority.UseTextAlignment = false;
			this.xrTableCell4.Text = "Cost per M2";
			this.xrTableCell4.TextAlignment = DevExpress.XtraPrinting.TextAlignment.BottomRight;
			this.xrTableCell4.Weight = 50D;
			//
			// xrControlStyle1
			//
			this.xrControlStyle1.BackColor = System.Drawing.Color.WhiteSmoke;
			this.xrControlStyle1.Name = "xrControlStyle1";
			this.xrControlStyle1.Padding = new DevExpress.XtraPrinting.PaddingInfo(2, 2, 0, 0, 100F);
			//
			// rptM2Listing
			//
			this.Bands.AddRange(new DevExpress.XtraReports.UI.Band[] {
            this.TopMargin,
            this.BottomMargin,
            this.Detail,
            this.ReportHeader});
			this.Font = new System.Drawing.Font("Arial", 9.75F);
			this.Margins = new System.Drawing.Printing.Margins(26, 26, 26, 26);
			this.PageHeight = 1169;
			this.PageWidth = 827;
			this.PaperKind = System.Drawing.Printing.PaperKind.A4;
			this.StyleSheet.AddRange(new DevExpress.XtraReports.UI.XRControlStyle[] {
            this.xrControlStyle1});
			this.Version = "22.1";
			((System.ComponentModel.ISupportInitialize)(this.xrTable1)).EndInit();
			((System.ComponentModel.ISupportInitialize)(this)).EndInit();

			}

		#endregion

		private DevExpress.XtraReports.UI.TopMarginBand TopMargin;
		private DevExpress.XtraReports.UI.BottomMarginBand BottomMargin;
		private DevExpress.XtraReports.UI.DetailBand Detail;
		private DevExpress.XtraReports.UI.XRLabel xrLabel5;
		private DevExpress.XtraReports.UI.XRLabel xrLabel4;
		private DevExpress.XtraReports.UI.XRLabel xrLabel3;
		private DevExpress.XtraReports.UI.XRLabel xrLabel2;
		private DevExpress.XtraReports.UI.XRLabel xrLabel1;
		private DevExpress.XtraReports.UI.ReportHeaderBand ReportHeader;
		public DevExpress.XtraReports.UI.XRLabel label1;
		public DevExpress.XtraReports.UI.XRPictureBox xrPictureBox1;
		public DevExpress.XtraReports.UI.XRLabel lblStoreName;
		public DevExpress.XtraReports.UI.XRLabel lblPreparedBy;
		public DevExpress.XtraReports.UI.XRLabel lblBranches;
		private DevExpress.XtraReports.UI.XRLabel xrLabel7;
		private DevExpress.XtraReports.UI.XRLabel xrLabel6;
		private DevExpress.XtraReports.UI.XRTable xrTable1;
		private DevExpress.XtraReports.UI.XRTableRow xrTableRow1;
		private DevExpress.XtraReports.UI.XRTableCell xrTableCell1;
		private DevExpress.XtraReports.UI.XRTableCell xrTableCell2;
		private DevExpress.XtraReports.UI.XRTableCell xrTableCell3;
		private DevExpress.XtraReports.UI.XRTableCell xrTableCell4;
		private DevExpress.XtraReports.UI.XRControlStyle xrControlStyle1;
		}
	}
