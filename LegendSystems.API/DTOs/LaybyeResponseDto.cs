namespace LegendSystems.API.DTOs
{
    public class LaybyeResponseDto
    {
        public bool Success { get; set; }
        public string Message { get; set; }
        public LaybyeDto Data { get; set; }
    }
}
