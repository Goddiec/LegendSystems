using MySqlConnector;

namespace LegendSystems.API.Database;

internal static class CompanyAccounting
{
    internal static async Task ConfigureAsync(MySqlConnection connection, MySqlTransaction transaction,
        DateTime startDate, int periodCount, int currentPeriod, bool includeLegacyAdjustmentPeriod, CancellationToken ct)
    {
        // Build the accounting calendar from the month selected in Setup Interview.
        // Period 1 starts on the selected date's month; each following period
        // starts on the first day of the next calendar month.
        var start = new DateTime(startDate.Year, startDate.Month, 1);
        var finish = start.AddMonths(periodCount).AddDays(-1);
        var lastYearStart = start.AddYears(-1);


        var ledgerAssignments = new List<string>
        {
            "date_start=@date_start",
            "date_end=@date_end",
            "StartYear=@startYear",
            "StartMonth=@startMonth",
            "NumberPeriodsThis=@numberPeriodsThis",
            "NumberPeriodsLast=@numberPeriodsLast",
            "CurrentPeriod=@currentPeriod"
        };

        await using (var ledgerCommand = new MySqlCommand())
        {
            ledgerCommand.Connection = connection;
            ledgerCommand.Transaction = transaction;
            ledgerCommand.Parameters.AddWithValue("@date_start", start);
            ledgerCommand.Parameters.AddWithValue("@date_end", finish);
            ledgerCommand.Parameters.AddWithValue("@startYear", start.Year);
            ledgerCommand.Parameters.AddWithValue("@startMonth", start.ToString("MMMM", System.Globalization.CultureInfo.InvariantCulture));
            ledgerCommand.Parameters.AddWithValue("@numberPeriodsThis", periodCount);
            ledgerCommand.Parameters.AddWithValue("@numberPeriodsLast", periodCount);
            ledgerCommand.Parameters.AddWithValue("@currentPeriod", currentPeriod);

            for (var period = 1; period <= 13; period++)
            {
                var suffix = period.ToString("00", System.Globalization.CultureInfo.InvariantCulture);
                // Period 13 is the additional month immediately after
                // Period 12. It is populated even when the company uses
                // 12 normal accounting periods.
                var isConfiguredPeriod = period <= periodCount || (includeLegacyAdjustmentPeriod && period == 13);

                DateTime? thisPeriodStart = isConfiguredPeriod
                    ? start.AddMonths(period - 1)
                    : null;
                DateTime? thisPeriodEnd = isConfiguredPeriod
                    ? start.AddMonths(period).AddDays(-1)
                    : null;
                DateTime? lastPeriodStart = isConfiguredPeriod
                    ? lastYearStart.AddMonths(period - 1)
                    : null;
                DateTime? lastPeriodEnd = isConfiguredPeriod
                    ? lastYearStart.AddMonths(period).AddDays(-1)
                    : null;

                string? thisDescription = isConfiguredPeriod
                    ? thisPeriodStart!.Value.ToString("MMMM yyyy", System.Globalization.CultureInfo.InvariantCulture)
                    : null;
                string? lastDescription = isConfiguredPeriod
                    ? lastPeriodStart!.Value.ToString("MMMM yyyy", System.Globalization.CultureInfo.InvariantCulture)
                    : null;

                ledgerAssignments.Add($"PeriodStart{suffix}This=@periodStart{suffix}This");
                ledgerAssignments.Add($"PeriodEnd{suffix}This=@periodEnd{suffix}This");
                ledgerAssignments.Add($"PeriodDesc{suffix}This=@periodDesc{suffix}This");
                ledgerAssignments.Add($"PeriodStart{suffix}Last=@periodStart{suffix}Last");
                ledgerAssignments.Add($"PeriodEnd{suffix}Last=@periodEnd{suffix}Last");
                ledgerAssignments.Add($"PeriodDesc{suffix}Last=@periodDesc{suffix}Last");

                ledgerCommand.Parameters.AddWithValue($"@periodStart{suffix}This", (object?)thisPeriodStart ?? DBNull.Value);
                ledgerCommand.Parameters.AddWithValue($"@periodEnd{suffix}This", (object?)thisPeriodEnd ?? DBNull.Value);
                ledgerCommand.Parameters.AddWithValue($"@periodDesc{suffix}This", (object?)thisDescription ?? DBNull.Value);
                ledgerCommand.Parameters.AddWithValue($"@periodStart{suffix}Last", (object?)lastPeriodStart ?? DBNull.Value);
                ledgerCommand.Parameters.AddWithValue($"@periodEnd{suffix}Last", (object?)lastPeriodEnd ?? DBNull.Value);
                ledgerCommand.Parameters.AddWithValue($"@periodDesc{suffix}Last", (object?)lastDescription ?? DBNull.Value);
            }

            ledgerCommand.CommandText =
                "UPDATE tblledgerparameters SET " +
                string.Join(", ", ledgerAssignments) + ";";
            if (await ledgerCommand.ExecuteNonQueryAsync(ct) == 0 && !includeLegacyAdjustmentPeriod)
                throw new InvalidOperationException("Accounting defaults are missing.");
        }

    }
}
