using DevExpress.XtraReports.UI;
using System;
using System.Collections;
using System.ComponentModel;
using System.Drawing;
using System.Data;
using DevExpress.XtraPrinting.Drawing;

namespace LegendSystems.API.ReportsFiles.Layouts.GeneralLedger
{
	public partial class rpt_gl_list_report : DevExpress.XtraReports.UI.XtraReport
	{
		public rpt_gl_list_report()
		{
			InitializeComponent();
		}

        internal void BindListing(DataTable data, string company, string branches, string username, ImageSource? logo)
        {
            DataSource = data;
            DataMember = string.Empty;
            DisplayName = label1.Text = "General Ledger Account Listing";
            xrTableCell1.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", "[Number]"));
            xrTableCell2.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", "[LedgerDescription]"));
            xrTableCell3.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", "[Description]"));
            lblPreparedBy.Text = "Prepared by: " + username;
            lblStoreName.Text = "Company: " + company;
            lblBranches.Text = branches;
            lblVersion.Text = typeof(rpt_gl_list_report).Assembly.GetName().Version?.ToString();
            xrPictureBox1.ImageSource = logo;
        }

	}
}
