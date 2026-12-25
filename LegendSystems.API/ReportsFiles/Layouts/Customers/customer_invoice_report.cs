using System.Data;
using DevExpress.XtraReports.UI;

namespace LegendSystems.API.ReportsFiles.Layouts;

public partial class customer_invoice_report : XtraReport
{
    public customer_invoice_report() => InitializeComponent();

    public void BindDocument(DataTable data, int docType)
    {
        DataSource = data;
        DataMember = string.Empty;
        string title = docType switch
        {
            1 => "TAX INVOICE", 2 => "CREDIT NOTE", 3 => "QUOTATION", 4 => "SALES ORDER",
            _ => throw new ArgumentOutOfRangeException(nameof(docType))
        };
        // The original heading artwork was a WinForms project resource.
        // Use the existing heading label instead of referencing that resource.
        xrPictureBox1.Visible = false;
        xrLabel1.BeforePrint += (_, _) => xrLabel1.Text = title;
        xrPictureBox2.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "ImageSource", "[com_logo]"));
        Bind(txt_address_1, "[Address01]");
        Bind(txt_address_2, "[Address02]");
        Bind(txt_address_3, "[Address03]");
        Bind(txt_address_4, "[Address04]");
        Bind(txt_address_5, "[Address05]");
        Bind(txt_address_6, "[Address06]");
        Bind(txt_contact, "[contact_name]");
        Bind(lblAddrLine1, "[delivery_1]");
        Bind(lblAddrLine2, "[delivery_2]");
        Bind(lblAddrLine3, "[delivery_3]");
        Bind(lblAddrLine4, "[delivery_4]");
        Bind(lblAddrLine5, "[delivery_5]");
        Bind(lbl_item_code, "[item_code]");
        Bind(lbl_description, "[description]");
        Bind(lbl_qty, "[quantity]");
        Bind(lbl_unit_price, "[CurrencySymbol] + FormatString('{0:N2}', [excl_price])");
        Bind(txt_mass, "[net_mass]");
        Bind(txt_unit, "[unit]");
        Bind(txt_discount, "FormatString('{0:N2}', [total_incl_disc])");
        Bind(lbl_tax, "FormatString('{0:N2}', [tax_per])");
        Bind(txt_reference, "[reference_1]");
        Bind(txt_sales_code, "[sales_code]");
        Bind(lblweight, "[weight_total]");
        Bind(lbl_total_line_incl, "[CurrencySymbol] + FormatString('{0:N2}', [excl_line_total])");
        Bind(lblAccNum, "[customer]");
        Bind(lblVatTotal, "[CurrencySymbol] + FormatString('{0:N2}', [total_tax])");
        Bind(lblSubTotal, "[CurrencySymbol] + FormatString('{0:N2}', [total_exlusive])");
        Bind(lblDiscount, "[CurrencySymbol] + FormatString('{0:N2}', [discount])");
        Bind(lblTotal, "[CurrencySymbol] + FormatString('{0:N2}', [total_incl])");
        Bind(lblCompanyName, "[CompanyName]");
        Bind(lblCompanyAddr1, "[Address1]");
        Bind(lblCompanyAddr2, "[Address2]");
        Bind(lblCompanyAddr3, "[Address3]");
        Bind(lblCompanySuburb, "[Address4]");
        Bind(lblCompanyCity, "[Address5]");
        Bind(lblUser, "[user_id]");
        Bind(lblInvDate, "[sale_date]");
        Bind(lblBank, "[BankDetails]");
        Bind(lblNotes, "[Message1]");
        Bind(lblInvNo, "[doc_number]");
        Bind(lblTerms, "[terms]");
        Bind(xrLabel14, "[invoice_by]");
        Bind(xrLabel17, "[invoiced_date]");
        Bind(xrLabel15, "[header]");
        Bind(txt_delivery_vat, "[customer_VAT_reg]");
        Bind(txt_vat, "[VatNumber]");
        lblInvDate.TextFormatString = "{0:yyyy-MM-dd}";
        // Do not display sample values or imply that credit/settlement calculations are implemented.
        foreach (var label in new[] { lblSettlementValue, lblEarlyValue, lbl_reprinted_by,
            lblCreditLimit, lblCreditUsed, lblAvailableBalance, xrLabel39,
            xrLabel44, xrLabel45, xrLabel46, xrLabel38 })
        {
            label.ExpressionBindings.Clear();
            label.BeforePrint += (_, _) => label.Text = string.Empty;
        }
        xrPictureBox3.Visible = false;
        if (Convert.ToString(data.Rows[0]["smart_invoice"]) == "1")
            throw new InvalidOperationException("Smart Invoice PDF requires the ZRA QR and fiscal layout integration.");
    }

    private static void Bind(XRLabel label, string expression)
    {
        label.ExpressionBindings.Clear();
        label.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", expression));
    }
}
