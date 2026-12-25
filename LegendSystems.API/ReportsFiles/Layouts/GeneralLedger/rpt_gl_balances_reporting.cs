using System.Data;
using DevExpress.XtraReports.UI;
using DevExpress.XtraPrinting.Drawing;
namespace LegendSystems.API.ReportsFiles.Layouts.Legacy.GeneralLedger;
public partial class rpt_gl_balances_reporting : XtraReport
{
    public rpt_gl_balances_reporting(){InitializeComponent();}
    internal void Bind(DataTable rows,string title,string company,string user,string branches,ImageSource? logo)
    {
        DataSource=rows;DataMember=null;label1.Text=title;lblPreparedBy.Text="Prepared by: "+user;lblStoreName.Text="Company: "+company;lblBranches.Text=branches;lblVersion.Text="Version: "+typeof(rpt_gl_balances_reporting).Assembly.GetName().Version;xrPictureBox1.ImageSource=logo;
        GroupHeader1.GroupFields.Clear();
        GroupHeader1.GroupFields.Add(new GroupField("Store",XRColumnSortOrder.Ascending));
        GroupHeader1.GroupFields.Add(new GroupField("Number",XRColumnSortOrder.Ascending));
        tableCell1.ExpressionBindings.Clear();
        tableCell1.ExpressionBindings.Add(new ExpressionBinding("BeforePrint","Text","Concat('BRANCH: ', [Store], '   GL NUMBER: ', [Number], ' - ', [Description])"));
    }
}
