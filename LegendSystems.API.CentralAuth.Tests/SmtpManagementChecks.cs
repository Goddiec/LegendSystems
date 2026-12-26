using System.Text.Json;
using System.Text.RegularExpressions;
using LegendSystems.API.Authentication;

internal static class SmtpManagementChecks
{
    internal static async Task RunAsync(Action<bool, string> check)
    {
        if (!OperatingSystem.IsWindows())
        {
            Console.WriteLine("Skipped: SMTP management persistence requires Windows DPAPI.");
            return;
        }

        var directory = Directory.CreateTempSubdirectory("works-admin-smtp-");
        const string file = "smtp-platform-production.dpapi";
        try
        {
            var installed = new CentralEmailManagement.Configuration("smtp.example.test", "587", "sender@example.test",
                null, "original", "installation-fixture-password", "20", "true", "owner@example.test", null);
            string? code = null;
            string? recipient = null;
            var settings = new CentralEmailManagement(directory.FullName, file, installed, (_, to, _, body, _) =>
            {
                code = Regex.Match(body, @"\b[0-9]{6}\b").Value;
                recipient = to;
                return Task.CompletedTask;
            });
            var forbidden = new CentralSmtpInput("another.example.test", 587, installed.From, null, "replacement", "test-secret", 20);
            check(!await settings.TestAsync(forbidden, 9, true, default) && code is null,
                "SMTP editor rejects an endpoint outside the installation policy");
            var candidate = forbidden with { Host = installed.Host };
            check(await settings.TestAsync(candidate, 9, true, default) && recipient == installed.Recipient &&
                code is { Length: 6 }, "SMTP test targets only the installation owner address");
            check(!File.Exists(Path.Combine(directory.FullName, file)) && !settings.Save(10, code),
                "Testing does not change the relay and another session cannot confirm");
            check(settings.Save(9, code) && !settings.Save(9, code), "The initiating session can confirm once");
            var reloaded = new CentralEmailManagement(directory.FullName, file, installed);
            var snapshot = JsonSerializer.Serialize(reloaded.Snapshot());
            check(snapshot.Contains("replacement", StringComparison.Ordinal) &&
                !snapshot.Contains("test-secret", StringComparison.Ordinal) &&
                !File.ReadAllText(Path.Combine(directory.FullName, file)).Contains("test-secret", StringComparison.Ordinal),
                "Saved settings reload under DPAPI and omit the password from the API snapshot");
        }
        finally
        {
            foreach (var fileInfo in directory.GetFiles()) fileInfo.Delete();
            directory.Delete();
        }
    }
}
