using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MySqlConnector;

namespace LegendSystems.API.Authentication;

internal sealed partial class PlatformAdministration
{
    private const string EmailAttempt = "bal_";

    private async Task<PlatformAuthResult> AuthenticateEmailAsync(MySqlConnection db, MySqlTransaction tx,
        ulong userId, string address, string passwordHash, PlatformCredentials input, string operation, DateTime now, uint factorFailures, CancellationToken ct)
    {
        var config = emailOtp!;
        var options = config.ConfigurableTesting || config.ConfigurableProduction
            ? await PlatformOtpConfiguration.ReadAsync(db, tx, ct, config.ConfigurableProduction)
            : PlatformOtpOptions.Default;
        var attemptLimit = (uint)options.VerificationAttempts;
        await using var lookup = Command(db, tx, """
            SELECT login_digest,login_until,code_digest,code_until,attempts,sent_times
            FROM tblplatformemailmfa WHERE user_id=@id FOR UPDATE
            """, ("id", userId));
        byte[]? loginDigest, codeDigest;
        DateTime? loginUntil, codeUntil;
        uint attempts;
        List<DateTime> sends;
        await using (var reader = await lookup.ExecuteReaderAsync(ct))
        {
            if (!await reader.ReadAsync(ct)) return new("InvalidFactor");
            loginDigest = reader.IsDBNull(0) ? null : reader.GetFieldValue<byte[]>(0);
            loginUntil = reader.IsDBNull(1) ? null : reader.GetDateTime(1);
            codeDigest = reader.IsDBNull(2) ? null : reader.GetFieldValue<byte[]>(2);
            codeUntil = reader.IsDBNull(3) ? null : reader.GetDateTime(3);
            attempts = reader.GetUInt32(4);
            sends = reader.IsDBNull(5) ? [] : JsonSerializer.Deserialize<List<DateTime>>(reader.GetString(5))!;
        }


        var starting = operation == "login";
        var attempt = input.Attempt;
        if (!starting && (!CentralTokenBoundary.Is(attempt, EmailAttempt) || loginDigest is null || loginUntil <= now ||
            !CryptographicOperations.FixedTimeEquals(loginDigest, AttemptDigest(config.Key, userId, address, passwordHash, attempt!))))
            return new("EmailAttemptExpired");

        if (operation == "verify-code")
        {
            if (codeDigest is null || codeUntil <= now || attempts >= attemptLimit) return new("EmailCodeExpired");
            if (input.Code is not { Length: 6 } code || !code.All(char.IsAsciiDigit) ||
                !CryptographicOperations.FixedTimeEquals(codeDigest, EmailDigest(config.Key, userId, address, passwordHash, attempt!, code)))
            {
                await Execute(db, tx, """
                    UPDATE tblplatformemailmfa SET attempts=attempts+1,
                        code_digest=IF(@limit,NULL,code_digest) WHERE user_id=@id
                    """, ct, ("id", userId), ("limit", attempts + 1 >= attemptLimit));
                var lockAccount = factorFailures + 1 >= attemptLimit;
                await Execute(db, tx, """
                    UPDATE tblplatformmfa SET failures=@failures,locked_until=@until WHERE user_id=@id
                    """, ct, ("id", userId), ("failures", factorFailures + 1),
                    ("until", lockAccount ? now.AddMinutes(15) : null));
                await Audit(db, tx, userId, userId, "PlatformMfa", "Denied", "EmailOtp", ct);
                await tx.CommitAsync(ct);
                return new(lockAccount ? "MfaLocked" : "InvalidFactor");
            }
            await Execute(db, tx, """
                UPDATE tblplatformemailmfa SET login_digest=NULL,code_digest=NULL WHERE user_id=@id
                """, ct, ("id", userId));

            await Execute(db, tx, "UPDATE tblplatformmfa SET failures=0,locked_until=NULL WHERE user_id=@id",
                ct, ("id", userId));
            return await IssueSessionAsync(db, tx, userId, now, "EmailOtp", ct);
        }

        sends.RemoveAll(time => time <= now.AddHours(-1));
        var nextSend = now;
        if (options.LimitHourlySends && sends.Count >= options.SendsPerHour)
            nextSend = sends[^options.SendsPerHour].AddHours(1);
        if (options.EnforceCooldown && sends.Count > 0)
        {
            var cooldownEnd = sends[^1].AddSeconds(options.CooldownSeconds);
            if (cooldownEnd > nextSend) nextSend = cooldownEnd;
        }
        if (nextSend > now)
            return new("EmailSendLimited", ResendAfter: (int)Math.Ceiling((nextSend - now).TotalSeconds));
        if (!starting && attempts >= attemptLimit) return new("EmailCodeExpired");

        attempt = starting ? CentralTokenBoundary.Create(EmailAttempt) : attempt!;
        loginUntil = starting ? now.AddMinutes(15) : loginUntil;
        var expiry = now.AddMinutes(options.ExpiryMinutes);
        if (loginUntil < expiry) expiry = loginUntil!.Value;
        string otp;
        do { otp = RandomNumberGenerator.GetInt32(1_000_000).ToString("D6", CultureInfo.InvariantCulture); }
        while (!starting && codeDigest is not null &&
            CryptographicOperations.FixedTimeEquals(codeDigest, EmailDigest(config.Key, userId, address, passwordHash, attempt, otp)));
        var newCodeDigest = EmailDigest(config.Key, userId, address, passwordHash, attempt, otp);
        sends.Add(now);
        await Execute(db, tx, """
            UPDATE tblplatformemailmfa SET login_digest=@login,login_until=@until,code_digest=@code,
                code_until=@expiry,attempts=@attempts,sent_times=@sends WHERE user_id=@id
            """, ct, ("login", AttemptDigest(config.Key, userId, address, passwordHash, attempt)), ("until", loginUntil),
            ("code", newCodeDigest), ("expiry", expiry),
            ("attempts", starting ? 0 : attempts), ("sends", JsonSerializer.Serialize(sends)), ("id", userId));
        await tx.CommitAsync(ct);
        var delivery = await config.Delivery.DeliverPlatformCodeAsync(address, otp, expiry, ct);
        var completed = clock.GetUtcNow().UtcDateTime;
        var resendAfter = options.EnforceCooldown
            ? Math.Max(0, (int)Math.Ceiling((now.AddSeconds(options.CooldownSeconds) - completed).TotalSeconds)) : 0;
        if (delivery == PlatformCodeDelivery.Failed || expiry <= completed)
        {
            // Preserve send quotas. Invalidate only this code in case another send has already replaced it.
            await using var invalidate = new MySqlCommand("""
                UPDATE tblplatformemailmfa SET code_digest=NULL,code_until=NULL WHERE user_id=@id AND code_digest=@code
                """, db);
            invalidate.Parameters.AddWithValue("@id", userId);
            invalidate.Parameters.AddWithValue("@code", newCodeDigest);
            await invalidate.ExecuteNonQueryAsync(CancellationToken.None);
            return new("EmailDeliveryFailed", ResendAfter: resendAfter);
        }
        return new("EmailCodeRequired", Attempt: attempt, Destination: MaskAddress(address),
            CodeExpiresIn: (int)(expiry - completed).TotalSeconds, ResendAfter: resendAfter,
            Delivery: delivery == PlatformCodeDelivery.LocalMailbox ? "LocalMailbox" : "SmtpAccepted");
    }

    private static byte[] AttemptDigest(byte[] key, ulong userId, string address, string passwordHash, string attempt) =>
        HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(FormattableString.Invariant(
            $"backoffice/platform-email/attempt/v1/{userId}/{address}/{passwordHash}/{attempt}")));

    private static byte[] EmailDigest(byte[] key, ulong userId, string address, string passwordHash, string attempt, string otp) =>
        HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(FormattableString.Invariant(
            $"backoffice/platform-email/login/v1/{userId}/{address}/{passwordHash}/{attempt}/{otp}")));

    private static string MaskAddress(string address) =>
        address[..1] + "***" + address[address.LastIndexOf('@')..];
}

internal sealed record PlatformEmailOtp(byte[] Key, IPlatformCodeDelivery Delivery, bool ConfigurableTesting = false,
    bool ConfigurableProduction = false)
{
    public override string ToString() => nameof(PlatformEmailOtp);
}

internal enum PlatformCodeDelivery { Failed, LocalMailbox, SmtpAccepted }

internal interface IPlatformCodeDelivery
{
    Task<PlatformCodeDelivery> DeliverPlatformCodeAsync(string address, string code, DateTime expiresAt, CancellationToken ct);
}
