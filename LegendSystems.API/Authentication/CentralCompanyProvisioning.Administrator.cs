using System.Net.Mail;
using System.Text;
using System.Text.RegularExpressions;
using LegendSystems.API.Controllers;
using LegendSystems.API.Database;
using Microsoft.AspNetCore.DataProtection;
using MySqlConnector;

namespace LegendSystems.API.Authentication;

public sealed record InitialErpAdministrator(string? Username, string? Password, string? ConfirmPassword)
{
    public override string ToString() => nameof(InitialErpAdministrator);

    internal string Login => string.IsNullOrEmpty(Username) ? "admin" : Username;

    internal bool IsValid => Regex.IsMatch(Login, @"\A[A-Za-z0-9_.-]{1,100}\z") &&
        Password is { Length: >= 12 and <= 128 } && Password == Password.Trim() &&
        string.Equals(Password, ConfirmPassword, StringComparison.Ordinal);
}

internal sealed partial class CentralCompanyProvisioning
{
    private const string AdministratorGroup = "ADMINISTRATOR";
    private readonly IDataProtectionProvider? jobProtection;
    private readonly IConfiguration? installationConfiguration;

    private sealed record ProtectedProvisioningJob(CompanyProvisionRequest Request, string ProtectedPassword);

    private ITimeLimitedDataProtector JobPasswordProtector(Guid job) =>
        (jobProtection ?? throw new ProvisionFailure("AdministratorProtectionUnavailable"))
            .CreateProtector("IQora.CompanyProvisioning.InitialErpPassword.v1", job.ToString("D"))
            .ToTimeLimitedDataProtector();

    private string AdministratorPasswordKey()
    {
        var key = installationConfiguration?["Security:CryptoKey"];
        if (key is null || Encoding.UTF8.GetByteCount(key) is not (16 or 24 or 32))
            throw new ProvisionFailure("AdministratorProtectionUnavailable");
        return key;
    }

    private async Task<bool> InitializeAdministratorAsync(MySqlConnection db, MySqlTransaction tx, ulong company,
        string database, ulong centralUser, string username, string password, CancellationToken ct)
    {
        // The caller validates the registered endpoint against DefaultConnection before using qualified identifiers.
        if (!ValidName(database)) throw new ProvisionFailure("InvalidDatabaseName");
        var prefix = $"`{database}`.";
        await using var group = Command(db, tx, $"""
            SELECT code, name FROM {prefix}tblusergroups WHERE code=1 OR name=@name FOR UPDATE
            """, ("name", AdministratorGroup));
        bool groupExists;
        await using (var rows = await group.ExecuteReaderAsync(ct))
        {
            groupExists = await rows.ReadAsync(ct);
            if (groupExists && (rows.IsDBNull(0) || rows.GetInt32(0) != 1 || rows.IsDBNull(1) ||
                !string.Equals(rows.GetString(1), AdministratorGroup, StringComparison.OrdinalIgnoreCase) ||
                await rows.ReadAsync(ct)))
                throw new ProvisionFailure("AdministratorGroupConflict");
        }

        ulong? mappedId = null;
        await using (var mapping = Command(db, tx, """
            SELECT local_user_id, local_username, is_active FROM tblusercompanies
            WHERE company_id=@company AND user_id=@user FOR UPDATE
            """, ("company", company), ("user", centralUser)))
        await using (var rows = await mapping.ExecuteReaderAsync(ct))
            if (await rows.ReadAsync(ct))
            {
                if (rows.IsDBNull(1) || !string.Equals(rows.GetString(1), username, StringComparison.Ordinal) || !rows.GetBoolean(2))
                    throw new ProvisionFailure("AdministratorMappingConflict");
                mappedId = rows.GetUInt64(0);
            }

        ulong? localId = null;
        await using (var local = Command(db, tx, $"""
            SELECT idx,code,username,COALESCE(group_id,0),COALESCE(admin,0),COALESCE(blocked,1),
                   NOT COALESCE(TRIM(password)='',TRUE)
            FROM {prefix}tblusers WHERE username=@username OR code='001' FOR UPDATE
            """, ("username", username)))
        await using (var rows = await local.ExecuteReaderAsync(ct))
            if (await rows.ReadAsync(ct))
            {
                localId = rows.GetUInt64(0);
                // Existing users may be reused only if already linked to this exact central identity.
                if (mappedId != localId || rows.IsDBNull(1) || rows.GetString(1) != "001" ||
                    rows.IsDBNull(2) || rows.GetString(2) != username || rows.GetInt32(3) != 1 ||
                    rows.GetInt32(4) != 1 || rows.GetInt32(5) != 0 || !rows.GetBoolean(6) || await rows.ReadAsync(ct))
                    throw new ProvisionFailure("AdministratorUserConflict");
            }
        if (mappedId is not null && localId is null) throw new ProvisionFailure("AdministratorMappingConflict");

        if (!groupExists)
        {
            var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            await using (var metadata = Command(db, tx, """
                SELECT COLUMN_NAME FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_SCHEMA=@database AND TABLE_NAME='tblusergroups'
                """, ("database", database)))
            await using (var rows = await metadata.ExecuteReaderAsync(ct))
                while (await rows.ReadAsync(ct)) columns.Add(rows.GetString(0));
            if (!new[] { "ERPUserAccount", "ERPUserGroups", "ERPReports", "ERPPOS", "POSCashSales" }.All(columns.Contains))
                throw new ProvisionFailure("AdministratorSchemaUnsupported");

            var permissions = UserGroupController.SupportedPermissionColumns.Where(columns.Contains).ToArray();
            var names = string.Join(",", permissions.Select(column => $"`{column}`"));
            var values = string.Join(",", permissions.Select(column =>
                column is "ERPHideCostPrice" or "ERPCustomerEditOnly" or "ERPBTMode" ? "0" : "1"));
            await Execute(db, tx, $"INSERT INTO {prefix}tblusergroups(code,name,{names}) VALUES(1,@name,{values})",
                ct, ("name", AdministratorGroup));
        }

        if (localId is not null) return !groupExists;
        var encrypted = NewCompanyController.EncryptString(AdministratorPasswordKey(), password);
        await using var create = Command(db, tx, $"""
            INSERT INTO {prefix}tblusers(code,username,description,password,group_id,admin,explorer,blocked)
            VALUES('001',@username,'Administrator',@password,1,1,1,0)
            """, ("username", username), ("password", encrypted));
        await create.ExecuteNonQueryAsync(ct);
        if (create.LastInsertedId <= 0) throw new ProvisionFailure("AdministratorVerificationFailed");
        await Execute(db, tx, """
            INSERT INTO tblusercompanies(company_id,user_id,local_user_id,local_username,is_active)
            VALUES(@company,@user,@local,@username,TRUE)
            """, ct, ("company", company), ("user", centralUser), ("local", create.LastInsertedId), ("username", username));
        await using var verify = Command(db, tx, $"""
            SELECT COUNT(*) FROM {prefix}tblusers u
            JOIN {prefix}tblusergroups g ON g.code=u.group_id
            JOIN tblusercompanies a ON a.local_user_id=u.idx AND BINARY a.local_username=BINARY u.username
            WHERE u.idx=@local AND u.code='001' AND u.admin=1 AND u.blocked=0 AND u.password=@password
              AND g.name=@name AND a.company_id=@company AND a.user_id=@user AND a.is_active
            """, ("local", create.LastInsertedId), ("password", encrypted), ("name", AdministratorGroup),
            ("company", company), ("user", centralUser));
        if (Convert.ToInt32(await verify.ExecuteScalarAsync(ct)) != 1)
            throw new ProvisionFailure("AdministratorVerificationFailed");
        return true;
    }

