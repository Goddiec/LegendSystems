using LegendSystems.API.Database;
using MySqlConnector;

namespace LegendSystems.API.Database.Migrations
{
    public sealed class V043_EmployeeLeaveAccrualEngine : IDatabaseMigration, IDatabaseMigrationChecksum
    {
        public string Version => "051";
        public string Description => "Add employee work schedules and monthly annual leave accrual ledger";

        public async Task UpAsync(MySqlConnection connection)
        {
            await DatabaseMigrationService.ExecuteSqlAsync(connection, @"
CREATE TABLE IF NOT EXISTS tblbo_hr_employee_workdays (
    ID BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
    EmployeeId BIGINT UNSIGNED NOT NULL,
    DayOfWeek TINYINT UNSIGNED NOT NULL COMMENT 'ISO weekday: Monday=1 through Sunday=7',
    IsWorkingDay TINYINT(1) NOT NULL DEFAULT 1,
    UpdatedAt DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
    PRIMARY KEY (ID),
    UNIQUE KEY UX_HrEmployeeWorkday (EmployeeId,DayOfWeek),
    KEY IX_HrEmployeeWorkday_Employee (EmployeeId)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;");

            // Existing employees receive a Monday-Friday default. HR can tailor each employee's
            // schedule by changing the rows in tblbo_hr_employee_workdays.
            await DatabaseMigrationService.ExecuteSqlAsync(connection, @"
INSERT IGNORE INTO tblbo_hr_employee_workdays (EmployeeId,DayOfWeek,IsWorkingDay)
SELECT e.ID,d.DayNo,1
FROM tblbo_hr_employees e
CROSS JOIN (
    SELECT 1 AS DayNo UNION ALL SELECT 2 UNION ALL SELECT 3 UNION ALL SELECT 4 UNION ALL SELECT 5
) d;");

            await DatabaseMigrationService.ExecuteSqlAsync(connection, @"
CREATE TABLE IF NOT EXISTS tblbo_hr_leaveaccrualledger (
    ID BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
    EmployeeId BIGINT UNSIGNED NOT NULL,
    LeaveTypeId BIGINT UNSIGNED NOT NULL,
    AccrualDate DATE NOT NULL,
    LeaveCycleStart DATE NOT NULL,
    LeaveCycleEnd DATE NOT NULL,
    AccruedDays DECIMAL(10,4) NOT NULL,
    CreatedAt DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
    PRIMARY KEY (ID),
    UNIQUE KEY UX_HrLeaveAccrual_Month (EmployeeId,LeaveTypeId,AccrualDate),
    KEY IX_HrLeaveAccrual_EmployeeType (EmployeeId,LeaveTypeId,AccrualDate)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;");
        }

        public string ChecksumContent => @"VERSION: 051
DESCRIPTION: Employee-specific work schedules and monthly annual leave accrual
TABLES: tblbo_hr_employee_workdays, tblbo_hr_leaveaccrualledger
RULES: Monthly accrual after each completed employment month; annual leave carries forward";
    }
}
