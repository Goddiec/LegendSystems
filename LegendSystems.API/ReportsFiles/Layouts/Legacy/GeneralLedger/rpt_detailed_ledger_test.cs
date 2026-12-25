using DevExpress.XtraReports.UI;
using System;
using System.Collections;
using System.ComponentModel;
using System.Drawing;

namespace LegendSystems.API.ReportsFiles.Layouts.Legacy.GeneralLedger
	{
	public partial class rpt_detailed_ledger_test : DevExpress.XtraReports.UI.XtraReport
		{
		private decimal runningTotal = 0;
		public rpt_detailed_ledger_test()
			{
			InitializeComponent();
			}


		private void lbl_cumulative_BeforePrint(object sender, System.Drawing.Printing.PrintEventArgs e)
			{
			// Add the current row's value to the total
			runningTotal += Convert.ToDecimal(GetCurrentColumnValue("Debit")) - Convert.ToDecimal(GetCurrentColumnValue("Credit"));

			// Assign to the label
			((XRLabel)sender).Text = runningTotal.ToString("N2");
			}

			}
	}
