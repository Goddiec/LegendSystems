using LegendSystems.API.Database;
using MySqlConnector;

namespace LegendSystems.API.Database.Migrations
{
    public class V010_CreateApprovalWorkflow :
        IDatabaseMigration,
        IDatabaseMigrationChecksum
    {
        public string Version => "010";

        public string Description =>
            "Create generic approval workflow tables";

        public async Task UpAsync(MySqlConnection connection)
        {
            // 1. Approval request header
            await DatabaseMigrationService.ExecuteSqlAsync(
                connection,
                @"
CREATE TABLE IF NOT EXISTS tblapprovalrequest (
 ID BIGINT NOT NULL AUTO_INCREMENT,
 RequestNumber VARCHAR(40) NOT NULL,
 RequestType VARCHAR(50) NOT NULL,
 SourceModule VARCHAR(50) NOT NULL,
 SourceTable VARCHAR(100) DEFAULT NULL,
 SourceRecordId BIGINT DEFAULT NULL,
 SourceDocumentNumber VARCHAR(100) DEFAULT NULL,
 Store VARCHAR(3) NOT NULL,
 DepartmentCode VARCHAR(50) DEFAULT NULL,
 RequestedBy VARCHAR(100) NOT NULL,
 RequestedDate DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
 RequestTitle VARCHAR(200) NOT NULL,
 RequestDescription TEXT DEFAULT NULL,
 BusinessReason TEXT DEFAULT NULL,
 Amount DECIMAL(18,3) DEFAULT NULL,
 CurrencyCode CHAR(3) DEFAULT 'ZAR',
 Priority ENUM('Low','Normal','High','Urgent') NOT NULL DEFAULT 'Normal',
 Status ENUM('Draft','Submitted','Pending','In Review','Returned','Approved','Rejected','Cancelled','Withdrawn') NOT NULL DEFAULT 'Draft',
 CurrentStepNo INT NOT NULL DEFAULT 0,
 CurrentApproverUserId VARCHAR(100) DEFAULT NULL,
 CurrentApproverRole VARCHAR(100) DEFAULT NULL,
 SubmittedAt DATETIME DEFAULT NULL,
 CompletedAt DATETIME DEFAULT NULL,
 DueAt DATETIME DEFAULT NULL,
 IsUrgent TINYINT(1) NOT NULL DEFAULT 0,
 IsPosted TINYINT(1) NOT NULL DEFAULT 0,
 PostedAt DATETIME DEFAULT NULL,
 PostedBy VARCHAR(100) DEFAULT NULL,
 CancellationReason TEXT DEFAULT NULL,
 CreatedAt DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
 CreatedBy VARCHAR(100) NOT NULL,
 UpdatedAt DATETIME DEFAULT NULL ON UPDATE CURRENT_TIMESTAMP,
 UpdatedBy VARCHAR(100) DEFAULT NULL,
 RowVersion TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
 PRIMARY KEY (ID),
 UNIQUE KEY UX_ApprovalRequest_Number (RequestNumber),
 KEY IX_ApprovalRequest_Inbox (Store, Status, CurrentApproverUserId, RequestedDate),
 KEY IX_ApprovalRequest_Type (RequestType, Status, RequestedDate),
 KEY IX_ApprovalRequest_Source (SourceModule, SourceTable, SourceRecordId),
 KEY IX_ApprovalRequest_Requester (RequestedBy, RequestedDate),
 KEY IX_ApprovalRequest_StoreDate (Store, RequestedDate)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;
");

            // 2. Approval routing steps
            await DatabaseMigrationService.ExecuteSqlAsync(
                connection,
                @"
CREATE TABLE IF NOT EXISTS tblapprovalstep (
 ID BIGINT NOT NULL AUTO_INCREMENT,
 ApprovalRequestId BIGINT NOT NULL,
 StepNo INT NOT NULL,
 StepName VARCHAR(120) NOT NULL,
 ApproverType ENUM('User','Role','Manager','Rule') NOT NULL DEFAULT 'User',
 ApproverUserId VARCHAR(100) DEFAULT NULL,
 ApproverRole VARCHAR(100) DEFAULT NULL,
 AssignedAt DATETIME DEFAULT NULL,
 ActionedAt DATETIME DEFAULT NULL,
 Decision ENUM('Waiting','Pending','Approved','Rejected','Returned','Skipped','Delegated') NOT NULL DEFAULT 'Waiting',
 IsMandatory TINYINT(1) NOT NULL DEFAULT 1,
 MinimumApprovals INT NOT NULL DEFAULT 1,
 DecisionComment TEXT DEFAULT NULL,
 DelegatedFromUserId VARCHAR(100) DEFAULT NULL,
 DelegatedToUserId VARCHAR(100) DEFAULT NULL,
 CreatedAt DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
 PRIMARY KEY (ID),
 UNIQUE KEY UX_ApprovalStep_RequestStep (ApprovalRequestId, StepNo),
 KEY IX_ApprovalStep_Assignee (ApproverUserId, Decision),
 KEY IX_ApprovalStep_Role (ApproverRole, Decision),
 CONSTRAINT FK_ApprovalStep_Request FOREIGN KEY (ApprovalRequestId)
  REFERENCES tblapprovalrequest(ID) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;
");

            // 3. Approval audit history
            await DatabaseMigrationService.ExecuteSqlAsync(
                connection,
                @"
CREATE TABLE IF NOT EXISTS tblapprovalhistory (
 ID BIGINT NOT NULL AUTO_INCREMENT,
 ApprovalRequestId BIGINT NOT NULL,
 ApprovalStepId BIGINT DEFAULT NULL,
 ActionType ENUM('Created','Submitted','Assigned','Viewed','Approved','Rejected','Returned','Resubmitted','Delegated','Cancelled','Withdrawn','Posted','AttachmentAdded','Commented') NOT NULL,
 FromStatus VARCHAR(30) DEFAULT NULL,
 ToStatus VARCHAR(30) DEFAULT NULL,
 ActionBy VARCHAR(100) NOT NULL,
 ActionDate DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
 Comment TEXT DEFAULT NULL,
 ClientIp VARCHAR(45) DEFAULT NULL,
 PRIMARY KEY (ID),
 KEY IX_ApprovalHistory_RequestDate (ApprovalRequestId, ActionDate),
 CONSTRAINT FK_ApprovalHistory_Request FOREIGN KEY (ApprovalRequestId)
  REFERENCES tblapprovalrequest(ID) ON DELETE CASCADE,
 CONSTRAINT FK_ApprovalHistory_Step FOREIGN KEY (ApprovalStepId)
  REFERENCES tblapprovalstep(ID) ON DELETE SET NULL
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;
");

            // 4. Supporting attachments
            await DatabaseMigrationService.ExecuteSqlAsync(
                connection,
                @"
CREATE TABLE IF NOT EXISTS tblapprovalattachment (
 ID BIGINT NOT NULL AUTO_INCREMENT,
 ApprovalRequestId BIGINT NOT NULL,
 ApprovalStepId BIGINT DEFAULT NULL,
 FileName VARCHAR(255) NOT NULL,
 StoredFileName VARCHAR(255) NOT NULL,
 StoragePath VARCHAR(1000) NOT NULL,
 ContentType VARCHAR(150) DEFAULT NULL,
 FileSize BIGINT DEFAULT NULL,
 FileHash CHAR(64) DEFAULT NULL,
 UploadedBy VARCHAR(100) NOT NULL,
 UploadedAt DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
 IsDeleted TINYINT(1) NOT NULL DEFAULT 0,
 PRIMARY KEY (ID),
 KEY IX_ApprovalAttachment_Request (ApprovalRequestId),
 CONSTRAINT FK_ApprovalAttachment_Request FOREIGN KEY (ApprovalRequestId)
  REFERENCES tblapprovalrequest(ID) ON DELETE CASCADE,
 CONSTRAINT FK_ApprovalAttachment_Step FOREIGN KEY (ApprovalStepId)
  REFERENCES tblapprovalstep(ID) ON DELETE SET NULL
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;
");

            // 5. Approval routing rules
            await DatabaseMigrationService.ExecuteSqlAsync(
                connection,
                @"
CREATE TABLE IF NOT EXISTS tblapprovalrule (
 ID BIGINT NOT NULL AUTO_INCREMENT,
 RuleName VARCHAR(150) NOT NULL,
 RequestType VARCHAR(50) NOT NULL,
 Store VARCHAR(3) DEFAULT NULL,
 DepartmentCode VARCHAR(50) DEFAULT NULL,
 MinimumAmount DECIMAL(18,3) DEFAULT NULL,
 MaximumAmount DECIMAL(18,3) DEFAULT NULL,
 CurrencyCode CHAR(3) DEFAULT 'ZAR',
 StepNo INT NOT NULL,
 StepName VARCHAR(120) NOT NULL,
 ApproverType ENUM('User','Role','Manager','Rule') NOT NULL DEFAULT 'Role',
 ApproverUserId VARCHAR(100) DEFAULT NULL,
 ApproverRole VARCHAR(100) DEFAULT NULL,
 RequiredApprovals INT NOT NULL DEFAULT 1,
 IsActive TINYINT(1) NOT NULL DEFAULT 1,
 EffectiveFrom DATE DEFAULT NULL,
 EffectiveTo DATE DEFAULT NULL,
 CreatedAt DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
 CreatedBy VARCHAR(100) NOT NULL,
 PRIMARY KEY (ID),
 KEY IX_ApprovalRule_Match (RequestType, Store, IsActive, StepNo)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;
");

            // 6. Temporary approver delegations
            await DatabaseMigrationService.ExecuteSqlAsync(
                connection,
                @"
CREATE TABLE IF NOT EXISTS tblapprovaldelegation (
 ID BIGINT NOT NULL AUTO_INCREMENT,
 FromUserId VARCHAR(100) NOT NULL,
 ToUserId VARCHAR(100) NOT NULL,
 RequestType VARCHAR(50) DEFAULT NULL,
 Store VARCHAR(3) DEFAULT NULL,
 StartDate DATETIME NOT NULL,
 EndDate DATETIME NOT NULL,
 Reason VARCHAR(500) DEFAULT NULL,
 IsActive TINYINT(1) NOT NULL DEFAULT 1,
 CreatedBy VARCHAR(100) NOT NULL,
 CreatedAt DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
 PRIMARY KEY (ID),
 KEY IX_ApprovalDelegation_UserDates (FromUserId, StartDate, EndDate, IsActive)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;
");


        }

        public string ChecksumContent => @"
VERSION: 010
DESCRIPTION: Create generic approval workflow tables
TABLES: tblapprovalrequest, tblapprovalstep, tblapprovalhistory, tblapprovalattachment, tblapprovalrule, tblapprovaldelegation
OPERATION: CREATE TABLE IF NOT EXISTS
PURPOSE: Shared approvals for finance, procurement, sales, inventory and HR workflows
LINKING: SourceModule + SourceTable + SourceRecordId
POSTING: Approval is separate from source transaction posting
";
    }
}
