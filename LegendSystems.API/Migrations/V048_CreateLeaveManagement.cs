using LegendSystems.API.Database;
using MySqlConnector;

namespace LegendSystems.API.Database.Migrations
{
    public sealed class V040_CreateLeaveManagement : IDatabaseMigration, IDatabaseMigrationChecksum
    {
        public string Version => "048";
        public string Description => "Create HR leave management and employee leave balances";
        public async Task UpAsync(MySqlConnection connection)
        {
            await DatabaseMigrationService.ExecuteSqlAsync(connection, @"
CREATE TABLE IF NOT EXISTS tblbo_hr_leavetypes (
 ID BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
 LeaveCode VARCHAR(30) NOT NULL,
 LeaveName VARCHAR(100) NOT NULL,
 IsPaid TINYINT(1) NOT NULL DEFAULT 1,
 RequiresDocument TINYINT(1) NOT NULL DEFAULT 0,
 IsActive TINYINT(1) NOT NULL DEFAULT 1,
 SortOrder INT NOT NULL DEFAULT 0,
 CreatedAt DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
 PRIMARY KEY(ID), UNIQUE KEY UX_HrLeaveType_Code(LeaveCode)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;");
            await DatabaseMigrationService.ExecuteSqlAsync(connection, @"
INSERT IGNORE INTO tblbo_hr_leavetypes (LeaveCode,LeaveName,IsPaid,RequiresDocument,SortOrder) VALUES
('ANNUAL','Annual leave',1,0,1),('SICK','Sick leave',1,0,2),('FAMILY','Family responsibility leave',1,0,3),
('UNPAID','Unpaid leave',0,0,4),('MATERNITY','Maternity leave',1,1,5),('PARENTAL','Paternity / parental leave',1,0,6),
('STUDY','Study leave',1,0,7),('OTHER','Other leave',0,0,8);");
            await DatabaseMigrationService.ExecuteSqlAsync(connection, @"
CREATE TABLE IF NOT EXISTS tblbo_hr_leavebalances (
 ID BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
 EmployeeId BIGINT UNSIGNED NOT NULL,
 LeaveTypeId BIGINT UNSIGNED NOT NULL,
 LeaveYear INT NOT NULL,
 EntitledDays DECIMAL(10,2) NOT NULL DEFAULT 0,
 CarriedForwardDays DECIMAL(10,2) NOT NULL DEFAULT 0,
 AdjustmentDays DECIMAL(10,2) NOT NULL DEFAULT 0,
 UsedDays DECIMAL(10,2) NOT NULL DEFAULT 0,
 UpdatedAt DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
 PRIMARY KEY(ID), UNIQUE KEY UX_HrLeaveBalance_EmployeeTypeYear(EmployeeId,LeaveTypeId,LeaveYear),
 KEY IX_HrLeaveBalance_Year(LeaveYear)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;");
            await DatabaseMigrationService.ExecuteSqlAsync(connection, @"
CREATE TABLE IF NOT EXISTS tblbo_hr_leaverequests (
 ID BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
 RequestNumber VARCHAR(40) NOT NULL,
 EmployeeId BIGINT UNSIGNED NOT NULL,
 EmployeeNumber VARCHAR(40) NOT NULL,
 RequestedByUserId BIGINT NOT NULL,
 RequestedByUserCode VARCHAR(100) NOT NULL,
 LeaveTypeId BIGINT UNSIGNED NOT NULL,
 StartDate DATE NOT NULL,
 EndDate DATE NOT NULL,
 ReturnToWorkDate DATE NULL,
 RequestedDays DECIMAL(10,2) NOT NULL,
 ContactNumber VARCHAR(50) NULL,
 HandoverTo VARCHAR(150) NULL,
 Reason TEXT NOT NULL,
 Status ENUM('Pending','More information','Approved','Rejected','Cancelled') NOT NULL DEFAULT 'Pending',
 ApprovalRequestId BIGINT NULL,
 HrComment TEXT NULL,
 ReviewedBy VARCHAR(100) NULL,
 ReviewedAt DATETIME NULL,
 SubmittedAt DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
 UpdatedAt DATETIME NULL ON UPDATE CURRENT_TIMESTAMP,
 PRIMARY KEY(ID), UNIQUE KEY UX_HrLeaveRequest_Number(RequestNumber),
 KEY IX_HrLeaveRequest_Employee(EmployeeId,SubmittedAt), KEY IX_HrLeaveRequest_Status(Status,SubmittedAt),
 KEY IX_HrLeaveRequest_Approval(ApprovalRequestId)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;");
        }
        public string ChecksumContent => @"VERSION: 048
DESCRIPTION: Create HR leave management and employee leave balances
TABLES: tblbo_hr_leavetypes, tblbo_hr_leavebalances, tblbo_hr_leaverequests
PURPOSE: Employee leave applications, approval tracking and leave balance ledger";
    }
}
