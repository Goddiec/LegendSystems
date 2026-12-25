using LegendSystems.API.Database;
using MySqlConnector;

namespace LegendSystems.API.Database.Migrations
{
    public sealed class V043_AddPayrollPaymentBatches : IDatabaseMigration, IDatabaseMigrationChecksum
    {
        public string Version => "044";
        public string Description => "Add payroll bank-file and manual-transfer payment batches";

        public async Task UpAsync(MySqlConnection connection)
        {
            const string sql1 = @"
CREATE TABLE IF NOT EXISTS tblbo_payroll_payment_batches
(
    ID BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
    payment_batch_number VARCHAR(50) NOT NULL,
    payroll_run_id BIGINT UNSIGNED NOT NULL,
    payment_method ENUM('BankFile','ManualTransfer') NOT NULL,
    batch_status ENUM('Draft','FileGenerated','SubmittedToBank','PartiallyPaid','Paid','Failed','Cancelled') NOT NULL DEFAULT 'Draft',
    currency_code CHAR(3) NOT NULL DEFAULT 'ZAR',
    pay_date DATE NOT NULL,
    employee_count INT UNSIGNED NOT NULL DEFAULT 0,
    total_amount DECIMAL(18,2) NOT NULL DEFAULT 0,
    paid_amount DECIMAL(18,2) NOT NULL DEFAULT 0,
    file_generated_at DATETIME NULL,
    submitted_to_bank_at DATETIME NULL,
    completed_at DATETIME NULL,
    created_by VARCHAR(120) NOT NULL,
    created_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
    updated_at DATETIME NULL ON UPDATE CURRENT_TIMESTAMP,
    PRIMARY KEY (ID),
    UNIQUE KEY uq_bo_payroll_payment_batch_number (payment_batch_number),
    UNIQUE KEY uq_bo_payroll_payment_batch_run (payroll_run_id),
    KEY ix_bo_payroll_payment_batch_status (batch_status,pay_date),
    CONSTRAINT fk_bo_payroll_payment_batch_run
        FOREIGN KEY (payroll_run_id) REFERENCES tblbo_payroll_runs(ID)
        ON UPDATE CASCADE ON DELETE RESTRICT
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;";
            await DatabaseMigrationService.ExecuteSqlAsync(connection, sql1);
            const string sql2 = @"
CREATE TABLE IF NOT EXISTS tblbo_payroll_payment_batch_lines
(
    ID BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
    payment_batch_id BIGINT UNSIGNED NOT NULL,
    run_employee_id BIGINT UNSIGNED NOT NULL,
    employee_id BIGINT UNSIGNED NOT NULL,
    employee_number VARCHAR(40) NOT NULL,
    employee_name VARCHAR(300) NOT NULL,
    bank_name VARCHAR(100) NOT NULL,
    account_holder VARCHAR(150) NOT NULL,
    account_number VARCHAR(50) NOT NULL,
    branch_code VARCHAR(20) NOT NULL,
    account_type VARCHAR(30) NOT NULL,
    net_pay DECIMAL(18,2) NOT NULL DEFAULT 0,
    payment_status ENUM('Pending','Paid','Failed') NOT NULL DEFAULT 'Pending',
    payment_date DATE NULL,
    bank_reference VARCHAR(120) NULL,
    payment_notes VARCHAR(500) NULL,
    paid_by VARCHAR(120) NULL,
    paid_at DATETIME NULL,
    created_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
    updated_at DATETIME NULL ON UPDATE CURRENT_TIMESTAMP,
    PRIMARY KEY (ID),
    UNIQUE KEY uq_bo_payroll_payment_batch_run_employee (payment_batch_id,run_employee_id),
    KEY ix_bo_payroll_payment_line_employee (employee_id),
    KEY ix_bo_payroll_payment_line_status (payment_batch_id,payment_status),
    CONSTRAINT fk_bo_payroll_payment_line_batch
        FOREIGN KEY (payment_batch_id) REFERENCES tblbo_payroll_payment_batches(ID)
        ON UPDATE CASCADE ON DELETE RESTRICT,
    CONSTRAINT fk_bo_payroll_payment_line_run_employee
        FOREIGN KEY (run_employee_id) REFERENCES tblbo_payroll_run_employees(ID)
        ON UPDATE CASCADE ON DELETE RESTRICT,
    CONSTRAINT fk_bo_payroll_payment_line_employee
        FOREIGN KEY (employee_id) REFERENCES tblbo_hr_employees(ID)
        ON UPDATE CASCADE ON DELETE RESTRICT
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;";
            await DatabaseMigrationService.ExecuteSqlAsync(connection, sql2);
            const string sql3 = @"
CREATE TABLE IF NOT EXISTS tblbo_payroll_payment_batch_audit
(
    ID BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
    payment_batch_id BIGINT UNSIGNED NOT NULL,
    action_code VARCHAR(40) NOT NULL,
    action_by VARCHAR(120) NOT NULL,
    comments VARCHAR(1000) NULL,
    action_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
    PRIMARY KEY (ID),
    KEY ix_bo_payroll_payment_batch_audit (payment_batch_id,action_at),
    CONSTRAINT fk_bo_payroll_payment_batch_audit
        FOREIGN KEY (payment_batch_id) REFERENCES tblbo_payroll_payment_batches(ID)
        ON UPDATE CASCADE ON DELETE RESTRICT
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;";
            await DatabaseMigrationService.ExecuteSqlAsync(connection, sql3);

        }

        public string ChecksumContent => @"
VERSION: 044
DESCRIPTION: Support both bank-file and manual-transfer payroll payment batches.
TABLES:
- tblbo_payroll_payment_batches: one payment batch per processed payroll run and selected payment method.
- tblbo_payroll_payment_batch_lines: immutable employee and bank-account snapshots with per-employee payment status.
- tblbo_payroll_payment_batch_audit: traceable batch actions.
PAYMENT METHODS: BankFile, ManualTransfer.
STATUSES: Draft, FileGenerated, SubmittedToBank, PartiallyPaid, Paid, Failed, Cancelled.
Payroll payment settlement is separate from payroll expense and payroll journal posting.
";
    }
}
