using System.Text.Json;
using MySqlConnector;

namespace LegendSystems.API.Authentication;

internal sealed class CompanyLicensingStore(CentralAuthStore store, TimeProvider clock)
{
    internal static readonly string[] Modules =
        ["inventory", "customers", "suppliers", "accounting", "pos", "stores", "manufacturing",
         "procurement", "treasury", "reporting", "ai", "whatsapp"];

    internal DateTime Now => clock.GetUtcNow().UtcDateTime;

    private const string Fields = """
        company_id,registration_reference,subscription_type,starts_at,expires_at,grace_days,
        max_users,max_stores,suspended,last_payment_at,notes,revision
        """;

    internal static async Task<CompanyLicence?> ReadAsync(MySqlConnection db, MySqlTransaction? tx,
        ulong companyId, CancellationToken ct)
    {
        CompanyLicence? licence;
        await using (var query = Command(db, tx, $"SELECT {Fields} FROM tblcompanylicences WHERE company_id=@id", ("id", companyId)))
        await using (var row = await query.ExecuteReaderAsync(ct))
            licence = await row.ReadAsync(ct) ? Read(row) : null;
        if (licence is null) return null;
        PackageAgreement? package = null;
        await using (var assignment = Command(db, tx, """
            SELECT p.id,p.name,a.monthly,a.annual,a.currency,a.effective_at,p.max_users,p.max_stores
            FROM tblcompanylicencepackages a JOIN tblsubscriptionpackages p ON p.id=a.package_id
            WHERE a.company_id=@id
            """, ("id", companyId)))
        await using (var row = await assignment.ExecuteReaderAsync(ct))
            if (await row.ReadAsync(ct))
            {
                package = new(row.GetUInt64(0), row.GetString(1), row.GetDecimal(2), row.GetDecimal(3), row.GetString(4), Utc(row.GetDateTime(5)));
                licence = licence with { Package = package, MaxUsers = row.GetInt32(6), MaxStores = row.GetInt32(7) };
            }
        var modules = new List<string>();
        await using var moduleQuery = Command(db, tx,
            package is null
                ? "SELECT a.module_code FROM tblcompanylicensedmodules a JOIN tblmodules m ON m.module_code=a.module_code AND m.is_active WHERE a.company_id=@id AND a.enabled ORDER BY a.module_code"
                : "SELECT a.module_code FROM tblsubscriptionpackagemodules a JOIN tblmodules m ON m.module_code=a.module_code AND m.is_active WHERE a.package_id=@id AND a.enabled ORDER BY a.module_code",
            ("id", package?.Id ?? companyId));
        await using var moduleRows = await moduleQuery.ExecuteReaderAsync(ct);
        while (await moduleRows.ReadAsync(ct)) modules.Add(moduleRows.GetString(0));
        return licence with { Modules = modules };
    }

    internal async Task<CompanyLicence?> GetAsync(ulong companyId, CancellationToken ct)
    {
        await using var db = store.CreateConnection();
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        var result = await ReadAsync(db, tx, companyId, ct);
        await tx.CommitAsync(ct);
        return result;
    }

    internal MySqlConnection CreateConnection() => store.CreateConnection();

    internal async Task<CompanyLicence?> FindByEndpointAsync(string host, uint port, string schema, CancellationToken ct)
    {
        await using var db = store.CreateConnection();
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        await using var query = Command(db, tx, """
            SELECT id FROM tblcompanies WHERE status='Active' AND database_server=@host AND database_port=@port
                AND BINARY database_name=@schema LIMIT 2
            """, ("host", host), ("port", port), ("schema", schema));
        ulong id;
        await using (var reader = await query.ExecuteReaderAsync(ct))
        {
            if (!await reader.ReadAsync(ct)) return null;
            id = reader.GetUInt64(0);
            if (await reader.ReadAsync(ct)) return null;
        }
        var licence = await ReadAsync(db, tx, id, ct);
        await tx.CommitAsync(ct);
        return licence;
    }

