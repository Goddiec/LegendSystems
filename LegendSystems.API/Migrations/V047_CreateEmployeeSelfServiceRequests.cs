using LegendSystems.API.Database;
using MySqlConnector;

namespace LegendSystems.API.Database.Migrations
{
    public sealed class V039_CreateEmployeeSelfServiceRequests :
        IDatabaseMigration,
        IDatabaseMigrationChecksum
    {
        public string Version => "047";
        public string Description => "Create employee self-service detail change requests";

        public async Task UpAsync(MySqlConnection connection)
        {
            await DatabaseMigrationService.ExecuteSqlAsync(connection, @"
CREATE TABLE IF NOT EXISTS tblbo_hr_employeechanges
(
    ID BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
    RequestNumber VARCHAR(40) NOT NULL,
    EmployeeId BIGINT UNSIGNED NOT NULL,
    EmployeeNumber VARCHAR(40) NOT NULL,
    RequestedByUserId BIGINT NOT NULL,
    RequestedByUserCode VARCHAR(100) NULL,
    RequestType VARCHAR(50) NOT NULL DEFAULT 'EMPLOYEE_DETAILS_UPDATE',
    RequestTitle VARCHAR(200) NOT NULL,
    SubmissionData JSON NOT NULL,
    Status ENUM('Pending','More information','Approved','Rejected','Withdrawn') NOT NULL DEFAULT 'Pending',
    HrComment TEXT NULL,
    ReviewedBy VARCHAR(100) NULL,
    ReviewedAt DATETIME NULL,
    SubmittedAt DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
    UpdatedAt DATETIME NULL ON UPDATE CURRENT_TIMESTAMP,
    PRIMARY KEY (ID),
    UNIQUE KEY UX_HrEmployeeChange_RequestNumber (RequestNumber),
    KEY IX_HrEmployeeChange_Employee (EmployeeId, SubmittedAt),
    KEY IX_HrEmployeeChange_User (RequestedByUserId, SubmittedAt),
    KEY IX_HrEmployeeChange_Status (Status, SubmittedAt)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;
");

            await DatabaseMigrationService.ExecuteSqlAsync(connection, @"
CREATE TABLE IF NOT EXISTS tblbo_hr_employeechangefiles
(
    ID BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
    EmployeeChangeId BIGINT UNSIGNED NOT NULL,
    OriginalFileName VARCHAR(255) NOT NULL,
    StoredFileName VARCHAR(255) NOT NULL,
    StoragePath VARCHAR(1000) NOT NULL,
    ContentType VARCHAR(150) NULL,
    FileSize BIGINT NOT NULL DEFAULT 0,
    UploadedAt DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
    PRIMARY KEY (ID),
    KEY IX_HrEmployeeChangeFiles_Request (EmployeeChangeId),
    CONSTRAINT FK_HrEmployeeChangeFiles_Request
        FOREIGN KEY (EmployeeChangeId)
        REFERENCES tblbo_hr_employeechanges(ID) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;
");
        }

        public string ChecksumContent => @"
VERSION: 047
DESCRIPTION: Create employee self-service detail change requests
TABLES: tblbo_hr_employeechanges, tblbo_hr_employeechangefiles
PURPOSE: Store employee-submitted changes pending HR review; do not overwrite official employee master data until approval
";
    }
}
