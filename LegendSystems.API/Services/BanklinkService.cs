using System.Net.Http.Headers;
using System.Text.Json;
namespace LegendSystems.API.Services;
public sealed class BanklinkService(IHttpClientFactory factory, IConfiguration config)
{
    public bool Configured(ulong companyId) => config.GetValue<bool>("Banklink:Enabled") &&
        config.GetValue<bool>("Banklink:SandboxMode") && Key(companyId).StartsWith("sk_test_", StringComparison.Ordinal);
    private string Key(ulong id) => config[$"Banklink:Companies:{id}:ApiKey"] ?? "";
    public async Task<JsonElement> ReadAsync(ulong companyId, string path, CancellationToken ct)
    {
        if (!Configured(companyId)) throw new InvalidOperationException("Sandbox is not configured.");
        using var client = factory.CreateClient("BanklinkSandbox");
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.banklink.co.za/v1/" + path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Key(companyId));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using var response = await client.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode) throw new HttpRequestException("Banklink request failed.", null, response.StatusCode);
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var json = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        return json.RootElement.Clone();
    }
}
