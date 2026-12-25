using System.Data;
using DevExpress.XtraReports.UI;
using DevExpress.XtraPrinting.Drawing;
namespace LegendSystems.API.ReportsFiles.Layouts.Legacy.GeneralLedger;
public partial class tax_report : XtraReport
{
    public tax_report(){InitializeComponent();}
    internal void Bind(DataTable rows,string title,string company,string user,string branches,ImageSource? logo)
    {
        DataSource=rows;DataMember=null;label1.Text=title;lblPreparedBy.Text="Prepared by: "+user;lblStoreName.Text="Company: "+company;lblBranches.Text=branches;xrPictureBox1.ImageSource=logo;
        GroupFooter1.Level=GroupHeader1.Level;
        xrLabel2.ExpressionBindings.Add(new ExpressionBinding("BeforePrint","Text","Concat('Store: ',[store],' - ',[store_name])"));
        tableCell3.ExpressionBindings.Add(new ExpressionBinding("BeforePrint","Text","Concat('Tax Type: ',[tax_type],' - ',[tax_description])"));
        xrLabel4.ExpressionBindings.Add(new ExpressionBinding("BeforePrint","Text","[trans_type]"));
    }
}
