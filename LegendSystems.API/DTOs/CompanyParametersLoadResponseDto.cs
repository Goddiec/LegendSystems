namespace LegendSystems.API.DTOs
{
    public class CompanyParametersLoadResponseDto
    {
        public bool Success { get; set; }
        public string Message { get; set; }

        public CompanyParametersDto Parameters { get; set; }
        public List<TaxTypeDto> VatTypes { get; set; } = new();

        public string DefaultVatDisplay { get; set; }
    }
}
