using System.Data;
using DevExpress.XtraReports.UI;
using DevExpress.XtraPrinting.Drawing;
namespace LegendSystems.API.ReportsFiles.Layouts.Legacy.POS;
public partial class cashup_reporting : XtraReport
{
    public cashup_reporting(){InitializeComponent();}
    internal void Bind(DataTable rows,ImageSource? logo)
    {
        DataSource=rows;DataMember=null;label1.Text="Cashup Summary Report";xrPictureBox1.ImageSource=logo;
        GroupHeader1.GroupFields.Clear();
        GroupHeader1.GroupFields.Add(new GroupField("store",XRColumnSortOrder.Ascending));
        GroupHeader1.GroupFields.Add(new GroupField("CashupNum",XRColumnSortOrder.Ascending));
    }
}
