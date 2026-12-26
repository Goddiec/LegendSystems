namespace LegendSystems.API.ReportsFiles.Layouts.Legacy.Manufacturing
	{
	partial class bom_listing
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
			this.GroupHeader1 = new DevExpress.XtraReports.UI.GroupHeaderBand();
			this.GroupHeader3 = new DevExpress.XtraReports.UI.GroupHeaderBand();
			this.pageInfo2 = new DevExpress.XtraReports.UI.XRPageInfo();
			this.pageInfo1 = new DevExpress.XtraReports.UI.XRPageInfo();
			this.xrLabel2 = new DevExpress.XtraReports.UI.XRLabel();
			this.lblVersion = new DevExpress.XtraReports.UI.XRLabel();
			this.label1 = new DevExpress.XtraReports.UI.XRLabel();
			this.xrPictureBox1 = new DevExpress.XtraReports.UI.XRPictureBox();
			this.lblStoreName = new DevExpress.XtraReports.UI.XRLabel();
			this.lblPreparedBy = new DevExpress.XtraReports.UI.XRLabel();
			this.lblBranches = new DevExpress.XtraReports.UI.XRLabel();
			this.xrTable4 = new DevExpress.XtraReports.UI.XRTable();
			this.xrTableRow4 = new DevExpress.XtraReports.UI.XRTableRow();
			this.xrTableCell21 = new DevExpress.XtraReports.UI.XRTableCell();
			this.xrTableCell22 = new DevExpress.XtraReports.UI.XRTableCell();
			this.xrTableCell23 = new DevExpress.XtraReports.UI.XRTableCell();
			this.xrTableCell24 = new DevExpress.XtraReports.UI.XRTableCell();
			this.xrTableCell25 = new DevExpress.XtraReports.UI.XRTableCell();
			this.xrLine1 = new DevExpress.XtraReports.UI.XRLine();
			this.table1 = new DevExpress.XtraReports.UI.XRTable();
			this.tableRow1 = new DevExpress.XtraReports.UI.XRTableRow();
			this.tableCell1 = new DevExpress.XtraReports.UI.XRTableCell();
			this.xrTable1 = new DevExpress.XtraReports.UI.XRTable();
			this.xrTableRow1 = new DevExpress.XtraReports.UI.XRTableRow();
			this.xrTableCell1 = new DevExpress.XtraReports.UI.XRTableCell();
			this.xrTableCell2 = new DevExpress.XtraReports.UI.XRTableCell();
			this.xrTableCell3 = new DevExpress.XtraReports.UI.XRTableCell();
			this.xrTableCell11 = new DevExpress.XtraReports.UI.XRTableCell();
			this.xrTableCell12 = new DevExpress.XtraReports.UI.XRTableCell();
			this.GroupFooter1 = new DevExpress.XtraReports.UI.GroupFooterBand();
			((System.ComponentModel.ISupportInitialize)(this.xrTable4)).BeginInit();
			((System.ComponentModel.ISupportInitialize)(this.table1)).BeginInit();
			((System.ComponentModel.ISupportInitialize)(this.xrTable1)).BeginInit();
			((System.ComponentModel.ISupportInitialize)(this)).BeginInit();
			//
			// TopMargin
			//
			this.TopMargin.HeightF = 25F;
			this.TopMargin.Name = "TopMargin";
			//
			// BottomMargin
			//
			this.BottomMargin.Controls.AddRange(new DevExpress.XtraReports.UI.XRControl[] {
            this.pageInfo2,
            this.pageInfo1,
            this.xrLabel2,
            this.lblVersion});
			this.BottomMargin.HeightF = 25F;
			this.BottomMargin.Name = "BottomMargin";
			//
			// Detail
			//
			this.Detail.Controls.AddRange(new DevExpress.XtraReports.UI.XRControl[] {
            this.xrTable1});
			this.Detail.HeightF = 16.1667F;
			this.Detail.Name = "Detail";
			//
			// ReportHeader
			//
			this.ReportHeader.Controls.AddRange(new DevExpress.XtraReports.UI.XRControl[] {
            this.label1,
            this.xrPictureBox1,
            this.lblStoreName,
            this.lblPreparedBy,
            this.lblBranches});
			this.ReportHeader.Name = "ReportHeader";
			//
			// GroupHeader1
			//
			this.GroupHeader1.Controls.AddRange(new DevExpress.XtraReports.UI.XRControl[] {
            this.table1});
			this.GroupHeader1.GroupFields.AddRange(new DevExpress.XtraReports.UI.GroupField[] {
            new DevExpress.XtraReports.UI.GroupField("bomcode", DevExpress.XtraReports.UI.XRColumnSortOrder.Ascending)});
			this.GroupHeader1.GroupUnion = DevExpress.XtraReports.UI.GroupUnion.WithFirstDetail;
			this.GroupHeader1.HeightF = 25F;
			this.GroupHeader1.Name = "GroupHeader1";
			//
			// GroupHeader3
			//
			this.GroupHeader3.Controls.AddRange(new DevExpress.XtraReports.UI.XRControl[] {
            this.xrTable4,
            this.xrLine1});
			this.GroupHeader3.HeightF = 19.125F;
			this.GroupHeader3.Level = 1;
			this.GroupHeader3.Name = "GroupHeader3";
			//
			// pageInfo2
			//
			this.pageInfo2.LocationFloat = new DevExpress.Utils.PointFloat(680.4167F, 0F);
			this.pageInfo2.Name = "pageInfo2";
			this.pageInfo2.SizeF = new System.Drawing.SizeF(96.58331F, 23F);
			this.pageInfo2.StylePriority.UseTextAlignment = false;
			this.pageInfo2.TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleRight;
			this.pageInfo2.TextFormatString = "Page {0} of {1}";
			//
			// pageInfo1
			//
			this.pageInfo1.LocationFloat = new DevExpress.Utils.PointFloat(0F, 0F);
			this.pageInfo1.Name = "pageInfo1";
			this.pageInfo1.PageInfo = DevExpress.XtraPrinting.PageInfo.DateTime;
			this.pageInfo1.SizeF = new System.Drawing.SizeF(119.042F, 23F);
			this.pageInfo1.StylePriority.UseTextAlignment = false;
			this.pageInfo1.TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleLeft;
			//
			// xrLabel2
			//
			this.xrLabel2.LocationFloat = new DevExpress.Utils.PointFloat(119.042F, 0F);
			this.xrLabel2.Multiline = true;
			this.xrLabel2.Name = "xrLabel2";
			this.xrLabel2.Padding = new DevExpress.XtraPrinting.PaddingInfo(2, 2, 0, 0, 100F);
			this.xrLabel2.SizeF = new System.Drawing.SizeF(412.4164F, 23F);
			this.xrLabel2.StylePriority.UseTextAlignment = false;
			this.xrLabel2.Text = "Reports - 5. Inventory - 7. Listing - 4. BOM Listing";
			this.xrLabel2.TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleLeft;
			//
			// lblVersion
			//
			this.lblVersion.LocationFloat = new DevExpress.Utils.PointFloat(531.4584F, 0F);
			this.lblVersion.Multiline = true;
			this.lblVersion.Name = "lblVersion";
			this.lblVersion.Padding = new DevExpress.XtraPrinting.PaddingInfo(2, 2, 0, 0, 100F);
			this.lblVersion.SizeF = new System.Drawing.SizeF(148.9583F, 23F);
			this.lblVersion.StylePriority.UseTextAlignment = false;
			this.lblVersion.TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleLeft;
			//
			// label1
			//
			this.label1.Font = new System.Drawing.Font("Arial", 11.25F, System.Drawing.FontStyle.Bold, System.Drawing.GraphicsUnit.Point, ((byte)(0)));
			this.label1.ForeColor = System.Drawing.Color.Black;
			this.label1.LocationFloat = new DevExpress.Utils.PointFloat(0F, 0F);
			this.label1.Name = "label1";
			this.label1.SizeF = new System.Drawing.SizeF(547.5013F, 29.79167F);
			this.label1.StylePriority.UseFont = false;
			this.label1.StylePriority.UseForeColor = false;
			this.label1.Text = "Report Title";
			//
			// xrPictureBox1
			//
			this.xrPictureBox1.ImageSource = global::LegendSystems.API.ReportsFiles.Layouts.LegacyReportImages.LoadDefaultLogo();
			this.xrPictureBox1.LocationFloat = new DevExpress.Utils.PointFloat(551.3334F, 1.333364F);
			this.xrPictureBox1.Name = "xrPictureBox1";
			this.xrPictureBox1.SizeF = new System.Drawing.SizeF(225.6667F, 97.45827F);
			this.xrPictureBox1.Sizing = DevExpress.XtraPrinting.ImageSizeMode.ZoomImage;
			//
			// lblStoreName
			//
			this.lblStoreName.LocationFloat = new DevExpress.Utils.PointFloat(0F, 29.79164F);
			this.lblStoreName.Multiline = true;
			this.lblStoreName.Name = "lblStoreName";
			this.lblStoreName.Padding = new DevExpress.XtraPrinting.PaddingInfo(2, 2, 0, 0, 100F);
			this.lblStoreName.SizeF = new System.Drawing.SizeF(547.1067F, 23F);
			this.lblStoreName.StylePriority.UseTextAlignment = false;
			this.lblStoreName.TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleLeft;
			//
			// lblPreparedBy
			//
			this.lblPreparedBy.LocationFloat = new DevExpress.Utils.PointFloat(0F, 52.79164F);
			this.lblPreparedBy.Multiline = true;
			this.lblPreparedBy.Name = "lblPreparedBy";
			this.lblPreparedBy.Padding = new DevExpress.XtraPrinting.PaddingInfo(2, 2, 0, 0, 100F);
			this.lblPreparedBy.SizeF = new System.Drawing.SizeF(547.1067F, 23F);
			this.lblPreparedBy.StylePriority.UseTextAlignment = false;
			this.lblPreparedBy.TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleLeft;
			//
			// lblBranches
			//
			this.lblBranches.LocationFloat = new DevExpress.Utils.PointFloat(0.3947144F, 75.79164F);
			this.lblBranches.Multiline = true;
			this.lblBranches.Name = "lblBranches";
			this.lblBranches.Padding = new DevExpress.XtraPrinting.PaddingInfo(2, 2, 0, 0, 100F);
			this.lblBranches.SizeF = new System.Drawing.SizeF(547.1067F, 23F);
			this.lblBranches.StylePriority.UseTextAlignment = false;
			this.lblBranches.TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleLeft;
			//
			// xrTable4
			//
			this.xrTable4.Font = new System.Drawing.Font("Arial", 7.8F, System.Drawing.FontStyle.Regular, System.Drawing.GraphicsUnit.Point, ((byte)(0)));
			this.xrTable4.LocationFloat = new DevExpress.Utils.PointFloat(0.3947152F, 0F);
			this.xrTable4.Name = "xrTable4";
			this.xrTable4.Padding = new DevExpress.XtraPrinting.PaddingInfo(2, 2, 0, 0, 96F);
			this.xrTable4.Rows.AddRange(new DevExpress.XtraReports.UI.XRTableRow[] {
            this.xrTableRow4});
			this.xrTable4.SizeF = new System.Drawing.SizeF(776.6053F, 16F);
			this.xrTable4.StylePriority.UseFont = false;
			this.xrTable4.StylePriority.UseTextAlignment = false;
			this.xrTable4.TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleLeft;
			//
			// xrTableRow4
			//
			this.xrTableRow4.Cells.AddRange(new DevExpress.XtraReports.UI.XRTableCell[] {
            this.xrTableCell21,
            this.xrTableCell22,
            this.xrTableCell23,
            this.xrTableCell24,
            this.xrTableCell25});
			this.xrTableRow4.Name = "xrTableRow4";
			this.xrTableRow4.Weight = 1D;
			//
			// xrTableCell21
			//
			this.xrTableCell21.Font = new System.Drawing.Font("Arial", 8.25F, System.Drawing.FontStyle.Bold, System.Drawing.GraphicsUnit.Point, ((byte)(0)));
			this.xrTableCell21.Multiline = true;
			this.xrTableCell21.Name = "xrTableCell21";
			this.xrTableCell21.StylePriority.UseFont = false;
			this.xrTableCell21.StylePriority.UseTextAlignment = false;
			this.xrTableCell21.Text = "Item Code";
			this.xrTableCell21.TextAlignment = DevExpress.XtraPrinting.TextAlignment.BottomLeft;
			this.xrTableCell21.Weight = 0.97127719698197534D;
			//
			// xrTableCell22
			//
			this.xrTableCell22.Font = new System.Drawing.Font("Arial", 8.25F, System.Drawing.FontStyle.Bold, System.Drawing.GraphicsUnit.Point, ((byte)(0)));
			this.xrTableCell22.Multiline = true;
			this.xrTableCell22.Name = "xrTableCell22";
			this.xrTableCell22.StylePriority.UseFont = false;
			this.xrTableCell22.StylePriority.UseTextAlignment = false;
			this.xrTableCell22.Text = "Description";
			this.xrTableCell22.TextAlignment = DevExpress.XtraPrinting.TextAlignment.BottomLeft;
			this.xrTableCell22.Weight = 2.93685372657571D;
			//
			// xrTableCell23
			//
			this.xrTableCell23.Font = new System.Drawing.Font("Arial", 8.25F, System.Drawing.FontStyle.Bold, System.Drawing.GraphicsUnit.Point, ((byte)(0)));
			this.xrTableCell23.Multiline = true;
			this.xrTableCell23.Name = "xrTableCell23";
			this.xrTableCell23.StylePriority.UseFont = false;
			this.xrTableCell23.StylePriority.UseTextAlignment = false;
			this.xrTableCell23.Text = "BOM Qty";
			this.xrTableCell23.TextAlignment = DevExpress.XtraPrinting.TextAlignment.BottomRight;
			this.xrTableCell23.TextFormatString = "{0:C2}";
			this.xrTableCell23.Weight = 0.81468451767032857D;
			//
			// xrTableCell24
			//
			this.xrTableCell24.Font = new System.Drawing.Font("Arial", 8.25F, System.Drawing.FontStyle.Bold, System.Drawing.GraphicsUnit.Point, ((byte)(0)));
			this.xrTableCell24.Multiline = true;
			this.xrTableCell24.Name = "xrTableCell24";
			this.xrTableCell24.StylePriority.UseFont = false;
			this.xrTableCell24.StylePriority.UseTextAlignment = false;
			this.xrTableCell24.Text = "Ratio";
			this.xrTableCell24.TextAlignment = DevExpress.XtraPrinting.TextAlignment.BottomRight;
			this.xrTableCell24.TextFormatString = "{0:C2}";
			this.xrTableCell24.Weight = 0.81843677263177039D;
			//
			// xrTableCell25
			//
			this.xrTableCell25.Font = new System.Drawing.Font("Arial", 8.25F, System.Drawing.FontStyle.Bold, System.Drawing.GraphicsUnit.Point, ((byte)(0)));
			this.xrTableCell25.Multiline = true;
			this.xrTableCell25.Name = "xrTableCell25";
			this.xrTableCell25.StylePriority.UseFont = false;
			this.xrTableCell25.StylePriority.UseTextAlignment = false;
			this.xrTableCell25.Text = "Ratiod Qty";
			this.xrTableCell25.TextAlignment = DevExpress.XtraPrinting.TextAlignment.BottomRight;
			this.xrTableCell25.TextFormatString = "{0:C2}";
			this.xrTableCell25.Weight = 0.81623768939080332D;
			//
			// xrLine1
			//
			this.xrLine1.LineWidth = 2F;
			this.xrLine1.LocationFloat = new DevExpress.Utils.PointFloat(0F, 16F);
			this.xrLine1.Name = "xrLine1";
			this.xrLine1.SizeF = new System.Drawing.SizeF(777.0001F, 3.125F);
			//
			// table1
			//
			this.table1.LocationFloat = new DevExpress.Utils.PointFloat(0F, 0F);
			this.table1.Name = "table1";
			this.table1.Rows.AddRange(new DevExpress.XtraReports.UI.XRTableRow[] {
            this.tableRow1});
			this.table1.SizeF = new System.Drawing.SizeF(777.0001F, 25F);
			//
			// tableRow1
			//
			this.tableRow1.Cells.AddRange(new DevExpress.XtraReports.UI.XRTableCell[] {
            this.tableCell1});
			this.tableRow1.Name = "tableRow1";
			this.tableRow1.Weight = 1D;
			//
			// tableCell1
			//
			this.tableCell1.BackColor = System.Drawing.Color.White;
			this.tableCell1.BorderColor = System.Drawing.Color.Black;
			this.tableCell1.Borders = DevExpress.XtraPrinting.BorderSide.Bottom;
			this.tableCell1.BorderWidth = 3F;
			this.tableCell1.Font = new System.Drawing.Font("Arial Black", 9F, System.Drawing.FontStyle.Bold, System.Drawing.GraphicsUnit.Point, ((byte)(0)));
			this.tableCell1.ForeColor = System.Drawing.Color.Black;
			this.tableCell1.Name = "tableCell1";
			this.tableCell1.Padding = new DevExpress.XtraPrinting.PaddingInfo(6, 2, 0, 0, 100F);
			this.tableCell1.StylePriority.UseBackColor = false;
			this.tableCell1.StylePriority.UseBorderColor = false;
			this.tableCell1.StylePriority.UseBorders = false;
			this.tableCell1.StylePriority.UseBorderWidth = false;
			this.tableCell1.StylePriority.UseFont = false;
			this.tableCell1.StylePriority.UseForeColor = false;
			this.tableCell1.StylePriority.UsePadding = false;
			this.tableCell1.StylePriority.UseTextAlignment = false;
			this.tableCell1.Text = "BOM ITEM: [bomcode] - [bomdescription]";
			this.tableCell1.TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleLeft;
			this.tableCell1.Weight = 0.1621479210486779D;
			//
			// xrTable1
			//
			this.xrTable1.Font = new System.Drawing.Font("Arial", 7.8F, System.Drawing.FontStyle.Regular, System.Drawing.GraphicsUnit.Point, ((byte)(0)));
			this.xrTable1.LocationFloat = new DevExpress.Utils.PointFloat(0F, 0.1667023F);
			this.xrTable1.Name = "xrTable1";
			this.xrTable1.Padding = new DevExpress.XtraPrinting.PaddingInfo(2, 2, 0, 0, 96F);
			this.xrTable1.Rows.AddRange(new DevExpress.XtraReports.UI.XRTableRow[] {
            this.xrTableRow1});
			this.xrTable1.SizeF = new System.Drawing.SizeF(777F, 16F);
			this.xrTable1.StylePriority.UseFont = false;
			this.xrTable1.StylePriority.UseTextAlignment = false;
			this.xrTable1.TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleLeft;
			//
			// xrTableRow1
			//
			this.xrTableRow1.Cells.AddRange(new DevExpress.XtraReports.UI.XRTableCell[] {
            this.xrTableCell1,
            this.xrTableCell2,
            this.xrTableCell3,
            this.xrTableCell11,
            this.xrTableCell12});
			this.xrTableRow1.Name = "xrTableRow1";
			this.xrTableRow1.Weight = 1D;
			//
			// xrTableCell1
			//
			this.xrTableCell1.ExpressionBindings.AddRange(new DevExpress.XtraReports.UI.ExpressionBinding[] {
            new DevExpress.XtraReports.UI.ExpressionBinding("BeforePrint", "Text", "[line_item_code]")});
			this.xrTableCell1.Font = new System.Drawing.Font("Arial", 8.25F, System.Drawing.FontStyle.Regular, System.Drawing.GraphicsUnit.Point, ((byte)(0)));
			this.xrTableCell1.Multiline = true;
			this.xrTableCell1.Name = "xrTableCell1";
			this.xrTableCell1.StylePriority.UseFont = false;
			this.xrTableCell1.Text = "Item Code";
			this.xrTableCell1.Weight = 0.97605605045113242D;
			//
			// xrTableCell2
			//
			this.xrTableCell2.ExpressionBindings.AddRange(new DevExpress.XtraReports.UI.ExpressionBinding[] {
            new DevExpress.XtraReports.UI.ExpressionBinding("BeforePrint", "Text", "[line_item_description]")});
			this.xrTableCell2.Font = new System.Drawing.Font("Arial", 8.25F, System.Drawing.FontStyle.Regular, System.Drawing.GraphicsUnit.Point, ((byte)(0)));
			this.xrTableCell2.Multiline = true;
			this.xrTableCell2.Name = "xrTableCell2";
			this.xrTableCell2.StylePriority.UseFont = false;
			this.xrTableCell2.Text = "Description";
			this.xrTableCell2.Weight = 2.9415184953103428D;
			//
			// xrTableCell3
			//
			this.xrTableCell3.ExpressionBindings.AddRange(new DevExpress.XtraReports.UI.ExpressionBinding[] {
            new DevExpress.XtraReports.UI.ExpressionBinding("BeforePrint", "Text", "[line_qty]")});
			this.xrTableCell3.Font = new System.Drawing.Font("Arial", 8.25F, System.Drawing.FontStyle.Regular, System.Drawing.GraphicsUnit.Point, ((byte)(0)));
			this.xrTableCell3.Multiline = true;
			this.xrTableCell3.Name = "xrTableCell3";
			this.xrTableCell3.StylePriority.UseFont = false;
			this.xrTableCell3.StylePriority.UseTextAlignment = false;
			this.xrTableCell3.Text = "Selling Excl";
			this.xrTableCell3.TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleRight;
			this.xrTableCell3.TextFormatString = "{0:N3}";
			this.xrTableCell3.Weight = 0.81597854976271822D;
			//
			// xrTableCell11
			//
			this.xrTableCell11.ExpressionBindings.AddRange(new DevExpress.XtraReports.UI.ExpressionBinding[] {
            new DevExpress.XtraReports.UI.ExpressionBinding("BeforePrint", "Text", "[line_ratio]")});
			this.xrTableCell11.Font = new System.Drawing.Font("Arial", 8.25F, System.Drawing.FontStyle.Regular, System.Drawing.GraphicsUnit.Point, ((byte)(0)));
			this.xrTableCell11.Multiline = true;
			this.xrTableCell11.Name = "xrTableCell11";
			this.xrTableCell11.StylePriority.UseFont = false;
			this.xrTableCell11.StylePriority.UseTextAlignment = false;
			this.xrTableCell11.Text = "Selling Incl";
			this.xrTableCell11.TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleRight;
			this.xrTableCell11.TextFormatString = "{0:N3}";
			this.xrTableCell11.Weight = 0.81973607591333841D;
			//
			// xrTableCell12
			//
			this.xrTableCell12.ExpressionBindings.AddRange(new DevExpress.XtraReports.UI.ExpressionBinding[] {
            new DevExpress.XtraReports.UI.ExpressionBinding("BeforePrint", "Text", "[line_used_qty]")});
			this.xrTableCell12.Font = new System.Drawing.Font("Arial", 8.25F, System.Drawing.FontStyle.Regular, System.Drawing.GraphicsUnit.Point, ((byte)(0)));
			this.xrTableCell12.Multiline = true;
			this.xrTableCell12.Name = "xrTableCell12";
			this.xrTableCell12.StylePriority.UseFont = false;
			this.xrTableCell12.StylePriority.UseTextAlignment = false;
			this.xrTableCell12.Text = "Last Cost";
			this.xrTableCell12.TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleRight;
			this.xrTableCell12.TextFormatString = "{0:N3}";
			this.xrTableCell12.Weight = 0.81753403998347052D;
			//

			// GroupFooter1
			//
			this.GroupFooter1.HeightF = 9.972126F;
			this.GroupFooter1.Name = "GroupFooter1";
			//
			// bom_listing
			//
			this.Bands.AddRange(new DevExpress.XtraReports.UI.Band[] {
            this.TopMargin,
            this.BottomMargin,
            this.Detail,
            this.ReportHeader,
            this.GroupHeader1,
            this.GroupHeader3,
            this.GroupFooter1});
			this.Font = new System.Drawing.Font("Arial", 9.75F);
			this.Margins = new System.Drawing.Printing.Margins(25, 24, 25, 25);
			this.PageHeight = 1169;
			this.PageWidth = 827;
			this.PaperKind = System.Drawing.Printing.PaperKind.A4;
			this.Version = "22.1";
			((System.ComponentModel.ISupportInitialize)(this.xrTable4)).EndInit();
			((System.ComponentModel.ISupportInitialize)(this.table1)).EndInit();
			((System.ComponentModel.ISupportInitialize)(this.xrTable1)).EndInit();
			((System.ComponentModel.ISupportInitialize)(this)).EndInit();

			}

		#endregion

		private DevExpress.XtraReports.UI.TopMarginBand TopMargin;
		private DevExpress.XtraReports.UI.BottomMarginBand BottomMargin;
		private DevExpress.XtraReports.UI.DetailBand Detail;
		private DevExpress.XtraReports.UI.ReportHeaderBand ReportHeader;
		private DevExpress.XtraReports.UI.GroupHeaderBand GroupHeader1;
		private DevExpress.XtraReports.UI.GroupHeaderBand GroupHeader3;
		private DevExpress.XtraReports.UI.XRPageInfo pageInfo2;
		private DevExpress.XtraReports.UI.XRPageInfo pageInfo1;
		private DevExpress.XtraReports.UI.XRLabel xrLabel2;
		public DevExpress.XtraReports.UI.XRLabel lblVersion;
		public DevExpress.XtraReports.UI.XRLabel label1;
		public DevExpress.XtraReports.UI.XRPictureBox xrPictureBox1;
		public DevExpress.XtraReports.UI.XRLabel lblStoreName;
		public DevExpress.XtraReports.UI.XRLabel lblPreparedBy;
		public DevExpress.XtraReports.UI.XRLabel lblBranches;
		private DevExpress.XtraReports.UI.XRTable xrTable4;
		private DevExpress.XtraReports.UI.XRTableRow xrTableRow4;
		public DevExpress.XtraReports.UI.XRTableCell xrTableCell21;
		public DevExpress.XtraReports.UI.XRTableCell xrTableCell22;
		public DevExpress.XtraReports.UI.XRTableCell xrTableCell23;
		public DevExpress.XtraReports.UI.XRTableCell xrTableCell24;
		public DevExpress.XtraReports.UI.XRTableCell xrTableCell25;
		private DevExpress.XtraReports.UI.XRLine xrLine1;
		private DevExpress.XtraReports.UI.XRTable table1;
		private DevExpress.XtraReports.UI.XRTableRow tableRow1;
		private DevExpress.XtraReports.UI.XRTableCell tableCell1;
		private DevExpress.XtraReports.UI.XRTable xrTable1;
		private DevExpress.XtraReports.UI.XRTableRow xrTableRow1;
		public DevExpress.XtraReports.UI.XRTableCell xrTableCell1;
		public DevExpress.XtraReports.UI.XRTableCell xrTableCell2;
		public DevExpress.XtraReports.UI.XRTableCell xrTableCell3;
		public DevExpress.XtraReports.UI.XRTableCell xrTableCell11;
		public DevExpress.XtraReports.UI.XRTableCell xrTableCell12;
		private DevExpress.XtraReports.UI.GroupFooterBand GroupFooter1;
		}
	}
