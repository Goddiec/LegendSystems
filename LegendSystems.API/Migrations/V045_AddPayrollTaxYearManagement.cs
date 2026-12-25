using LegendSystems.API.Database;
using MySqlConnector;

namespace LegendSystems.API.Database.Migrations
{
    public sealed class V045_AddPayrollTaxYearManagement : IDatabaseMigration, IDatabaseMigrationChecksum
    {
        public string Version => "045";
        public string Description => "Add payroll tax-year approval workflow and automated SARS publication monitoring";

        public async Task UpAsync(MySqlConnection connection)
        {
            var statements = new[]
            {
                @"ALTER TABLE tblbo_payroll_tax_tables
                    ADD COLUMN tax_status VARCHAR(20) NOT NULL DEFAULT 'Active',
                    ADD COLUMN created_by VARCHAR(120) NULL,
                    ADD COLUMN approved_by VARCHAR(120) NULL,
                    ADD COLUMN approved_at DATETIME NULL;",
                @"UPDATE tblbo_payroll_tax_tables SET tax_status=IF(is_active=1,'Active','Draft');",
                @"CREATE TABLE IF NOT EXISTS tblbo_payroll_tax_automation
                (
                    ID TINYINT UNSIGNED NOT NULL,
                    is_enabled TINYINT(1) NOT NULL DEFAULT 0,
                    frequency ENUM('Daily','Weekly','Monthly') NOT NULL DEFAULT 'Weekly',
                    notify_administrator TINYINT(1) NOT NULL DEFAULT 1,
                    last_checked_at DATETIME NULL,
                    next_check_at DATETIME NULL,
                    last_result VARCHAR(1000) NULL,
                    updated_by VARCHAR(120) NULL,
                    updated_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
                    PRIMARY KEY (ID),
                    CONSTRAINT ck_bo_payroll_tax_automation_singleton CHECK (ID=1)
                ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;",
                @"INSERT IGNORE INTO tblbo_payroll_tax_automation(ID,is_enabled,frequency,notify_administrator) VALUES(1,0,'Weekly',1);",
                @"CREATE TABLE IF NOT EXISTS tblbo_payroll_tax_check_log
                (
                    ID BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
                    tax_year VARCHAR(20) NOT NULL,
                    checked_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
                    content_hash CHAR(64) NOT NULL,
                    source_url VARCHAR(500) NOT NULL,
                    result_status VARCHAR(40) NOT NULL,
                    result_message VARCHAR(1000) NULL,
                    draft_tax_table_id BIGINT UNSIGNED NULL,
                    PRIMARY KEY (ID),
                    KEY ix_bo_payroll_tax_check_year_date (tax_year,checked_at),
                    CONSTRAINT fk_bo_payroll_tax_check_draft FOREIGN KEY (draft_tax_table_id)
                      REFERENCES tblbo_payroll_tax_tables(ID) ON UPDATE CASCADE ON DELETE SET NULL
                ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;"
            };

            foreach (var sql in statements)
                await DatabaseMigrationService.ExecuteSqlAsync(connection, sql);
        }

        public string ChecksumContent => @"
VERSION: 045
DESCRIPTION: Payroll tax-year workflow and SARS publication monitoring.
- Adds draft/active/superseded status and approval audit fields to tax tables.
- Adds singleton automation settings for Daily, Weekly or Monthly checks.
- Adds an immutable SARS publication check log and content fingerprints.
- Existing tax tables are retained and their status is backfilled from is_active.
- No historic tax brackets, rebates or statutory rates are overwritten.
";
    }
}
