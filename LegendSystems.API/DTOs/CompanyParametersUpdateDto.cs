namespace LegendSystems.API.DTOs
{
    public class CompanyParametersUpdateDto
    {
        public string CompanyName { get; set; }
        public string Address1 { get; set; }
        public string Address2 { get; set; }
        public string Address3 { get; set; }
        public string Address4 { get; set; }
        public string Address5 { get; set; }
        public string Info1 { get; set; }
        public string Info2 { get; set; }
        public string Info3 { get; set; }
        public string Info4 { get; set; }
        public string Info5 { get; set; }
        public int QuoteValidFor { get; set; }

        public string txtCashAcc { get; set; }
        public string txtVoucherAcc { get; set; }
        public string txtCCAcc { get; set; }
        public string txtDCAcc { get; set; }
        public string txtChequeAcc { get; set; }
        public string txtCashupVAcc { get; set; }
        public string txtStockVAcc { get; set; }
        public string txtCashCus { get; set; }
        public string txtOrderCus { get; set; }
        public string txtCashDropAcc { get; set; }
        public string txtDiscountAcc { get; set; }
        public string txtSnapScan { get; set; }
        public string txtZapper { get; set; }
        public string txtFNBQR { get; set; }
        public string txtUbereats { get; set; }
        public string txtDeliveryPay { get; set; }

        public string txtSupControl { get; set; }
        public string txtSPCBDiscount { get; set; }
        public string txtCusControl { get; set; }
        public string txtCSCBDiscount { get; set; }
        public string txtInterestAcc { get; set; }
        public string txtSales { get; set; }
        public string txtInvenAdjust { get; set; }
        public string txtCOS { get; set; }
        public string txtInventory { get; set; }
        public string txtMsg1 { get; set; }
        public string txtMsg2 { get; set; }
        public string txtMsg3 { get; set; }
        public string txtCode1 { get; set; }
        public string txtCode2 { get; set; }
        public string txtCode3 { get; set; }
        public string txtCode4 { get; set; }
        public string txtCode5 { get; set; }
        public string txtCode6 { get; set; }
        public string txtCode7 { get; set; }
        public string txtCode8 { get; set; }
        public string txtCode9 { get; set; }
        public string txt_culture_info { get; set; }
        public string txtSymbol { get; set; }
        public string txtInvPrefix { get; set; }
        public string txtCusPrefix { get; set; }
        public string txtSupPrefix { get; set; }
        public bool check_store_first { get; set; }

        public bool change_pop_up { get; set; }
        public bool show_item_code { get; set; }
        public bool check_plu { get; set; }
        public string AutoGenInvCodes { get; set; }
        public string AutoGenSupCodes { get; set; }
        public string AutoGenCusCodes { get; set; }
        public bool normal_statement { get; set; }
        public bool show_cost_price_ibt { get; set; }

        public bool use_inclusive { get; set; }
        public bool max_windows { get; set; }
        public bool negative_stock { get; set; }
        public bool save_inoives { get; set; }
        public string NegStockMan { get; set; }
        public string branch_store { get; set; }
        public string update_db { get; set; } = "0";
        public string tender_sell { get; set; } = "0";
        public string AllowCancel { get; set; }
        public string defult_vat { get; set; }

        public string approve_first { get; set; }
        public string PrintDeliveryNote { get; set; }
        public string SyncPO { get; set; }
        public string cus_invoice_incl { get; set; }
        public string user_multicurrency { get; set; }
        public string ho_trans { get; set; }
        public string print_supporting_doc { get; set; }
        public string use_smart_invoice { get; set; }
        public string direct_smart { get; set; }
        public string use_grn_price { get; set; }
        public string default_remarks { get; set; }
    }
}
