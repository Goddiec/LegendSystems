using MySqlConnector;
using Microsoft.AspNetCore.Identity;

namespace LegendSystems.API.Authentication;

internal sealed partial class PlatformAdministration
{
    internal async Task<PlatformActor?> ActorAsync(string? credential, CancellationToken ct)
    {
        if (!CentralTokenBoundary.Is(credential, PlatformToken)) return null;
        await using var db = store.CreateConnection();
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var actor = await ActorAsync(db, tx, credential!, ct);
        if (actor is null) return null;
        await Execute(db, tx, """
            UPDATE tblusersessions SET last_activity_at=UTC_TIMESTAMP(6)
            WHERE id=@id AND (last_activity_at IS NULL OR last_activity_at<UTC_TIMESTAMP(6)-INTERVAL 1 MINUTE)
            """, ct, ("id", actor.SessionId));
        await tx.CommitAsync(ct);
        return actor;
    }

    private async Task<PlatformActor?> ActorAsync(MySqlConnection db, MySqlTransaction tx, string credential, CancellationToken ct)
    {
        var factorPolicy = emailOtp is null ? "m.enabled_at IS NOT NULL" : """
            ((NOT s.platform_email_mfa AND m.enabled_at IS NOT NULL)
             OR (s.platform_email_mfa AND m.enabled_at IS NULL AND EXISTS(
                SELECT 1 FROM tblplatformemailmfa e WHERE e.user_id=u.id AND e.authorized_at IS NOT NULL)))
            """;
        await using var lookup = Command(db, tx, $"""
            SELECT u.id,s.id,CONCAT(u.first_name,' ',u.last_name),s.platform_mfa_at,
                EXISTS(SELECT 1 FROM tbluserroles a JOIN tblroles r ON r.id=a.role_id
                       WHERE a.user_id=u.id AND r.name='PlatformOwner'),
                s.created_at,{(emailOtp is null ? "FALSE" : "s.platform_email_mfa")}
            FROM tblusersessions s JOIN tblusers u ON u.id=s.user_id JOIN tblplatformmfa m ON m.user_id=u.id
            WHERE s.access_digest=@digest AND s.access_expires_at>@now AND s.expires_at>@now
              AND s.revoked_at IS NULL AND s.platform_mfa_at IS NOT NULL AND {factorPolicy}
              AND u.account_status='Active' AND u.email_verified AND u.approved_at<=@now
              AND (u.locked_until IS NULL OR u.locked_until<=@now)
              AND EXISTS(SELECT 1 FROM tbluserroles a JOIN tblroles r ON r.id=a.role_id
                         WHERE a.user_id=u.id AND r.name IN ('PlatformAdmin','PlatformOwner'))
            FOR UPDATE
            """, ("now", Now), ("digest", CentralTokenBoundary.Digest(credential)));
        await using var row = await lookup.ExecuteReaderAsync(ct);
        return await row.ReadAsync(ct)
            ? new(row.GetUInt64(0), row.GetUInt64(1), row.GetString(2), row.GetBoolean(4), row.GetDateTime(3), row.GetDateTime(5), row.GetBoolean(6))
            : null;
    }

    internal async Task<object> DashboardAsync(CancellationToken ct)
    {
        var totals = await Query("""
            SELECT COUNT(*) AS total, COUNT(CASE WHEN email_verified THEN 1 END) AS verified,
                COUNT(CASE WHEN NOT email_verified THEN 1 END) AS unverified,
                COUNT(CASE WHEN account_status='PendingApproval' THEN 1 END) AS pending,
                COUNT(CASE WHEN account_status='Active' THEN 1 END) AS active,
                COUNT(CASE WHEN account_status='Suspended' THEN 1 END) AS suspended,
                COUNT(CASE WHEN account_status='Rejected' THEN 1 END) AS rejected,
                (SELECT COUNT(*) FROM tblcompanies) AS companies,
                (SELECT COUNT(*) FROM tblusersessions WHERE revoked_at IS NULL AND expires_at>UTC_TIMESTAMP(6)) AS sessions
            FROM tblusers
            """, ct);
        var recent = await Query("""
            SELECT id,first_name AS firstName,last_name AS lastName,email,account_status AS status,created_at AS registeredAt
            FROM tblusers ORDER BY id DESC LIMIT 8
            """, ct);
        return new { totals = totals.Single(), recent, activity = await DirectoryAsync("audit", "", 1, "", null, null, null, null, ct, true) };
    }

