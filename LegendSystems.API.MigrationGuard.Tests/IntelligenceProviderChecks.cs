using System.Net;
using LegendSystems.API.Authentication;
using LegendSystems.API.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

internal static class IntelligenceProviderChecks
{
    internal static async Task RunAsync()
    {
        var settings = new ConfigurationManager();
        settings["Intelligence:Companies:1:AllowExternalQuestionInterpretation"] = "true";
        settings["Intelligence:Companies:1:Provider"] = "Ollama";
        settings["Intelligence:Providers:Ollama:Model"] = "fixture-local";
        var company = new AssignmentCompany(1, "Synthetic", "active", "invalid", 3306, "synthetic", null, null);
        var scope = new CompanyScope(company, 1, 1, 1, "test", "test", new Dictionary<string, int>(), ["001"], 1, false, false);
        using var transport = new FixtureTransport();
        using var client = new HttpClient(transport);
        var service = new ExternalIntelligenceInterpreter(new FixtureClient(client), settings,
            NullLogger<ExternalIntelligenceInterpreter>.Instance);
        var day = new DateOnly(2026, 12, 14);
        var plan = await service.InterpretAsync(scope, "fixture question", day, default);
        Check(plan is { Metric: "sales", Store: "001" } && transport.Uri?.ToString() == "http://127.0.0.1:11434/api/chat" &&
            !transport.HasAuthorization && transport.Body.Contains("fixture question") && transport.Body.Contains("fixture-local"),
            "Ollama loopback request and approved structured plan");
        transport.Status = HttpStatusCode.ServiceUnavailable;
        Check(await service.InterpretAsync(scope, "fixture question", day, default) is null,
            "provider HTTP failure returns no plan");
    }

    private static void Check(bool valid, string name)
    {
        if (!valid) throw new InvalidOperationException(name);
        Console.WriteLine("Passed Intelligence provider: " + name);
    }

    private sealed class FixtureClient(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }

    private sealed class FixtureTransport : HttpMessageHandler
    {
        internal Uri? Uri { get; private set; }
        internal string Body { get; private set; } = "";
        internal bool HasAuthorization { get; private set; }
        internal HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Uri = request.RequestUri;
            HasAuthorization = request.Headers.Authorization is not null;
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new(Status)
            {
                Content = new StringContent("""
                    {"message":{"content":"{\"report\":\"sales\",\"from\":\"2026-12-01\",\"through\":\"2026-12-14\",\"store\":\"001\",\"compare\":false}"}}
                    """)
            };
        }
    }
}
