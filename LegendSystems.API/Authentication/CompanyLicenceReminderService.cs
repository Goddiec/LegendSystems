using System.Net.Mail;
using MySqlConnector;

namespace LegendSystems.API.Authentication;

internal sealed class CompanyLicenceReminderService(
    IServiceScopeFactory scopeFactory, IConfiguration configuration,
    ILogger<CompanyLicenceReminderService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (!CompanyLicensingPolicy.Enabled(configuration) ||
            !configuration.GetValue<bool>("CompanyLicensing:RemindersEnabled")) return;
        var settings = configuration.GetSection("CentralRegistration");
        if (!settings.GetValue<bool>("LiveDeliveryApproved")) return;
        var smtp = settings.GetSection("Smtp");
        var transport = CentralSmtpSettings.Create(smtp["Host"], smtp["Port"], smtp["From"], smtp["DisplayName"],
            smtp["Username"], smtp["Password"], smtp["TimeoutSeconds"], smtp["Tls"]);
        if (transport is null)
        {
            logger.LogWarning("Subscription reminders are enabled but central SMTP settings are incomplete.");
            return;
        }

        var configuredDays = configuration.GetSection("CompanyLicensing:ReminderDays").Get<int[]>() ?? CompanyLicence.ReminderDays;
        var intervals = configuredDays.Where(day => CompanyLicence.ReminderDays.Contains(day)).Distinct().ToHashSet();
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        do
        {
            try { await SendDueAsync(transport, intervals, ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception error)
            {
                logger.LogWarning("Subscription reminder check failed: {ErrorType}.", error.GetType().Name);
            }
        } while (await timer.WaitForNextTickAsync(ct));
    }

    private async Task SendDueAsync(CentralSmtpSettings transport, HashSet<int> intervals, CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var licensing = scope.ServiceProvider.GetRequiredService<CompanyLicensingStore>();
        await using var db = licensing.CreateConnection();
        await db.OpenAsync(ct);
        var now = licensing.Now;
        var preferences = await SubscriptionPackages.PreferencesAsync(db, ct);
        var enabledIntervals = preferences.EmailDays?.ToHashSet() ?? intervals;
        if (enabledIntervals.Count == 0) return;
        var reminders = new List<(ulong Id, string Company, string Address, DateTime Expiry, int Days)>();
        await using (var query = CompanyLicensingStore.Command(db, null, """
            SELECT c.id,c.company_name,c.contact_email,l.expires_at
            FROM tblcompanylicences l JOIN tblcompanies c ON c.id=l.company_id
            WHERE c.status='Active' AND NOT l.suspended AND l.starts_at<=@now AND l.expires_at>=@date AND l.expires_at<=@until
              AND c.contact_email IS NOT NULL
            """, ("now", now), ("date", now.Date), ("until", now.AddDays(14))))
        await using (var row = await query.ExecuteReaderAsync(ct))
            while (await row.ReadAsync(ct))
            {
                var expiry = DateTime.SpecifyKind(row.GetDateTime(3), DateTimeKind.Utc);
                var days = (expiry.Date - now.Date).Days;
                if (enabledIntervals.Contains(days) && MailAddress.TryCreate(row.GetString(2), out var address))
                    reminders.Add((row.GetUInt64(0), row.GetString(1), address.Address, expiry, days));
            }

        foreach (var reminder in reminders)
        {
            await using var claim = CompanyLicensingStore.Command(db, null, """
                INSERT INTO tblcompanylicencereminders(company_id,expires_at,days_before)
                SELECT company_id,expires_at,@days FROM tblcompanylicences
                WHERE company_id=@id AND expires_at=@expiry AND NOT suspended
                """, ("id", reminder.Id), ("expiry", reminder.Expiry), ("days", reminder.Days));
            try { if (await claim.ExecuteNonQueryAsync(ct) != 1) continue; }
            catch (MySqlException error) when (error.Number == 1062) { continue; }

            try
            {
                await transport.SendAsync(reminder.Address, $"{ProductBrand.Erp} subscription expiry",
                    $"The {ProductBrand.Erp} subscription for {reminder.Company} {(reminder.Expiry <= now ? "expired" : "expires")} at {reminder.Expiry:yyyy-MM-dd HH:mm} UTC. Contact your platform administrator to renew.", ct);
                await using var delivered = CompanyLicensingStore.Command(db, null, """
                    UPDATE tblcompanylicencereminders SET delivered_at=UTC_TIMESTAMP(6)
                    WHERE company_id=@id AND expires_at=@expiry AND days_before=@days
                    """, ("id", reminder.Id), ("expiry", reminder.Expiry), ("days", reminder.Days));
                await delivered.ExecuteNonQueryAsync(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception error)
            {
                logger.LogWarning("Subscription reminder for {CompanyId} ({Days} days) failed: {ErrorType}.",
                    reminder.Id, reminder.Days, error.GetType().Name);
            }
        }
    }
}
