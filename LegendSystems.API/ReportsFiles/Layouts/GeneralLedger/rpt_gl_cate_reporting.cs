using DevExpress.XtraReports.UI;
using System;
using System.Collections;
using System.ComponentModel;
using System.Drawing;
using System.Data;
using DevExpress.XtraPrinting.Drawing;

namespace LegendSystems.API.ReportsFiles.Layouts.GeneralLedger
{
	public partial class rpt_gl_cate_reporting : DevExpress.XtraReports.UI.XtraReport
	{
		public rpt_gl_cate_reporting()
		{
			InitializeComponent();
		}

        internal void BindListing(DataTable data, string company, string username, ImageSource? logo)
        {
            DataSource = data;
            DataMember = string.Empty;
            DisplayName = label1.Text = "General Ledger Category Listing";
            lblVersion.Text = "Version: " + typeof(rpt_gl_cate_reporting).Assembly.GetName().Version;
            xrTableCell3.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", "[Code]"));
            xrTableCell4.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", "[Description]"));
            lblPreparedBy.Text = "Prepared by: " + username;
            lblStoreName.Text = "Company: " + company;
            xrPictureBox1.ImageSource = logo;
        }

	}
}
