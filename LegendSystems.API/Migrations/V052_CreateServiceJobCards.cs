using LegendSystems.API.Database;
using MySqlConnector;

namespace LegendSystems.API.Database.Migrations
{
    public sealed class V044_CreateServiceJobCards : IDatabaseMigration, IDatabaseMigrationChecksum
    {
        public string Version => "052";
        public string Description => "Create service job cards with approval workflow linkage";

        public async Task UpAsync(MySqlConnection connection)
        {
            await DatabaseMigrationService.ExecuteSqlAsync(connection, @"
CREATE TABLE IF NOT EXISTS tblbo_jobcards
(
 ID BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
 JobCardNumber VARCHAR(40) NOT NULL,
 Store VARCHAR(3) NOT NULL,
 JobDate DATE NOT NULL,
 JobStatus ENUM('Pending Approval','Approved','In Progress','Waiting for Parts','Completed','Invoiced','Rejected','More information','Cancelled') NOT NULL DEFAULT 'Pending Approval',
 Priority ENUM('Low','Normal','High','Urgent') NOT NULL DEFAULT 'Normal',
 AssignedTechnicianUserId BIGINT NULL,
 AssignedTechnicianCode VARCHAR(100) NULL,
 AssignedTechnicianName VARCHAR(150) NULL,
 CustomerCode VARCHAR(50) NULL,
 CustomerName VARCHAR(200) NOT NULL,
 ContactPerson VARCHAR(150) NULL,
 ContactNumber VARCHAR(50) NULL,
 EmailAddress VARCHAR(180) NULL,
 ItemCategory VARCHAR(100) NULL,
 ItemDescription VARCHAR(255) NOT NULL,
 ItemBrand VARCHAR(120) NULL,
 ItemModel VARCHAR(150) NULL,
 SerialNumber VARCHAR(120) NULL,
 AccessoriesReceived VARCHAR(500) NULL,
 ItemCondition VARCHAR(80) NULL,
 ExpectedCompletionDate DATE NULL,
 Complaint TEXT NOT NULL,
 WorkInstructions TEXT NULL,
 ServiceType VARCHAR(80) NOT NULL,
 QuoteAmount DECIMAL(18,2) NOT NULL DEFAULT 0,
 ReceivedBy VARCHAR(150) NULL,
 InitialAssessment VARCHAR(80) NULL,
 CustomerQuoteApproval VARCHAR(40) NULL,
 WarrantyType VARCHAR(40) NULL,
 WarrantyReference VARCHAR(100) NULL,
 ApprovalRequestId BIGINT NULL,
 SubmittedBy VARCHAR(100) NOT NULL,
 SubmittedAt DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
 ApprovedAt DATETIME NULL,
 StartedAt DATETIME NULL,
 CompletedAt DATETIME NULL,
 UpdatedAt DATETIME NULL ON UPDATE CURRENT_TIMESTAMP,
 UpdatedBy VARCHAR(100) NULL,
 PRIMARY KEY(ID),
 UNIQUE KEY UX_JobCard_Number(JobCardNumber),
 KEY IX_JobCard_StoreStatus(Store,JobStatus,JobDate),
 KEY IX_JobCard_Customer(CustomerCode,CustomerName),
 KEY IX_JobCard_Approval(ApprovalRequestId)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;");

            await DatabaseMigrationService.ExecuteSqlAsync(connection, @"
CREATE TABLE IF NOT EXISTS tblbo_jobcardlabour
(
 ID BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
 JobCardId BIGINT UNSIGNED NOT NULL,
 EntryStage ENUM('Estimate','Actual') NOT NULL DEFAULT 'Estimate',
 TechnicianUserId BIGINT NULL,
 TechnicianCode VARCHAR(100) NULL,
 TechnicianName VARCHAR(150) NOT NULL,
 LabourDescription VARCHAR(500) NOT NULL,
 HoursWorked DECIMAL(10,2) NOT NULL,
 HourlyRate DECIMAL(18,2) NOT NULL,
 LabourTotal DECIMAL(18,2) NOT NULL,
 StartedAt DATETIME NULL,
 CompletedAt DATETIME NULL,
 Notes TEXT NULL,
 CreatedBy VARCHAR(100) NOT NULL,
 CreatedAt DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
 PRIMARY KEY(ID),
 KEY IX_JobCardLabour_Job(JobCardId,EntryStage),
 CONSTRAINT FK_JobCardLabour_Job FOREIGN KEY(JobCardId)
  REFERENCES tblbo_jobcards(ID) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;");

            await DatabaseMigrationService.ExecuteSqlAsync(connection, @"
CREATE TABLE IF NOT EXISTS tblbo_jobcardparts
(
 ID BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
 JobCardId BIGINT UNSIGNED NOT NULL,
 EntryStage ENUM('Estimate','Actual') NOT NULL DEFAULT 'Estimate',
 ItemCode VARCHAR(100) NULL,
 ItemDescription VARCHAR(255) NOT NULL,
 Quantity DECIMAL(18,3) NOT NULL,
 UnitPrice DECIMAL(18,2) NOT NULL,
 VatRate DECIMAL(7,3) NOT NULL DEFAULT 15,
 NetAmount DECIMAL(18,2) NOT NULL,
 VatAmount DECIMAL(18,2) NOT NULL,
 LineTotal DECIMAL(18,2) NOT NULL,
 CreatedBy VARCHAR(100) NOT NULL,
 CreatedAt DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
 PRIMARY KEY(ID),
 KEY IX_JobCardParts_Job(JobCardId,EntryStage),
 CONSTRAINT FK_JobCardParts_Job FOREIGN KEY(JobCardId)
  REFERENCES tblbo_jobcards(ID) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;");

            await DatabaseMigrationService.ExecuteSqlAsync(connection, @"
CREATE TABLE IF NOT EXISTS tblbo_jobcardhistory
(
 ID BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
 JobCardId BIGINT UNSIGNED NOT NULL,
 ActivityType VARCHAR(60) NOT NULL,
 Description VARCHAR(1000) NOT NULL,
 ChangedBy VARCHAR(100) NOT NULL,
 ChangedAt DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
 PRIMARY KEY(ID),
 KEY IX_JobCardHistory_JobDate(JobCardId,ChangedAt),
 CONSTRAINT FK_JobCardHistory_Job FOREIGN KEY(JobCardId)
  REFERENCES tblbo_jobcards(ID) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;");
        }

        public string ChecksumContent => @"
VERSION: 052
DESCRIPTION: Create service job cards with approval workflow linkage
TABLES: tblbo_jobcards, tblbo_jobcardlabour, tblbo_jobcardparts, tblbo_jobcardhistory
PURPOSE: Service/repair job card capture, estimated and actual labour/parts, status tracking and Approval Centre integration
APPROVAL: Uses existing tblapprovalrequest, tblapprovalstep, tblapprovalhistory and tblapprovalrule tables; no duplicate approval tables are created";
    }
}
