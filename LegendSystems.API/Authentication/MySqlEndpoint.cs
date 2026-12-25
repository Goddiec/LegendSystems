namespace LegendSystems.API.Authentication;

internal static class MySqlEndpoint
{
    internal static string? CanonicalHost(string? host) =>
        string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) ? "127.0.0.1" : host;

    internal static bool SameHost(string? left, string? right) =>
        string.Equals(CanonicalHost(left), CanonicalHost(right), StringComparison.OrdinalIgnoreCase);
}
