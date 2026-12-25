using LegendSystems.API.Database;
using MySqlConnector;

namespace LegendSystems.API.Database.Migrations
{
    public sealed class V042_CreateBusinessTravelRequests : IDatabaseMigration, IDatabaseMigrationChecksum
    {
        public string Version => "050";
        public string Description => "Create employee business travel requests and approval linkage";
        public async Task UpAsync(MySqlConnection connection)
        {
            await DatabaseMigrationService.ExecuteSqlAsync(connection, @"
CREATE TABLE IF NOT EXISTS tblbo_hr_travelrequests
(
 ID BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
 RequestNumber VARCHAR(40) NOT NULL,
 EmployeeId BIGINT UNSIGNED NOT NULL,
 EmployeeNumber VARCHAR(40) NOT NULL,
 RequestedByUserId BIGINT NOT NULL,
 RequestedByUserCode VARCHAR(100) NOT NULL,
 Purpose VARCHAR(180) NOT NULL,
 Destination VARCHAR(255) NOT NULL,
 DepartureDate DATE NOT NULL,
 ReturnDate DATE NOT NULL,
 Transport VARCHAR(80) NOT NULL,
 AccommodationRequired TINYINT(1) NOT NULL DEFAULT 0,
 EstimatedCost DECIMAL(18,2) NULL,
 CostCentre VARCHAR(100) NULL,
 Details TEXT NOT NULL,
 Status ENUM('Pending','More information','Approved','Rejected','Cancelled') NOT NULL DEFAULT 'Pending',
 ApprovalRequestId BIGINT NULL,
 HrComment TEXT NULL,
 ReviewedBy VARCHAR(100) NULL,
 ReviewedAt DATETIME NULL,
 SubmittedAt DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
 UpdatedAt DATETIME NULL ON UPDATE CURRENT_TIMESTAMP,
 PRIMARY KEY(ID),
 UNIQUE KEY UX_HrTravelRequest_Number(RequestNumber),
 KEY IX_HrTravelRequest_Employee(EmployeeId,SubmittedAt),
 KEY IX_HrTravelRequest_Status(Status,SubmittedAt),
 KEY IX_HrTravelRequest_Approval(ApprovalRequestId)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;");
        }
        public string ChecksumContent => @"VERSION: 050
DESCRIPTION: Create employee business travel requests and approval linkage
TABLES: tblbo_hr_travelrequests
PURPOSE: Employee business travel submissions, itinerary/quotation attachments and sequential Approval Centre workflow";
    }
}
