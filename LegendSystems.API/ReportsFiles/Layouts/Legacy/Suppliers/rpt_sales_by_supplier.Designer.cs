namespace LegendSystems.API.ReportsFiles.Layouts.Legacy.Suppliers
	{
	partial class rpt_sales_by_supplier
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
            this.lblGpperc = new DevExpress.XtraReports.UI.XRLabel();
            this.lblGpAmnt = new DevExpress.XtraReports.UI.XRLabel();
            this.lblCostTotal = new DevExpress.XtraReports.UI.XRLabel();
            this.lblInclTotal = new DevExpress.XtraReports.UI.XRLabel();
            this.lblSoh = new DevExpress.XtraReports.UI.XRLabel();
            this.lblQtySold = new DevExpress.XtraReports.UI.XRLabel();
            this.lblItem = new DevExpress.XtraReports.UI.XRLabel();
            this.ReportHeader = new DevExpress.XtraReports.UI.ReportHeaderBand();
            this.label1 = new DevExpress.XtraReports.UI.XRLabel();
            this.xrPictureBox1 = new DevExpress.XtraReports.UI.XRPictureBox();
            this.lblStoreName = new DevExpress.XtraReports.UI.XRLabel();
            this.lblPreparedBy = new DevExpress.XtraReports.UI.XRLabel();
            this.lblBranches = new DevExpress.XtraReports.UI.XRLabel();
            this.xrTable2 = new DevExpress.XtraReports.UI.XRTable();
            this.xrTableRow2 = new DevExpress.XtraReports.UI.XRTableRow();
            this.xrTableCell1 = new DevExpress.XtraReports.UI.XRTableCell();
            this.xrTableCell7 = new DevExpress.XtraReports.UI.XRTableCell();
            this.xrTableCell2 = new DevExpress.XtraReports.UI.XRTableCell();
            this.xrTableCell3 = new DevExpress.XtraReports.UI.XRTableCell();
            this.xrTableCell4 = new DevExpress.XtraReports.UI.XRTableCell();
            this.xrTableCell5 = new DevExpress.XtraReports.UI.XRTableCell();
            this.xrTableCell6 = new DevExpress.XtraReports.UI.XRTableCell();
            this.xrLabel2 = new DevExpress.XtraReports.UI.XRLabel();
            this.GroupHeader1 = new DevExpress.XtraReports.UI.GroupHeaderBand();
            this.xrLabel1 = new DevExpress.XtraReports.UI.XRLabel();
            this.GroupHeader2 = new DevExpress.XtraReports.UI.GroupHeaderBand();
            this.table2 = new DevExpress.XtraReports.UI.XRTable();
            this.tableRow2 = new DevExpress.XtraReports.UI.XRTableRow();
            this.tableCell3 = new DevExpress.XtraReports.UI.XRTableCell();
            this.GroupFooter1 = new DevExpress.XtraReports.UI.GroupFooterBand();
            this.xrTable1 = new DevExpress.XtraReports.UI.XRTable();
            this.xrTableRow1 = new DevExpress.XtraReports.UI.XRTableRow();
            this.xrTableCell11 = new DevExpress.XtraReports.UI.XRTableCell();
            this.xrTableCell8 = new DevExpress.XtraReports.UI.XRTableCell();
            this.xrTableCell12 = new DevExpress.XtraReports.UI.XRTableCell();
            this.xrTableCell9 = new DevExpress.XtraReports.UI.XRTableCell();
            this.xrTableCell10 = new DevExpress.XtraReports.UI.XRTableCell();
            this.PageHeader = new DevExpress.XtraReports.UI.PageHeaderBand();
            ((System.ComponentModel.ISupportInitialize)(this.xrTable2)).BeginInit();
            ((System.ComponentModel.ISupportInitialize)(this.table2)).BeginInit();
            ((System.ComponentModel.ISupportInitialize)(this.xrTable1)).BeginInit();
            ((System.ComponentModel.ISupportInitialize)(this)).BeginInit();
            //
            // TopMargin
            //
            this.TopMargin.Name = "TopMargin";
            //
            // BottomMargin
            //
            this.BottomMargin.Name = "BottomMargin";
            //
            // Detail
            //
            this.Detail.Controls.AddRange(new DevExpress.XtraReports.UI.XRControl[] {
            this.lblGpperc,
            this.lblGpAmnt,
            this.lblCostTotal,
            this.lblInclTotal,
            this.lblSoh,
            this.lblQtySold,
            this.lblItem});
            this.Detail.Name = "Detail";
            //
            // lblGpperc
            //
            this.lblGpperc.ExpressionBindings.AddRange(new DevExpress.XtraReports.UI.ExpressionBinding[] {
            new DevExpress.XtraReports.UI.ExpressionBinding("BeforePrint", "Text", "[gpperc]")});
            this.lblGpperc.Multiline = true;
            this.lblGpperc.Name = "lblGpperc";
            this.lblGpperc.Padding = new DevExpress.XtraPrinting.PaddingInfo(2, 2, 0, 0, 100F);
            this.lblGpperc.TextAlignment = DevExpress.XtraPrinting.TextAlignment.TopRight;
            //
            // lblGpAmnt
            //
            this.lblGpAmnt.ExpressionBindings.AddRange(new DevExpress.XtraReports.UI.ExpressionBinding[] {
            new DevExpress.XtraReports.UI.ExpressionBinding("BeforePrint", "Text", "[gpamnt]")});
            this.lblGpAmnt.Multiline = true;
            this.lblGpAmnt.Name = "lblGpAmnt";
            this.lblGpAmnt.Padding = new DevExpress.XtraPrinting.PaddingInfo(2, 2, 0, 0, 100F);
            this.lblGpAmnt.TextAlignment = DevExpress.XtraPrinting.TextAlignment.TopRight;
            //
            // lblCostTotal
            //
            this.lblCostTotal.ExpressionBindings.AddRange(new DevExpress.XtraReports.UI.ExpressionBinding[] {
            new DevExpress.XtraReports.UI.ExpressionBinding("BeforePrint", "Text", "[excl_price_total]")});
            this.lblCostTotal.Multiline = true;
            this.lblCostTotal.Name = "lblCostTotal";
            this.lblCostTotal.Padding = new DevExpress.XtraPrinting.PaddingInfo(2, 2, 0, 0, 100F);
            this.lblCostTotal.TextAlignment = DevExpress.XtraPrinting.TextAlignment.TopRight;
            //
            // lblInclTotal
            //
            this.lblInclTotal.ExpressionBindings.AddRange(new DevExpress.XtraReports.UI.ExpressionBinding[] {
            new DevExpress.XtraReports.UI.ExpressionBinding("BeforePrint", "Text", "[incl_total]")});
            this.lblInclTotal.Multiline = true;
            this.lblInclTotal.Name = "lblInclTotal";
            this.lblInclTotal.Padding = new DevExpress.XtraPrinting.PaddingInfo(2, 2, 0, 0, 100F);
            this.lblInclTotal.TextAlignment = DevExpress.XtraPrinting.TextAlignment.TopRight;
            //
            // lblSoh
            //
            this.lblSoh.ExpressionBindings.AddRange(new DevExpress.XtraReports.UI.ExpressionBinding[] {
            new DevExpress.XtraReports.UI.ExpressionBinding("BeforePrint", "Text", "[soh]")});
            this.lblSoh.Multiline = true;
            this.lblSoh.Name = "lblSoh";
            this.lblSoh.Padding = new DevExpress.XtraPrinting.PaddingInfo(2, 2, 0, 0, 100F);
            this.lblSoh.TextAlignment = DevExpress.XtraPrinting.TextAlignment.TopRight;
            //
            // lblQtySold
            //
            this.lblQtySold.ExpressionBindings.AddRange(new DevExpress.XtraReports.UI.ExpressionBinding[] {
            new DevExpress.XtraReports.UI.ExpressionBinding("BeforePrint", "Text", "[qty_sold]")});
            this.lblQtySold.Multiline = true;
            this.lblQtySold.Name = "lblQtySold";
            this.lblQtySold.Padding = new DevExpress.XtraPrinting.PaddingInfo(2, 2, 0, 0, 100F);
            this.lblQtySold.TextAlignment = DevExpress.XtraPrinting.TextAlignment.TopRight;
            //
            // lblItem
            //
            this.lblItem.ExpressionBindings.AddRange(new DevExpress.XtraReports.UI.ExpressionBinding[] {
            new DevExpress.XtraReports.UI.ExpressionBinding("BeforePrint", "Text", "[item_description]")});
            this.lblItem.Multiline = true;
            this.lblItem.Name = "lblItem";
            this.lblItem.Padding = new DevExpress.XtraPrinting.PaddingInfo(2, 2, 0, 0, 100F);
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
            // label1
            //
            this.label1.ForeColor = System.Drawing.Color.Black;
            this.label1.Name = "label1";
            this.label1.StylePriority.UseFont = false;
            this.label1.StylePriority.UseForeColor = false;
            //
            // xrPictureBox1
            //
            this.xrPictureBox1.ImageSource = global::LegendSystems.API.ReportsFiles.Layouts.LegacyReportImages.LoadDefaultLogo();
            this.xrPictureBox1.Name = "xrPictureBox1";
            this.xrPictureBox1.Sizing = DevExpress.XtraPrinting.ImageSizeMode.ZoomImage;
            //
            // lblStoreName
            //
            this.lblStoreName.Multiline = true;
            this.lblStoreName.Name = "lblStoreName";
            this.lblStoreName.Padding = new DevExpress.XtraPrinting.PaddingInfo(2, 2, 0, 0, 100F);
            //
            // lblPreparedBy
            //
            this.lblPreparedBy.Multiline = true;
            this.lblPreparedBy.Name = "lblPreparedBy";
            this.lblPreparedBy.Padding = new DevExpress.XtraPrinting.PaddingInfo(2, 2, 0, 0, 100F);
            //
            // lblBranches
            //
            this.lblBranches.Multiline = true;
            this.lblBranches.Name = "lblBranches";
            this.lblBranches.Padding = new DevExpress.XtraPrinting.PaddingInfo(2, 2, 0, 0, 100F);
            //
            // xrTable2
            //
            this.xrTable2.Name = "xrTable2";
            this.xrTable2.Padding = new DevExpress.XtraPrinting.PaddingInfo(2, 2, 0, 0, 96F);
            this.xrTable2.Rows.AddRange(new DevExpress.XtraReports.UI.XRTableRow[] {
            this.xrTableRow2});
            //
            // xrTableRow2
            //
            this.xrTableRow2.Cells.AddRange(new DevExpress.XtraReports.UI.XRTableCell[] {
            this.xrTableCell1,
            this.xrTableCell7,
            this.xrTableCell2,
            this.xrTableCell3,
            this.xrTableCell4,
            this.xrTableCell5,
            this.xrTableCell6});
            this.xrTableRow2.Name = "xrTableRow2";
            //
            // xrTableCell1
            //
            this.xrTableCell1.Multiline = true;
            this.xrTableCell1.Name = "xrTableCell1";
            this.xrTableCell1.StylePriority.UseFont = false;
            this.xrTableCell1.StylePriority.UseTextAlignment = false;
            this.xrTableCell1.TextAlignment = DevExpress.XtraPrinting.TextAlignment.BottomLeft;
            //
            // xrTableCell7
            //
            this.xrTableCell7.Multiline = true;
            this.xrTableCell7.Name = "xrTableCell7";
            this.xrTableCell7.StylePriority.UseFont = false;
            this.xrTableCell7.StylePriority.UseTextAlignment = false;
            this.xrTableCell7.TextAlignment = DevExpress.XtraPrinting.TextAlignment.BottomRight;
            //
            // xrTableCell2
            //
            this.xrTableCell2.Multiline = true;
            this.xrTableCell2.Name = "xrTableCell2";
            this.xrTableCell2.StylePriority.UseFont = false;
            this.xrTableCell2.StylePriority.UseTextAlignment = false;
            this.xrTableCell2.TextAlignment = DevExpress.XtraPrinting.TextAlignment.BottomRight;
            //
            // xrTableCell3
            //
            this.xrTableCell3.Multiline = true;
            this.xrTableCell3.Name = "xrTableCell3";
            this.xrTableCell3.StylePriority.UseFont = false;
            this.xrTableCell3.StylePriority.UseTextAlignment = false;
            this.xrTableCell3.TextAlignment = DevExpress.XtraPrinting.TextAlignment.BottomRight;
            //
            // xrTableCell4
            //
            this.xrTableCell4.Multiline = true;
            this.xrTableCell4.Name = "xrTableCell4";
            this.xrTableCell4.StylePriority.UseFont = false;
            this.xrTableCell4.StylePriority.UseTextAlignment = false;
            this.xrTableCell4.TextAlignment = DevExpress.XtraPrinting.TextAlignment.BottomRight;
            //
            // xrTableCell5
            //
            this.xrTableCell5.Multiline = true;
            this.xrTableCell5.Name = "xrTableCell5";
            this.xrTableCell5.StylePriority.UseFont = false;
            this.xrTableCell5.StylePriority.UseTextAlignment = false;
            this.xrTableCell5.TextAlignment = DevExpress.XtraPrinting.TextAlignment.BottomRight;
            //
            // xrTableCell6
            //
            this.xrTableCell6.Multiline = true;
            this.xrTableCell6.Name = "xrTableCell6";
            this.xrTableCell6.StylePriority.UseFont = false;
            this.xrTableCell6.StylePriority.UseTextAlignment = false;
            this.xrTableCell6.TextAlignment = DevExpress.XtraPrinting.TextAlignment.BottomRight;
            //
            // xrLabel2
            //
            this.xrLabel2.BackColor = System.Drawing.Color.Black;
            this.xrLabel2.Borders = DevExpress.XtraPrinting.BorderSide.None;
            this.xrLabel2.Name = "xrLabel2";
            this.xrLabel2.StylePriority.UseBackColor = false;
            this.xrLabel2.StylePriority.UseBorders = false;
            //
            // GroupHeader1
            //
            this.GroupHeader1.Controls.AddRange(new DevExpress.XtraReports.UI.XRControl[] {
            this.xrLabel1});
            this.GroupHeader1.GroupFields.AddRange(new DevExpress.XtraReports.UI.GroupField[] {
            new DevExpress.XtraReports.UI.GroupField("supp_code", DevExpress.XtraReports.UI.XRColumnSortOrder.Ascending)});
            this.GroupHeader1.Name = "GroupHeader1";
            //
            // xrLabel1
            //
            this.xrLabel1.Borders = DevExpress.XtraPrinting.BorderSide.Bottom;
            this.xrLabel1.BorderWidth = 3F;
            this.xrLabel1.Multiline = true;
            this.xrLabel1.Name = "xrLabel1";
            this.xrLabel1.Padding = new DevExpress.XtraPrinting.PaddingInfo(2, 2, 0, 0, 100F);
            this.xrLabel1.StylePriority.UseBorders = false;
            this.xrLabel1.StylePriority.UseBorderWidth = false;
            this.xrLabel1.StylePriority.UseFont = false;
            this.xrLabel1.StylePriority.UseTextAlignment = false;
            this.xrLabel1.TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleLeft;
            //
            // GroupHeader2
            //
            this.GroupHeader2.Controls.AddRange(new DevExpress.XtraReports.UI.XRControl[] {
            this.table2});
            this.GroupHeader2.GroupFields.AddRange(new DevExpress.XtraReports.UI.GroupField[] {
            new DevExpress.XtraReports.UI.GroupField("store", DevExpress.XtraReports.UI.XRColumnSortOrder.Ascending)});
            this.GroupHeader2.Level = 1;
            this.GroupHeader2.Name = "GroupHeader2";
            //
            // table2
            //
            this.table2.Name = "table2";
            this.table2.Rows.AddRange(new DevExpress.XtraReports.UI.XRTableRow[] {
            this.tableRow2});
            //
            // tableRow2
            //
            this.tableRow2.Cells.AddRange(new DevExpress.XtraReports.UI.XRTableCell[] {
            this.tableCell3});
            this.tableRow2.Name = "tableRow2";
            //
            // tableCell3
            //
            this.tableCell3.BackColor = System.Drawing.Color.White;
            this.tableCell3.BorderColor = System.Drawing.Color.Red;
            this.tableCell3.Borders = DevExpress.XtraPrinting.BorderSide.Bottom;
            this.tableCell3.BorderWidth = 3F;
            this.tableCell3.ForeColor = System.Drawing.Color.Red;
            this.tableCell3.Name = "tableCell3";
            this.tableCell3.StylePriority.UseBackColor = false;
            this.tableCell3.StylePriority.UseBorderColor = false;
            this.tableCell3.StylePriority.UseBorders = false;
            this.tableCell3.StylePriority.UseBorderWidth = false;
            this.tableCell3.StylePriority.UseFont = false;
            this.tableCell3.StylePriority.UseForeColor = false;
            this.tableCell3.StylePriority.UseTextAlignment = false;
            this.tableCell3.TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleLeft;
            //

            // GroupFooter1
            //
            this.GroupFooter1.Controls.AddRange(new DevExpress.XtraReports.UI.XRControl[] {
            this.xrTable1});
            this.GroupFooter1.Name = "GroupFooter1";
            //
            // xrTable1
            //
            this.xrTable1.Borders = DevExpress.XtraPrinting.BorderSide.Top;
            this.xrTable1.Name = "xrTable1";
            this.xrTable1.Padding = new DevExpress.XtraPrinting.PaddingInfo(2, 2, 0, 0, 96F);
            this.xrTable1.Rows.AddRange(new DevExpress.XtraReports.UI.XRTableRow[] {
            this.xrTableRow1});
            this.xrTable1.StylePriority.UseBorders = false;
            //
            // xrTableRow1
            //
            this.xrTableRow1.Cells.AddRange(new DevExpress.XtraReports.UI.XRTableCell[] {
            this.xrTableCell11,
            this.xrTableCell8,
            this.xrTableCell12,
            this.xrTableCell9,
            this.xrTableCell10});
            this.xrTableRow1.Name = "xrTableRow1";
            //
            // xrTableCell11
            //
            this.xrTableCell11.ExpressionBindings.AddRange(new DevExpress.XtraReports.UI.ExpressionBinding[] {
            new DevExpress.XtraReports.UI.ExpressionBinding("BeforePrint", "Text", "Sum([qty_sold])")});
            this.xrTableCell11.Multiline = true;
            this.xrTableCell11.Name = "xrTableCell11";
            this.xrTableCell11.StylePriority.UseTextAlignment = false;
            this.xrTableCell11.TextAlignment = DevExpress.XtraPrinting.TextAlignment.TopRight;
            //
            // xrTableCell8
            //
            this.xrTableCell8.ExpressionBindings.AddRange(new DevExpress.XtraReports.UI.ExpressionBinding[] {
            new DevExpress.XtraReports.UI.ExpressionBinding("BeforePrint", "Text", "Sum([incl_total])")});
            this.xrTableCell8.Multiline = true;
            this.xrTableCell8.Name = "xrTableCell8";
            this.xrTableCell8.StylePriority.UseTextAlignment = false;
            this.xrTableCell8.TextAlignment = DevExpress.XtraPrinting.TextAlignment.TopRight;
            //
            // xrTableCell12
            //
            this.xrTableCell12.ExpressionBindings.AddRange(new DevExpress.XtraReports.UI.ExpressionBinding[] {
            new DevExpress.XtraReports.UI.ExpressionBinding("BeforePrint", "Text", "Sum([excl_price_total])")});
            this.xrTableCell12.Multiline = true;
            this.xrTableCell12.Name = "xrTableCell12";
            this.xrTableCell12.StylePriority.UseTextAlignment = false;
            this.xrTableCell12.TextAlignment = DevExpress.XtraPrinting.TextAlignment.TopRight;
            //
            // xrTableCell9
            //
            this.xrTableCell9.ExpressionBindings.AddRange(new DevExpress.XtraReports.UI.ExpressionBinding[] {
            new DevExpress.XtraReports.UI.ExpressionBinding("BeforePrint", "StyleName", "Sum([excl_total]) - Sum([excl_price_total])"),
            new DevExpress.XtraReports.UI.ExpressionBinding("BeforePrint", "Text", "(Sum([excl_total]) - Sum([excl_price_total]))")});
            this.xrTableCell9.Multiline = true;
            this.xrTableCell9.Name = "xrTableCell9";
            this.xrTableCell9.StylePriority.UseTextAlignment = false;
            this.xrTableCell9.TextAlignment = DevExpress.XtraPrinting.TextAlignment.TopRight;
            //
            // xrTableCell10
            //
            this.xrTableCell10.ExpressionBindings.AddRange(new DevExpress.XtraReports.UI.ExpressionBinding[] {
            new DevExpress.XtraReports.UI.ExpressionBinding("BeforePrint", "Text", "((Sum([excl_total]) - Sum([excl_price_total])) / sum([excl_total])) * 100\n")});
            this.xrTableCell10.Multiline = true;
            this.xrTableCell10.Name = "xrTableCell10";
            this.xrTableCell10.StylePriority.UseTextAlignment = false;
            this.xrTableCell10.TextAlignment = DevExpress.XtraPrinting.TextAlignment.TopRight;
            //
            // PageHeader
            //
            this.PageHeader.Controls.AddRange(new DevExpress.XtraReports.UI.XRControl[] {
            this.xrLabel2,
            this.xrTable2});
            this.PageHeader.Name = "PageHeader";
            //
            // rpt_sales_by_supplier
            //
            this.Bands.AddRange(new DevExpress.XtraReports.UI.Band[] {
            this.TopMargin,
            this.BottomMargin,
            this.Detail,
            this.ReportHeader,
            this.GroupHeader1,
            this.GroupHeader2,
            this.GroupFooter1,
            this.PageHeader});
            this.LocalizationItems.AddRange(new DevExpress.XtraReports.Localization.LocalizationItem[] {
            new DevExpress.XtraReports.Localization.LocalizationItem(this.BottomMargin, "Default", "HeightF", 30F),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.Detail, "Default", "HeightF", 23F),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.GroupFooter1, "Default", "HeightF", 25F),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.GroupHeader1, "Default", "HeightF", 19.91667F),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.GroupHeader2, "Default", "HeightF", 25F),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.label1, "Default", "Font", new System.Drawing.Font("Arial", 11.25F, System.Drawing.FontStyle.Bold, System.Drawing.GraphicsUnit.Point, ((byte)(0)))),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.label1, "Default", "LocationFloat", new DevExpress.Utils.PointFloat(0F, 0F)),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.label1, "Default", "SizeF", new System.Drawing.SizeF(520.75F, 23.125F)),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.label1, "Default", "Text", "Sales By Supplier"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.label1, "pt-BR", "Text", "Vendas por fornecedor"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.lblBranches, "Default", "LocationFloat", new DevExpress.Utils.PointFloat(0F, 69.12502F)),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.lblBranches, "Default", "SizeF", new System.Drawing.SizeF(520.7501F, 23F)),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.lblCostTotal, "Default", "LocationFloat", new DevExpress.Utils.PointFloat(544.9999F, 0F)),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.lblCostTotal, "Default", "SizeF", new System.Drawing.SizeF(100F, 23F)),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.lblCostTotal, "Default", "Text", "lblCostTotal"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.lblCostTotal, "pt-BR", "Text", "lblCustoTotal"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.lblCostTotal, "Default", "TextFormatString", "{0:N2}"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.lblGpAmnt, "Default", "LocationFloat", new DevExpress.Utils.PointFloat(644.9999F, 0F)),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.lblGpAmnt, "Default", "SizeF", new System.Drawing.SizeF(75.00012F, 23F)),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.lblGpAmnt, "Default", "Text", "lblGpAmnt"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.lblGpAmnt, "pt-BR", "Text", "lblGpAmnt"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.lblGpAmnt, "Default", "TextFormatString", "{0:N2}"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.lblGpperc, "Default", "LocationFloat", new DevExpress.Utils.PointFloat(720.0001F, 0F)),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.lblGpperc, "Default", "SizeF", new System.Drawing.SizeF(45.83337F, 23F)),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.lblGpperc, "Default", "Text", "lblGpperc"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.lblGpperc, "pt-BR", "Text", "lblGpperc"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.lblGpperc, "Default", "TextFormatString", "{0:N2}"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.lblInclTotal, "Default", "LocationFloat", new DevExpress.Utils.PointFloat(457.2084F, 0F)),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.lblInclTotal, "Default", "SizeF", new System.Drawing.SizeF(87.7915F, 23F)),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.lblInclTotal, "Default", "Text", "lblInclTotal"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.lblInclTotal, "pt-BR", "Text", "lblInclTotal"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.lblInclTotal, "Default", "TextFormatString", "{0:N2}"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.lblItem, "Default", "LocationFloat", new DevExpress.Utils.PointFloat(0F, 0F)),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.lblItem, "Default", "SizeF", new System.Drawing.SizeF(306.5833F, 23F)),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.lblItem, "Default", "Text", "lblItem"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.lblItem, "pt-BR", "Text", "lblItem"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.lblPreparedBy, "Default", "LocationFloat", new DevExpress.Utils.PointFloat(0F, 46.12502F)),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.lblPreparedBy, "Default", "SizeF", new System.Drawing.SizeF(520.7501F, 23F)),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.lblQtySold, "Default", "LocationFloat", new DevExpress.Utils.PointFloat(380.5416F, 0F)),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.lblQtySold, "Default", "SizeF", new System.Drawing.SizeF(76.66687F, 23F)),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.lblQtySold, "Default", "Text", "lblQtySold"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.lblQtySold, "pt-BR", "Text", "lblQtyVendido"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.lblQtySold, "Default", "TextFormatString", "{0:N2}"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.lblSoh, "Default", "LocationFloat", new DevExpress.Utils.PointFloat(306.5833F, 0F)),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.lblSoh, "Default", "SizeF", new System.Drawing.SizeF(73.95834F, 23F)),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.lblSoh, "Default", "Text", "lblSoh"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.lblSoh, "pt-BR", "Text", "lblSoh"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.lblSoh, "Default", "TextFormatString", "{0:N2}"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.lblStoreName, "Default", "LocationFloat", new DevExpress.Utils.PointFloat(0F, 23.12501F)),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.lblStoreName, "Default", "SizeF", new System.Drawing.SizeF(520.7501F, 23F)),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.PageHeader, "Default", "HeightF", 18F),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.ReportHeader, "Default", "HeightF", 104.25F),
            new DevExpress.XtraReports.Localization.LocalizationItem(this, "Default", "Font", new System.Drawing.Font("Arial", 9.75F)),
            new DevExpress.XtraReports.Localization.LocalizationItem(this, "Default", "Margins", new System.Drawing.Printing.Margins(30, 30, 30, 30)),
            new DevExpress.XtraReports.Localization.LocalizationItem(this, "Default", "PaperKind", System.Drawing.Printing.PaperKind.A4),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.table2, "Default", "LocationFloat", new DevExpress.Utils.PointFloat(0F, 0F)),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.table2, "Default", "SizeF", new System.Drawing.SizeF(767F, 25F)),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.tableCell3, "Default", "Font", new System.Drawing.Font("Arial Black", 9F, System.Drawing.FontStyle.Bold)),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.tableCell3, "Default", "Text", "STORE: [store] - [store_name]"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.tableCell3, "pt-BR", "Text", "LOJA: [store] - [store_name]"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.tableCell3, "Default", "Weight", 0.07571335082229054D),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.tableRow2, "Default", "Weight", 1D),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.TopMargin, "Default", "HeightF", 30F),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrLabel1, "Default", "Font", new System.Drawing.Font("Arial Black", 9F, System.Drawing.FontStyle.Bold)),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrLabel1, "Default", "LocationFloat", new DevExpress.Utils.PointFloat(0F, 0F)),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrLabel1, "Default", "SizeF", new System.Drawing.SizeF(767F, 19.91667F)),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrLabel1, "Default", "Text", "Supplier: [supp_code] - [supp_name]"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrLabel1, "pt-BR", "Text", "Fornecedor: [supp_code] - [supp_name]"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrLabel2, "Default", "LocationFloat", new DevExpress.Utils.PointFloat(2.384186E-05F, 16F)),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrLabel2, "Default", "SizeF", new System.Drawing.SizeF(767F, 2F)),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrPictureBox1, "Default", "LocationFloat", new DevExpress.Utils.PointFloat(523.125F, 1.250013F)),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrPictureBox1, "Default", "SizeF", new System.Drawing.SizeF(242.7084F, 90.87498F)),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrTable1, "Default", "LocationFloat", new DevExpress.Utils.PointFloat(380.5416F, 0F)),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrTable1, "Default", "SizeF", new System.Drawing.SizeF(386.4584F, 25F)),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrTable2, "Default", "LocationFloat", new DevExpress.Utils.PointFloat(2.384186E-05F, 0F)),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrTable2, "Default", "SizeF", new System.Drawing.SizeF(767F, 16F)),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrTableCell1, "Default", "Font", new System.Drawing.Font("Arial", 8.25F, System.Drawing.FontStyle.Bold, System.Drawing.GraphicsUnit.Point, ((byte)(0)))),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrTableCell1, "Default", "Text", "Item"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrTableCell1, "Default", "Weight", 3.6142814816862181D),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrTableCell10, "Default", "Text", "xrTableCell10"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrTableCell10, "pt-BR", "Text", "xrTableCell10"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrTableCell10, "Default", "TextFormatString", "{0:N2}"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrTableCell10, "Default", "Weight", 0.59840820822323693D),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrTableCell11, "Default", "Text", "xrTableCell11"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrTableCell11, "pt-BR", "Text", "xrTableCell11"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrTableCell11, "Default", "TextFormatString", "{0:N2}"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrTableCell11, "Default", "Weight", 0.97612916534364447D),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrTableCell12, "Default", "Text", "xrTableCell12"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrTableCell12, "pt-BR", "Text", "xrTableCell12"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrTableCell12, "Default", "TextFormatString", "{0:N2}"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrTableCell12, "Default", "Weight", 1.2732088184997108D),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrTableCell2, "Default", "Font", new System.Drawing.Font("Arial", 8.25F, System.Drawing.FontStyle.Bold, System.Drawing.GraphicsUnit.Point, ((byte)(0)))),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrTableCell2, "Default", "Text", "Qty Sold"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrTableCell2, "pt-BR", "Text", "Quantidade vendida"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrTableCell2, "Default", "Weight", 0.90381786134418352D),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrTableCell3, "Default", "Font", new System.Drawing.Font("Arial", 8.25F, System.Drawing.FontStyle.Bold, System.Drawing.GraphicsUnit.Point, ((byte)(0)))),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrTableCell3, "Default", "Text", "Selling Total"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrTableCell3, "pt-BR", "Text", "Venda total"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrTableCell3, "Default", "Weight", 1.0349665722780514D),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrTableCell4, "Default", "Font", new System.Drawing.Font("Arial", 8.25F, System.Drawing.FontStyle.Bold, System.Drawing.GraphicsUnit.Point, ((byte)(0)))),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrTableCell4, "Default", "Text", "Cost Total"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrTableCell4, "pt-BR", "Text", "Custo total"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrTableCell4, "Default", "Weight", 1.1788906419230183D),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrTableCell5, "Default", "Font", new System.Drawing.Font("Arial", 8.25F, System.Drawing.FontStyle.Bold, System.Drawing.GraphicsUnit.Point, ((byte)(0)))),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrTableCell5, "Default", "Text", "GP"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrTableCell5, "Default", "Weight", 0.884167983164037D),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrTableCell6, "Default", "Font", new System.Drawing.Font("Arial", 8.25F, System.Drawing.FontStyle.Bold, System.Drawing.GraphicsUnit.Point, ((byte)(0)))),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrTableCell6, "Default", "Text", "Gp %"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrTableCell6, "pt-BR", "Text", "GP %"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrTableCell6, "Default", "Weight", 0.55407881562225292D),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrTableCell7, "Default", "Font", new System.Drawing.Font("Arial", 8.25F, System.Drawing.FontStyle.Bold, System.Drawing.GraphicsUnit.Point, ((byte)(0)))),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrTableCell7, "Default", "Text", "SOH"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrTableCell7, "Default", "Weight", 0.87188801361114465D),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrTableCell8, "Default", "Text", "xrTableCell8"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrTableCell8, "pt-BR", "Text", "xrTableCell8"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrTableCell8, "Default", "TextFormatString", "{0:N2}"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrTableCell8, "Default", "Weight", 1.117770626594135D),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrTableCell9, "Default", "TextFormatString", "{0:N2}"),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrTableCell9, "Default", "Weight", 0.95490874605793818D),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrTableRow1, "Default", "Weight", 1D),
            new DevExpress.XtraReports.Localization.LocalizationItem(this.xrTableRow2, "Default", "Weight", 1D)});
            this.PageHeight = 1169;
            this.PageWidth = 827;
            this.Version = "22.1";
            ((System.ComponentModel.ISupportInitialize)(this.xrTable2)).EndInit();
            ((System.ComponentModel.ISupportInitialize)(this.table2)).EndInit();
            ((System.ComponentModel.ISupportInitialize)(this.xrTable1)).EndInit();
            ((System.ComponentModel.ISupportInitialize)(this)).EndInit();

			}

		#endregion

		private DevExpress.XtraReports.UI.TopMarginBand TopMargin;
		private DevExpress.XtraReports.UI.BottomMarginBand BottomMargin;
		private DevExpress.XtraReports.UI.DetailBand Detail;
		private DevExpress.XtraReports.UI.ReportHeaderBand ReportHeader;
		private DevExpress.XtraReports.UI.GroupHeaderBand GroupHeader1;
		private DevExpress.XtraReports.UI.GroupHeaderBand GroupHeader2;
		public DevExpress.XtraReports.UI.XRLabel label1;
		private DevExpress.XtraReports.UI.XRTable xrTable2;
		private DevExpress.XtraReports.UI.XRTableRow xrTableRow2;
		public DevExpress.XtraReports.UI.XRTableCell xrTableCell1;
		public DevExpress.XtraReports.UI.XRTableCell xrTableCell2;
		public DevExpress.XtraReports.UI.XRTableCell xrTableCell3;
		public DevExpress.XtraReports.UI.XRTableCell xrTableCell4;
		public DevExpress.XtraReports.UI.XRTableCell xrTableCell5;
		public DevExpress.XtraReports.UI.XRTableCell xrTableCell6;
		private DevExpress.XtraReports.UI.XRLabel xrLabel2;
		public DevExpress.XtraReports.UI.XRPictureBox xrPictureBox1;
		public DevExpress.XtraReports.UI.XRLabel lblStoreName;
		public DevExpress.XtraReports.UI.XRLabel lblPreparedBy;
		public DevExpress.XtraReports.UI.XRLabel lblBranches;
		private DevExpress.XtraReports.UI.XRTable table2;
		private DevExpress.XtraReports.UI.XRTableRow tableRow2;
		private DevExpress.XtraReports.UI.XRTableCell tableCell3;
		private DevExpress.XtraReports.UI.XRLabel xrLabel1;
		private DevExpress.XtraReports.UI.GroupFooterBand GroupFooter1;
		private DevExpress.XtraReports.UI.XRTableCell xrTableCell7;
		private DevExpress.XtraReports.UI.XRTable xrTable1;
		private DevExpress.XtraReports.UI.XRTableRow xrTableRow1;
		private DevExpress.XtraReports.UI.XRTableCell xrTableCell11;
		private DevExpress.XtraReports.UI.XRTableCell xrTableCell8;
		private DevExpress.XtraReports.UI.XRTableCell xrTableCell12;
		private DevExpress.XtraReports.UI.XRTableCell xrTableCell9;
		private DevExpress.XtraReports.UI.XRTableCell xrTableCell10;
		private DevExpress.XtraReports.UI.PageHeaderBand PageHeader;
		public DevExpress.XtraReports.UI.XRLabel lblGpperc;
		public DevExpress.XtraReports.UI.XRLabel lblGpAmnt;
		public DevExpress.XtraReports.UI.XRLabel lblCostTotal;
		public DevExpress.XtraReports.UI.XRLabel lblInclTotal;
		public DevExpress.XtraReports.UI.XRLabel lblSoh;
		public DevExpress.XtraReports.UI.XRLabel lblQtySold;
		public DevExpress.XtraReports.UI.XRLabel lblItem;
		}
	}