    internal async Task<object> DirectoryAsync(string view, string? search, int page, string? sort, string? status,
        bool? verified, DateTime? after, bool? assigned, CancellationToken ct, bool administrationOnly = false)
    {
        const int size = 25;
        var limit = size + 1;
        var first = (Math.Clamp(page, 1, 10_000) - 1) * size;
        var pattern = "%" + (search ?? "").Trim().Replace("!", "!!").Replace("%", "!%").Replace("_", "!_") + "%";
        var order = sort switch
        {
            "oldest" => "u.id ASC",
            "email" => "u.normalized_email ASC,u.id ASC",
            "name" => "u.last_name ASC,u.first_name ASC,u.id ASC",
            _ => "u.id DESC"
        };
        var sql = view switch
        {
            "companies" => """
                SELECT c.id,COALESCE(c.company_code,CAST(c.id AS CHAR)) AS companyCode,
                    c.company_name AS companyName,c.database_name AS databaseIdentifier,c.status,
                    (SELECT COUNT(*) FROM tblusercompanies a WHERE a.company_id=c.id AND a.is_active) AS assignedCount
                FROM tblcompanies c WHERE c.company_name LIKE @term ESCAPE '!'
                    OR c.database_name LIKE @term ESCAPE '!' OR c.company_code LIKE @term ESCAPE '!'
                ORDER BY c.id DESC LIMIT @limit OFFSET @first
                """,
            "sessions" => """
                SELECT s.id,u.id AS userId,u.email,s.created_at AS createdAt,s.last_activity_at AS lastActivity,
                    s.expires_at AS expiresAt,CASE WHEN s.revoked_at IS NOT NULL THEN 'Revoked'
                    WHEN s.expires_at<=UTC_TIMESTAMP(6) THEN 'Expired' ELSE 'Active' END AS status
                FROM tblusersessions s JOIN tblusers u ON u.id=s.user_id
                WHERE u.email LIKE @term ESCAPE '!' ORDER BY s.id DESC LIMIT @limit OFFSET @first
                """,
            "audit" => """
                SELECT a.id,a.actor_user_id AS actorId,a.subject_user_id AS userId,
                    actor.email AS actorEmail,subject.email AS subjectEmail,a.event_type AS action,
                    a.outcome,a.reason,a.occurred_at AS occurredAt
                FROM tblauthenticationaudit a
                LEFT JOIN tblusers actor ON actor.id=a.actor_user_id LEFT JOIN tblusers subject ON subject.id=a.subject_user_id
                WHERE (NOT @adminOnly OR a.actor_user_id IS NOT NULL) AND
                    (a.event_type LIKE @term ESCAPE '!' OR actor.email LIKE @term ESCAPE '!' OR subject.email LIKE @term ESCAPE '!')
                ORDER BY a.id DESC LIMIT @limit OFFSET @first
                """,
            _ => $"""
                SELECT u.id,u.first_name AS firstName,u.last_name AS lastName,u.email,u.phone_number AS phoneNumber,
                    u.email_verified AS emailVerified,u.account_status AS status,u.created_at AS registeredAt,
                    u.approved_at AS approvedAt,approver.email AS approvedBy,u.last_login_at AS lastLoginAt,
                    (SELECT COUNT(*) FROM tblusercompanies a WHERE a.user_id=u.id AND a.is_active) AS assignedCount,
                    EXISTS(SELECT 1 FROM tbluserroles a JOIN tblroles r ON r.id=a.role_id
                           WHERE a.user_id=u.id AND r.name='PlatformAdmin') AS platformAdmin,
                    EXISTS(SELECT 1 FROM tbluserroles a JOIN tblroles r ON r.id=a.role_id
                           WHERE a.user_id=u.id AND r.name='PlatformOwner') AS platformOwner
                FROM tblusers u LEFT JOIN tblusers approver ON approver.id=u.approved_by
                WHERE (NOT @admins OR EXISTS(SELECT 1 FROM tbluserroles a JOIN tblroles r ON r.id=a.role_id
                    WHERE a.user_id=u.id AND r.name IN ('PlatformAdmin','PlatformOwner')))
                    AND (@status IS NULL OR u.account_status=@status) AND (@verified IS NULL OR u.email_verified=@verified)
                    AND (@after IS NULL OR u.created_at>=@after)
                    AND (@assigned IS NULL OR @assigned=EXISTS(SELECT 1 FROM tblusercompanies a WHERE a.user_id=u.id AND a.is_active))
                    AND (u.email LIKE @term ESCAPE '!' OR u.first_name LIKE @term ESCAPE '!' OR u.last_name LIKE @term ESCAPE '!')
                ORDER BY {order} LIMIT @limit OFFSET @first
                """
        };
        var entries = await Query(sql, ct, ("status", status), ("verified", verified), ("after", after),
            ("assigned", assigned), ("term", pattern), ("adminOnly", administrationOnly),
            ("admins", view == "admins"), ("first", first), ("limit", limit));
        return new { data = entries.Take(size), hasMore = entries.Count > size };
    }

