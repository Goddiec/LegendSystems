using System.Net.Mail;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace LegendSystems.API.Authentication;

public sealed record CentralSmtpInput(string? Host, int Port, string? From, string? DisplayName,
    string? Username, string? Password, int TimeoutSeconds)
{
    public override string ToString() => nameof(CentralSmtpInput);
}

public sealed record CentralSmtpConfirmation(string? Code)
{
    public override string ToString() => nameof(CentralSmtpConfirmation);
}

[SupportedOSPlatform("windows")]
internal sealed class CentralEmailManagement
{
    internal sealed record Configuration(string Host, string Port, string From, string? DisplayName, string Username,
        string Password, string TimeoutSeconds, string Tls, string Recipient, string? RegistrationRecoveryRecipient)
    {
        public override string ToString() => nameof(Configuration);
    }
    private sealed record Delivery(DateTimeOffset At, string Purpose, string Result);
    private sealed record Pending(ulong Session, Configuration Candidate, byte[] Digest, DateTimeOffset Until, int Failures);

    private readonly Func<CentralSmtpSettings, string, string, string, CancellationToken, Task> sendConfirmation;
    private readonly object gate = new();
    private readonly string path;
    private readonly string historyPath;
    private readonly string[] endpoints;
    private readonly List<Delivery> history;
    private Configuration current;
    private Pending? pending;
    private long testVersion;
    private readonly byte[] confirmationKey = RandomNumberGenerator.GetBytes(32);
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    internal CentralEmailManagement(string directory, string? selectedFile = null, Configuration? fallback = null,
        Func<CentralSmtpSettings, string, string, string, CancellationToken, Task>? sendConfirmation = null)
    {
        this.sendConfirmation = sendConfirmation ??
            ((transport, recipient, subject, body, ct) => transport.SendAsync(recipient, subject, body, ct));
        path = Path.Combine(directory, selectedFile ?? "smtp-testing.dpapi");
        historyPath = Path.Combine(directory, fallback is null ? "smtp-history.dpapi" : "smtp-platform-production-history.dpapi");
        current = fallback is null || File.Exists(path)
            ? JsonSerializer.Deserialize<Configuration>(ReadProtected(path), JsonOptions)
                ?? throw new InvalidOperationException("Initial SMTP configuration is required.")
            : fallback;
        if (fallback is not null)
            current = current with { Recipient = fallback.Recipient, RegistrationRecoveryRecipient = null };
        var approvals = Path.Combine(directory, "smtp-endpoints.dpapi");
        var approved = fallback is null && File.Exists(approvals) ? JsonSerializer.Deserialize<string[]>(ReadProtected(approvals)) ?? [] : [];
        endpoints = approved.Append(fallback is null ? $"{current.Host}:{current.Port}" : $"{fallback.Host}:{fallback.Port}").Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (!Approved(current) || Transport(current) is null || !IsAddress(current.Recipient) ||
            (current.RegistrationRecoveryRecipient is { } alias && !IsAddress(alias)))
            throw new InvalidOperationException("The approved live email configuration is invalid.");
        history = File.Exists(historyPath) ? JsonSerializer.Deserialize<List<Delivery>>(ReadProtected(historyPath)) ?? [] : [];
    }

    internal (string Owner, string? User) Recipients => (current.Recipient, current.RegistrationRecoveryRecipient);
    internal CentralSmtpSettings Transport() => Transport(Volatile.Read(ref current))!;
    internal object Snapshot()
    {
        var config = Volatile.Read(ref current);
        lock (gate)
            return new { config.Host, port = int.Parse(config.Port), config.From, config.DisplayName, config.Username,
                timeoutSeconds = int.Parse(config.TimeoutSeconds), tls = true, hasPassword = true,
                approvedEndpoints = endpoints, history = history.AsEnumerable().Reverse().Take(60).ToArray() };
    }

