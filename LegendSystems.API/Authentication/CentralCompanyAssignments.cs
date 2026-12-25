using MySqlConnector;

namespace LegendSystems.API.Authentication;

public sealed record CentralAssignmentChange(long? LocalUserId, bool? Active);
internal sealed record AssignmentErpUser(ulong Id, string Username, string Description, string? GroupCode, string? Role, bool Eligible);
internal sealed record AssignmentCompany(ulong Id, string Name, string Status, string Server, int Port,
    string Database, string? Username, string? Reference, string? Code = null);
internal sealed record AssignmentView(ulong CompanyId, string Company, ulong LocalUserId, string? ErpUser,
    string? Role, bool Active, string AccessStatus);

internal sealed class CentralCompanyAssignments(CentralAuthStore store, CompanyRegistry registry, IConfiguration? configuration = null,
    ILogger<CentralCompanyAssignments>? logger = null)
{
    internal async Task<object?> ListAsync(PlatformActor actor, ulong user, CancellationToken ct)
    {
        await using var db = await Open(ct);
        var target = await Target(db, null, actor, user, ct);
        if (target is null) return null;
        await using var command = Command(db, null, """
            SELECT c.id,c.company_name,c.status,c.database_server,c.database_port,c.database_name,c.database_username,
                   c.credential_reference,a.local_user_id,a.is_active,a.local_username
            FROM tblusercompanies a JOIN tblcompanies c ON c.id=a.company_id WHERE a.user_id=@user
            ORDER BY c.company_name,c.id
            """, ("user", user));
        var rows = new List<(AssignmentCompany Company, ulong Local, bool Active, string? Username)>();
        await using (var reader = await command.ExecuteReaderAsync(ct))
            while (await reader.ReadAsync(ct))
                rows.Add((ReadCompany(reader), reader.GetUInt64(8), reader.GetBoolean(9), reader.IsDBNull(10) ? null : reader.GetString(10)));

        var assignments = new List<AssignmentView>();
        foreach (var row in rows)
        {
            var erp = row.Company.Status == "Active" && !string.IsNullOrWhiteSpace(row.Username) ? (await ReadErp(row.Company, null, "", 1, ct, row.Username))?.SingleOrDefault() : null;
            var status = !row.Active ? "Assignment inactive" : target != "Active" ? "Central account inactive" :
                row.Company.Status != "Active" ? "Company inactive" : erp is null ? "ERP mapping unavailable" :
                !erp.Eligible ? "ERP user inactive or role invalid" : "Assigned";
            assignments.Add(new(row.Company.Id, row.Company.Name, erp?.Id ?? row.Local, row.Username, erp?.Role, row.Active, status));
        }

        await using var choices = Command(db, null, """
            SELECT id,company_name FROM tblcompanies WHERE status='Active' AND credential_reference IS NOT NULL
            ORDER BY company_name,id
            """);
        var companies = new List<object>();
        await using var list = await choices.ExecuteReaderAsync(ct);
        while (await list.ReadAsync(ct)) companies.Add(new { id = list.GetUInt64(0), name = list.GetString(1) });
        return new { assignments, companies, subjectActive = target == "Active" };
    }

    internal async Task<object?> UsersAsync(PlatformActor actor, ulong user, ulong company, string search, int page, CancellationToken ct)
    {
        await using var db = await Open(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        if (await Target(db, tx, actor, user, ct) != "Active") return null;
        var target = await Company(db, tx, company, ct);
        if (target?.Status != "Active") return null;
        var results = await ReadErp(target, null, search, page, ct);
        await tx.CommitAsync(ct);
        return results is null ? null : new { users = results.Take(30), hasMore = results.Count > 30 };
    }

    internal async Task<string> ChangeAsync(PlatformActor actor, ulong user, ulong company, CentralAssignmentChange input, CancellationToken ct)
    {
        if (input.Active is not { } active || input.LocalUserId is <= 0) return "Invalid";
        await using var db = await Open(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var status = await Target(db, tx, actor, user, ct);
        if (status is null) return "Denied";
        var target = await Company(db, tx, company, ct);
        if (target is null) return "NotFound";
        await using var lookup = Command(db, tx,
            "SELECT local_user_id,is_active,local_username FROM tblusercompanies WHERE user_id=@user AND company_id=@company FOR UPDATE",
            ("user", user), ("company", company));
        ulong? previous = null;
        var wasActive = false;
        string? previousUsername = null;
        await using (var row = await lookup.ExecuteReaderAsync(ct))
            if (await row.ReadAsync(ct)) { previous = row.GetUInt64(0); wasActive = row.GetBoolean(1); previousUsername = row.IsDBNull(2) ? null : row.GetString(2); }

        ulong local;
        string? username = previousUsername;
        if (!active)
        {
            if (input.LocalUserId is not null || previous is null) return "Invalid";
            local = previous.Value;
        }
        else
        {
            if (status != "Active" || target.Status != "Active") return "Inactive";
            if (input.LocalUserId is not { } selected) return "Invalid";
            local = (ulong)selected;
            var candidates = await ReadErp(target, local, "", 1, ct);
            var selectedUser = candidates?.SingleOrDefault();
            if (selectedUser?.Eligible != true || string.IsNullOrWhiteSpace(selectedUser.Username) || selectedUser.Username.Length > 100) return "ErpUnavailable";
            username = selectedUser.Username;
            var matches = await ReadErp(target, null, "", 1, ct, username);
            if (matches?.Count != 1 || matches[0].Id != local) return "ErpUnavailable";
        }
        if (previous == local && wasActive == active && previousUsername == username) return "Unchanged";

        if (!wasActive && active && configuration is not null && CompanyLicensingPolicy.Enforced(configuration))
        {
            var (_, licence) = await CompanyLicensingPolicy.ReadForAccessAsync(
                () => CompanyLicensingStore.ReadAsync(db, tx, company, ct),
                logger ?? (ILogger)Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, "ActivateAssignment", company, true);
            if (licence is null || !licence.CanWrite(DateTime.UtcNow)) return "LicenceUnavailable";
            await using var count = Command(db, tx,
                "SELECT COUNT(*) FROM tblusercompanies WHERE company_id=@company AND is_active", ("company", company));
            if (Convert.ToInt64(await count.ExecuteScalarAsync(ct)) >= licence.MaxUsers) return "LicenceUserLimit";
        }
        try
        {
            var sql = previous is null ? """
                INSERT INTO tblusercompanies(user_id,company_id,local_user_id,local_username,is_active) VALUES(@user,@company,@local,@username,@active)
                """ : """
                UPDATE tblusercompanies SET local_user_id=@local,local_username=@username,is_active=@active WHERE user_id=@user AND company_id=@company
                """;
            await Execute(db, tx, sql, ct, ("user", user), ("company", company), ("local", local), ("username", username), ("active", active));
        }
        catch (MySqlException e) when (e.Number == 1062) { return "Duplicate"; }
        await Execute(db, tx, "UPDATE tblcompanysessions SET revoked_at=UTC_TIMESTAMP(6) WHERE user_id=@user AND company_id=@company AND revoked_at IS NULL", ct, ("user", user), ("company", company));
        var action = !active ? "CompanyAssignmentDeactivated" : previous is null ? "CompanyAssignmentCreated" :
            previous != local ? "CompanyAssignmentRemapped" : "CompanyAssignmentActivated";
        await Execute(db, tx, """
            INSERT INTO tblauthenticationaudit(actor_user_id,subject_user_id,event_type,outcome,reason)
            VALUES(@actor,@user,@action,'Success',@reason)
            """, ct, ("actor", actor.UserId), ("user", user), ("action", action),
            ("reason", FormattableString.Invariant($"c:{company} u:{local}")));
        await tx.CommitAsync(ct);
        return "Saved";
    }

    private async Task<IReadOnlyList<AssignmentErpUser>?> ReadErp(AssignmentCompany company, ulong? id, string search, int page, CancellationToken ct, string? exactUsername = null)
    {
        try
        {
            return await registry.ReadAssignmentUsersAsync(company.Server, company.Port, company.Database, company.Username,
                company.Reference, id, search, page, ct, exactUsername);
        }
        catch (MySqlException) { return null; }
    }

    private static async Task<string?> Target(MySqlConnection db, MySqlTransaction? tx, PlatformActor actor, ulong user, CancellationToken ct)
    {
        var lockRow = tx is null ? "" : " FOR UPDATE";
        await using var query = Command(db, tx, $"""
            SELECT IF(u.email_verified AND u.approved_at<=UTC_TIMESTAMP(6)
                        AND (u.locked_until IS NULL OR u.locked_until<=UTC_TIMESTAMP(6)),u.account_status,'Unavailable'),
                   EXISTS(SELECT 1 FROM tbluserroles a JOIN tblroles r ON r.id=a.role_id
                          WHERE a.user_id=u.id AND r.name IN ('PlatformOwner','PlatformAdmin'))
            FROM tblusers u WHERE u.id=@user{lockRow}
            """, ("user", user));
        await using var row = await query.ExecuteReaderAsync(ct);
        return await row.ReadAsync(ct) && (actor.Owner || !row.GetBoolean(1)) ? row.GetString(0) : null;
    }

    private static async Task<AssignmentCompany?> Company(MySqlConnection db, MySqlTransaction? tx, ulong id, CancellationToken ct)
    {
        var lockRow = tx is null ? "" : " FOR UPDATE";
        await using var query = Command(db, tx, $"""
            SELECT id,company_name,status,database_server,database_port,database_name,database_username,credential_reference
            FROM tblcompanies WHERE id=@company{lockRow}
            """, ("company", id));
        await using var row = await query.ExecuteReaderAsync(ct);
        return await row.ReadAsync(ct) ? ReadCompany(row) : null;
    }

    private static AssignmentCompany ReadCompany(MySqlDataReader row) => new(row.GetUInt64(0), row.GetString(1), row.GetString(2),
        row.GetString(3), row.GetInt32(4), row.GetString(5), row.IsDBNull(6) ? null : row.GetString(6),
        row.IsDBNull(7) ? null : row.GetString(7));

    private async Task<MySqlConnection> Open(CancellationToken ct)
    {
        var db = store.CreateConnection();
        try { await db.OpenAsync(ct); return db; }
        catch { await db.DisposeAsync(); throw; }
    }

    private static MySqlCommand Command(MySqlConnection db, MySqlTransaction? tx, string sql,
        params (string Name, object? Value)[] args)
    {
        var command = new MySqlCommand(sql, db, tx);
        foreach (var (name, value) in args) command.Parameters.AddWithValue("@" + name, value);
        return command;
    }

    private static async Task Execute(MySqlConnection db, MySqlTransaction tx, string sql, CancellationToken ct,
        params (string Name, object? Value)[] args)
    {
        await using var command = Command(db, tx, sql, args);
        await command.ExecuteNonQueryAsync(ct);
    }
}