    internal async Task<object?> UserAsync(ulong id, CancellationToken ct)
    {
        var profile = await Query("""
            SELECT u.id,u.first_name AS firstName,u.last_name AS lastName,u.email,u.phone_number AS phoneNumber,
                u.email_verified AS emailVerified,u.account_status AS status,u.created_at AS registeredAt,
                u.approved_at AS approvedAt,a.email AS approvedBy,u.last_login_at AS lastLoginAt
            FROM tblusers u LEFT JOIN tblusers a ON a.id=u.approved_by WHERE u.id=@id
            """, ct, ("id", id));
        if (profile.Count == 0) return null;
        var activity = await Query("""
            SELECT event_type AS action,outcome,reason,occurred_at AS occurredAt,actor_user_id AS actorId
            FROM tblauthenticationaudit WHERE subject_user_id=@id ORDER BY id DESC LIMIT 25
            """, ct, ("id", id));
        return new { profile = profile[0], activity };
    }

    private async Task<List<Dictionary<string, object?>>> Query(string sql, CancellationToken ct,
        params (string Name, object? Value)[] args)
    {
        await using var db = store.CreateConnection();
        await db.OpenAsync(ct);
        await using var command = Command(db, null, sql, args);
        await using var reader = await command.ExecuteReaderAsync(ct);
        var records = new List<Dictionary<string, object?>>();
        while (await reader.ReadAsync(ct))
        {
            var item = new Dictionary<string, object?>();
            for (int index = 0; index < reader.FieldCount; index++)
                item.Add(reader.GetName(index), reader.IsDBNull(index) ? null : reader.GetValue(index));
            records.Add(item);
        }
        return records;
    }

