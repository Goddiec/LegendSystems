using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.IdentityModel.Tokens;
using Microsoft.Extensions.Configuration;
using MySqlConnector;

namespace LegendSystems.API.Authentication;

internal sealed record CompanyScope(AssignmentCompany Company, ulong CentralUser, ulong ParentSession, ulong ErpUser,
    string Username, string Group, IReadOnlyDictionary<string, int> Permissions, IReadOnlyList<string> Stores,
    int ErpGroupId, bool ErpAdministrator, bool ErpExplorer)
{
    public override string ToString() => nameof(CompanyScope);
}

internal sealed class OperationalCompanySessions(CentralAuthStore store, CompanyRegistry registry, IConfiguration config,
    TimeProvider clock, string allowedDatabase, string? secondaryDatabase = null, IReadOnlyCollection<string>? additionalDatabases = null,
    ILogger<OperationalCompanySessions>? logger = null)
{
    private ILogger Log => logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<OperationalCompanySessions>.Instance;

    internal const string Purpose = "central-company";
    internal const string PurposeClaim = "bo_purpose";
    internal const string ScopeItem = "BackOffice.CompanyScope";
    internal const string CentralUserClaim = "bo_central_user";
    internal const string CompanyClaim = "bo_company";
    internal const string ParentClaim = "bo_parent";
    internal const string LocalClaim = "bo_erp_user";
    internal static string Audience(string legacyAudience) => legacyAudience + ".company";

    private const string ParentConditions = """
        p.revoked_at IS NULL AND p.expires_at>UTC_TIMESTAMP(6)
        AND u.account_status='Active' AND u.email_verified AND u.approved_at<=UTC_TIMESTAMP(6)
        AND (u.locked_until IS NULL OR u.locked_until<=UTC_TIMESTAMP(6))
        """;

    private bool IsApproved(string name) => registry.UsesPrimaryAccount || name == allowedDatabase || name == secondaryDatabase ||
        additionalDatabases?.Contains(name, StringComparer.Ordinal) == true;

    internal async Task<object?> ListAsync(string? access, CancellationToken ct)
    {
        if (!CentralTokenBoundary.Is(access, CentralTokenBoundary.Identity)) return null;
        await using var db = store.CreateConnection();
        await db.OpenAsync(ct);
        await using var command = new MySqlCommand($"""
            SELECT c.id,c.company_name,c.status,c.database_server,c.database_port,c.database_name,c.database_username,
                   c.credential_reference,u.id,p.id,a.local_username,p.access_expires_at,c.company_code,c.trading_name
            FROM tblusersessions p JOIN tblusers u ON u.id=p.user_id
            JOIN tblusercompanies a ON a.user_id=u.id JOIN tblcompanies c ON c.id=a.company_id
            WHERE p.access_digest=@digest AND p.access_expires_at>UTC_TIMESTAMP(6)
              AND c.status='Active' AND a.is_active AND {ParentConditions}
            ORDER BY c.company_name,c.id
            """, db);
        command.Parameters.AddWithValue("@digest", CentralTokenBoundary.Digest(access!));
        var candidates = new List<(Candidate Target, string? Code, string? Trading)>();
        await using (var reader = await command.ExecuteReaderAsync(ct))
            while (await reader.ReadAsync(ct))
                candidates.Add((ReadCandidate(reader), reader.IsDBNull(12) ? null : reader.GetString(12),
                    reader.IsDBNull(13) ? null : reader.GetString(13)));
        var companies = new List<object>();
        var unavailable = false;
        foreach (var item in candidates)
        {
            if (!(IsApproved(item.Target.Company.Database) || item.Target.Company.Reference?.StartsWith("local-company-", StringComparison.Ordinal) == true)) { unavailable = true; continue; }
            try
            {
                var scope = await ReadErpAsync(item.Target, ct, reportUnavailable: true);
                if (scope is not null)
                {
                    var enforced = CompanyLicensingPolicy.Enforced(config);
                    var enabled = CompanyLicensingPolicy.Enabled(config);
                    var (available, licence) = enabled
                        ? await CompanyLicensingPolicy.ReadForAccessAsync(
                            () => CompanyLicensingStore.ReadAsync(db, null, scope.Company.Id, ct),
                            Log, "ListAssignments", scope.Company.Id, enforced)
                        : (false, null);
                    companies.Add(new
                    {
                        id = scope.Company.Id,
                        name = scope.Company.Name,
                        code = item.Code,
                        tradingName = item.Trading,
                        permissionGroup = scope.Group,
                        logo = await ReadLogoAsync(scope.Company, ct),
                        licence = enabled && (available || enforced) ? new {
                            state = !available ? "Unavailable" : licence?.Status(clock.GetUtcNow().UtcDateTime) ?? "Unlicensed",
                            expiry = licence?.ExpiresAt,
                            selectable = !enforced || (available && CompanyLicensingPolicy.CanEnter(licence, clock.GetUtcNow().UtcDateTime))
                        } : null
                    });
                }
                else
                {
                    unavailable = true;
                    System.Diagnostics.Trace.TraceWarning("Company {0}: mapped ERP user or group unavailable.", item.Target.Company.Id);
                }
            }
            catch (Exception error) when (error is MySqlException or InvalidOperationException)
            {
                unavailable = true;
                System.Diagnostics.Trace.TraceWarning("Company {0}: {1}", item.Target.Company.Id,
                    error is MySqlException mysql ? $"MySQL error {mysql.Number}" : "Company connection unavailable");
            }
        }
        return new { companies, unavailable };
    }

    internal async Task<object?> IssueAsync(string? access, ulong companyId, CancellationToken ct, Guid? previousSession = null)
    {
        if (!CentralTokenBoundary.Is(access, CentralTokenBoundary.Identity) || companyId == 0) return null;
        await using var db = store.CreateConnection();
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await using var command = new MySqlCommand($"""
            SELECT c.id,c.company_name,c.status,c.database_server,c.database_port,c.database_name,c.database_username,
                   c.credential_reference,u.id,p.id,a.local_username,p.access_expires_at,c.company_code
            FROM tblusersessions p JOIN tblusers u ON u.id=p.user_id
            JOIN tblusercompanies a ON a.user_id=u.id JOIN tblcompanies c ON c.id=a.company_id
            WHERE p.access_digest=@digest AND p.access_expires_at>UTC_TIMESTAMP(6)
              AND c.id=@company AND c.status='Active' AND a.is_active AND {ParentConditions}
            FOR UPDATE
            """, db, tx);
        command.Parameters.AddWithValue("@digest", CentralTokenBoundary.Digest(access!));
        command.Parameters.AddWithValue("@company", companyId);
        var candidate = await ReadAsync(command, ct);
        if (candidate is null || !(IsApproved(candidate.Company.Database) || candidate.Company.Reference?.StartsWith("local-company-", StringComparison.Ordinal) == true)) return null;
        var scope = await ReadErpAsync(candidate, ct);
        if (scope is null) return null;
        if (CompanyLicensingPolicy.Enforced(config))
        {
            var (available, licence) = await CompanyLicensingPolicy.ReadForAccessAsync(
                () => CompanyLicensingStore.ReadAsync(db, tx, companyId, ct), Log, "IssueCompanySession", companyId, true);
            if (!available || !CompanyLicensingPolicy.CanEnter(licence, clock.GetUtcNow().UtcDateTime)) return null;
        }

        var id = Guid.NewGuid().ToString("D");
        var expires = clock.GetUtcNow().UtcDateTime.AddMinutes(5);
        if (candidate.Deadline < expires) expires = candidate.Deadline;
        if (expires <= clock.GetUtcNow().UtcDateTime) return null;
        ulong? previousCompany = null;
        if (previousSession.HasValue)
        {
            await using var prior = new MySqlCommand("""
                SELECT company_id FROM tblcompanysessions WHERE id=@id AND parent_session_id=@parent AND user_id=@user
                    AND revoked_at IS NULL
                FOR UPDATE
                """, db, tx);
            prior.Parameters.AddWithValue("@id", previousSession.Value.ToString("D"));
            prior.Parameters.AddWithValue("@parent", scope.ParentSession);
            prior.Parameters.AddWithValue("@user", scope.CentralUser);
            if (await prior.ExecuteScalarAsync(ct) is not ulong priorCompany) return null;
            previousCompany = priorCompany;
        }
        var token = CreateToken(id, scope, expires);
        await using var write = new MySqlCommand("""
            UPDATE tblcompanysessions SET revoked_at=UTC_TIMESTAMP(6)
             WHERE parent_session_id=@parent AND user_id=@user AND id=@previous AND revoked_at IS NULL;
            INSERT INTO tblcompanysessions(id,parent_session_id,user_id,company_id,local_user_id,expires_at)
             VALUES(@id,@parent,@user,@company,@local,@expires);
            """, db, tx);
        write.Parameters.AddWithValue("@id", id);
        write.Parameters.AddWithValue("@parent", scope.ParentSession);
        write.Parameters.AddWithValue("@user", scope.CentralUser);
        write.Parameters.AddWithValue("@company", companyId);
        write.Parameters.AddWithValue("@local", scope.ErpUser);
        write.Parameters.AddWithValue("@expires", expires);
        write.Parameters.AddWithValue("@previous", previousSession?.ToString("D"));
        await write.ExecuteNonQueryAsync(ct);
        if (previousCompany is { } from && from != companyId)
        {
            await using var audit = new MySqlCommand("""
                INSERT INTO tblauthenticationaudit(actor_user_id,subject_user_id,event_type,outcome,reason)
                VALUES(@user,@user,'CompanySwitched','Success',@reason)
                """, db, tx);
            audit.Parameters.AddWithValue("@user", scope.CentralUser);
            audit.Parameters.AddWithValue("@reason", FormattableString.Invariant($"c:{from}>{companyId}"));
            await audit.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
        return new
        {
            token,
            expiresAt = DateTime.SpecifyKind(expires, DateTimeKind.Utc),
            company = scope.Company.Database,
            sessionId = id
        };
    }

    internal async Task<CompanyScope?> ValidateAsync(ClaimsPrincipal principal, string header, CancellationToken ct)
    {
        var id = principal.FindFirstValue(JwtRegisteredClaimNames.Jti);
        if (!Guid.TryParseExact(id, "D", out _) ||
            !Unsigned(principal, CentralUserClaim, out var user) || !Unsigned(principal, CompanyClaim, out var company) ||
            !Unsigned(principal, ParentClaim, out var parent) || !Unsigned(principal, LocalClaim, out var local))
            return null;
        var subject = principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? principal.FindFirstValue(JwtRegisteredClaimNames.Sub);
        if (subject != local.ToString(CultureInfo.InvariantCulture)) return null;

        await using var db = store.CreateConnection();
        await db.OpenAsync(ct);
        await using var command = new MySqlCommand($"""
            SELECT c.id,c.company_name,c.status,c.database_server,c.database_port,c.database_name,c.database_username,
                   c.credential_reference,u.id,p.id,a.local_username,s.expires_at,c.company_code
            FROM tblcompanysessions s JOIN tblusersessions p ON p.id=s.parent_session_id AND p.user_id=s.user_id
            JOIN tblusers u ON u.id=s.user_id JOIN tblcompanies c ON c.id=s.company_id
            JOIN tblusercompanies a ON a.user_id=u.id AND a.company_id=c.id
            WHERE s.id=@id AND s.revoked_at IS NULL AND s.expires_at>UTC_TIMESTAMP(6)
               AND s.user_id=@user AND s.company_id=@company AND s.parent_session_id=@parent AND s.local_user_id=@local
               AND c.status='Active' AND a.is_active AND {ParentConditions}
            """, db);
        command.Parameters.AddWithValue("@id", id);
        command.Parameters.AddWithValue("@user", user);
        command.Parameters.AddWithValue("@company", company);
        command.Parameters.AddWithValue("@parent", parent);
        command.Parameters.AddWithValue("@local", local);
        var candidate = await ReadAsync(command, ct);
        if (candidate is null || !(IsApproved(header) || candidate.Company.Reference?.StartsWith("local-company-", StringComparison.Ordinal) == true) || header != candidate.Company.Database) return null;
        var scope = await ReadErpAsync(candidate, ct);
        var username = principal.FindFirstValue(ClaimTypes.Name) ?? principal.FindFirstValue(JwtRegisteredClaimNames.UniqueName);
        return scope is not null && scope.ErpUser == local && scope.Username == username ? scope : null;
    }

    internal async Task RevokeAsync(string? access, ulong company, CancellationToken ct)
    {
        if (!CentralTokenBoundary.Is(access, CentralTokenBoundary.Identity)) return;
        await using var db = store.CreateConnection();
        await db.OpenAsync(ct);
        await using var command = new MySqlCommand("""
            UPDATE tblcompanysessions s JOIN tblusersessions p ON p.id=s.parent_session_id
            SET s.revoked_at=UTC_TIMESTAMP(6)
            WHERE p.access_digest=@digest AND p.revoked_at IS NULL AND p.access_expires_at>UTC_TIMESTAMP(6)
              AND s.company_id=@company AND s.revoked_at IS NULL
            """, db);
        command.Parameters.AddWithValue("@digest", CentralTokenBoundary.Digest(access!));
        command.Parameters.AddWithValue("@company", company);
        await command.ExecuteNonQueryAsync(ct);
    }

    // Dedicated POS credentials have no central browser parent session.
    internal async Task<CompanyScope?> ValidatePosAsync(AssignmentCompany company, string username, ulong localId, string storeCode, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(username) || localId == 0 || string.IsNullOrWhiteSpace(storeCode)) return null;
        await using var db = store.CreateConnection();
        await db.OpenAsync(ct);
        await using var command = new MySqlCommand("""
            SELECT u.id FROM tblusercompanies a JOIN tblusers u ON u.id=a.user_id
            WHERE a.company_id=@company AND a.is_active AND BINARY a.local_username=@username
              AND u.account_status='Active' AND u.email_verified AND u.approved_at<=UTC_TIMESTAMP(6)
              AND (u.locked_until IS NULL OR u.locked_until<=UTC_TIMESTAMP(6)) LIMIT 2
            """, db);
        command.Parameters.AddWithValue("@company", company.Id);
        command.Parameters.AddWithValue("@username", username);
        ulong centralId;
        await using (var row = await command.ExecuteReaderAsync(ct))
        {
            if (!await row.ReadAsync(ct)) return null;
            centralId = row.GetUInt64(0);
            if (await row.ReadAsync(ct)) return null;
        }
        var scope = await ReadErpAsync(new Candidate(company, centralId, 0, username, DateTime.MaxValue), ct);
        if (scope is null || scope.ErpUser != localId || !scope.Stores.Contains(storeCode, StringComparer.Ordinal)) return null;
        return scope with { Stores = new[] { storeCode } };
    }

    private sealed record Candidate(AssignmentCompany Company, ulong User, ulong Parent, string? LocalUsername, DateTime Deadline);

    private static async Task<Candidate?> ReadAsync(MySqlCommand command, CancellationToken ct)
    {
        await using var row = await command.ExecuteReaderAsync(ct);
        return await row.ReadAsync(ct) ? ReadCandidate(row) : null;
    }

    private static Candidate ReadCandidate(MySqlDataReader row)
    {
        var company = new AssignmentCompany(row.GetUInt64(0), row.GetString(1), row.GetString(2), row.GetString(3),
            row.GetInt32(4), row.GetString(5), row.IsDBNull(6) ? null : row.GetString(6), row.IsDBNull(7) ? null : row.GetString(7), row.IsDBNull(12) ? null : row.GetString(12));
        return new(company, row.GetUInt64(8), row.GetUInt64(9), row.IsDBNull(10) ? null : row.GetString(10), row.GetDateTime(11));
    }

    private async Task<CompanyScope?> ReadErpAsync(Candidate candidate, CancellationToken ct, bool reportUnavailable = false)
    {
        await using var connection = await registry.OpenOperationalAsync(candidate.Company, ct);
        if (connection is null)
        {
            if (reportUnavailable) throw new InvalidOperationException("The approved company connection is unavailable.");
            return null;
        }
        await using var tx = await connection.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, true, ct);
        if (string.IsNullOrWhiteSpace(candidate.LocalUsername)) return null;
        ulong localId;
        var permissions = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        string username, group;
        int groupId;
        bool administrator, explorer;
        await using (var command = new MySqlCommand("""
            SELECT u.username AS mapped_username,u.group_id,COALESCE(u.admin,0),COALESCE(u.explorer,0),u.idx,g.*
            FROM tblusers u JOIN tblusergroups g ON CAST(g.code AS UNSIGNED)=u.group_id
            WHERE u.username=@username AND u.idx>0 AND NOT COALESCE(u.blocked,1) AND g.code REGEXP '^[0-9]+$'
              AND (SELECT COUNT(*) FROM tblusers x WHERE x.username=@username)=1
            """, connection, tx))
        {
            command.Parameters.AddWithValue("@username", candidate.LocalUsername);
            await using var row = await command.ExecuteReaderAsync(ct);
            if (!await row.ReadAsync(ct) || row.IsDBNull(0)) return null;
            username = row.GetString(0);
            if (string.IsNullOrWhiteSpace(username)) return null;
            group = Convert.ToString(row["name"], CultureInfo.InvariantCulture) ?? "";
            groupId = row.GetInt32(1);
            administrator = row.GetBoolean(2);
            explorer = row.GetBoolean(3);
            localId = Convert.ToUInt64(row.GetValue(4));
            for (var i = 5; i < row.FieldCount; i++)
                if (row.GetName(i) is var name && !new[] { "id", "code", "name" }.Contains(name, StringComparer.OrdinalIgnoreCase) &&
                    int.TryParse(Convert.ToString(row.GetValue(i), CultureInfo.InvariantCulture), out var permission))
                    permissions[name] = permission;
            if (await row.ReadAsync(ct)) return null;
        }
        var stores = new List<string>();
        await using (var storesCommand = new MySqlCommand("""
            SELECT DISTINCT TRIM(store) FROM tbluserstores WHERE username=@username AND NULLIF(TRIM(store),'') IS NOT NULL
            ORDER BY TRIM(store)
            """, connection, tx))
        {
            storesCommand.Parameters.AddWithValue("@username", username);
            await using var row = await storesCommand.ExecuteReaderAsync(ct);
            while (await row.ReadAsync(ct)) stores.Add(row.GetString(0));
        }
        await tx.CommitAsync(ct);
        return new(candidate.Company, candidate.User, candidate.Parent, localId, username, group, permissions, stores, groupId, administrator, explorer);
    }

    private async Task<string?> ReadLogoAsync(AssignmentCompany company, CancellationToken ct)
    {
        try
        {
            await using var db = await registry.OpenOperationalAsync(company, ct);
            if (db is null) return null;
            await using var command = new MySqlCommand("""
                SELECT com_logo FROM tblparameters WHERE OCTET_LENGTH(com_logo) BETWEEN 3 AND 48000 ORDER BY ID LIMIT 1
                """, db);
            if (await command.ExecuteScalarAsync(ct) is not byte[] logo) return null;
            var format = logo.AsSpan().StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ? "png" :
                logo.AsSpan().StartsWith(new byte[] { 255, 216, 255 }) ? "jpeg" : null;
            return format is null ? null : $"data:image/{format};base64,{Convert.ToBase64String(logo)}";
        }
        catch (MySqlException error) when (error.Number is 1054 or 1146) { return null; }
    }

    internal async Task<object?> ReadWorkspaceSettingsAsync(CompanyScope scope, CancellationToken ct)
    {
        try
        {
            await using var db = await registry.OpenOperationalAsync(scope.Company, ct);
            if (db is null) return null;
            await using var command = new MySqlCommand("""
                SELECT p.CompanyName,p.CurrencySymbol,l.CurrentPeriod,l.NumberPeriodsThis,l.date_start,l.date_end
                FROM tblparameters p CROSS JOIN tblledgerparameters l ORDER BY p.ID LIMIT 1
                """, db);
            await using var row = await command.ExecuteReaderAsync(ct);
            if (!await row.ReadAsync(ct)) return null;
            object? Read(int index) => row.IsDBNull(index) ? null : row.GetValue(index);
            return new
            {
                companyName = Read(0),
                currencySymbol = Read(1),
                currentPeriod = Read(2),
                periodCount = Read(3),
                financialStart = Read(4),
                financialEnd = Read(5)
            };
        }
        catch (MySqlException error) when (error.Number is 1054 or 1146) { return null; }
    }

    private string CreateToken(string id, CompanyScope scope, DateTime expires)
    {
        var claims = new Claim[]
        {
            new(JwtRegisteredClaimNames.Jti,id), new(PurposeClaim,Purpose),
            new(JwtRegisteredClaimNames.Sub, scope.ErpUser.ToString(CultureInfo.InvariantCulture)),
            new(JwtRegisteredClaimNames.UniqueName, scope.Username),
            new(LocalClaim,scope.ErpUser.ToString(CultureInfo.InvariantCulture)),
            new(CentralUserClaim,scope.CentralUser.ToString(CultureInfo.InvariantCulture)),
            new(CompanyClaim,scope.Company.Id.ToString(CultureInfo.InvariantCulture)),
            new(ParentClaim,scope.ParentSession.ToString(CultureInfo.InvariantCulture))
        };
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(config["Jwt:Key"]!));
        return new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(config["Jwt:Issuer"],
            Audience(config["Jwt:Audience"]!), claims, expires: expires,
            signingCredentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha256)));
    }

    private static bool Unsigned(ClaimsPrincipal principal, string claim, out ulong value) =>
        ulong.TryParse(principal.FindFirstValue(claim), NumberStyles.None, CultureInfo.InvariantCulture, out value) && value > 0;
}