    internal async Task<bool> HasActiveAssignmentAsync(ulong companyId, string username, CancellationToken ct)
    {
        await using var db = store.CreateConnection();
        await db.OpenAsync(ct);
        await using var query = Command(db, null, """
            SELECT 1 FROM tblusercompanies a JOIN tblusers u ON u.id=a.user_id
            WHERE a.company_id=@id AND a.is_active AND BINARY a.local_username=@username
              AND u.account_status='Active' AND u.email_verified AND u.approved_at<=UTC_TIMESTAMP(6)
              AND (u.locked_until IS NULL OR u.locked_until<=UTC_TIMESTAMP(6)) LIMIT 1
            """, ("id", companyId), ("username", username));
        return await query.ExecuteScalarAsync(ct) is not null;
    }

    internal async Task<object> ListAsync(string? search, string? status, int page, CancellationToken ct)
    {
        await using var db = store.CreateConnection();
        await db.OpenAsync(ct);
        var now = Now;
        var rows = new List<(ulong Id, string Company, string Status, DateTime? Expiry, string? Reference, long Users, int? MaxUsers, string? Code)>();
        await using var query = Command(db, null, """
            SELECT c.id,c.company_name,l.registration_reference,l.starts_at,l.expires_at,l.grace_days,l.suspended,COALESCE(p.max_users,l.max_users),
                   COALESCE(a.active_users,0),c.company_code
            FROM tblcompanies c LEFT JOIN tblcompanylicences l ON l.company_id=c.id
            LEFT JOIN tblcompanylicencepackages pa ON pa.company_id=c.id
            LEFT JOIN tblsubscriptionpackages p ON p.id=pa.package_id
            LEFT JOIN (SELECT company_id,COUNT(*) active_users FROM tblusercompanies WHERE is_active GROUP BY company_id) a ON a.company_id=c.id
            ORDER BY c.company_name,c.id
            """);
        await using var reader = await query.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var id = reader.GetUInt64(0);
            var expiry = reader.IsDBNull(4) ? (DateTime?)null : Utc(reader.GetDateTime(4));
            var reference = reader.IsDBNull(2) ? null : ReadReference(reader.GetValue(2));
            int? limit = reader.IsDBNull(7) ? null : checked((int)reader.GetUInt32(7));
            var state = reference is null ? "Unlicensed" : CompanyLicence.Status(
                Utc(reader.GetDateTime(3)), expiry, reader.GetUInt16(5), reader.GetBoolean(6), now);
            rows.Add((id, reader.GetString(1), state, expiry, reference, reader.GetInt64(8), limit, reader.IsDBNull(9) ? null : reader.GetString(9)));
        }