    internal async Task<(bool Success, string? Email)> ChangeAsync(string credential, ulong target,
        PlatformChange change, CancellationToken ct)
    {
        var action = change.Action;
        var reason = change.Reason;
        if (action is not ("approve" or "reject" or "suspend" or "reactivate" or "revoke" or
            "recover" or "grant-admin" or "remove-admin" or "reset-mfa") ||
            (reason is not null && reason is not ("PolicyViolation" or "NotEligible" or "UserRequest" or "SecurityReview")) ||
            (action is "reject" or "suspend" && reason is null)) return (false, null);
        await using var db = store.CreateConnection();
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await using var writeLock = Command(db, tx, """
            SELECT setting_value FROM tblsystemsettings WHERE setting_key='platform_admin_write_lock' FOR UPDATE
            """);
        if (await writeLock.ExecuteScalarAsync(ct) is not "1") return (false, null);
        var actor = await ActorAsync(db, tx, credential, ct);
        if (actor is null) return (false, null);
        async Task<(bool, string?)> Deny()
        {
            await Audit(db, tx, actor.UserId, null, "PlatformChange", "Denied", null, ct);
            await tx.CommitAsync(ct);
            return (false, null);
        }
        if (actor.UserId == target) return await Deny();
        await using var user = Command(db, tx, """
            SELECT u.email,u.email_verified,u.account_status,
                EXISTS(SELECT 1 FROM tbluserroles a JOIN tblroles r ON r.id=a.role_id
                    WHERE a.user_id=u.id AND r.name='PlatformOwner'),
                EXISTS(SELECT 1 FROM tbluserroles a JOIN tblroles r ON r.id=a.role_id
                    WHERE a.user_id=u.id AND r.name='PlatformAdmin')
            FROM tblusers u WHERE u.id=@id FOR UPDATE
            """, ("id", target));
        string? email = null;
        string? state = null;
        bool verified = false, owner = false, admin = false;
        await using (var row = await user.ExecuteReaderAsync(ct))
        {
            if (await row.ReadAsync(ct))
            {
                email = row.GetString(0);
                verified = row.GetBoolean(1);
                state = row.GetString(2);
                owner = row.GetBoolean(3);
                admin = row.GetBoolean(4);
            }
        }
        // The interactive bootstrap is the only owner-role entry point. The portal
        // cannot change an owner's status, factors or roles.
        if (email is null || owner || (admin && !actor.Owner)) return await Deny();

        if (action is "grant-admin" or "remove-admin" or "reset-mfa")
        {
            if (!actor.Owner || actor.MfaAt < Now.AddMinutes(-5)) return await Deny();
            if ((action == "grant-admin" && (!verified || state != "Active" || admin)) ||
                (action is "remove-admin" or "reset-mfa" && !admin)) return await Deny();
            var statement = action switch
            {
                "grant-admin" => "INSERT INTO tbluserroles (user_id,role_id) SELECT @id,id FROM tblroles WHERE name='PlatformAdmin'",
                "remove-admin" => "DELETE a FROM tbluserroles a JOIN tblroles r ON r.id=a.role_id WHERE a.user_id=@id AND r.name='PlatformAdmin'",
                _ => "UPDATE tblplatformmfa SET encrypted_secret=NULL,enabled_at=NULL,last_step=NULL,enrollment_digest=NULL,enrollment_until=NULL,enrollment_sent=NULL,failures=0,locked_until=NULL WHERE user_id=@id"
            };
            await Execute(db, tx, statement, ct, ("id", target));
            await Execute(db, tx, "UPDATE tblplatformrecovery SET consumed_at=UTC_TIMESTAMP(6) WHERE user_id=@id AND consumed_at IS NULL", ct, ("id", target));
            if (action == "remove-admin") await Execute(db, tx, """
                UPDATE tblplatformmfa SET encrypted_secret=NULL,enabled_at=NULL,last_step=NULL,enrollment_digest=NULL,
                    enrollment_until=NULL,enrollment_sent=NULL,failures=0,locked_until=NULL WHERE user_id=@id
                """, ct, ("id", target));
            if (emailOtp is not null)
                await Execute(db, tx, """
                    UPDATE tblplatformemailmfa SET authorized_at=NULL,login_digest=NULL,code_digest=NULL WHERE user_id=@id
                    """, ct, ("id", target));
            await RevokeAll(db, tx, target, ct);
        }
        else if (action == "revoke")
        {
            int changed;
            if (change.SessionId is { } session)
                changed = await Execute(db, tx, """
                    UPDATE tblusersessions SET revoked_at=UTC_TIMESTAMP(6)
                    WHERE id=@session AND user_id=@id AND revoked_at IS NULL AND expires_at>UTC_TIMESTAMP(6)
                    """, ct, ("session", session), ("id", target));
            else
                changed = await Execute(db, tx, """
                    UPDATE tblusersessions SET revoked_at=UTC_TIMESTAMP(6)
                    WHERE user_id=@id AND revoked_at IS NULL AND expires_at>UTC_TIMESTAMP(6)
                    """, ct, ("id", target));
            if (changed == 0) return await Deny();
        }
        else if (action == "recover")
        {
            if (!verified || state != "Active") return await Deny();
        }
        else
        {
            var next = action switch
            {
                "approve" when verified && state == "PendingApproval" => "Active",
                "reject" when state is "PendingApproval" or "PendingVerification" => "Rejected",
                "suspend" when state == "Active" => "Suspended",
                "reactivate" when verified && state == "Suspended" => "Active",
                _ => null
            };
            if (next is null) return await Deny();
            await Execute(db, tx, """
                UPDATE tblusers SET account_status=@state,
                    approved_at=IF(@approval,UTC_TIMESTAMP(6),approved_at),approved_by=IF(@approval,@actor,approved_by)
                WHERE id=@id
                """, ct, ("state", next), ("approval", action == "approve"), ("actor", actor.UserId), ("id", target));
        }
        if (emailOtp is not null && action is "suspend" or "revoke")
            await Execute(db, tx, """
                UPDATE tblplatformemailmfa SET login_digest=NULL,code_digest=NULL WHERE user_id=@id
                """, ct, ("id", target));
        await Audit(db, tx, actor.UserId, target, "Platform:" + action, "Success", reason, ct);
        await tx.CommitAsync(ct);
        return (true, action == "recover" ? email : null);
    }

