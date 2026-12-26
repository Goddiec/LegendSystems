using MySqlConnector;

namespace LegendSystems.API.Services
{
    /// <summary>
    /// Employee-specific weekly schedule and monthly annual-leave accrual.
    /// DayOfWeek uses ISO numbering: Monday=1 ... Sunday=7.
    /// </summary>
    public static class EmployeeLeaveAccrualService
    {
        public static async Task<HashSet<int>> GetWorkingDaysAsync(
            MySqlConnection cn, MySqlTransaction? tx, long employeeId, CancellationToken ct)
        {
            var days = new HashSet<int>();
            const string selectSql = @"SELECT DayOfWeek FROM tblbo_hr_employee_workdays
WHERE EmployeeId=@employee AND IsWorkingDay=1 ORDER BY DayOfWeek;";
            await using (var cmd = new MySqlCommand(selectSql, cn, tx))
            {
                cmd.Parameters.AddWithValue("@employee", employeeId);
                await using var rd = await cmd.ExecuteReaderAsync(ct);
                while (await rd.ReadAsync(ct)) days.Add(Convert.ToInt32(rd["DayOfWeek"]));
            }

            // A new employee without an HR-configured schedule starts with the common
            // Monday-Friday pattern. HR can change the employee's rows at any time.
            if (days.Count == 0)
            {
                const string insertSql = @"INSERT IGNORE INTO tblbo_hr_employee_workdays
(EmployeeId,DayOfWeek,IsWorkingDay) VALUES
(@employee,1,1),(@employee,2,1),(@employee,3,1),(@employee,4,1),(@employee,5,1);";
                await using var insert = new MySqlCommand(insertSql, cn, tx);
                insert.Parameters.AddWithValue("@employee", employeeId);
                await insert.ExecuteNonQueryAsync(ct);
                days.UnionWith(new[] { 1, 2, 3, 4, 5 });
            }
            return days;
        }

        public static int CountWorkingDays(DateTime start, DateTime end, ISet<int> isoWorkingDays)
        {
            if (end.Date < start.Date || isoWorkingDays.Count == 0) return 0;
            var count = 0;
            for (var day = start.Date; day <= end.Date; day = day.AddDays(1))
            {
                var isoDay = ((int)day.DayOfWeek + 6) % 7 + 1;
                if (isoWorkingDays.Contains(isoDay)) count++;
            }
            return count;
        }

        public static async Task<DateTime?> GetEmploymentStartDateAsync(
            MySqlConnection cn, MySqlTransaction? tx, long employeeId, CancellationToken ct)
        {
            const string sql = @"SELECT start_date FROM tblbo_hr_employments
WHERE employee_id=@employee AND is_primary=1 LIMIT 1;";
            await using var cmd = new MySqlCommand(sql, cn, tx);
            cmd.Parameters.AddWithValue("@employee", employeeId);
            var value = await cmd.ExecuteScalarAsync(ct);
            return value == null || value == DBNull.Value ? null : Convert.ToDateTime(value).Date;
        }

