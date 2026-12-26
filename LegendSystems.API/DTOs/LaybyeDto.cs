namespace LegendSystems.API.DTOs
{
    public class LaybyeDto
    {
        public int Uselaybye { get; set; }
        public string CustCat { get; set; }
        public decimal DefDepPerc { get; set; }
        public int DefMonths { get; set; }
        public int ChargeFee { get; set; }
        public int FeeMethod { get; set; }
        public decimal FeeAmt { get; set; }
        public decimal FeePerc { get; set; }
        public decimal MinimumFee { get; set; }
        public decimal MaximumFee { get; set; }
        public string CustPref { get; set; }
        public int DueDateDay { get; set; }
        public string FeeAccount { get; set; }
        public string ForcePriceList { get; set; }
        public string LaybyePrefix { get; set; }
    }
}
