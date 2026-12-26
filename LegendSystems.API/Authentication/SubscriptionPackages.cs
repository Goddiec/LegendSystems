using System.Text.Json;
using MySqlConnector;
using static LegendSystems.API.Authentication.CompanyLicensingStore;

namespace LegendSystems.API.Authentication;

public sealed record SubscriptionPackageInput(string Name, string? Description, decimal Monthly, decimal Annual,
    string Currency, int MaxUsers, int MaxStores, int TrialDays, int GraceDays, bool Active, string[] Modules, ulong Revision);

internal sealed record SubscriptionPackage(ulong Id, SubscriptionPackageInput Settings, long Assigned);
internal sealed record PackageAgreement(ulong Id, string Name, decimal Monthly, decimal Annual, string Currency, DateTime EffectiveAt);
public sealed record LicensingPreferences(int WarningDays = 14, string RenewalContact = "", string PaymentInstructions = "", int[]? EmailDays = null);

internal static class SubscriptionPackages
{
    internal static async Task<IReadOnlyList<SubscriptionPackage>> ListAsync(MySqlConnection db, MySqlTransaction? tx, CancellationToken ct)
    {
        var packages = new List<SubscriptionPackage>();
        await using var query = Command(db, tx, """
            SELECT p.id,p.name,p.description,p.monthly,p.annual,p.currency,p.max_users,p.max_stores,p.trial_days,
                   p.grace_days,p.active,p.revision,
                   (SELECT COUNT(*) FROM tblcompanylicencepackages a WHERE a.package_id=p.id),
                   (SELECT GROUP_CONCAT(m.module_code ORDER BY m.module_code) FROM tblsubscriptionpackagemodules m
                    WHERE m.package_id=p.id AND m.enabled)
            FROM tblsubscriptionpackages p ORDER BY p.name
            """);
        await using var row = await query.ExecuteReaderAsync(ct);
        while (await row.ReadAsync(ct))
            packages.Add(new(row.GetUInt64(0), new(row.GetString(1), row.GetString(2), row.GetDecimal(3),
                row.GetDecimal(4), row.GetString(5), row.GetInt32(6), row.GetInt32(7), row.GetInt32(8),
                row.GetInt32(9), row.GetBoolean(10), row.IsDBNull(13) ? [] : row.GetString(13).Split(','), row.GetUInt64(11)),
                row.GetInt64(12)));
        return packages;
    }

    internal static async Task<object> DetailsAsync(MySqlConnection db, ulong id, CancellationToken ct)
    {
        var companies = new List<object>();
        await using (var query = Command(db, null, """
            SELECT c.id,c.company_name FROM tblcompanylicencepackages a JOIN tblcompanies c ON c.id=a.company_id
            WHERE a.package_id=@id ORDER BY c.company_name,c.id
            """, ("id", id)))
        await using (var row = await query.ExecuteReaderAsync(ct))
            while (await row.ReadAsync(ct)) companies.Add(new { id = row.GetUInt64(0), company = row.GetString(1) });
        var history = new List<object>();
        await using (var query = Command(db, null, """
            SELECT actor_id,snapshot,created_at FROM tblsubscriptionpackageaudit WHERE package_id=@id ORDER BY id DESC LIMIT 100
            """, ("id", id)))
        await using (var row = await query.ExecuteReaderAsync(ct))
            while (await row.ReadAsync(ct)) history.Add(new
            {
                actorId = row.GetUInt64(0),
                snapshot = JsonSerializer.Deserialize<JsonElement>(row.GetString(1)),
                createdAt = DateTime.SpecifyKind(row.GetDateTime(2), DateTimeKind.Utc)
            });
        return new { companies, history };
    }

    internal static async Task<bool> LockAsync(MySqlConnection db, MySqlTransaction tx, ulong id, CancellationToken ct)
    {
        await using var query = Command(db, tx, "SELECT id FROM tblsubscriptionpackages WHERE id=@id FOR UPDATE", ("id", id));
        return await query.ExecuteScalarAsync(ct) is not null;
    }

