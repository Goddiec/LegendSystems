using System.Globalization;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using MySqlConnector;

namespace LegendSystems.API.Authentication;

public sealed record CentralRegistrationRequest(
    string? FirstName, string? LastName, string? Email, string? PhoneNumber,
    string? Password, string? ConfirmPassword)
{
    // Avoid spilling credentials if a request object is logged by a caller.
    public override string ToString() => nameof(CentralRegistrationRequest);
}

public sealed record CentralEmailRequest(string? Email)
{
    public override string ToString() => nameof(CentralEmailRequest);
}

public sealed record CentralVerifyRequest(string? Email, string? Code)
{
    public override string ToString() => nameof(CentralVerifyRequest);
}

internal sealed class RegistrationValidationException(string message) : Exception(message);

public interface ICentralRegistration
{
    Task RegisterAsync(CentralRegistrationRequest request, CancellationToken ct);
    Task ResendAsync(string? email, CancellationToken ct);
    Task<bool> VerifyAsync(string? email, string? code, CancellationToken ct);
}

internal sealed class CentralRegistration(
    CentralAuthStore store, CentralPasswordHasher hasher, byte[] otpKey, TimeProvider clock, IOtpDelivery delivery)
    : ICentralRegistration
{
    private static string Name(string? candidate)
    {
        var name = candidate?.Trim() ?? "";
        if (name.Length is < 1 or > 100 || name.Any(char.IsControl))
            throw new RegistrationValidationException("Enter a first and last name of at most 100 characters each.");
        return name;
    }

    private static (string Address, string Normalized) Email(string? candidate)
    {
        var address = candidate?.Trim() ?? "";
        if (address.Length > 254 || address.Any(char.IsControl) ||
            !MailAddress.TryCreate(address, out var parsed) || parsed.Address != address)
            throw new RegistrationValidationException("Enter a valid email address.");
        var normalized = address.Normalize().ToUpperInvariant();
        if (normalized.Length > 254) throw new RegistrationValidationException("Enter a shorter email address.");
        return (address, normalized);
    }

    public async Task RegisterAsync(CentralRegistrationRequest request, CancellationToken ct)
    {
        var first = Name(request.FirstName);
        var last = Name(request.LastName);
        var email = Email(request.Email);
        var phone = request.PhoneNumber?.Trim() ?? "";
        if (phone.Length is < 7 or > 32 || phone.Count(char.IsAsciiDigit) < 7 ||
            phone.Any(c => !char.IsAsciiDigit(c) && c is not ('+' or '-' or '(' or ')' or ' ' or '.')))
            throw new RegistrationValidationException("Enter a valid phone number.");
        var password = request.Password;
        if (!CentralPasswordHasher.IsSupported(password))
            throw new RegistrationValidationException($"Enter a nonempty password of at most {CentralPasswordHasher.MaximumLength} characters.");
        if (!string.Equals(password, request.ConfirmPassword, StringComparison.Ordinal))
            throw new RegistrationValidationException("Passwords do not match.");

        // Hash before the unique insert so duplicate and new address requests both incur the work factor.
        var hash = hasher.Hash(password);
        await using var db = store.CreateConnection();
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await using var insert = Command(tx, """
            INSERT INTO tblusers (first_name,last_name,email,normalized_email,phone_number,password_hash)
            VALUES (@first,@last,@email,@normalized,@phone,@hash)
            """, ("first", first), ("last", last), ("email", email.Address), ("normalized", email.Normalized),
            ("phone", phone), ("hash", hash));
        try { await insert.ExecuteNonQueryAsync(ct); }
        catch (MySqlException error) when (error.Number == 1062) { return; }

        var now = clock.GetUtcNow().UtcDateTime;
        var code = await IssueAsync(tx, (ulong)insert.LastInsertedId, now, resend: false, ct);
        await AuditAsync(tx, (ulong)insert.LastInsertedId, "AccountRegistered", now, ct);
        await tx.CommitAsync(ct);
        delivery.Queue(email.Address, code, now.AddMinutes(10));
    }

    public async Task ResendAsync(string? emailInput, CancellationToken ct)
    {
        var email = Email(emailInput);
        await using var db = store.CreateConnection();
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var user = await LockPendingUserAsync(tx, email.Normalized, ct);
        if (user is null) return;

        var now = clock.GetUtcNow().UtcDateTime;
        await using var limits = Command(tx, """
            SELECT MAX(created_at), COUNT(CASE WHEN is_resend AND created_at > @hour THEN 1 END)
            FROM tblemailverification WHERE user_id = @user
            """, ("user", user.Value.Id), ("hour", now.AddHours(-1)));
        await using (var row = await limits.ExecuteReaderAsync(ct))
        {
            await row.ReadAsync(ct);
            if ((!row.IsDBNull(0) && row.GetDateTime(0) > now.AddSeconds(-60)) || row.GetInt64(1) >= 5)
                return;
        }

        var code = await IssueAsync(tx, user.Value.Id, now, resend: true, ct);
        await tx.CommitAsync(ct);
        delivery.Queue(user.Value.Address, code, now.AddMinutes(10));
    }

    public async Task<bool> VerifyAsync(string? emailInput, string? code, CancellationToken ct)
    {
        var email = Email(emailInput);
        if (code is not { Length: 6 } || !code.All(char.IsAsciiDigit))
            throw new RegistrationValidationException("Enter the six-digit verification code.");

        await using var db = store.CreateConnection();
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var user = await LockPendingUserAsync(tx, email.Normalized, ct);
        if (user is null) return false;

        var now = clock.GetUtcNow().UtcDateTime;
        await using var lookup = Command(tx, """
            SELECT id, code_digest FROM tblemailverification WHERE user_id = @user
              AND consumed_at IS NULL AND expires_at > @now AND attempts < 5
            ORDER BY id DESC LIMIT 1
            """, ("user", user.Value.Id), ("now", now));
        ulong id;
        bool valid;
        await using (var row = await lookup.ExecuteReaderAsync(ct))
        {
            if (!await row.ReadAsync(ct)) return false;
            id = row.GetUInt64(0);
            valid = CryptographicOperations.FixedTimeEquals(
                row.GetFieldValue<byte[]>(1), Digest(user.Value.Id, code));
        }

        await using var attempt = Command(tx, """
            UPDATE tblemailverification SET attempts = attempts + 1,
                consumed_at = CASE WHEN @valid THEN @now ELSE consumed_at END
            WHERE id = @id
            """, ("valid", valid), ("now", now), ("id", id));
        await attempt.ExecuteNonQueryAsync(ct);
        if (valid)
        {
            await using var update = Command(tx, """
                UPDATE tblusers SET email_verified = TRUE, account_status = 'PendingApproval'
                WHERE id = @user
                """, ("user", user.Value.Id));
            await update.ExecuteNonQueryAsync(ct);
            await AuditAsync(tx, user.Value.Id, "EmailVerified", now, ct);
        }
        await tx.CommitAsync(ct);
        return valid;
    }

    private async Task<string> IssueAsync(MySqlTransaction tx, ulong user, DateTime now, bool resend, CancellationToken ct)
    {
        await using var retire = Command(tx, """
            UPDATE tblemailverification SET consumed_at = @now WHERE user_id = @user AND consumed_at IS NULL
            """, ("now", now), ("user", user));
        await retire.ExecuteNonQueryAsync(ct);
        await using var seen = Command(tx, """
            SELECT 1 FROM tblemailverification WHERE user_id = @user AND code_digest = @digest LIMIT 1
            """, ("user", user));
        var digestParameter = seen.Parameters.Add("@digest", MySqlDbType.Binary);
        for (var draw = 0; draw < 16; draw++)
        {
            var code = RandomNumberGenerator.GetInt32(1_000_000).ToString("D6", CultureInfo.InvariantCulture);
            var digest = Digest(user, code);
            digestParameter.Value = digest;
            if (await seen.ExecuteScalarAsync(ct) is not null) continue;

            await using var insert = Command(tx, """
                INSERT INTO tblemailverification (user_id,code_digest,created_at,expires_at,is_resend)
                VALUES (@user,@digest,@now,@expires,@resend)
                """, ("user", user), ("digest", digest), ("now", now),
                ("expires", now.AddMinutes(10)), ("resend", resend));
            await insert.ExecuteNonQueryAsync(ct);
            return code;
        }
        throw new InvalidOperationException("Unable to issue a new verification code.");
    }

    private static async Task<(ulong Id, string Address)?> LockPendingUserAsync(
        MySqlTransaction tx, string email, CancellationToken ct)
    {
        await using var command = Command(tx, """
            SELECT id,email FROM tblusers
            WHERE normalized_email = @email AND account_status = 'PendingVerification'
              AND email_verified = FALSE
            FOR UPDATE
            """, ("email", email));
        await using var row = await command.ExecuteReaderAsync(ct);
        return await row.ReadAsync(ct) ? (row.GetUInt64(0), row.GetString(1)) : null;
    }

    private byte[] Digest(ulong user, string code) =>
        HMACSHA256.HashData(otpKey, Encoding.ASCII.GetBytes(FormattableString.Invariant($"backoffice/email-otp/v1/{user}/{code}")));

    private static async Task AuditAsync(MySqlTransaction tx, ulong user, string action, DateTime now, CancellationToken ct)
    {
        await using var insert = Command(tx, """
            INSERT INTO tblauthenticationaudit (subject_user_id,event_type,occurred_at)
            VALUES (@user,@action,@now)
            """, ("user", user), ("action", action), ("now", now));
        await insert.ExecuteNonQueryAsync(ct);
    }

    private static MySqlCommand Command(MySqlTransaction tx, string text, params (string Name, object Value)[] parameters)
    {
        var cmd = new MySqlCommand(text, tx.Connection, tx);
        foreach (var (name, value) in parameters) cmd.Parameters.AddWithValue("@" + name, value);
        return cmd;
    }
}

internal interface IOtpDelivery
{
    void Queue(string address, string code, DateTime expiresAt);
}
