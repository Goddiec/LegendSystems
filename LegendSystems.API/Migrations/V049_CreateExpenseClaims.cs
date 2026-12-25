using LegendSystems.API.Database;
using MySqlConnector;

namespace LegendSystems.API.Database.Migrations
{
    public sealed class V041_CreateExpenseClaims : IDatabaseMigration, IDatabaseMigrationChecksum
    {
        public string Version => "049";
        public string Description => "Create employee expense claims and approval linkage";
        public async Task UpAsync(MySqlConnection connection)
        {
            await DatabaseMigrationService.ExecuteSqlAsync(connection, @"
CREATE TABLE IF NOT EXISTS tblbo_hr_expenseclaims
(
 ID BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
 RequestNumber VARCHAR(40) NOT NULL,
 EmployeeId BIGINT UNSIGNED NOT NULL,
 EmployeeNumber VARCHAR(40) NOT NULL,
 RequestedByUserId BIGINT NOT NULL,
 RequestedByUserCode VARCHAR(100) NOT NULL,
 ClaimCategory VARCHAR(80) NOT NULL,
 ExpenseDate DATE NOT NULL,
 Amount DECIMAL(18,2) NOT NULL,
 Merchant VARCHAR(180) NULL,
 PaymentMethod VARCHAR(60) NOT NULL DEFAULT 'Paid personally',
 CostCentre VARCHAR(100) NULL,
 Description TEXT NOT NULL,
 Status ENUM('Pending','More information','Approved','Rejected','Paid','Cancelled') NOT NULL DEFAULT 'Pending',
 ApprovalRequestId BIGINT NULL,
 FinanceComment TEXT NULL,
 ReviewedBy VARCHAR(100) NULL,
 ReviewedAt DATETIME NULL,
 PaidAt DATETIME NULL,
 PaymentReference VARCHAR(100) NULL,
 SubmittedAt DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
 UpdatedAt DATETIME NULL ON UPDATE CURRENT_TIMESTAMP,
 PRIMARY KEY(ID),
 UNIQUE KEY UX_HrExpenseClaim_Number(RequestNumber),
 KEY IX_HrExpenseClaim_Employee(EmployeeId,SubmittedAt),
 KEY IX_HrExpenseClaim_Status(Status,SubmittedAt),
 KEY IX_HrExpenseClaim_Approval(ApprovalRequestId)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;");
        }
        public string ChecksumContent => @"VERSION: 049
DESCRIPTION: Create employee expense claims and approval linkage
TABLES: tblbo_hr_expenseclaims
PURPOSE: Employee business expense claims, receipt attachment linkage and sequential Approval Centre workflow";
    }
}
