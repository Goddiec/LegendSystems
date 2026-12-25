using LegendSystems.API.Database;
using MySqlConnector;

namespace LegendSystems.API.Database.Migrations
{
    public sealed class V071_CreateCustomerPrintDocumentsView
        : IDatabaseMigration, IDatabaseMigrationChecksum
    {
        public string Version => "071";
        public string Description => "Create customer print documents view";

        private const string ViewSql = @"
CREATE OR REPLACE VIEW view_customer_print_documents AS
SELECT l.ID AS line_id, h.count_num, h.currency_code, h.exchange_rate, 
                        CASE WHEN h.doc_type in (1,111) THEN 'Invoice by: ' WHEN h.doc_type=2 THEN 'Credit by: ' WHEN h.doc_type=3 THEN 'Quote by: ' WHEN h.doc_type=4 THEN 'Order by: ' WHEN h.doc_type=7 THEN 'Proforma by: ' END As invoice_by, CASE WHEN h.doc_type in (1,111) THEN 'Invoice Date: ' WHEN h.doc_type=2 THEN 'Credit Date: ' WHEN h.doc_type=3 THEN 'Quote Date: ' WHEN h.doc_type=4 THEN 'Order Date: ' WHEN h.doc_type=7 THEN 'Proforma Date: ' END As invoiced_date, h.doc_number, h.till_num, 
                        h.user_id, h.weight_total, h.shift_num, h.doc_type, h.doc_desc, 
                        CASE WHEN h.doc_type in (1,111) THEN 'Invoice No.' WHEN h.doc_type=2 THEN 'Credit No.' WHEN h.doc_type=3 THEN 'Quote No.' WHEN h.doc_type=4 THEN 'Sales Order No.' WHEN h.doc_type=7 THEN 'Proforma No.' END As header, h.sale_date, 
                        h.sale_time, round(h.total_incl,2) As total_incl, round(-h.discount,2) As discount, 
                        round(h.total_tax,2) As total_tax, round((h.total_incl-h.total_tax),2) As total_exlusive, 
                        round(h.change_amnt,2) As change_amnt, h.customer As customercode, c.Description As customer, 
                        h.sales_code, round(h.total_tender,2) As total_tender, round(h.cash,2) As cash, 
                        round(h.credit_card,2) As credit_card, round(h.debit_card,2) As debit_card, 
                        round(h.cheque,2) As cheque, round(h.voucher,2) As voucher, round(h.account,2) As account, 
                        round(h.snap_scan,2) snap_scan, round(h.zapper,2) As zapper, round(h.extra,2) As extra, 
                        round(h.offline_card,2) As offline_card, round(h.fnb_qr,2) As fnb_qr, h.CC_detail, 
                        h.DC_detail, h.CQ_detail, h.store, CASE WHEN h.delivery_1 = '' THEN CONCAT(c.PhysicalAddress1, ' ', c.PhysicalAddress2, ' ', c.PhysicalAddress3,' ', c.PhysicalAddress4,' ', c.PhysicalAddress5,' ', c.PhysicalAddress6,' ', c.PhysicalAddress7,' ', c.PhysicalAddress8) ELSE CONCAT(h.delivery_1, ' ',h.delivery_2, ' ', h.delivery_3, ' ', h.delivery_4, ' ', h.delivery_5) END As customerAddress, h.delivery_1, h.delivery_2, h.delivery_3, h.delivery_4, h.delivery_5, 
                        h.contact_name, h.customer_VAT_reg, h.delivery_date, h.total_cost As total_cost, h.supplier_num, 
                        h.reference_1, h.reference_2, h.deliveryTel, h.disc_per, h.excl_invoice, 
                        l.item_code As item_code, l.item_code As main_item, l.description, l.serialNumber, l.unit, 
                        l.quantity, round(l.excl_price,2) As excl_price, round(l.incl_price,2) As incl_price, 
                        round(l.tax,2) As tax, l.tax_per, round(l.incl_line_total,2) As incl_line_total, 
                        round((l.incl_line_total/((tax_per+100)/100)),2) As excl_line_total, l.deposit, 
                        l.total_incl_disc, l.deliver, l.cost_price, (l.quantity*l.net_mass) As net_mass, 
                        c.Description As customer_name, c.hide_credit_limit, c.Balance01, c.Balance02, 
                        c.Balance03, c.Balance04, c.Balance05, c.Balance06, c.Balance07, c.Balance08, c.Balance09, c.Balance10, c.Balance11, c.Balance12, c.Balance13, c.LastBal01, c.LastBal02, c.LastBal03, c.LastBal04, c.LastBal05, c.LastBal06, c.LastBal07, c.LastBal08, c.LastBal09, c.LastBal10, c.LastBal11, c.LastBal12, c.LastBal13, c.SalesBal01, c.SalesBal02, c.SalesBal03, c.SalesBal04, c.SalesBal05, c.SalesBal06, c.SalesBal07, c.SalesBal08, c.SalesBal09, c.SalesBal10, c.SalesBal11, c.SalesBal12, c.SalesBal13, c.LastSalesBal01, c.LastSalesBal02, c.LastSalesBal03, c.LastSalesBal04, c.LastSalesBal05, c.LastSalesBal06, c.LastSalesBal07, c.LastSalesBal08, c.LastSalesBal09, c.LastSalesBal10, c.LastSalesBal11, c.LastSalesBal12, c.LastSalesBal13, c.Address01, c.Address02, c.Address03, c.Address04, c.Address05, c.Address06, c.Address07, c.Address08, c.PhysicalAddress1, c.PhysicalAddress2, c.PhysicalAddress3, c.PhysicalAddress4, c.PhysicalAddress5, c.PhysicalAddress6, c.PhysicalAddress7, c.PhysicalAddress8, c.Creditlimit, c.Cellphone, c.Tel, c.Fax, c.Email, c.TaxRef, c.UserDefined1, c.UserDefined2, c.UserDefined3, c.UserDefined4, c.UserDefined5, c.UserDefined6, c.DocContact, c.balance, c.CustomerName, c.VatNumber, c.Birthday, c.Title, c.RegNumber, c.OrderNumber, c.reference As customer_reference, c.terms, h.user_id As username, m.Description As salesman_name, r.InvoiceMsg1, r.InvoiceMsg2, r.InvoiceMsg3, p.description As CompanyName, p.address_1 As Address1, p.address_2 As Address2, p.address_3 As Address3, p.address_4 As Address4, p.address_5 As Address5, p.Info1, p.Info2, p.Info3, p.Info4, p.Info5, p.BankDetails, p.Message1, p.Message2, p.Message3, r.com_logo, CONCAT('*',h.doc_number,'*') As barcode, (c.Balance01 + c.Balance02 + c.Balance03 + c.Balance04 + c.Balance05 + c.Balance06 + c.Balance07 + c.Balance08 + c.Balance09 + c.Balance10 + c.Balance11 + c.Balance12 + c.Balance13 + c.LastBal01 + c.LastBal02 + c.LastBal03 + c.LastBal04 + c.LastBal05 + c.LastBal06 + c.LastBal07 + c.LastBal08 + c.LastBal09 + c.LastBal10 + c.LastBal11 + c.LastBal12 + c.LastBal13) As BalanceTotal, cy.Symbol As CurrencySymbol, h.user_id AS Reprinted_By, v.description As ReprintedByName, h.smart_invoice, h.smart_invoice_number, h.sdcId, h.rcptSign, h.mrcNo, h.vsdcRcptPbctDate, h.zraqrcodelink, 0 AS bt_mode 
                        FROM tblsalesheader h 
                        JOIN tblsaleslines l ON h.doc_number=l.doc_number AND h.store=l.store AND h.doc_type=l.doc_type 
                        JOIN tblcustomers c ON h.customer=c.Code AND h.store = c.store 
                        LEFT JOIN tblsalesman m ON h.sales_code=m.Code 
                        JOIN tblmultistore p ON h.store=p.code 
                        JOIN tblmulticurrency cy ON h.currency_code=cy.Code 
                        LEFT JOIN tblusers v ON h.user_id=v.username 
                        CROSS JOIN tblparameters r
WHERE h.doc_type IN (1, 2, 3, 4);
";

        public async Task UpAsync(MySqlConnection connection)
        {
            await DatabaseMigrationService.ExecuteSqlAsync(connection, ViewSql);
        }

        public string ChecksumContent => ViewSql;
    }
}
