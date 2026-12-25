namespace LegendSystems.API.DTOs
{
    public sealed class PostPaymentBatchRequestDto
    {
        public string CashbookAccount { get; set; } = string.Empty;
        public string Store { get; set; } = string.Empty;
        public string UserId { get; set; } = string.Empty;
        public bool IsLastYear { get; set; }
        public string gl_column_name { get; set; } = string.Empty;
        public string sup_column_name { get; set; } = string.Empty;
        public string cus_column_name { get; set; } = string.Empty;
        public List<int>? JournalIds { get; set; }
    }
}