    internal async Task LogoutAsync(string credential, CancellationToken ct)
    {
        await using var db = store.CreateConnection();
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var actor = await ActorAsync(db, tx, credential, ct);
        if (actor is null) return;
        await Execute(db, tx, "UPDATE tblusersessions SET revoked_at=UTC_TIMESTAMP(6) WHERE id=@id",
            ct, ("id", actor.SessionId));
        await Audit(db, tx, actor.UserId, actor.UserId, "PlatformLogout", "Success", null, ct);
        await tx.CommitAsync(ct);
    }

    internal async Task<bool> ChangePasswordAsync(string credential, CentralPasswordChangeRequest request, CancellationToken ct)
    {
        if (!CentralPasswordHasher.IsSupported(request.CurrentPassword) || !CentralPasswordHasher.IsSupported(request.Password) ||
            !string.Equals(request.Password, request.ConfirmPassword, StringComparison.Ordinal)) return false;
        await using var db = store.CreateConnection();
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var actor = await ActorAsync(db, tx, credential, ct);
        if (actor is null || actor.MfaAt < Now.AddMinutes(-5)) return false;
        await using var lookup = Command(db, tx, "SELECT password_hash FROM tblusers WHERE id=@id FOR UPDATE",
            ("id", actor.UserId));
        if (await lookup.ExecuteScalarAsync(ct) is not string hash ||
            passwords.Verify(hash, request.CurrentPassword) == PasswordVerificationResult.Failed) return false;
        await Execute(db, tx, "UPDATE tblusers SET password_hash=@hash WHERE id=@id",
            ct, ("hash", passwords.Hash(request.Password)), ("id", actor.UserId));
        await RevokeAll(db, tx, actor.UserId, ct);
        await Audit(db, tx, actor.UserId, actor.UserId, "PlatformPasswordChanged", "Success", null, ct);
        await tx.CommitAsync(ct);
        return true;
    }
}
