namespace LegendSystems.API.ReportsFiles.Layouts.Legacy.Sales
	{
	partial class rptSales_per_month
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
			this.GroupHeader1 = new DevExpress.XtraReports.UI.GroupHeaderBand();
			this.GroupHeader2 = new DevExpress.XtraReports.UI.GroupHeaderBand();
			this.ReportHeader = new DevExpress.XtraReports.UI.ReportHeaderBand();
			this.label1 = new DevExpress.XtraReports.UI.XRLabel();
			this.xrPictureBox1 = new DevExpress.XtraReports.UI.XRPictureBox();
			this.lblStoreName = new DevExpress.XtraReports.UI.XRLabel();
			this.lblPreparedBy = new DevExpress.XtraReports.UI.XRLabel();
			this.lblBranches = new DevExpress.XtraReports.UI.XRLabel();
			this.table2 = new DevExpress.XtraReports.UI.XRTable();
			this.tableRow2 = new DevExpress.XtraReports.UI.XRTableRow();
			this.tableCell3 = new DevExpress.XtraReports.UI.XRTableCell();
			this.table1 = new DevExpress.XtraReports.UI.XRTable();
			this.tableRow1 = new DevExpress.XtraReports.UI.XRTableRow();
			this.tableCell1 = new DevExpress.XtraReports.UI.XRTableCell();
			this.QtyJan = new DevExpress.XtraReports.UI.CalculatedField();
			this.QtyFeb = new DevExpress.XtraReports.UI.CalculatedField();
			this.QtyMar = new DevExpress.XtraReports.UI.CalculatedField();
			this.QtyApr = new DevExpress.XtraReports.UI.CalculatedField();
			this.QtyMay = new DevExpress.XtraReports.UI.CalculatedField();
			this.QtyJun = new DevExpress.XtraReports.UI.CalculatedField();
			this.QtyJul = new DevExpress.XtraReports.UI.CalculatedField();
			this.QtyAug = new DevExpress.XtraReports.UI.CalculatedField();
			this.QtySep = new DevExpress.XtraReports.UI.CalculatedField();
			this.QtyOct = new DevExpress.XtraReports.UI.CalculatedField();
			this.QtyNov = new DevExpress.XtraReports.UI.CalculatedField();
			this.QtyDec = new DevExpress.XtraReports.UI.CalculatedField();
			((System.ComponentModel.ISupportInitialize)(this.table2)).BeginInit();
			((System.ComponentModel.ISupportInitialize)(this.table1)).BeginInit();
			((System.ComponentModel.ISupportInitialize)(this)).BeginInit();
			//
			// TopMargin
			//
			this.TopMargin.HeightF = 20F;
			this.TopMargin.Name = "TopMargin";
			//
			// BottomMargin
			//
			this.BottomMargin.HeightF = 23F;
			this.BottomMargin.Name = "BottomMargin";
			//
			// Detail
			//
			this.Detail.HeightF = 125F;
			this.Detail.Name = "Detail";
			//

			// GroupHeader1
			//
			this.GroupHeader1.Controls.AddRange(new DevExpress.XtraReports.UI.XRControl[] {
            this.table1});
			this.GroupHeader1.GroupFields.AddRange(new DevExpress.XtraReports.UI.GroupField[] {
            new DevExpress.XtraReports.UI.GroupField("cat_code", DevExpress.XtraReports.UI.XRColumnSortOrder.Ascending)});
			this.GroupHeader1.GroupUnion = DevExpress.XtraReports.UI.GroupUnion.WithFirstDetail;
			this.GroupHeader1.HeightF = 20F;
			this.GroupHeader1.Name = "GroupHeader1";
			//
			// GroupHeader2
			//
			this.GroupHeader2.Controls.AddRange(new DevExpress.XtraReports.UI.XRControl[] {
            this.table2});
			this.GroupHeader2.GroupFields.AddRange(new DevExpress.XtraReports.UI.GroupField[] {
            new DevExpress.XtraReports.UI.GroupField("store", DevExpress.XtraReports.UI.XRColumnSortOrder.Ascending)});
			this.GroupHeader2.GroupUnion = DevExpress.XtraReports.UI.GroupUnion.WithFirstDetail;
			this.GroupHeader2.HeightF = 25F;
			this.GroupHeader2.Level = 1;
			this.GroupHeader2.Name = "GroupHeader2";
			//
			// ReportHeader
			//
			this.ReportHeader.Controls.AddRange(new DevExpress.XtraReports.UI.XRControl[] {
            this.label1,
            this.xrPictureBox1,
            this.lblStoreName,
            this.lblPreparedBy,
            this.lblBranches});
			this.ReportHeader.HeightF = 135F;
			this.ReportHeader.Name = "ReportHeader";
			//
			// label1
			//
			this.label1.Font = new System.Drawing.Font("Arial", 11.25F, System.Drawing.FontStyle.Bold, System.Drawing.GraphicsUnit.Point, ((byte)(0)));
			this.label1.ForeColor = System.Drawing.Color.Black;
			this.label1.LocationFloat = new DevExpress.Utils.PointFloat(0F, 0F);
			this.label1.Name = "label1";
			this.label1.SizeF = new System.Drawing.SizeF(544.2917F, 24.70832F);
			this.label1.StylePriority.UseFont = false;
			this.label1.StylePriority.UseForeColor = false;
			this.label1.Text = "report";
			//
			// xrPictureBox1
			//
			this.xrPictureBox1.ImageSource = global::LegendSystems.API.ReportsFiles.Layouts.LegacyReportImages.LoadDefaultLogo();
			this.xrPictureBox1.LocationFloat = new DevExpress.Utils.PointFloat(889.4166F, 0.8333206F);
			this.xrPictureBox1.Name = "xrPictureBox1";
			this.xrPictureBox1.SizeF = new System.Drawing.SizeF(239.5834F, 92.70839F);
			this.xrPictureBox1.Sizing = DevExpress.XtraPrinting.ImageSizeMode.ZoomImage;
			//
			// lblStoreName
			//
			this.lblStoreName.LocationFloat = new DevExpress.Utils.PointFloat(0.002876997F, 24.70832F);
			this.lblStoreName.Multiline = true;
			this.lblStoreName.Name = "lblStoreName";
			this.lblStoreName.Padding = new DevExpress.XtraPrinting.PaddingInfo(2, 2, 0, 0, 100F);
			this.lblStoreName.SizeF = new System.Drawing.SizeF(544.2915F, 22.91671F);
			this.lblStoreName.StylePriority.UseTextAlignment = false;
			this.lblStoreName.TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleLeft;
			//
			// lblPreparedBy
			//
			this.lblPreparedBy.LocationFloat = new DevExpress.Utils.PointFloat(0.002868652F, 47.70829F);
			this.lblPreparedBy.Multiline = true;
			this.lblPreparedBy.Name = "lblPreparedBy";
			this.lblPreparedBy.Padding = new DevExpress.XtraPrinting.PaddingInfo(2, 2, 0, 0, 100F);
			this.lblPreparedBy.SizeF = new System.Drawing.SizeF(544.2915F, 22.91671F);
			this.lblPreparedBy.StylePriority.UseTextAlignment = false;
			this.lblPreparedBy.TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleLeft;
			//
			// lblBranches
			//
			this.lblBranches.LocationFloat = new DevExpress.Utils.PointFloat(0.002876918F, 70.625F);
			this.lblBranches.Multiline = true;
			this.lblBranches.Name = "lblBranches";
			this.lblBranches.Padding = new DevExpress.XtraPrinting.PaddingInfo(2, 2, 0, 0, 100F);
			this.lblBranches.SizeF = new System.Drawing.SizeF(544.2915F, 22.91671F);
			this.lblBranches.StylePriority.UseTextAlignment = false;
			this.lblBranches.TextAlignment = DevExpress.XtraPrinting.TextAlignment.MiddleLeft;
			//
			// table2
			//
			this.table2.LocationFloat = new DevExpress.Utils.PointFloat(0F, 0F);
			this.table2.Name = "table2";
			this.table2.Rows.AddRange(new DevExpress.XtraReports.UI.XRTableRow[] {
            this.tableRow2});
			this.table2.SizeF = new System.Drawing.SizeF(1129F, 25F);
			//
			// tableRow2
			//
			this.tableRow2.Cells.AddRange(new DevExpress.XtraReports.UI.XRTableCell[] {
            this.tableCell3});
			this.tableRow2.Name = "tableRow2";
			this.tableRow2.Weight = 1D;
			//
			// tableCell3
			//
			this.tableCell3.BackColor = System.Drawing.Color.White;
			this.tableCell3.BorderColor = System.Drawing.Color.Red;
			this.tableCell3.BorderWidth = 5F;
			this.tableCell3.ForeColor = System.Drawing.Color.Red;
			this.tableCell3.Name = "tableCell3";
			this.tableCell3.StylePriority.UseBackColor = false;
			this.tableCell3.StylePriority.UseBorderColor = false;
			this.tableCell3.StylePriority.UseBorderWidth = false;
			this.tableCell3.StylePriority.UseForeColor = false;
			this.tableCell3.Text = "STORE: [store] - [StoreDesc]";
			this.tableCell3.Weight = 0.073034263023963347D;
			//
			// table1
			//
			this.table1.LocationFloat = new DevExpress.Utils.PointFloat(0F, 0F);
			this.table1.Name = "table1";
			this.table1.Rows.AddRange(new DevExpress.XtraReports.UI.XRTableRow[] {
            this.tableRow1});
			this.table1.SizeF = new System.Drawing.SizeF(1129F, 20F);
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
			this.tableCell1.BorderWidth = 1F;
			this.tableCell1.ForeColor = System.Drawing.Color.Black;
			this.tableCell1.Name = "tableCell1";
			this.tableCell1.StylePriority.UseBackColor = false;
			this.tableCell1.StylePriority.UseBorderColor = false;
			this.tableCell1.StylePriority.UseBorderWidth = false;
			this.tableCell1.StylePriority.UseForeColor = false;
			this.tableCell1.Text = "CATEGORY: [category]";
			this.tableCell1.Weight = 0.11220708993765025D;
			//
			// QtyJan
			//
			this.QtyJan.DataMember = "Query";
			this.QtyJan.Expression = "Iif([monthdate] = 1, [totalqty], 0)";
			this.QtyJan.Name = "QtyJan";
			//
			// QtyFeb
			//
			this.QtyFeb.DataMember = "Query";
			this.QtyFeb.Name = "QtyFeb";
			//
			// QtyMar
			//
			this.QtyMar.DataMember = "Query";
			this.QtyMar.Name = "QtyMar";
			//
			// QtyApr
			//
			this.QtyApr.DataMember = "Query";
			this.QtyApr.Name = "QtyApr";
			//
			// QtyMay
			//
			this.QtyMay.DataMember = "Query";
			this.QtyMay.Name = "QtyMay";
			//
			// QtyJun
			//
			this.QtyJun.DataMember = "Query";
			this.QtyJun.Name = "QtyJun";
			//
			// QtyJul
			//
			this.QtyJul.DataMember = "Query";
			this.QtyJul.Name = "QtyJul";
			//
			// QtyAug
			//
			this.QtyAug.DataMember = "Query";
			this.QtyAug.Name = "QtyAug";
			//
			// QtySep
			//
			this.QtySep.DataMember = "Query";
			this.QtySep.Name = "QtySep";
			//
			// QtyOct
			//
			this.QtyOct.DataMember = "Query";
			this.QtyOct.Name = "QtyOct";
			//
			// QtyNov
			//
			this.QtyNov.DataMember = "Query";
			this.QtyNov.Name = "QtyNov";
			//
			// QtyDec
			//
			this.QtyDec.DataMember = "Query";
			this.QtyDec.Name = "QtyDec";
			//
			// rptSales_per_month
			//
			this.Bands.AddRange(new DevExpress.XtraReports.UI.Band[] {
            this.TopMargin,
            this.BottomMargin,
            this.Detail,
            this.GroupHeader1,
            this.GroupHeader2,
            this.ReportHeader});
			this.CalculatedFields.AddRange(new DevExpress.XtraReports.UI.CalculatedField[] {
            this.QtyJan,
            this.QtyFeb,
            this.QtyMar,
            this.QtyApr,
            this.QtyMay,
            this.QtyJun,
            this.QtyJul,
            this.QtyAug,
            this.QtySep,
            this.QtyOct,
            this.QtyNov,
            this.QtyDec});
			this.Font = new System.Drawing.Font("Arial", 9.75F);
			this.Landscape = true;
			this.Margins = new System.Drawing.Printing.Margins(20, 20, 20, 23);
			this.PageHeight = 827;
			this.PageWidth = 1169;
			this.PaperKind = System.Drawing.Printing.PaperKind.A4;
			this.Version = "22.1";
			((System.ComponentModel.ISupportInitialize)(this.table2)).EndInit();
			((System.ComponentModel.ISupportInitialize)(this.table1)).EndInit();
			((System.ComponentModel.ISupportInitialize)(this)).EndInit();

			}

		#endregion

		private DevExpress.XtraReports.UI.TopMarginBand TopMargin;
		private DevExpress.XtraReports.UI.BottomMarginBand BottomMargin;
		private DevExpress.XtraReports.UI.DetailBand Detail;
		private DevExpress.XtraReports.UI.GroupHeaderBand GroupHeader1;
		private DevExpress.XtraReports.UI.GroupHeaderBand GroupHeader2;
		private DevExpress.XtraReports.UI.ReportHeaderBand ReportHeader;
		public DevExpress.XtraReports.UI.XRLabel label1;
		public DevExpress.XtraReports.UI.XRPictureBox xrPictureBox1;
		public DevExpress.XtraReports.UI.XRLabel lblStoreName;
		public DevExpress.XtraReports.UI.XRLabel lblPreparedBy;
		public DevExpress.XtraReports.UI.XRLabel lblBranches;
		private DevExpress.XtraReports.UI.XRTable table2;
		private DevExpress.XtraReports.UI.XRTableRow tableRow2;
		private DevExpress.XtraReports.UI.XRTableCell tableCell3;
		private DevExpress.XtraReports.UI.XRTable table1;
		private DevExpress.XtraReports.UI.XRTableRow tableRow1;
		private DevExpress.XtraReports.UI.XRTableCell tableCell1;
		private DevExpress.XtraReports.UI.CalculatedField QtyJan;
		private DevExpress.XtraReports.UI.CalculatedField QtyFeb;
		private DevExpress.XtraReports.UI.CalculatedField QtyMar;
		private DevExpress.XtraReports.UI.CalculatedField QtyApr;
		private DevExpress.XtraReports.UI.CalculatedField QtyMay;
		private DevExpress.XtraReports.UI.CalculatedField QtyJun;
		private DevExpress.XtraReports.UI.CalculatedField QtyJul;
		private DevExpress.XtraReports.UI.CalculatedField QtyAug;
		private DevExpress.XtraReports.UI.CalculatedField QtySep;
		private DevExpress.XtraReports.UI.CalculatedField QtyOct;
		private DevExpress.XtraReports.UI.CalculatedField QtyNov;
		private DevExpress.XtraReports.UI.CalculatedField QtyDec;
		}
	}
