namespace LegendSystems.API.DataProcessing.DTOs
{
    public class InvoicePostingLineDto
    {
        public int ID { get; set; }
        public decimal discount { get; set; }
        public int isSpecial { get; set; }
        public decimal discount_perc { get; set; }
        public string doc_number { get; set; }
        public string item_code { get; set; }
        public string description { get; set; }
        public string serialNumber { get; set; }
        public string unit { get; set; }
        public decimal quantity { get; set; }
        public decimal excl_price { get; set; }
        public decimal incl_price { get; set; }
        public decimal tax { get; set; }
        public decimal tax_per { get; set; }
        public decimal incl_line_total { get; set; }
        public int QtyOnHand { get; set; }
        public string store { get; set; }
        public decimal deposit { get; set; }
        public decimal total_incl_disc { get; set; }
        public DateTime sale_date { get; set; }
        public string deliver { get; set; }
        public decimal cost_price { get; set; }
        public string tax_type { get; set; }
        public string rep_code { get; set; }
        public string doc_type { get; set; }
        public string customer { get; set; }
        public string category { get; set; }
        public string lot_item { get; set; }
        public string period { get; set; }
        public string type { get; set; }
        public decimal net_mass { get; set; }
        public int status { get; set; }
        public int link { get; set; }
        public decimal link_qty { get; set; }
        public int DI { get; set; }
        public int ho_sales { get; set; }
        public decimal qty_left { get; set; }
        public string DocLinked { get; set; }
        public string main_item { get; set; }
        public string supplier { get; set; }
        public int smart { get; set; }
        public decimal int_line_excl { get; set; }
        public decimal int_line_incl { get; set; }
        public decimal int_line_tax { get; set; }
        public decimal int_line_total { get; set; }
        public decimal exchange_rate_line { get; set; }
        public int commission_item { get; set; }
        public decimal commission_per { get; set; }
        public string com_group { get; set; }
        //mmmmmmmmmmmmmmmmmm
        public string store_code { get; set; }
        public string group_num { get; set; }
        public decimal total_after_disc { get; set; }
        public decimal Tax { get; set; }
        public decimal cost_this_13 { get; set; }
        public string sales { get; set; }
        public string inventory { get; set; }
        public string supplier_control { get; set; }
        public string grn_control { get; set; }
        public string cos { get; set; }
        public string countvar { get; set; }
        public string purvar { get; set; }
        public string customer_control { get; set; }
        public string tax_control { get; set; }
        public string category_main { get; set; }
    }
}
