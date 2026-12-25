using System.Text.Json;
using MySqlConnector;

namespace LegendSystems.API.Authentication;

public sealed record PlatformOtpOptions(int ExpiryMinutes, int CooldownSeconds, int SendsPerHour,
    int VerificationAttempts, bool LimitHourlySends, bool EnforceCooldown)
{
    internal static PlatformOtpOptions Default { get; } = new(5, 60, 5, 5, true, true);
    internal bool IsValidProduction => IsValid && LimitHourlySends && EnforceCooldown &&
        ExpiryMinutes <= 5 && CooldownSeconds >= 60 && SendsPerHour is >= 2 and <= 5 && VerificationAttempts is >= 2 and <= 5;
    internal bool IsValid => ExpiryMinutes is >= 1 and <= 15 && CooldownSeconds is >= 1 and <= 300 &&
        SendsPerHour is >= 1 and <= 30 && VerificationAttempts is >= 1 and <= 10;
}

internal sealed class PlatformOtpConfiguration(CentralAuthStore store, bool production = false)
{
    private static string Key(bool production) => production ? "platform_email_otp_options" : "local_platform_email_otp_options";

    internal static async Task<PlatformOtpOptions> ReadAsync(MySqlConnection db, MySqlTransaction? tx, CancellationToken ct, bool production = false)
    {
        await using var command = new MySqlCommand("SELECT setting_value FROM tblsystemsettings WHERE setting_key=@key", db, tx);
        command.Parameters.AddWithValue("@key", Key(production));
        if (await command.ExecuteScalarAsync(ct) is not string value) return PlatformOtpOptions.Default;
        try
        {
            return JsonSerializer.Deserialize<PlatformOtpOptions>(value) is { IsValid: true } options && (!production || options.IsValidProduction)
                ? options : PlatformOtpOptions.Default;
        }
        catch (JsonException) { return PlatformOtpOptions.Default; }
    }

    internal async Task<PlatformOtpOptions> ReadAsync(CancellationToken ct)
    {
        await using var db = store.CreateConnection();
        await db.OpenAsync(ct);
        return await ReadAsync(db, null, ct, production);
    }

    internal async Task SaveAsync(PlatformOtpOptions options, ulong actor, CancellationToken ct)
    {
        await using var db = store.CreateConnection();
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await using var command = new MySqlCommand("""
            INSERT INTO tblsystemsettings(setting_key,setting_value) VALUES(@key,@value)
            ON DUPLICATE KEY UPDATE setting_value=@value;
            INSERT INTO tblauthenticationaudit(actor_user_id,event_type,outcome)
            VALUES(@actor,'PlatformOtpSettingsChanged','Success');
            """, db, tx);
        command.Parameters.AddWithValue("@key", Key(production));
        command.Parameters.AddWithValue("@value", JsonSerializer.Serialize(options));
        command.Parameters.AddWithValue("@actor", actor);
        await command.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
    }
}
