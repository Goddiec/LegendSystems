using System.Data;
using DevExpress.XtraReports.UI;
using DevExpress.XtraPrinting.Drawing;
namespace LegendSystems.API.ReportsFiles.Layouts.Legacy.GeneralLedger;
public partial class rpt_cash_movement : XtraReport
{
    public rpt_cash_movement(){InitializeComponent();}
    internal void Bind(DataTable rows,string title,string company,string user,string branches,ImageSource? logo)
    {
        DataSource=rows;DataMember=null;label1.Text=title;lblPreparedBy.Text="Prepared by: "+user;lblStoreName.Text="Company: "+company;lblBranches.Text=branches;lblVersion.Text="Version: "+typeof(rpt_cash_movement).Assembly.GetName().Version;xrPictureBox1.ImageSource=logo;
        void Set(XRTableCell cell,string expression){cell.ExpressionBindings.Clear();cell.ExpressionBindings.Add(new ExpressionBinding("BeforePrint","Text",expression));}
        Set(lbl_date,"[Date]");Set(lbl_acc,"[Acc]");Set(lbl_ref,"[Reference]");Set(lbl_description,"[Description]");Set(lbl_tax,"[Tax]");Set(lbl_amount,"[Amount]");Set(lbl_name,"Concat([customername], [ledgername], [suppliername])");Set(tableCell1,"[PR]");Set(tableCell3,"Concat('GL ACCOUNT: ', [LinkAcc], ' - ', [ledgername])");
        Detail.SortFields.Add(new GroupField("Date",XRColumnSortOrder.Ascending));
    }
}
