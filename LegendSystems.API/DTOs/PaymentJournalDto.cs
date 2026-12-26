using System;
namespace LegendSystems.API.DTOs
{
    public sealed class PaymentJournalDto
    {
        public int ID { get; set; }
        public DateTime Date { get; set; }
        public decimal Credit { get; set; }
        public decimal Debit { get; set; }
        public decimal Tax { get; set; }
        public decimal Discount { get; set; }
        public decimal Average { get; set; }
        public decimal UnitCost { get; set; }
        public decimal NewQty { get; set; }
        public decimal Value { get; set; }
        public decimal PeriodQty { get; set; }
        public decimal QtyIn { get; set; }
        public decimal QtyOut { get; set; }
        public decimal Matched_Amount { get; set; }
        public int Period { get; set; }
        public int Type { get; set; }
        public int Status { get; set; }
        public int Matched { get; set; }
        public int number_per { get; set; }
        public string DocNumber { get; set; } = "";
        public string Account { get; set; } = "";
        public string Reference { get; set; } = "";
        public string Description { get; set; } = "";
        public string Contra { get; set; } = "";
        public string Store { get; set; } = "";
        public string GCS { get; set; } = "G";
        public string DC { get; set; } = "";
        public string UserID { get; set; } = "";
        public string MainAccoutnNumber { get; set; } = "";
        public string MainAccountNumber { get; set; } = "";
        public string StoreTo { get; set; } = "";
        public string TaxType { get; set; } = "";
        public string CashbookAccount { get; set; } = "";
        public string StoreCashbok { get; set; } = "";
        public DateTime DateCaptured { get; set; }
        public string smart_invoice { get; set; } = "";
        public string adjustments { get; set; } = "";
        public string inventory { get; set; } = "";
        public string supplier_control { get; set; } = "";
        public string tax_control { get; set; } = "";
        public string customer_control { get; set; } = "";
        public string cus_cashbook { get; set; } = "";
        public string sup_cashbook { get; set; } = "";
    }
}