        public static async Task<object> GetAnnualBalanceAsync(
            MySqlConnection cn, MySqlTransaction tx, long employeeId, long annualLeaveTypeId,
            DateTime employmentStart, HashSet<int> workingDays, DateTime asAt, CancellationToken ct)
        {
            if (employmentStart.Date > asAt.Date)
                return new
                {
                    earned = 0m,
                    used = 0m,
                    pending = 0m,
                    carriedForward = 0m,
                    adjustment = 0m,
                    available = 0m,
                    annualEntitlement = workingDays.Count * 3m,
                    monthlyAccrual = workingDays.Count * 3m / 12m,
                    completedMonths = 0,
                    employmentStartDate = employmentStart.ToString("yyyy-MM-dd")
                };

            var annualEntitlement = workingDays.Count * 3m;
            var monthlyAccrual = annualEntitlement / 12m;
            var completedMonths = 0;

            // Accrue only when a complete employment month has elapsed.
            while (employmentStart.AddMonths(completedMonths + 1) <= asAt.Date)
                completedMonths++;

            for (var month = 1; month <= completedMonths; month++)
            {
                var cycleStart = employmentStart.AddMonths(month - 1);
                var accrualDate = employmentStart.AddMonths(month);
                const string insertAccrual = @"INSERT IGNORE INTO tblbo_hr_leaveaccrualledger
(EmployeeId,LeaveTypeId,AccrualDate,LeaveCycleStart,LeaveCycleEnd,AccruedDays)
VALUES (@employee,@type,@date,@cycleStart,@cycleEnd,@days);";
                await using var accrual = new MySqlCommand(insertAccrual, cn, tx);
                accrual.Parameters.AddWithValue("@employee", employeeId);
                accrual.Parameters.AddWithValue("@type", annualLeaveTypeId);
                accrual.Parameters.AddWithValue("@date", accrualDate.Date);
                accrual.Parameters.AddWithValue("@cycleStart", cycleStart.Date);
                accrual.Parameters.AddWithValue("@cycleEnd", accrualDate.Date);
                accrual.Parameters.AddWithValue("@days", monthlyAccrual);
                await accrual.ExecuteNonQueryAsync(ct);
            }

            decimal earned;
            await using (var sum = new MySqlCommand(@"SELECT COALESCE(SUM(AccruedDays),0)
FROM tblbo_hr_leaveaccrualledger WHERE EmployeeId=@employee AND LeaveTypeId=@type AND AccrualDate<=@asAt;", cn, tx))
            {
                sum.Parameters.AddWithValue("@employee", employeeId);
                sum.Parameters.AddWithValue("@type", annualLeaveTypeId);
                sum.Parameters.AddWithValue("@asAt", asAt.Date);
                earned = Convert.ToDecimal(await sum.ExecuteScalarAsync(ct));
            }

            // Preserve HR carry-forward and adjustment entries from the existing balance table.
            decimal carriedForward, adjustment;
            await using (var legacy = new MySqlCommand(@"SELECT
COALESCE(SUM(CarriedForwardDays),0), COALESCE(SUM(AdjustmentDays),0)
FROM tblbo_hr_leavebalances WHERE EmployeeId=@employee AND LeaveTypeId=@type;", cn, tx))
            {
                legacy.Parameters.AddWithValue("@employee", employeeId);
                legacy.Parameters.AddWithValue("@type", annualLeaveTypeId);
                await using var rd = await legacy.ExecuteReaderAsync(ct);
                await rd.ReadAsync(ct);
                carriedForward = Convert.ToDecimal(rd.GetValue(0));
                adjustment = Convert.ToDecimal(rd.GetValue(1));
            }

            // Recalculate historical requests against the employee's schedule.
            // This corrects older records that were originally saved as calendar days.
            var requests = new List<(long Id, DateTime Start, DateTime End, string Status, decimal StoredDays)>();
            await using (var cmd = new MySqlCommand(@"SELECT ID,StartDate,EndDate,Status,RequestedDays
FROM tblbo_hr_leaverequests WHERE EmployeeId=@employee AND LeaveTypeId=@type
AND Status IN ('Approved','Pending');", cn, tx))
            {
                cmd.Parameters.AddWithValue("@employee", employeeId);
                cmd.Parameters.AddWithValue("@type", annualLeaveTypeId);
                await using var rd = await cmd.ExecuteReaderAsync(ct);
                while (await rd.ReadAsync(ct))
                    requests.Add((Convert.ToInt64(rd["ID"]), Convert.ToDateTime(rd["StartDate"]),
                        Convert.ToDateTime(rd["EndDate"]), Convert.ToString(rd["Status"]) ?? "",
                        Convert.ToDecimal(rd["RequestedDays"])));
            }

            decimal used = 0m, pending = 0m;
            foreach (var request in requests)
            {
                var days = CountWorkingDays(request.Start, request.End, workingDays);
                if (Math.Abs(request.StoredDays - days) >= 0.005m)
                {
                    await using var fix = new MySqlCommand(
                        "UPDATE tblbo_hr_leaverequests SET RequestedDays=@days WHERE ID=@id;", cn, tx);
                    fix.Parameters.AddWithValue("@days", days);
                    fix.Parameters.AddWithValue("@id", request.Id);
                    await fix.ExecuteNonQueryAsync(ct);
                }

                if (request.Status == "Approved") used += days;
                else if (request.Status == "Pending") pending += days;
            }

            var available = earned + carriedForward + adjustment - used - pending;
            return new
            {
                earned = decimal.Round(earned, 2),
                used = decimal.Round(used, 2),
                pending = decimal.Round(pending, 2),
                carriedForward = decimal.Round(carriedForward, 2),
                adjustment = decimal.Round(adjustment, 2),
                available = decimal.Round(available, 2),
                annualEntitlement = decimal.Round(annualEntitlement, 2),
                monthlyAccrual = decimal.Round(monthlyAccrual, 4),
                completedMonths,
                employmentStartDate = employmentStart.ToString("yyyy-MM-dd")
            };
        }
    }
}