    internal static async Task<ulong?> SaveAsync(MySqlConnection db, ulong id, ulong actor, SubscriptionPackageInput input, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(input.Name) || input.Name.Trim().Length > 100 || input.Description?.Length > 500 ||
            input.Monthly is < 0 or > 9999999999999.99m || input.Annual is < 0 or > 9999999999999.99m ||
            decimal.Round(input.Monthly, 2) != input.Monthly || decimal.Round(input.Annual, 2) != input.Annual ||
            input.Currency is null || !System.Text.RegularExpressions.Regex.IsMatch(input.Currency, @"\A[A-Z]{3}\z") ||
            input.MaxUsers is < 1 or > 100000 || input.MaxStores is < 1 or > 100000 ||
            input.TrialDays is not (7 or 14 or 30) || input.GraceDays is < 0 or > 365 ||
            input.Modules is null)
            throw new ArgumentException("Check package name, prices, currency, limits, periods and modules.");
        await using var tx = await db.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, ct);
        if (id != 0 && !await LockAsync(db, tx, id, ct)) return null;
        var previous = id == 0 ? null : (await ListAsync(db, tx, ct)).Single(p => p.Id == id);
        if ((previous?.Settings.Revision ?? 0) != input.Revision) return null;
        var catalogue = await ModuleRegistry.ListAsync(db, tx, ct);
        var allowed = catalogue.Where(m => m.Active || (previous?.Settings.Modules.Contains(m.Code) ?? false)).Select(m => m.Code).ToArray();
        if (input.Modules.Except(allowed, StringComparer.Ordinal).Any() || input.Modules.Length > allowed.Length)
            throw new ArgumentException("Select registered active modules only.");
        await using var save = Command(db, tx, id == 0 ? """
            INSERT INTO tblsubscriptionpackages(name,description,monthly,annual,currency,max_users,max_stores,trial_days,grace_days,active,revision)
            VALUES(@name,@description,@monthly,@annual,@currency,@users,@stores,@trial,@grace,@active,1)
            """ : """
            UPDATE tblsubscriptionpackages SET name=@name,description=@description,monthly=@monthly,annual=@annual,currency=@currency,
                max_users=@users,max_stores=@stores,trial_days=@trial,grace_days=@grace,active=@active,revision=revision+1 WHERE id=@id
            """, ("name", input.Name.Trim()), ("description", input.Description?.Trim() ?? ""), ("monthly", input.Monthly),
            ("annual", input.Annual), ("currency", input.Currency), ("users", input.MaxUsers), ("stores", input.MaxStores),
            ("trial", input.TrialDays), ("grace", input.GraceDays), ("active", input.Active), ("id", id));
        await save.ExecuteNonQueryAsync(ct);
        if (id == 0) id = checked((ulong)save.LastInsertedId);
        foreach (var module in catalogue.Select(m => m.Code).Union(previous?.Settings.Modules ?? [], StringComparer.Ordinal))
        {
            await using var allocation = Command(db, tx, """
                INSERT INTO tblsubscriptionpackagemodules(package_id,module_code,enabled) VALUES(@id,@module,@enabled)
                ON DUPLICATE KEY UPDATE enabled=@enabled
                """, ("id", id), ("module", module), ("enabled", input.Modules.Contains(module, StringComparer.Ordinal)));
            await allocation.ExecuteNonQueryAsync(ct);
        }
        await using var audit = Command(db, tx, """
            INSERT INTO tblsubscriptionpackageaudit(package_id,actor_id,snapshot) VALUES(@id,@actor,@snapshot)
            """, ("id", id), ("actor", actor), ("snapshot", JsonSerializer.Serialize(new { previous, next = input })));
        await audit.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
        return id;
    }

    internal static async Task<LicensingPreferences> PreferencesAsync(MySqlConnection db, CancellationToken ct)
    {
        await using var query = Command(db, null, "SELECT warning_days,renewal_contact,payment_instructions,email_days FROM tblcompanylicensingpreferences WHERE id=1");
        await using var row = await query.ExecuteReaderAsync(ct);
        return await row.ReadAsync(ct) ? new(row.GetInt32(0), row.GetString(1), row.GetString(2),
            row.IsDBNull(3) ? null : JsonSerializer.Deserialize<int[]>(row.GetString(3))) : new();
    }
}
