namespace LegendSystems.API.DataProcessing.DTOs
{
    public class ProcessLogDto
    {
        public string Company { get; set; }

        public string Message { get; set; }

        public DateTime Time { get; set; }

        public string Level { get; set; }   // INFO, SUCCESS, WARNING, ERROR

        public string Step { get; set; }    // STOCK_CHECK, LEDGER, TAX, PAYMENT

        public int Progress { get; set; }   // 0 - 100
    }
}
