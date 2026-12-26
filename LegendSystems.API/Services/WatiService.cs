using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MySqlConnector;

namespace LegendSystems.API.Services
{
    public sealed class WatiService
    {
        private static readonly HttpClient Client = new HttpClient(new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false
        })
        { Timeout = TimeSpan.FromSeconds(30) };

        public async Task SendTestAsync(MySqlConnection connection, string recipient, CancellationToken ct)
        {
            string url, token;
            await using (var command = new MySqlCommand(@"SELECT whatsapp_enabled, whatsapp_provider,
                clientIdUrl, authToken FROM tbltwilioparameters WHERE ID=1", connection))
            await using (var reader = await command.ExecuteReaderAsync(ct))
            {
                if (!await reader.ReadAsync(ct) || !reader.GetBoolean(0))
                    throw new InvalidOperationException("Enable and save WhatsApp settings first.");
                if (reader.IsDBNull(1) || !string.Equals(reader.GetString(1), "WATI", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Select WATI as the provider.");
                url = reader.IsDBNull(2) ? "" : reader.GetString(2).Trim();
                token = reader.IsDBNull(3) ? "" : reader.GetString(3).Trim();
            }
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
                !uri.Host.EndsWith(".wati.io", StringComparison.OrdinalIgnoreCase) || !uri.IsDefaultPort ||
                uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0)
                throw new InvalidOperationException("Enter your HTTPS WATI tenant URL on wati.io.");
            if (token.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) token = token.Substring(7).Trim();
            if (string.IsNullOrWhiteSpace(token)) throw new InvalidOperationException("Save your WATI API token first.");
            var endpoint = url.TrimEnd('/') + "/api/v1/sendSessionMessage/" + Uri.EscapeDataString(recipient)
                + "?messageText=" + Uri.EscapeDataString("Legend Systems - Test WhatsApp message. Your integration is working.");
            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await Client.SendAsync(request, ct);
            if ((int)response.StatusCode == 401 || (int)response.StatusCode == 403)
                throw new InvalidOperationException("WATI authentication failed. Check your API token and tenant URL.");
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"WATI rejected the request (HTTP {(int)response.StatusCode}). Check the recipient and active 24-hour conversation.");
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            if (!json.RootElement.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.True)
                throw new InvalidOperationException("WATI did not confirm acceptance. Check the active conversation and WATI dashboard before retrying.");
        }
    }
}
