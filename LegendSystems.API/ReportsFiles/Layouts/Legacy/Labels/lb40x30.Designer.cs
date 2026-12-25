namespace LegendSystems.API.ReportsFiles.Layouts.Legacy.Labels
{
	partial class lb40x30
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
            DevExpress.XtraPrinting.BarCode.Code128Generator code128Generator1 = new DevExpress.XtraPrinting.BarCode.Code128Generator();
            this.TopMargin = new DevExpress.XtraReports.UI.TopMarginBand();
            this.BottomMargin = new DevExpress.XtraReports.UI.BottomMarginBand();
            this.Detail = new DevExpress.XtraReports.UI.DetailBand();
            this.bcBarcode = new DevExpress.XtraReports.UI.XRBarCode();
            this.lblPrice = new DevExpress.XtraReports.UI.XRLabel();
            this.lblDescription = new DevExpress.XtraReports.UI.XRLabel();
            ((System.ComponentModel.ISupportInitialize)(this)).BeginInit();
            //
            // TopMargin
            //
            this.TopMargin.Dpi = 254F;
            this.TopMargin.HeightF = 40F;
            this.TopMargin.Name = "TopMargin";
            //
            // BottomMargin
            //
            this.BottomMargin.Dpi = 254F;
            this.BottomMargin.HeightF = 10F;
            this.BottomMargin.Name = "BottomMargin";
            //
            // Detail
            //
            this.Detail.Controls.AddRange(new DevExpress.XtraReports.UI.XRControl[] {
            this.bcBarcode,
            this.lblPrice,
            this.lblDescription});
            this.Detail.Dpi = 254F;
            this.Detail.HeightF = 254F;
            this.Detail.HierarchyPrintOptions.Indent = 50.8F;
            this.Detail.Name = "Detail";
            //
            // bcBarcode
            //
            this.bcBarcode.AutoModule = true;
            this.bcBarcode.Dpi = 254F;
            this.bcBarcode.LocationFloat = new DevExpress.Utils.PointFloat(0F, 108F);
            this.bcBarcode.Module = 5.08F;
            this.bcBarcode.Name = "bcBarcode";
            this.bcBarcode.Padding = new DevExpress.XtraPrinting.PaddingInfo(26, 26, 0, 0, 254F);
            this.bcBarcode.SizeF = new System.Drawing.SizeF(439.62F, 71.08331F);
            this.bcBarcode.StylePriority.UsePadding = false;
            this.bcBarcode.StylePriority.UseTextAlignment = false;
            this.bcBarcode.Symbology = code128Generator1;
            //
            // lblPrice
            //
            this.lblPrice.Dpi = 254F;
            this.lblPrice.Font = new System.Drawing.Font("Arial Black", 14.25F, System.Drawing.FontStyle.Bold, System.Drawing.GraphicsUnit.Point, ((byte)(0)));
            this.lblPrice.LocationFloat = new DevExpress.Utils.PointFloat(0F, 47.83671F);
            this.lblPrice.Multiline = true;
            this.lblPrice.Name = "lblPrice";
            this.lblPrice.Padding = new DevExpress.XtraPrinting.PaddingInfo(5, 5, 0, 0, 254F);
            this.lblPrice.SizeF = new System.Drawing.SizeF(442F, 53.12831F);
            this.lblPrice.StylePriority.UseFont = false;
            this.lblPrice.Text = "lblPrice";
            this.lblPrice.TextFormatString = "{0:C2}";
            //
            // lblDescription
            //
            this.lblDescription.Dpi = 254F;
            this.lblDescription.Font = new System.Drawing.Font("Arial", 6.75F, System.Drawing.FontStyle.Regular, System.Drawing.GraphicsUnit.Point, ((byte)(0)));
            this.lblDescription.LocationFloat = new DevExpress.Utils.PointFloat(0F, 0F);
            this.lblDescription.Multiline = true;
            this.lblDescription.Name = "lblDescription";
            this.lblDescription.Padding = new DevExpress.XtraPrinting.PaddingInfo(5, 5, 0, 0, 254F);
            this.lblDescription.SizeF = new System.Drawing.SizeF(441.9999F, 47.83667F);
            this.lblDescription.StylePriority.UseFont = false;
            this.lblDescription.Text = "lblDescription";
            //
            // lb40x30
            //
            this.Bands.AddRange(new DevExpress.XtraReports.UI.Band[] {
            this.TopMargin,
            this.BottomMargin,
            this.Detail});
            this.Dpi = 254F;
            this.Font = new System.Drawing.Font("Arial", 9.75F);
            this.Margins = new System.Drawing.Printing.Margins(25, 8, 40, 10);
            this.PageHeight = 300;
            this.PageWidth = 500;
            this.PaperKind = System.Drawing.Printing.PaperKind.Custom;
            this.ReportUnit = DevExpress.XtraReports.UI.ReportUnit.TenthsOfAMillimeter;
            this.SnapGridSize = 25F;
            this.Version = "22.1";
            ((System.ComponentModel.ISupportInitialize)(this)).EndInit();

		}

		#endregion

		private DevExpress.XtraReports.UI.TopMarginBand TopMargin;
		private DevExpress.XtraReports.UI.BottomMarginBand BottomMargin;
		private DevExpress.XtraReports.UI.DetailBand Detail;
		public DevExpress.XtraReports.UI.XRBarCode bcBarcode;
		public DevExpress.XtraReports.UI.XRLabel lblPrice;
		public DevExpress.XtraReports.UI.XRLabel lblDescription;
	}
}
