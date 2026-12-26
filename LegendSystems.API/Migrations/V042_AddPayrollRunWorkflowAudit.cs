using LegendSystems.API.Database;
using MySqlConnector;

namespace LegendSystems.API.Database.Migrations
{
    public class V042_AddPayrollRunWorkflowAudit : IDatabaseMigration, IDatabaseMigrationChecksum
    {
        public string Version => "042";
        public string Description => "Add payroll run calculation, submission, approval and rejection audit history";

        public async Task UpAsync(MySqlConnection connection)
        {
            const string sql = @"
CREATE TABLE IF NOT EXISTS tblbo_payroll_run_audit
(
    ID BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
    payroll_run_id BIGINT UNSIGNED NOT NULL,
    action_code VARCHAR(40) NOT NULL,
    action_from_status VARCHAR(30) NULL,
    action_to_status VARCHAR(30) NULL,
    action_by VARCHAR(120) NOT NULL,
    action_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
    comments VARCHAR(1000) NULL,
    PRIMARY KEY (ID),
    KEY ix_bo_payroll_run_audit_run (payroll_run_id, action_at),
    KEY ix_bo_payroll_run_audit_user (action_by, action_at),
    CONSTRAINT fk_bo_payroll_run_audit_run
        FOREIGN KEY (payroll_run_id)
        REFERENCES tblbo_payroll_runs(ID)
        ON UPDATE CASCADE ON DELETE RESTRICT
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;";
            await DatabaseMigrationService.ExecuteSqlAsync(connection, sql);
        }

        public string ChecksumContent => @"
VERSION: 042
DESCRIPTION: Add immutable audit history for payroll run calculations and workflow transitions.
TABLE:
- tblbo_payroll_run_audit
ACTIONS:
- Calculated
- SubmittedForApproval
- Approved
- Rejected
Payroll data remains on DefaultConnection; no X-Company switching is used.
";
    }
}
