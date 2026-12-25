namespace LegendSystems.API.Authentication;

internal sealed record CompanyLicence(ulong CompanyId, string Reference, string SubscriptionType,
    DateTime StartsAt, DateTime? ExpiresAt, int GraceDays, int MaxUsers, int MaxStores,
    bool Suspended, DateTime? LastPaymentAt, string Notes, ulong Revision, IReadOnlyList<string> Modules)
{
    public PackageAgreement? Package { get; init; }

    internal static readonly int[] ReminderDays = [14, 7, 3, 1, 0];

    internal string Status(DateTime now)
    {
        return Status(StartsAt, ExpiresAt, GraceDays, Suspended, now);
    }

    internal static string Status(DateTime startsAt, DateTime? expiresAt, int graceDays, bool suspended, DateTime now)
    {
        if (suspended) return "Suspended";
        if (startsAt > now) return "Pending activation";
        if (expiresAt is not { } expiry) return "Active";
        if (now >= expiry) return (now - expiry).TotalDays < graceDays ? "Grace period" : "Expired";
        return (expiry - now).TotalDays <= 14 ? "Expiring soon" : "Active";
    }

    internal bool CanEnter(DateTime now) => Status(now) is "Active" or "Expiring soon" or "Grace period" or "Expired";
    internal bool CanWrite(DateTime now) => Status(now) is "Active" or "Expiring soon" or "Grace period";

    internal DateTime RenewalStart(DateTime now, DateTimeOffset? startOverride)
    {
        if (ExpiresAt is null) throw new ArgumentException("Lifetime subscriptions do not expire.");
        if (ExpiresAt > now)
        {
            if (startOverride is not null) throw new ArgumentException("An active subscription renews from its existing expiry.");
            return ExpiresAt.Value;
        }
        return startOverride?.UtcDateTime ?? now;
    }

    internal static DateTime? CalculateExpiry(string type, DateTime start, int? trialDays, DateTimeOffset? customExpiry)
    {
        if (start.Year is < 2000 or > 9900) throw new ArgumentException("Start date is outside the supported range.");
        return type switch
        {
            "Trial" when trialDays is 7 or 14 or 30 => start.AddDays(trialDays.Value),
            "Monthly" => start.AddMonths(1),
            "Quarterly" => start.AddMonths(3),
            "Half-yearly" => start.AddMonths(6),
            "Annual" => start.AddYears(1),
            "Lifetime" => null,
            "Custom" when customExpiry is { } expiry && expiry.UtcDateTime > start && expiry.Year <= 9900 => expiry.UtcDateTime,
            _ => throw new ArgumentException("Choose a valid subscription period and expiry date.")
        };
    }
}

public sealed record LicenceSettingsInput(string SubscriptionType, DateTimeOffset? StartsAt,
    DateTimeOffset? ExpiresAt, int? TrialDays, int GraceDays, int MaxUsers, int MaxStores,
    string[]? Modules, string? Notes, ulong Revision, ulong? PackageId = null, ulong? PackageRevision = null);
public sealed record LicencePaymentInput(decimal Amount, string Currency, DateTimeOffset PaidAt,
    string Method, string Reference);
public sealed record LicenceRenewInput(Guid OperationId, ulong Revision, string SubscriptionType,
    int? TrialDays, DateTimeOffset? StartsAt, DateTimeOffset? ExpiresAt, LicencePaymentInput? Payment, ulong? PackagePricingRevision = null);
public sealed record LicenceStatusInput(bool Suspended, ulong Revision);
