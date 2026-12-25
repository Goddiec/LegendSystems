
using Microsoft.Extensions.Caching.Memory;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace LegendSystems.API.Services
{
    public sealed class SmartcallService
    {
        private readonly HttpClient _http;
        private readonly IConfiguration _configuration;
        private readonly IMemoryCache _cache;
        private readonly ILogger<SmartcallService> _logger;

        private const string TokenCacheKey = "SMARTCALL_ACCESS_TOKEN";
        private static readonly SemaphoreSlim TokenLock = new(1, 1);

        public SmartcallService(
            HttpClient http,
            IConfiguration configuration,
            IMemoryCache cache,
            ILogger<SmartcallService> logger)
        {
            _http = http;
            _configuration = configuration;
            _cache = cache;
            _logger = logger;

            var baseUrl = _configuration["Smartcall:BaseUrl"];

            if (string.IsNullOrWhiteSpace(baseUrl))
                throw new InvalidOperationException(
                    "Smartcall:BaseUrl is not configured.");

            _http.BaseAddress = new Uri(
                baseUrl.EndsWith("/") ? baseUrl : baseUrl + "/");
        }

        private string GetSetting(string key)
        {
            var value = _configuration[$"Smartcall:{key}"];

            if (string.IsNullOrWhiteSpace(value))
                throw new InvalidOperationException(
                    $"Smartcall:{key} is not configured.");

            return value;
        }

        public Task<JsonElement> GetNetworkHealthAsync(
    CancellationToken cancellationToken)
        {
            return SendAsync(
                HttpMethod.Get,
                "utilities/health",
                null,
                cancellationToken);
        }

        public Task<JsonElement> GetNetworkProductsAsync(
    string networkId,
    CancellationToken cancellationToken)
        {
            return SendAsync(
                HttpMethod.Get,
                $"smartload/networks/{Uri.EscapeDataString(networkId)}",
                null,
                cancellationToken);
        }


        private async Task<string> GetAccessTokenAsync(
            CancellationToken cancellationToken)
        {
            // Reuse cached token if it is still valid.
            if (_cache.TryGetValue(TokenCacheKey, out string? cachedToken)
                && !string.IsNullOrWhiteSpace(cachedToken))
            {
                return cachedToken;
            }

            await TokenLock.WaitAsync(cancellationToken);

            try
            {
                // Check cache again after acquiring the lock.
                if (_cache.TryGetValue(TokenCacheKey, out cachedToken)
                    && !string.IsNullOrWhiteSpace(cachedToken))
                {
                    return cachedToken;
                }

                var username = GetSetting("Username");
                var password = GetSetting("Password");

                var credentials = Convert.ToBase64String(
                    Encoding.UTF8.GetBytes($"{username}:{password}"));

                using var request = new HttpRequestMessage(
                    HttpMethod.Post, "auth");

                request.Headers.Authorization =
                    new AuthenticationHeaderValue("Basic", credentials);

                using var response = await _http.SendAsync(
                    request, cancellationToken);

                var responseBody = await response.Content.ReadAsStringAsync(
                    cancellationToken);

                if (!response.IsSuccessStatusCode)
                {
                    _logger.LogError(
                        "Smartcall authentication failed. HTTP {StatusCode}",
                        (int)response.StatusCode);

                    throw new HttpRequestException(
                        $"Smartcall authentication failed: HTTP {(int)response.StatusCode}");
                }

                using var json = JsonDocument.Parse(responseBody);

                var root = json.RootElement;

                if (!root.TryGetProperty("accessToken", out var tokenElement))
                {
                    throw new InvalidOperationException(
                        "Smartcall authentication response did not contain accessToken.");
                }

                var token = tokenElement.GetString();

                if (string.IsNullOrWhiteSpace(token))
                {
                    throw new InvalidOperationException(
                        "Smartcall returned an empty access token.");
                }

                // Default expiry if Smartcall does not return expiresAt.
                var expiry = DateTimeOffset.UtcNow.AddHours(20);

                if (root.TryGetProperty("expiresAt", out var expiresElement))
                {
                    long expiresAt;

                    if (expiresElement.ValueKind == JsonValueKind.Number)
                    {
                        expiresAt = expiresElement.GetInt64();
                    }
                    else if (expiresElement.ValueKind == JsonValueKind.String)
                    {
                        var expiryText = expiresElement.GetString();

                        if (!long.TryParse(expiryText, out expiresAt))
                        {
                            throw new InvalidOperationException(
                                "Invalid Smartcall token expiry value.");
                        }
                    }
                    else
                    {
                        throw new InvalidOperationException(
                            "Unexpected Smartcall token expiry format.");
                    }

                    // Convert milliseconds to seconds when necessary.
                    if (expiresAt > 253402300799L)
                    {
                        expiresAt /= 1000;
                    }

                    expiry = DateTimeOffset
                        .FromUnixTimeSeconds(expiresAt)
                        .AddMinutes(-5);
                }

                // Calculate remaining token lifetime.
                var cacheDuration = expiry - DateTimeOffset.UtcNow;

                if (cacheDuration <= TimeSpan.Zero)
                {
                    throw new InvalidOperationException(
                        "Smartcall returned an expired or invalid access token.");
                }

                _cache.Set(
                    TokenCacheKey,
                    token,
                    cacheDuration);

                return token;
            }
            finally
            {
                TokenLock.Release();
            }
        }


        public async Task<JsonElement> SendAsync(
            HttpMethod method,
            string endpoint,
            object? payload = null,
            CancellationToken cancellationToken = default)
        {
            var token = await GetAccessTokenAsync(cancellationToken);

            using var request = new HttpRequestMessage(method, endpoint);

            request.Headers.Authorization =
                new AuthenticationHeaderValue("Bearer", token);

            if (payload != null)
            {
                request.Content = JsonContent.Create(payload);
            }

            using var response = await _http.SendAsync(
                request, cancellationToken);

            var responseBody = await response.Content.ReadAsStringAsync(
                cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogError(
                    "Smartcall request failed. Endpoint: {Endpoint}, HTTP: {StatusCode}",
                    endpoint,
                    (int)response.StatusCode);

                throw new HttpRequestException(
                    $"Smartcall request failed: HTTP {(int)response.StatusCode}. {responseBody}");
            }

            if (string.IsNullOrWhiteSpace(responseBody))
                return JsonDocument.Parse("{}").RootElement.Clone();

            using var result = JsonDocument.Parse(responseBody);

            return result.RootElement.Clone();
        }

        public Task<JsonElement> GetNetworksAsync(
            CancellationToken cancellationToken)
        {
            return SendAsync(
                HttpMethod.Get,
                "smartload/networks",
                null,
                cancellationToken);
        }

        public Task<JsonElement> GetProductsAsync(
            string productId,
            CancellationToken cancellationToken)
        {
            return SendAsync(
                HttpMethod.Get,
                $"smartload/products/{Uri.EscapeDataString(productId)}",
                null,
                cancellationToken);
        }

        public Task<JsonElement> GetBalanceAsync(
            CancellationToken cancellationToken)
        {
            var smartloadId = GetSetting("SmartloadId");

            return SendAsync(
                HttpMethod.Get,
                $"smartload/balance/{Uri.EscapeDataString(smartloadId)}",
                null,
                cancellationToken);
        }

        public Task<JsonElement> GetDealerRegistrationAsync(
            CancellationToken cancellationToken)
        {
            var smartloadId = GetSetting("SmartloadId");

            return SendAsync(
                HttpMethod.Get,
                $"smartload/registered/{Uri.EscapeDataString(smartloadId)}",
                null,
                cancellationToken);
        }

        public Task<JsonElement> RechargeAsync(
            JsonElement payload,
            bool synchronous,
            CancellationToken cancellationToken)
        {
            var endpoint = synchronous
                ? "smartload/v2/recharges"
                : "smartload/recharges";

            return SendAsync(
                HttpMethod.Post,
                endpoint,
                payload,
                cancellationToken);
        }

        public Task<JsonElement> QueryTransactionAsync(
            string clientReference,
            CancellationToken cancellationToken)
        {
            var smartloadId = GetSetting("SmartloadId");

            return SendAsync(
                HttpMethod.Get,
                $"smartload/recharges/{Uri.EscapeDataString(smartloadId)}/{Uri.EscapeDataString(clientReference)}",
                null,
                cancellationToken);
        }
    }
}