    internal async Task<bool> TestAsync(CentralSmtpInput input, ulong session, bool send, CancellationToken ct)
    {
        var config = Candidate(input);
        if (config is null) return false;
        if (!send)
        {
            await ProbeAsync(config, ct);
            Record("TestConnection", "STARTTLS verified");
            return true;
        }

        var code = RandomNumberGenerator.GetInt32(1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
        long version;
        lock (gate)
        {
            pending = null;
            version = ++testVersion;
        }
        await sendConfirmation(Transport(config)!, config.Recipient, $"Confirm {ProductBrand.Erp} email settings",
            $"Enter this code in BackOffice Email Configuration to save the tested settings: {code}. It expires in five minutes.",
            ct);
        lock (gate)
        {
            if (version != testVersion) return false;
            pending = new(session, config, ConfirmationDigest(code), DateTimeOffset.UtcNow.AddMinutes(5), 0);
        }
        Record("TestEmail", "Accepted");
        return true;
    }

    internal bool Save(ulong session, string? code)
    {
        if (code is not { Length: 6 } || !code.All(char.IsAsciiDigit)) return false;
        lock (gate)
        {
            if (pending is not { } test || test.Session != session || test.Until <= DateTimeOffset.UtcNow)
                return false;
            if (!CryptographicOperations.FixedTimeEquals(test.Digest, ConfirmationDigest(code)))
            {
                pending = test.Failures >= 4 ? null : test with { Failures = test.Failures + 1 };
                return false;
            }
            WriteProtected(path, JsonSerializer.Serialize(test.Candidate));
            Volatile.Write(ref current, test.Candidate);
            pending = null;
        }
        Record("SaveSettings", "Saved");
        return true;
    }

    internal void Record(string purpose, string result)
    {
        lock (gate)
        {
            history.Add(new(DateTimeOffset.UtcNow, purpose, result));
            if (history.Count > 120) history.RemoveRange(0, history.Count - 120);
            try { WriteProtected(historyPath, JsonSerializer.Serialize(history)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException)
            {
                Console.Error.WriteLine("Central email delivery history could not be persisted.");
            }
        }
    }

    private byte[] ConfirmationDigest(string code) => HMACSHA256.HashData(confirmationKey, Encoding.ASCII.GetBytes(code));

    private Configuration? Candidate(CentralSmtpInput input)
    {
        var original = Volatile.Read(ref current);
        var candidate = original with
        {
            Host = input.Host?.Trim() ?? "",
            Port = input.Port.ToString(System.Globalization.CultureInfo.InvariantCulture),
            From = input.From?.Trim() ?? "",
            DisplayName = input.DisplayName,
            Username = input.Username?.Trim() ?? "",
            Password = string.IsNullOrEmpty(input.Password) ? original.Password : input.Password,
            TimeoutSeconds = input.TimeoutSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture)
        };
        if (!Approved(candidate) || !IsAddress(candidate.From) || Transport(candidate) is null) return null;
        if (string.IsNullOrEmpty(input.Password) && (candidate.Host != original.Host ||
            candidate.Port != original.Port || candidate.Username != original.Username)) return null;
        return candidate;
    }

    private bool Approved(Configuration config) => endpoints.Contains($"{config.Host}:{config.Port}", StringComparer.OrdinalIgnoreCase);
    private static bool IsAddress(string value) => MailAddress.TryCreate(value, out var address) && address.Address == value;
    private static CentralSmtpSettings? Transport(Configuration config) => CentralSmtpSettings.Create(config.Host, config.Port,
        config.From, config.DisplayName, config.Username, config.Password, config.TimeoutSeconds, config.Tls);

    private static async Task ProbeAsync(Configuration config, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(int.Parse(config.TimeoutSeconds)));
        var token = deadline.Token;
        using var client = new TcpClient();
        await client.ConnectAsync(config.Host, int.Parse(config.Port), token);
        await using var stream = client.GetStream();
        using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
        await Expect("220");
        await stream.WriteAsync("EHLO localhost\r\n"u8.ToArray(), token);
        await Expect("250");
        await stream.WriteAsync("STARTTLS\r\n"u8.ToArray(), token);
        await Expect("220");
        await using var tls = new SslStream(stream);
        await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = config.Host }, token);

        async Task Expect(string code)
        {
            for (var index = 0; index < 50; index++)
            {
                var line = await reader.ReadLineAsync(token);
                if (line is null || line.Length < 4 || !line.StartsWith(code, StringComparison.Ordinal)) break;
                if (line[3] == ' ') return;
                if (line[3] != '-') break;
            }
            throw new IOException("Unexpected SMTP response.");
        }
    }

    internal static string ReadProtected(string file)
    {
        var bytes = ProtectedData.Unprotect(Convert.FromHexString(File.ReadAllText(file).Trim()), null,
            DataProtectionScope.CurrentUser);
        try { return Encoding.Unicode.GetString(bytes); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    private static void WriteProtected(string file, string contents)
    {
        var buffer = Encoding.Unicode.GetBytes(contents);
        var staged = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var envelope = ProtectedData.Protect(buffer, null, DataProtectionScope.CurrentUser);
            File.WriteAllText(staged, Convert.ToHexString(envelope));
            File.Move(staged, file, overwrite: true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(buffer);
            if (File.Exists(staged)) File.Delete(staged);
        }
    }
}