    internal async Task<string> RepairAdministratorAsync(ulong actor, ulong company, InitialErpAdministrator input, CancellationToken ct)
    {
        if (!configuredAccount || !input.IsValid) return "InvalidAdministrator";
        await using var db = store.CreateConnection();
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await using var target = Command(db, tx, """
            SELECT c.database_server,c.database_port,c.database_name,j.administrator_user_id
            FROM tblcompanies c JOIN tblcompanyprovisioning j ON j.company_id=c.id AND j.status='Succeeded'
            JOIN tblusers u ON u.id=j.administrator_user_id AND u.email_verified AND u.account_status='Active'
            WHERE c.id=@company AND c.status='Suspended' AND c.credential_reference=@reference
            ORDER BY j.id DESC LIMIT 1 FOR UPDATE
            """, ("company", company), ("reference", CompanyRegistry.CredentialReference));
        string database;
        ulong administrator;
        await using (var row = await target.ExecuteReaderAsync(ct))
        {
            if (!await row.ReadAsync(ct) || !registry.AllowsConfiguredTarget(row.GetString(0), row.GetInt32(1), row.GetString(2)))
                return "AdministratorRepairUnavailable";
            database = row.GetString(2);
            administrator = row.GetUInt64(3);
        }
        try
        {
            var changed = await InitializeAdministratorAsync(db, tx, company, database, administrator, input.Login, input.Password!, ct);
            if (changed)
            {
                await using var currentStore = new MySqlCommand($"""
                    SELECT EXISTS(SELECT 1 FROM `{database}`.tblmultistore WHERE code='001')
                       AND EXISTS(SELECT 1 FROM `{database}`.tblstores WHERE store_code='001' AND is_active=1)
                    """, db, tx);
                if (Convert.ToInt32(await currentStore.ExecuteScalarAsync(ct)) == 1)
                    await CompanyDefaultDataSeeder.AssignAdministratorStoreAsync(db, tx, database, input.Login, ct);
                await Audit(db, tx, actor, "CompanyAdministratorRepaired", "Success",
                    FormattableString.Invariant($"c:{company}"), ct);
            }
            await tx.CommitAsync(ct);
            return changed ? "AdministratorRepaired" : "AdministratorUnchanged";
        }
        catch (ProvisionFailure e) { return e.Message; }
        catch (CompanyDefaultDataException) { return "DefaultDataVerificationFailed"; }
        catch (MySqlException e) when (e.Number == 1062) { return "AdministratorMappingConflict"; }
    }
}