        await reader.DisposeAsync();
        var catalogue = await ModuleRegistry.ListAsync(db, null, ct);
        var filtered = rows.Where(row => (status is null || row.Status == status) &&
            (search is null || row.Company.Contains(search, StringComparison.OrdinalIgnoreCase) ||
             row.Reference?.Contains(search, StringComparison.OrdinalIgnoreCase) == true ||
             row.Code?.Contains(search, StringComparison.OrdinalIgnoreCase) == true)).ToArray();
        return new
        {
            totalCompanies = rows.Count,
            counts = rows.GroupBy(row => row.Status).ToDictionary(group => group.Key, group => group.Count()),
            page,
            hasMore = filtered.Length > page * 40,
            companies = filtered.Skip((page - 1) * 40).Take(40).Select(row => new
            {
                id = row.Id,
                company = row.Company,
                status = row.Status,
                expiresAt = row.Expiry,
                reference = row.Reference,
                activeUsers = row.Users,
                maxUsers = row.MaxUsers
            }),
            modules = catalogue.Where(m => m.Active).Select(m => m.Code)
        };
    }

    internal async Task<object> HistoryAsync(ulong id, int page, CancellationToken ct)
    {
        await using var db = store.CreateConnection();
        await db.OpenAsync(ct);
        var renewals = new List<object>();
        await using (var query = HistoryCommand(db, """
            SELECT r.id,r.subscription_type,r.period_start,r.previous_expiry,r.new_expiry,r.actor_id,r.created_at,
                   p.amount,p.currency,p.paid_at,p.payment_method,p.payment_reference
            FROM tblcompanylicencerenewals r LEFT JOIN tblcompanylicencepayments p ON p.renewal_id=r.id
            WHERE r.company_id=@id ORDER BY r.id DESC LIMIT 41 OFFSET @offset
            """, id, page))
        await using (var row = await query.ExecuteReaderAsync(ct))
            while (await row.ReadAsync(ct))
                renewals.Add(new
                {
                    id = row.GetUInt64(0),
                    subscriptionType = row.GetString(1),
                    startsAt = Date(row, 2),
                    previousExpiry = Date(row, 3),
                    expiresAt = Date(row, 4),
                    actorId = row.GetUInt64(5),
                    createdAt = Date(row, 6),
                    payment = row.IsDBNull(7) ? null : new
                    {
                        amount = row.GetDecimal(7),
                        currency = row.GetString(8),
                        paidAt = Date(row, 9),
                        method = row.GetString(10),
                        reference = row.GetString(11)
                    }
                });
        var audit = new List<object>();
        await using (var query = HistoryCommand(db, """
            SELECT actor_id,action,snapshot,created_at FROM tblcompanylicenceaudit WHERE company_id=@id
            ORDER BY id DESC LIMIT 41 OFFSET @offset
            """, id, page))
        await using (var row = await query.ExecuteReaderAsync(ct))
            while (await row.ReadAsync(ct))
                audit.Add(new
                {
                    actorId = row.GetUInt64(0),
                    action = row.GetString(1),
                    snapshot = JsonSerializer.Deserialize<JsonElement>(row.GetString(2)),
                    createdAt = Date(row, 3)
                });
        return new { renewals = renewals.Take(40), audit = audit.Take(40), hasMore = audit.Count > 40 || renewals.Count > 40 };
    }

    internal Task<string> SaveAsync(ulong id, ulong actor, LicenceSettingsInput input, CancellationToken ct) =>
        ChangeAsync(id, ct, async (db, tx, current) =>
        {
            if ((current?.Revision ?? 0) != input.Revision) return "Conflict";
            SubscriptionPackage? selected = null;
            if (input.PackageId is { } packageId)
            {
                if (!await SubscriptionPackages.LockAsync(db, tx, packageId, ct))
                    throw new ArgumentException("Select an available subscription package.");
                selected = (await SubscriptionPackages.ListAsync(db, tx, ct)).Single(package => package.Id == packageId);
                if (input.PackageRevision is { } reviewed && selected.Settings.Revision != reviewed) return "Conflict";
                if (!selected.Settings.Active && current?.Package?.Id != packageId)
                    throw new ArgumentException("This package is no longer available for new assignments.");
                input = input with
                {
                    Modules = selected.Settings.Modules,
                    MaxUsers = selected.Settings.MaxUsers,
                    MaxStores = selected.Settings.MaxStores,
                    GraceDays = current?.Package?.Id == packageId
                        ? current.GraceDays : selected.Settings.GraceDays,
                    TrialDays = input.TrialDays ?? selected.Settings.TrialDays
                };
            }
            else if (current is not null)
                input = input with
                {
                    Modules = current.Modules.ToArray(),
                    MaxUsers = current.MaxUsers,
                    MaxStores = current.MaxStores,
                    GraceDays = current.GraceDays
                };
            var registered = (await ModuleRegistry.ListAsync(db, tx, ct)).Select(m => m.Code).ToArray();
            if (input.GraceDays is < 0 or > 365 || input.MaxUsers is < 1 or > 100000 ||
                input.MaxStores is < 1 or > 100000 || input.Notes?.Length > 2000 ||
                input.Modules is null || input.Modules.Length > registered.Length ||
                input.Modules.Except(registered, StringComparer.Ordinal).Any())
                throw new ArgumentException("Check the grace period, user/store limits, modules and notes.");
            var start = input.StartsAt?.UtcDateTime ?? current?.StartsAt ?? Now;
            // Subscription dates change through the renewal workflow once a licence exists.
            var expiry = current is null
                ? CompanyLicence.CalculateExpiry(input.SubscriptionType, start, input.TrialDays, input.ExpiresAt)
                : current.ExpiresAt;
            var type = current?.SubscriptionType ?? input.SubscriptionType;
            var next = new CompanyLicence(id, current?.Reference ?? Guid.NewGuid().ToString(), type,
                current?.StartsAt ?? start, expiry, input.GraceDays, input.MaxUsers, input.MaxStores,
                current?.Suspended ?? false, current?.LastPaymentAt, input.Notes?.Trim() ?? "",
                (current?.Revision ?? 0) + 1, input.Modules.Distinct(StringComparer.Ordinal).ToArray());
            await WriteLicence(db, tx, next, actor, ct);
            if (selected is not null && selected.Id != current?.Package?.Id)
            {
                await using var assign = Command(db, tx, """
                    INSERT INTO tblcompanylicencepackages(company_id,package_id,monthly,annual,currency,effective_at)
                    VALUES(@company,@package,@monthly,@annual,@currency,UTC_TIMESTAMP(6))
                    ON DUPLICATE KEY UPDATE package_id=@package,monthly=@monthly,annual=@annual,currency=@currency,effective_at=UTC_TIMESTAMP(6)
                    """, ("company", id), ("package", selected.Id), ("monthly", selected.Settings.Monthly),
                    ("annual", selected.Settings.Annual), ("currency", selected.Settings.Currency));
                await assign.ExecuteNonQueryAsync(ct);
                next = next with
                {
                    Package = new(selected.Id, selected.Settings.Name, selected.Settings.Monthly,
                    selected.Settings.Annual, selected.Settings.Currency, Now)
                };
                await Audit(db, tx, next, actor, current is null ? "Registered" : "PackageChanged", ct);
                return "Saved";
            }
            if (current is not null)
            {
                await Audit(db, tx, next with { Package = current.Package }, actor, "Edited", ct);
                return "Saved";
            }
            await using (var clear = Command(db, tx, """
                UPDATE tblcompanylicensedmodules SET enabled=FALSE WHERE company_id=@id
                """, ("id", id)))
                await clear.ExecuteNonQueryAsync(ct);
            foreach (var module in next.Modules)
            {
                await using var add = Command(db, tx,
                    """
                    INSERT INTO tblcompanylicensedmodules(company_id,module_code,enabled) VALUES(@id,@module,TRUE)
                    ON DUPLICATE KEY UPDATE enabled=TRUE
                    """,
                    ("id", id), ("module", module));
                await add.ExecuteNonQueryAsync(ct);
            }
            await Audit(db, tx, next, actor, current is null ? "Registered" : "Edited", ct);
            return "Saved";
        });

    internal Task<string> SuspendAsync(ulong id, ulong actor, LicenceStatusInput input, CancellationToken ct) =>
        ChangeAsync(id, ct, async (db, tx, current) =>
        {
            if (current is null) return "NotFound";
            if (current.Revision != input.Revision) return "Conflict";
            if (current.Suspended == input.Suspended) return "Saved";
            var next = current with { Suspended = input.Suspended, Revision = current.Revision + 1 };
            await WriteLicence(db, tx, next, actor, ct);
            await Audit(db, tx, next, actor, next.Suspended ? "Suspended" : "Reactivated", ct);
            return "Saved";
        });

    internal Task<string> RenewAsync(ulong id, ulong actor, LicenceRenewInput input, CancellationToken ct) =>
        ChangeAsync(id, ct, async (db, tx, current) =>
        {
            if (current is null) return "NotFound";
            if (input.OperationId == Guid.Empty) throw new ArgumentException("A renewal request identifier is required.");
            await using (var duplicate = Command(db, tx, """
                SELECT 1 FROM tblcompanylicencerenewals WHERE company_id=@id AND operation_id=@operation
                """, ("id", id), ("operation", input.OperationId.ToString())))
                if (await duplicate.ExecuteScalarAsync(ct) is not null) return "Saved";
            if (current.Revision != input.Revision) return "Conflict";
            var now = Now;
            var start = current.RenewalStart(now, input.StartsAt);
            var expiry = CompanyLicence.CalculateExpiry(input.SubscriptionType, start, input.TrialDays, input.ExpiresAt);
            if (expiry is { } end && end <= now) throw new ArgumentException("The renewal must end in the future.");
            var payment = input.Payment;
            if (payment is not null && (payment.Amount <= 0 || payment.Amount > 9999999999999.99m ||
                decimal.Round(payment.Amount, 2) != payment.Amount || payment.Currency is null ||
                !System.Text.RegularExpressions.Regex.IsMatch(payment.Currency, @"\A[A-Z]{3}\z") ||
                payment.PaidAt.UtcDateTime > now || payment.PaidAt.Year < 2000 ||
                string.IsNullOrWhiteSpace(payment.Method) || payment.Method.Length > 60 ||
                string.IsNullOrWhiteSpace(payment.Reference) || payment.Reference.Length > 120))
                throw new ArgumentException("Check payment amount, currency, date, method and reference.");
            var next = current with
            {
                SubscriptionType = input.SubscriptionType,
                StartsAt = current.ExpiresAt > now ? current.StartsAt : start,
                ExpiresAt = expiry,
                LastPaymentAt = payment is null || current.LastPaymentAt > payment.PaidAt.UtcDateTime
                    ? current.LastPaymentAt : payment.PaidAt.UtcDateTime,
                Revision = current.Revision + 1
            };
            await WriteLicence(db, tx, next, actor, ct);
            await using var renewal = Command(db, tx, """
                INSERT INTO tblcompanylicencerenewals(company_id,operation_id,subscription_type,period_start,previous_expiry,new_expiry,actor_id)
                VALUES(@id,@operation,@type,@start,@previous,@expiry,@actor)
                """, ("id", id), ("operation", input.OperationId.ToString()), ("type", input.SubscriptionType),
                ("start", start), ("previous", current.ExpiresAt), ("expiry", expiry), ("actor", actor));
            await renewal.ExecuteNonQueryAsync(ct);
            if (input.PackagePricingRevision is { } pricingRevision)
            {
                if (current.Package is not { } agreement || !await SubscriptionPackages.LockAsync(db, tx, agreement.Id, ct))
                    throw new ArgumentException("The company has no package to reprice.");
                var pricing = (await SubscriptionPackages.ListAsync(db, tx, ct)).Single(package => package.Id == agreement.Id).Settings;
                if (pricing.Revision != pricingRevision) return "Conflict";
                await using var update = Command(db, tx, """
                    UPDATE tblcompanylicencepackages SET monthly=@monthly,annual=@annual,currency=@currency WHERE company_id=@id
                    """, ("id", id), ("monthly", pricing.Monthly), ("annual", pricing.Annual), ("currency", pricing.Currency));
                await update.ExecuteNonQueryAsync(ct);
                next = next with { Package = agreement with { Monthly = pricing.Monthly, Annual = pricing.Annual, Currency = pricing.Currency } };
            }
            if (payment is not null)
            {
                await using var record = Command(db, tx, """
                    INSERT INTO tblcompanylicencepayments(renewal_id,amount,currency,paid_at,payment_method,payment_reference)
                    VALUES(@renewal,@amount,@currency,@date,@method,@reference)
                    """, ("renewal", renewal.LastInsertedId), ("amount", payment.Amount), ("currency", payment.Currency),
                    ("date", payment.PaidAt.UtcDateTime), ("method", payment.Method.Trim()), ("reference", payment.Reference.Trim()));
                await record.ExecuteNonQueryAsync(ct);
            }
            await Audit(db, tx, next, actor, "Renewed", ct);
            return "Saved";
        });

    internal static async Task<bool> LockCompanyAsync(MySqlConnection db, MySqlTransaction tx, ulong id, CancellationToken ct)
    {
        await using var command = Command(db, tx, "SELECT id FROM tblcompanies WHERE id=@id FOR UPDATE", ("id", id));
        return await command.ExecuteScalarAsync(ct) is not null;
    }

    private async Task<string> ChangeAsync(ulong id, CancellationToken ct,
        Func<MySqlConnection, MySqlTransaction, CompanyLicence?, Task<string>> change)
    {
        await using var db = store.CreateConnection();
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, ct);
        if (!await LockCompanyAsync(db, tx, id, ct)) return "NotFound";
        var result = await change(db, tx, await ReadAsync(db, tx, id, ct));
        if (result == "Saved") await tx.CommitAsync(ct);
        return result;
    }

    private static async Task WriteLicence(MySqlConnection db, MySqlTransaction tx, CompanyLicence licence, ulong actor, CancellationToken ct)
    {
        var sql = licence.Revision == 1 ? """
            INSERT INTO tblcompanylicences(company_id,registration_reference,subscription_type,starts_at,expires_at,
                grace_days,max_users,max_stores,suspended,last_payment_at,notes,revision,created_by,modified_by)
            VALUES(@id,@reference,@type,@start,@expiry,@grace,@users,@stores,@suspended,@payment,@notes,@revision,@actor,@actor)
            """ : """
            UPDATE tblcompanylicences SET subscription_type=@type,starts_at=@start,expires_at=@expiry,grace_days=@grace,
                max_users=@users,max_stores=@stores,suspended=@suspended,last_payment_at=@payment,notes=@notes,
                revision=@revision,modified_by=@actor,modified_at=UTC_TIMESTAMP(6) WHERE company_id=@id
            """;
        await using var command = Command(db, tx, sql, ("id", licence.CompanyId), ("reference", licence.Reference), ("type", licence.SubscriptionType),
            ("start", licence.StartsAt), ("expiry", licence.ExpiresAt), ("grace", licence.GraceDays),
            ("users", licence.MaxUsers), ("stores", licence.MaxStores), ("suspended", licence.Suspended),
            ("payment", licence.LastPaymentAt), ("notes", licence.Notes), ("revision", licence.Revision), ("actor", actor));
        await command.ExecuteNonQueryAsync(ct);
    }

    private static async Task Audit(MySqlConnection db, MySqlTransaction tx, CompanyLicence licence, ulong actor, string action, CancellationToken ct)
    {
        await using var command = Command(db, tx, """
            INSERT INTO tblcompanylicenceaudit(company_id,actor_id,action,snapshot) VALUES(@id,@actor,@action,@snapshot)
            """, ("id", licence.CompanyId), ("actor", actor), ("action", action), ("snapshot", JsonSerializer.Serialize(licence)));
        await command.ExecuteNonQueryAsync(ct);
    }

    private static MySqlCommand HistoryCommand(MySqlConnection db, string sql, ulong id, int page) =>
        Command(db, null, sql, ("id", id), ("offset", (page - 1) * 40));

    internal static MySqlCommand Command(MySqlConnection db, MySqlTransaction? tx, string sql,
        params (string Name, object? Value)[] parameters)
    {
        var command = new MySqlCommand(sql, db, tx);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue("@" + name, value ?? DBNull.Value);
        return command;
    }

    private static CompanyLicence Read(MySqlDataReader row) => new(row.GetUInt64(0), ReadReference(row.GetValue(1)),
        row.GetString(2), Utc(row.GetDateTime(3)), Date(row, 4), row.GetUInt16(5),
        checked((int)row.GetUInt32(6)), checked((int)row.GetUInt32(7)), row.GetBoolean(8), Date(row, 9), row.GetString(10), row.GetUInt64(11), []);
    // MySqlConnector can return CHAR(36) as either a Guid or a string, depending on GuidFormat.
    internal static string ReadReference(object value) => value switch
    {
        Guid reference => reference.ToString("D"),
        string reference => reference,
        _ => throw new InvalidCastException("Unexpected type for the licence registration reference.")
    };

    private static DateTime? Date(MySqlDataReader row, int index) => row.IsDBNull(index) ? null : Utc(row.GetDateTime(index));
    private static DateTime Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);
}
