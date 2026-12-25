using Microsoft.Extensions.Hosting;

namespace LegendSystems.API.DataProcessing.DTOs
{
    public class InvoiceLineSaleDto
    {
        public string doc_number { get; set; }
        public string Store { get; set; }
        public string item_code { get; set; }
        public string Description { get; set; }
        public decimal Cost { get; set; }
        public int lot_item { get; set; }
        public decimal incl_line_total { get; set; }
        public decimal Quantity { get; set; }
        public string SubItem { get; set; }
        public decimal Units { get; set; }
        public decimal sell_qty { get; set; }
        public int recipe_item { get; set; }
        public int physical_item { get; set; }
        public string DocLinked { get; set; }
    }
}
