namespace LegendSystems.API.DataProcessing.DTOs
{
    public class GroupLedgerAccountsDto
    {
        public string countvar { get; set; }
        public string purvar { get; set; }
        public string cash { get; set; }
        public string voucher { get; set; }
        public string credit_card { get; set; }
        public string debit_card { get; set; }
        public string cheque { get; set; }
        public string cashup_variance { get; set; }
        public string stock_variance { get; set; }
        public string cash_drop { get; set; }
        public string discount_account { get; set; }
        public string snap_scan_account { get; set; }
        public string zapper_account { get; set; }
        public string fnbqr_account { get; set; }
        public string tax_control { get; set; }
        public string customer_control { get; set; }
        public string supplier_control { get; set; }
    }

}
