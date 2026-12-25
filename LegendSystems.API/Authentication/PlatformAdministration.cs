using System.Net.Mail;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;
using MySqlConnector;

namespace LegendSystems.API.Authentication;

public sealed record PlatformCredentials(string? Email, string? Password, string? Code)
{
    public string? Attempt { get; init; }
    public override string ToString() => nameof(PlatformCredentials);
}

public sealed record PlatformChange(string? Action, string? Reason, ulong? SessionId);

internal sealed record PlatformActor(ulong UserId, ulong SessionId, string Name, bool Owner, DateTime MfaAt, DateTime SignedInAt, bool EmailMfa);
internal sealed record PlatformAuthResult(string Status, string? Credential = null,
    DateTime? ExpiresAt = null, string? Secret = null, string[]? Recovery = null,
    string? Attempt = null, string? Destination = null, int CodeExpiresIn = 0, int ResendAfter = 60, string? Delivery = null)
{
    public override string ToString() => Status;
}

internal sealed partial class PlatformAdministration(
    CentralAuthStore store, CentralPasswordHasher passwords, PlatformTotp totp,
    TimeProvider clock, IPlatformEnrollmentDelivery mail, PlatformEmailOtp? emailOtp = null)
{
    internal const string PlatformToken = "bap_";
    private readonly string _dummyHash = passwords.Hash(CentralTokenBoundary.Create("pad_"));
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    internal async Task<PlatformAuthResult> AuthenticateAsync(
        PlatformCredentials input, string operation, CancellationToken ct)
    {
        var email = input.Email?.Trim() ?? "";
        var password = input.Password;
        if (!CentralPasswordHasher.IsSupported(password) || email.Length > 254 ||
            !MailAddress.TryCreate(email, out var parsed) || parsed.Address != email)
            return new("InvalidCredentials");

        await using var db = store.CreateConnection();
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var now = Now;
        await using var lookup = Command(db, tx, """
            SELECT u.id,u.email,u.password_hash,u.failed_login_attempts,u.locked_until
            FROM tblusers u WHERE u.normalized_email=@email AND u.account_status='Active'
              AND u.email_verified AND u.approved_at<=@now
              AND EXISTS(SELECT 1 FROM tbluserroles a JOIN tblroles r ON r.id=a.role_id
                WHERE a.user_id=u.id AND r.name IN ('PlatformOwner','PlatformAdmin'))
            FOR UPDATE
            """, ("email", email.Normalize().ToUpperInvariant()), ("now", now));
        ulong userId = 0;
        var address = "";
        var hash = _dummyHash;
        uint passwordFailures = 0;
        DateTime? passwordLock = null;
        await using (var reader = await lookup.ExecuteReaderAsync(ct))
        {
            if (await reader.ReadAsync(ct))
            {
                userId = reader.GetUInt64(0);
                address = reader.GetString(1);
                hash = reader.GetString(2);
                passwordFailures = reader.GetUInt32(3);
                passwordLock = reader.IsDBNull(4) ? null : reader.GetDateTime(4);
            }
        }
        var passwordOk = passwords.Verify(hash, password) != PasswordVerificationResult.Failed;
        if (!passwordOk || userId == 0 || passwordLock > now)
        {
            if (userId != 0 && !passwordOk && !(passwordLock > now))
            {
                var failures = (passwordLock.HasValue ? 0u : passwordFailures) + 1;
                await Execute(db, tx, "UPDATE tblusers SET failed_login_attempts=@fail,locked_until=@lock WHERE id=@id",
                    ct, ("fail", failures), ("lock", failures >= 5 ? now.AddMinutes(15) : null), ("id", userId));
            }
            await Audit(db, tx, null, userId == 0 ? null : userId, "PlatformSignIn", "Denied", null, ct);
            await tx.CommitAsync(ct);
            return new("InvalidCredentials");
        }

        await Execute(db, tx, """
            INSERT INTO tblplatformmfa (user_id) VALUES (@id) ON DUPLICATE KEY UPDATE user_id=user_id
            """, ct, ("id", userId));
        await using var factor = Command(db, tx, """
            SELECT encrypted_secret,enabled_at,last_step,enrollment_digest,enrollment_until,enrollment_sent,failures,locked_until
            FROM tblplatformmfa WHERE user_id=@id FOR UPDATE
            """, ("id", userId));
        byte[]? secret, proof;
        bool enabled;
        long last;
        DateTime? expiry, sent, locked;
        uint attempts;
        await using (var reader = await factor.ExecuteReaderAsync(ct))
        {
            await reader.ReadAsync(ct);
            secret = reader.IsDBNull(0) ? null : reader.GetFieldValue<byte[]>(0);
            enabled = !reader.IsDBNull(1);
            last = reader.IsDBNull(2) ? -1 : reader.GetInt64(2);
            proof = reader.IsDBNull(3) ? null : reader.GetFieldValue<byte[]>(3);
            expiry = reader.IsDBNull(4) ? null : reader.GetDateTime(4);
            sent = reader.IsDBNull(5) ? null : reader.GetDateTime(5);
            attempts = reader.GetUInt32(6);
            locked = reader.IsDBNull(7) ? null : reader.GetDateTime(7);
        }
        if (locked > now) return new("MfaLocked");

        if (!enabled && emailOtp is not null)
        {
            await using var policy = Command(db, tx,
                "SELECT 1 FROM tblplatformemailmfa WHERE user_id=@id AND authorized_at IS NOT NULL", ("id", userId));
            if (await policy.ExecuteScalarAsync(ct) is not null)
                return operation is "login" or "verify-code" or "resend-code"
                    ? await AuthenticateEmailAsync(db, tx, userId, address, hash, input, operation, now, locked.HasValue ? 0 : attempts, ct)
                    : new("InvalidFactor");
        }
        if (operation is "verify-code" or "resend-code") return new("InvalidFactor");

        if (operation == "login" && !enabled)
        {
            string? enrollment = null;
            if (sent is null || (sent <= now.AddMinutes(-1) && (proof is not null || expiry <= now)))
            {
                enrollment = CentralTokenBoundary.Create("bae_");
                expiry = now.AddMinutes(10);
                await Execute(db, tx, """
                    UPDATE tblplatformmfa SET enrollment_digest=@digest,enrollment_until=@expiry,
                        enrollment_sent=@now,encrypted_secret=NULL WHERE user_id=@id
                    """, ct, ("digest", CentralTokenBoundary.Digest(enrollment)), ("expiry", expiry), ("now", now), ("id", userId));
            }
            await tx.CommitAsync(ct);
            if (enrollment is not null) mail.QueueEnrollment(address, enrollment, expiry!.Value);
            return new("EnrollmentRequired");
        }

        if (operation == "login" && string.IsNullOrEmpty(input.Code)) return new("MfaRequired");
        var valid = false;
        long? step = null;
        if (operation == "enroll")
        {
            if (!enabled && proof is not null && expiry > now && CentralTokenBoundary.Is(input.Code, "bae_") &&
                CryptographicOperations.FixedTimeEquals(proof, CentralTokenBoundary.Digest(input.Code!)))
            {
                var seed = RandomNumberGenerator.GetBytes(20);
                try
                {
                    await Execute(db, tx, """
                        UPDATE tblplatformmfa SET encrypted_secret=@secret,enrollment_digest=NULL
                        WHERE user_id=@id
                        """, ct, ("secret", totp.Protect(userId, seed)), ("id", userId));
                    await Audit(db, tx, userId, userId, "MfaEnrollmentStarted", "Success", null, ct);
                    await tx.CommitAsync(ct);
                    return new("ConfirmEnrollment", Secret: PlatformTotp.Base32(seed));
                }
                finally { CryptographicOperations.ZeroMemory(seed); }
            }
        }
        else if (secret is not null && ((operation == "confirm" && !enabled && proof is null && expiry > now) ||
                 (operation == "login" && enabled)))
        {
            var seed = totp.Unprotect(userId, secret);
            try { step = PlatformTotp.Match(seed, input.Code, clock.GetUtcNow(), last); }
            finally { CryptographicOperations.ZeroMemory(seed); }
            valid = step.HasValue;
            if (!valid && operation == "login" && CentralTokenBoundary.Is(input.Code, "bam_"))
            {
                valid = await Execute(db, tx, """
                    UPDATE tblplatformrecovery SET consumed_at=@now
                    WHERE user_id=@id AND digest=@digest AND consumed_at IS NULL
                    """, ct, ("now", now), ("id", userId), ("digest", CentralTokenBoundary.Digest(input.Code!))) == 1;
            }
        }
        if (!valid)
        {
            attempts = (locked.HasValue ? 0u : attempts) + 1;
            await Execute(db, tx, "UPDATE tblplatformmfa SET failures=@fail,locked_until=@lock WHERE user_id=@id",
                ct, ("fail", attempts), ("lock", attempts >= 5 ? now.AddMinutes(15) : null), ("id", userId));
            await Audit(db, tx, userId, userId, "PlatformMfa", "Denied", null, ct);
            await tx.CommitAsync(ct);
            return new("InvalidFactor");
        }

        await Execute(db, tx, """
            UPDATE tblplatformmfa SET failures=0,locked_until=NULL,last_step=COALESCE(@step,last_step)
            WHERE user_id=@id
            """, ct, ("step", step), ("id", userId));
        if (operation == "confirm")
        {
            var recovery = new string[8];
            for (var index = 0; index < recovery.Length; index++)
            {
                recovery[index] = CentralTokenBoundary.Create("bam_");
                await Execute(db, tx, "INSERT INTO tblplatformrecovery (user_id,digest) VALUES (@id,@digest)",
                    ct, ("id", userId), ("digest", CentralTokenBoundary.Digest(recovery[index])));
            }
            await Execute(db, tx, """
                UPDATE tblplatformmfa SET enabled_at=@now,enrollment_until=NULL WHERE user_id=@id
                """, ct, ("now", now), ("id", userId));
            await RevokeAll(db, tx, userId, ct);
            await Audit(db, tx, userId, userId, "MfaEnrolled", "Success", null, ct);
            await tx.CommitAsync(ct);
            return new("Enrolled", Recovery: recovery);
        }


        return await IssueSessionAsync(db, tx, userId, now, step.HasValue ? "Totp" : "RecoveryCode", ct);
    }

    private static async Task<PlatformAuthResult> IssueSessionAsync(MySqlConnection db, MySqlTransaction tx,
        ulong userId, DateTime now, string method, CancellationToken ct)
    {
        var access = CentralTokenBoundary.Create(PlatformToken);
        var expires = now.AddMinutes(15);
        await Execute(db, tx, """
            INSERT INTO tblusersessions
                (user_id,created_at,expires_at,access_digest,access_expires_at,platform_mfa_at,last_activity_at)
            VALUES (@id,@now,@expires,@digest,@expires,@mfa,@now)
            """, ct, ("id", userId), ("now", now), ("expires", expires), ("digest", CentralTokenBoundary.Digest(access)),
            // Email and recovery prove MFA without satisfying the recent authenticator requirement.
            ("mfa", method == "Totp" ? now : now.AddHours(-1)));
        if (method == "EmailOtp")
            await Execute(db, tx, "UPDATE tblusersessions SET platform_email_mfa=TRUE WHERE access_digest=@digest",
                ct, ("digest", CentralTokenBoundary.Digest(access)));
        await Execute(db, tx, "UPDATE tblusers SET last_login_at=@now,failed_login_attempts=0,locked_until=NULL WHERE id=@id",
            ct, ("now", now), ("id", userId));
        await Audit(db, tx, userId, userId, "PlatformSignIn", "Success", method, ct);
        await tx.CommitAsync(ct);
        return new("Success", access, expires);
    }

    private static MySqlCommand Command(MySqlConnection db, MySqlTransaction? tx, string sql,
        params (string Name, object? Value)[] args)
    {
        var command = new MySqlCommand(sql, db, tx);
        foreach (var (name, value) in args) command.Parameters.AddWithValue("@" + name, value);
        return command;
    }

    private static async Task<int> Execute(MySqlConnection db, MySqlTransaction? tx, string sql, CancellationToken ct,
        params (string Name, object? Value)[] args)
    {
        await using var command = Command(db, tx, sql, args);
        return await command.ExecuteNonQueryAsync(ct);
    }

    private static Task Audit(MySqlConnection db, MySqlTransaction tx, ulong? actor, ulong? target, string action,
        string outcome, string? reason, CancellationToken ct) =>
        Execute(db, tx, """
            INSERT INTO tblauthenticationaudit (actor_user_id,subject_user_id,event_type,outcome,reason,occurred_at)
            VALUES (@actor,@target,@action,@outcome,@reason,UTC_TIMESTAMP(6))
            """, ct, ("actor", actor), ("target", target), ("action", action), ("outcome", outcome), ("reason", reason));

    private static Task RevokeAll(MySqlConnection db, MySqlTransaction tx, ulong id, CancellationToken ct) =>
        Execute(db, tx, "UPDATE tblusersessions SET revoked_at=UTC_TIMESTAMP(6) WHERE user_id=@id AND revoked_at IS NULL",
            ct, ("id", id));
}
