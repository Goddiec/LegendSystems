namespace LegendSystems.API.Authentication;

internal static class LicenceNotice
{
    internal static string? Warning(CompanyLicence? licence, DateTime now, int threshold)
    {
        if (licence is null) return "unlicensed";
        var state = licence.Status(now);
        if (state == "Suspended") return "suspended";
        if (state == "Pending activation") return "pending";
        if (state == "Grace period") return "grace";
        if (state == "Expired") return "expired";
        if (licence.ExpiresAt is not { } expiry) return null;
        var days = (expiry - now).TotalDays;
        if (days >= threshold) return null;
        return days < 1 ? "today" : days <= 3 ? "urgent" : days <= 7 ? "renewal" : "expiring";
    }

    internal static object View(CompanyLicence? licence, DateTime now, LicensingPreferences preferences, bool enforce, bool administrator)
    {
        var expiry = licence?.ExpiresAt;
        var state = licence?.Status(now) ?? "Unlicensed";
        var warning = Warning(licence, now, preferences.WarningDays);
        var graceEnd = expiry?.AddDays(licence!.GraceDays);
        var remaining = (state == "Grace period" ? graceEnd : expiry) - now;
        return new
        {
            state, warning, expiry, graceEnd, startsAt = licence?.StartsAt, reference = licence?.Reference,
            remainingHours = remaining is { } interval ? Math.Max(0, (int)Math.Ceiling(interval.TotalHours)) : (int?)null,
            package = licence?.Package?.Name, packageId = licence?.Package?.Id, modules = licence?.Modules ?? [],
            maxUsers = licence?.MaxUsers, maxStores = licence?.MaxStores, enforced = enforce,
            restricted = enforce && (state is "Unlicensed" or "Expired"),
            renewalContact = preferences.RenewalContact,
            billing = administrator ? new { monthly = licence?.Package?.Monthly, annual = licence?.Package?.Annual,
                currency = licence?.Package?.Currency, preferences.PaymentInstructions } : null,
            noticeKey = warning is null ? null : $"{licence?.CompanyId}:{warning}:{expiry:O}",
            revision = licence?.Revision
        };
    }
}
