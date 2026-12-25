namespace LegendSystems.API.DTOs
{
    public class CompanyParametersFullResponseDto
    {
        public bool Success { get; set; }
        public string Message { get; set; }

        public DenominatorsDto Denominators { get; set; }
        public CompanyParametersDto Parameters { get; set; }
        public CompanyParameters2Dto Parameters2 { get; set; }

        public List<TaxTypeDto> VatTypes { get; set; }
        public string DefaultVatDisplay { get; set; }

        public List<CustomerCategoryDto> CustomerCategories { get; set; }
        public List<PriceListDto> PriceLists { get; set; }
    }
}
