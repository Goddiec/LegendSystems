using System.Net.Mail;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;
using MySqlConnector;

namespace LegendSystems.API.Authentication;

internal sealed class CentralSessions(
    CentralAuthStore store, CentralPasswordHasher hasher, TimeProvider clock,
    TimeSpan refreshLife, IRecoveryDelivery? delivery) : ICentralSessions
{
    private readonly string _dummyHash = hasher.Hash(CentralTokenBoundary.Create("pad_"));
    private DateTime Now
    {
        get
        {
            var now = clock.GetUtcNow().UtcDateTime;
            return now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
        }
    }

    private sealed record User(CentralAccount Account, string Email, string PasswordHash,
        uint Failures);

    public async Task<CentralLoginResult> LoginAsync(CentralLoginRequest request, CancellationToken ct)
    {
        var email = Normalize(request.Email);
        var password = request.Password;
        if (email is null || !CentralPasswordHasher.IsSupported(password))
            return new("InvalidCredentials");

        await using var db = store.CreateConnection();
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var user = await LockUser(tx, email, null, ct);
        var now = Now;
        var matched = hasher.Verify(user?.PasswordHash ?? _dummyHash, password) != PasswordVerificationResult.Failed;
        if (user is null || !matched)
        {
            if (user is not null && !(user.Account.LockedUntil > now))
            {
                var failures = (user.Account.LockedUntil is not null ? 0u : user.Failures) + 1;
                var lockout = failures >= 5;
                await Write(tx, "UPDATE tblusers SET failed_login_attempts=@count,locked_until=@until WHERE id=@user", ct,
                    ("count", failures), ("until", lockout ? now.AddMinutes(15) : null), ("user", user.Account.Id));
                if (lockout) await Audit(tx, user.Account.Id, "AccountLocked", now, ct);
            }
            await Audit(tx, user?.Account.Id, "LoginRejected", now, ct);
            await tx.CommitAsync(ct);
            return new("InvalidCredentials");
        }

        var account = user.Account;
        var status = account.LockedUntil > now ? "Locked" : account.Status switch
        {
            CentralAccountStatus.PendingVerification => "VerificationRequired",
            CentralAccountStatus.PendingApproval => "PendingApproval",
            CentralAccountStatus.Active when account.CanAuthenticate(now) => "Success",
            _ => "Blocked"
        };
        if (status != "Success")
        {
            await Audit(tx, account.Id, "LoginRejected", now, ct);
            await tx.CommitAsync(ct);
            return new(status);
        }

        return new("Success", await CreateSessionAsync(tx, account.Id, ct));
    }

    private async Task<CentralSessionTokens> CreateSessionAsync(MySqlTransaction tx, ulong id, CancellationToken ct)
    {
        var now = Now;
        var tokens = Tokens(now, now.Add(refreshLife));
        await using var session = Command(tx, """
            INSERT INTO tblusersessions (user_id,created_at,expires_at,access_digest,access_expires_at)
            VALUES (@user,@now,@expires,@digest,@access)
            """, ("user", id), ("now", now), ("expires", tokens.RefreshExpiry),
            ("digest", CentralTokenBoundary.Digest(tokens.Access)), ("access", tokens.AccessExpiry));
        await session.ExecuteNonQueryAsync(ct);
        await SaveRefresh(tx, (ulong)session.LastInsertedId, tokens, now, ct);
        await Write(tx, """
            UPDATE tblusers SET failed_login_attempts=0,locked_until=NULL,last_login_at=@now WHERE id=@user
            """, ct, ("now", now), ("user", id));
        await Audit(tx, id, "LoginSucceeded", now, ct);
        await Audit(tx, id, "SessionCreated", now, ct);
        await tx.CommitAsync(ct);
        return tokens;
    }

    public async Task<CentralSessionTokens?> RefreshAsync(string? token, CancellationToken ct)
    {
        if (!CentralTokenBoundary.Is(token, CentralTokenBoundary.Refresh)) return null;
        await using var db = store.CreateConnection();
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var digest = CentralTokenBoundary.Digest(token!);
        var user = await LockTokenOwner(tx, digest, ct);
        if (user is null) return null;

        await using var lookup = Command(tx, """
            SELECT s.id,s.expires_at,s.revoked_at,r.id,r.rotated_at,r.revoked_at,r.expires_at
            FROM tblrefreshtokens r JOIN tblusersessions s ON s.id=r.session_id
            WHERE r.token_digest=@digest FOR UPDATE
            """, ("digest", digest));
        ulong sessionId, tokenId;
        DateTime expires;
        bool rotated, active;
        var now = Now;
        await using (var row = await lookup.ExecuteReaderAsync(ct))
        {
            if (!await row.ReadAsync(ct)) return null;
            sessionId = row.GetUInt64(0);
            expires = row.GetDateTime(1);
            tokenId = row.GetUInt64(3);
            rotated = !row.IsDBNull(4);

            active = expires > now && row.IsDBNull(2) && row.IsDBNull(5) && row.GetDateTime(6) > now;
        }
        if (rotated || !user.Account.CanAuthenticate(now))
        {
            await Revoke(tx, sessionId, now, ct);
            await Audit(tx, user.Account.Id, rotated ? "RefreshReuseDetected" : "SessionRevoked", now, ct);
            await tx.CommitAsync(ct);
            return null;
        }
        if (!active) return null;

        var replacement = Tokens(now, expires);
        await Write(tx, "UPDATE tblrefreshtokens SET rotated_at=@now WHERE id=@token", ct,
            ("now", now), ("token", tokenId));
        await Write(tx, "UPDATE tblusersessions SET access_digest=@digest,access_expires_at=@expires WHERE id=@session", ct,
            ("digest", CentralTokenBoundary.Digest(replacement.Access)), ("expires", replacement.AccessExpiry),
            ("session", sessionId));
        await SaveRefresh(tx, sessionId, replacement, now, ct);
        await tx.CommitAsync(ct);
        return replacement;
    }

    public async Task LogoutAsync(string? token, CancellationToken ct)
    {
        if (!CentralTokenBoundary.Is(token, CentralTokenBoundary.Refresh)) return;
        await using var db = store.CreateConnection();
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var digest = CentralTokenBoundary.Digest(token!);
        var user = await LockTokenOwner(tx, digest, ct);
        if (user is null) return;
        await using var lookup = Command(tx, "SELECT session_id FROM tblrefreshtokens WHERE token_digest=@digest",
            ("digest", digest));
        if (await lookup.ExecuteScalarAsync(ct) is not ulong sessionId) return;
        var now = Now;
        await Revoke(tx, sessionId, now, ct);
        await Audit(tx, user.Account.Id, "SessionRevoked", now, ct);
        await tx.CommitAsync(ct);
    }

    public async Task<CentralProfile?> ProfileAsync(string? token, CancellationToken ct)
    {
        if (!CentralTokenBoundary.Is(token, CentralTokenBoundary.Identity)) return null;
        await using var db = store.CreateConnection();
        await db.OpenAsync(ct);
        await using var command = new MySqlCommand("""
            SELECT u.id,u.first_name,u.last_name,u.email,
              EXISTS(SELECT 1 FROM tblusercompanies a JOIN tblcompanies c ON c.id=a.company_id
                WHERE a.user_id=u.id AND a.is_active AND c.status='Active')
            FROM tblusersessions s JOIN tblusers u ON u.id=s.user_id
            WHERE s.access_digest=@digest AND s.access_expires_at>@now AND s.expires_at>@now AND s.revoked_at IS NULL
              AND u.account_status='Active' AND u.email_verified AND u.approved_at<=@now
              AND (u.locked_until IS NULL OR u.locked_until<=@now)
            """, db);
        command.Parameters.AddWithValue("@digest", CentralTokenBoundary.Digest(token!));
        command.Parameters.AddWithValue("@now", Now);
        await using var row = await command.ExecuteReaderAsync(ct);
        return await row.ReadAsync(ct)
            ? new CentralProfile(row.GetUInt64(0), row.GetString(1), row.GetString(2), row.GetString(3), row.GetBoolean(4))
            : null;
    }

    public async Task RecoverAsync(string? email, CancellationToken ct)
    {
        var normalized = Normalize(email);
        if (normalized is null || delivery is null) return;
        await using var db = store.CreateConnection();
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var user = await LockUser(tx, normalized, null, ct);
        var now = Now;
        await Audit(tx, user?.Account.Id, "PasswordResetRequested", now, ct);
        if (user is null || !user.Account.CanAuthenticate(now))
        {
            await tx.CommitAsync(ct);
            return;
        }
        await using var limits = Command(tx, """
            SELECT MAX(created_at),COUNT(*) FROM tblpasswordreset
            WHERE user_id=@user AND created_at>@hour
            """, ("user", user.Account.Id), ("hour", now.AddHours(-1)));
        bool limited;
        await using (var row = await limits.ExecuteReaderAsync(ct))
        {
            await row.ReadAsync(ct);
            limited = row.GetInt64(1) >= 5 || (!row.IsDBNull(0) && row.GetDateTime(0) > now.AddMinutes(-1));
        }
        if (limited)
        {
            await tx.CommitAsync(ct);
            return;
        }
        var code = CentralTokenBoundary.Create("bop_");
        var expires = now.AddMinutes(15);
        await Write(tx, """
            UPDATE tblpasswordreset SET consumed_at=@now WHERE user_id=@user AND consumed_at IS NULL
            """, ct, ("now", now), ("user", user.Account.Id));
        await Write(tx, """
            INSERT INTO tblpasswordreset (user_id,token_digest,created_at,expires_at)
            VALUES (@user,@digest,@now,@expires)
            """, ct, ("user", user.Account.Id), ("digest", CentralTokenBoundary.Digest(code)),
            ("now", now), ("expires", expires));
        await tx.CommitAsync(ct);
        delivery.QueueRecovery(user.Email, code, expires);
    }

    public async Task<bool> ResetAsync(CentralResetRequest request, CancellationToken ct)
    {
        var normalized = Normalize(request.Email);
        var password = request.Password;
        if (normalized is null || !CentralTokenBoundary.Is(request.Code, "bop_") ||
            !CentralPasswordHasher.IsSupported(password) ||
            !string.Equals(password, request.ConfirmPassword, StringComparison.Ordinal))
            return false;
        await using var db = store.CreateConnection();
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var user = await LockUser(tx, normalized, null, ct);
        var now = Now;
        if (user is null || !user.Account.CanAuthenticate(now)) return false;

        await using var lookup = Command(tx, """
            SELECT id,token_digest FROM tblpasswordreset
            WHERE user_id=@user AND consumed_at IS NULL AND expires_at>@now AND attempts<5
            ORDER BY id DESC LIMIT 1
            """, ("user", user.Account.Id), ("now", now));
        ulong id;
        bool valid;
        await using (var row = await lookup.ExecuteReaderAsync(ct))
        {
            if (!await row.ReadAsync(ct)) return false;
            id = row.GetUInt64(0);
            valid = CryptographicOperations.FixedTimeEquals(row.GetFieldValue<byte[]>(1),
                CentralTokenBoundary.Digest(request.Code!));
        }
        await Write(tx, """
            UPDATE tblpasswordreset SET attempts=attempts+1,
              consumed_at=CASE WHEN @valid THEN @now ELSE consumed_at END WHERE id=@id
            """, ct, ("valid", valid), ("now", now), ("id", id));
        if (valid)
        {
            await Write(tx, "UPDATE tblusers SET password_hash=@hash,failed_login_attempts=0,locked_until=NULL WHERE id=@user",
                ct, ("hash", hasher.Hash(password)), ("user", user.Account.Id));
            await Write(tx, "UPDATE tblusersessions SET revoked_at=@now WHERE user_id=@user AND revoked_at IS NULL",
                ct, ("now", now), ("user", user.Account.Id));
            await Audit(tx, user.Account.Id, "PasswordResetCompleted", now, ct);
            await Audit(tx, user.Account.Id, "SessionsRevokedAfterPasswordReset", now, ct);
        }
        await tx.CommitAsync(ct);
        return valid;
    }

    public async Task<bool> ChangePasswordAsync(string? credential, CentralPasswordChangeRequest request, CancellationToken ct)
    {
        if (!CentralTokenBoundary.Is(credential, CentralTokenBoundary.Identity) ||
            !CentralPasswordHasher.IsSupported(request.CurrentPassword) || !CentralPasswordHasher.IsSupported(request.Password) ||
            !string.Equals(request.Password, request.ConfirmPassword, StringComparison.Ordinal)) return false;

        await using var db = store.CreateConnection();
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var digest = CentralTokenBoundary.Digest(credential!);
        await using var lookup = Command(tx, "SELECT user_id FROM tblusersessions WHERE access_digest=@digest", ("digest", digest));
        if (await lookup.ExecuteScalarAsync(ct) is not ulong userId) return false;
        var user = await LockUser(tx, null, userId, ct);
        var now = Now;
        if (user is null || !user.Account.CanAuthenticate(now) ||
            hasher.Verify(user.PasswordHash, request.CurrentPassword) == PasswordVerificationResult.Failed) return false;
        await using var access = Command(tx, """
            SELECT 1 FROM tblusersessions WHERE access_digest=@digest AND user_id=@user
            AND revoked_at IS NULL AND access_expires_at>@now AND expires_at>@now FOR UPDATE
            """, ("digest", digest), ("user", userId), ("now", now));
        if (await access.ExecuteScalarAsync(ct) is null) return false;
        await Write(tx, "UPDATE tblusers SET password_hash=@hash WHERE id=@user",
            ct, ("hash", hasher.Hash(request.Password)), ("user", userId));
        await Write(tx, "UPDATE tblusersessions SET revoked_at=@now WHERE user_id=@user AND revoked_at IS NULL",
            ct, ("now", now), ("user", userId));
        await Audit(tx, userId, "PasswordChanged", now, ct);
        await tx.CommitAsync(ct);
        return true;
    }

    private static string? Normalize(string? input)
    {
        var value = input?.Trim() ?? "";
        if (value.Length > 254 || value.Any(char.IsControl) ||
            !MailAddress.TryCreate(value, out var parsed) || parsed.Address != value)
            return null;
        value = value.Normalize().ToUpperInvariant();
        return value.Length <= 254 ? value : null;
    }

    private static async Task<User?> LockUser(MySqlTransaction tx, string? email, ulong? id, CancellationToken ct)
    {
        await using var command = Command(tx, """
            SELECT u.id,u.email,u.password_hash,u.email_verified,u.account_status,u.approved_at,u.locked_until,
              u.failed_login_attempts
            FROM tblusers u WHERE u.normalized_email=@email OR u.id=@id FOR UPDATE
            """, ("email", email), ("id", id));
        await using var row = await command.ExecuteReaderAsync(ct);
        if (!await row.ReadAsync(ct)) return null;
        var account = new CentralAccount(row.GetUInt64(0), row.GetBoolean(3),
            Enum.Parse<CentralAccountStatus>(row.GetString(4)),
            row.IsDBNull(5) ? null : row.GetDateTime(5), row.IsDBNull(6) ? null : row.GetDateTime(6));
        return new User(account, row.GetString(1), row.GetString(2), row.GetUInt32(7));
    }

    private static async Task<User?> LockTokenOwner(MySqlTransaction tx, byte[] digest, CancellationToken ct)
    {
        await using var lookup = Command(tx, """
            SELECT s.user_id FROM tblrefreshtokens r JOIN tblusersessions s ON s.id=r.session_id
            WHERE r.token_digest=@digest
            """, ("digest", digest));
        return await lookup.ExecuteScalarAsync(ct) is ulong id ? await LockUser(tx, null, id, ct) : null;
    }

    private static CentralSessionTokens Tokens(DateTime now, DateTime expires) =>
        new(CentralTokenBoundary.Create(CentralTokenBoundary.Identity), CentralTokenBoundary.Create(CentralTokenBoundary.Refresh),
            now.AddMinutes(15) < expires ? now.AddMinutes(15) : expires, expires);

    private static Task SaveRefresh(MySqlTransaction tx, ulong sessionId, CentralSessionTokens tokens, DateTime now, CancellationToken ct) =>
        Write(tx, """
            INSERT INTO tblrefreshtokens (session_id,token_digest,created_at,expires_at) VALUES (@session,@digest,@now,@expires)
            """, ct, ("session", sessionId), ("digest", CentralTokenBoundary.Digest(tokens.Refresh)),
            ("now", now), ("expires", tokens.RefreshExpiry));

    private static Task Revoke(MySqlTransaction tx, ulong sessionId, DateTime now, CancellationToken ct) =>
        Write(tx, "UPDATE tblusersessions SET revoked_at=@now WHERE id=@session AND revoked_at IS NULL",
            ct, ("now", now), ("session", sessionId));

    private static Task Audit(MySqlTransaction tx, ulong? user, string eventType, DateTime now, CancellationToken ct) =>
        Write(tx, """
            INSERT INTO tblauthenticationaudit (subject_user_id,event_type,occurred_at) VALUES (@user,@event,@now)
            """, ct, ("user", user), ("event", eventType), ("now", now));

    private static MySqlCommand Command(MySqlTransaction tx, string text, params (string Name, object? Value)[] parameters)
    {
        var cmd = new MySqlCommand(text, tx.Connection, tx);
        foreach (var (name, value) in parameters) cmd.Parameters.AddWithValue("@" + name, value);
        return cmd;
    }

    private static async Task Write(MySqlTransaction tx, string text, CancellationToken ct, params (string Name, object? Value)[] parameters)
    {
        await using var command = Command(tx, text, parameters);
        await command.ExecuteNonQueryAsync(ct);
    }
}
