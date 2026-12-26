namespace LegendSystems.API.Models.DataProcessing;

public sealed class ProcessingCompany
{
    public long Idx { get; init; }
    public string CompanyName { get; init; } = string.Empty;
    public string Host { get; init; } = string.Empty;
    public string DatabaseName { get; init; } = string.Empty;
    public string Username { get; init; } = string.Empty;
    public string Password { get; init; } = string.Empty;
    public uint Port { get; init; } = 3306;
    public string? Prefix { get; init; }
    public string? Country { get; init; }
    public string? CurrencyCode { get; init; }
}
