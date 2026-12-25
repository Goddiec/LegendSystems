using System.Data;
using System.Drawing;
using DevExpress.XtraReports.UI;
using DevExpress.XtraPrinting.Drawing;
namespace LegendSystems.API.ReportsFiles.Layouts.Legacy.Suppliers;
public partial class rptSupplier_doc_Analysis : XtraReport
{
    public rptSupplier_doc_Analysis(){InitializeComponent();}
    internal void Bind(DataTable rows, ImageSource? logo)
    {
        DataSource=rows; DataMember=null;
        label1.Text="Supplier Document Analysis";
        lblStoreName.Text=""; lblPreparedBy.Text=""; lblBranches.Text="";
        xrPictureBox1.ImageSource=logo;
        xrTableCell4.TextFormatString="{0:n2}";
        GroupHeader3.RepeatEveryPage=true;
        Detail.SortFields.Add(new GroupField("sale_date",XRColumnSortOrder.Ascending));
        Detail.SortFields.Add(new GroupField("total_incl",XRColumnSortOrder.Ascending));
        Detail.BeforePrint += (_,e) => {
            var description=Convert.ToString(GetCurrentColumnValue("doc_desc"))?.Trim().ToUpperInvariant();
            xrTableCell1.ForeColor=description switch { "GOODS RECEIVED NOTE" => Color.Blue, "SUPPLIER INVOICE" => Color.Green, _ => Color.Black };
        };
    }
}
