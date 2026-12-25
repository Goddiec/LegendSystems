using System.Data;
using DevExpress.XtraReports.UI;
namespace LegendSystems.API.ReportsFiles.Layouts;
public partial class supplier_invoice_report : XtraReport
{
    public supplier_invoice_report() => InitializeComponent();
    public void BindDocument(DataTable data, int docType, bool hideCost)
    {
        DataSource = data;
        DataMember = string.Empty;
        if (data.Columns.Contains("store"))
            GroupHeader1.GroupFields.Insert(0, new GroupField("store"));
        string title = docType switch { 10 => "SUPPLIER INVOICE", 11 => "RETURN & DEBIT", 12 => "PURCHASE ORDER", 13 => "GOODS RECEIVED NOTE", _ => throw new ArgumentOutOfRangeException(nameof(docType)) };
        xrPictureBox1.Visible = false;
        xrLabel1.BeforePrint += (_, _) => xrLabel1.Text = title;
        xrPictureBox2.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "ImageSource", "[com_logo]"));
        Bind(lbl_item_code, "[item_code]");
        Bind(lbl_description, "[description]");
        Bind(lbl_qty, "[quantity]");
        Bind(lbl_tax, "[tax_per]");
        Bind(lblAccNum, "[supplier_num]");
        Bind(lblCompanyName, "[CompanyName]");
        Bind(lblCompanyAddr1, "[Address1]");
        Bind(lblCompanyAddr2, "[Address2]");
        Bind(lblCompanyAddr3, "[Address3]");
        Bind(lblUser, "[user_description]");
        Bind(lbl_sale_date, "[sale_date]");
        Bind(lbl_net_mass, "[net_mass]");
        Bind(lblweight, "[weight_total]");
        Bind(xrLabel19, "[TaxCode]");
        Bind(xrLabel14, "[doc_by]");
        Bind(xrLabel17, "[doc_date]");
        Bind(txt_cell, "'Cellphone: ' + [Cellphone]");
        Bind(txt_email, "'Email: ' + [Email]");
        Bind(txt_tel, "'Tel: ' + [Telephone]");
        Bind(lblInfor1, "[Info1]");
        Bind(lblInfor2, "[Info2]");
        Bind(lblInfor3, "[Info3]");
        Bind(lblInfor4, "[Info4]");
        Bind(lblInfor5, "[Info5]");
        Bind(lbl_unit_price, hideCost ? "'****.**'" : "[CurrencySymbol] + FormatString('{0:N2}', [excl_price])");
        Bind(lbl_total_line_incl, hideCost ? "'****.**'" : "[CurrencySymbol] + FormatString('{0:N2}', [excl_line_total])");
        Bind(lblSubTotal, hideCost ? "'****.**'" : "[CurrencySymbol] + FormatString('{0:N2}', ([total_exlusive]-[discount]))");
        Bind(lblDiscount, hideCost ? "'****.**'" : "[CurrencySymbol] + FormatString('{0:N2}', [discount])");
        Bind(lblVatTotal, hideCost ? "'****.**'" : "[CurrencySymbol] + FormatString('{0:N2}', [total_tax])");
        Bind(lblTotal, hideCost ? "'****.**'" : "[CurrencySymbol] + FormatString('{0:N2}', [total_incl])");
        lbl_sale_date.TextFormatString = "{0:yyyy-MM-dd}";
    }
    private static void Bind(XRControl control, string expression)
    {
        control.ExpressionBindings.Clear();
        control.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", expression));
    }
}
