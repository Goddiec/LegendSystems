using LegendSystems.API.Database;
using MySqlConnector;

namespace LegendSystems.API.Database.Migrations
{
    public class V041_AddPayrollEmployeeTaxProfilesAndYtd : IDatabaseMigration, IDatabaseMigrationChecksum
    {
        public string Version => "041";
        public string Description => "Add employee payroll tax profiles and tax-year year-to-date opening balances";

        public async Task UpAsync(MySqlConnection connection)
        {
            var statements = new[]
            {
                @"
CREATE TABLE IF NOT EXISTS tblbo_payroll_employee_tax_profiles
(
    ID BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
    employee_id BIGINT UNSIGNED NOT NULL,
    tax_number VARCHAR(40) NULL,
    tax_directive_number VARCHAR(80) NULL,
    tax_directive_paye_amount DECIMAL(18,2) NULL,
    additional_paye_per_period DECIMAL(18,2) NOT NULL DEFAULT 0,
    medical_scheme_member_count TINYINT UNSIGNED NOT NULL DEFAULT 0,
    medical_scheme_dependant_count TINYINT UNSIGNED NOT NULL DEFAULT 0,
    retirement_fund_contribution_monthly DECIMAL(18,2) NOT NULL DEFAULT 0,
    notes VARCHAR(1000) NULL,
    updated_by VARCHAR(120) NULL,
    created_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
    updated_at DATETIME NULL ON UPDATE CURRENT_TIMESTAMP,
    PRIMARY KEY (ID),
    UNIQUE KEY uq_bo_payroll_tax_profile_employee (employee_id),
    UNIQUE KEY uq_bo_payroll_tax_profile_tax_number (tax_number),
    CONSTRAINT fk_bo_payroll_tax_profile_employee FOREIGN KEY (employee_id)
        REFERENCES tblbo_hr_employees(ID) ON UPDATE CASCADE ON DELETE RESTRICT,
    CONSTRAINT ck_bo_payroll_tax_profile_amounts CHECK
        (additional_paye_per_period >= 0 AND (tax_directive_paye_amount IS NULL OR tax_directive_paye_amount >= 0)
         AND retirement_fund_contribution_monthly >= 0)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;",
                @"
CREATE TABLE IF NOT EXISTS tblbo_payroll_employee_tax_ytd
(
    ID BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
    employee_id BIGINT UNSIGNED NOT NULL,
    tax_year VARCHAR(20) NOT NULL,
    periods_completed SMALLINT UNSIGNED NOT NULL DEFAULT 0,
    taxable_remuneration_ytd DECIMAL(18,2) NOT NULL DEFAULT 0,
    paye_ytd DECIMAL(18,2) NOT NULL DEFAULT 0,
    uif_employee_ytd DECIMAL(18,2) NOT NULL DEFAULT 0,
    retirement_contributions_ytd DECIMAL(18,2) NOT NULL DEFAULT 0,
    medical_scheme_fees_ytd DECIMAL(18,2) NOT NULL DEFAULT 0,
    notes VARCHAR(1000) NULL,
    updated_by VARCHAR(120) NULL,
    created_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
    updated_at DATETIME NULL ON UPDATE CURRENT_TIMESTAMP,
    PRIMARY KEY (ID),
    UNIQUE KEY uq_bo_payroll_employee_tax_ytd (employee_id,tax_year),
    KEY ix_bo_payroll_employee_tax_ytd_year (tax_year,employee_id),
    CONSTRAINT fk_bo_payroll_employee_tax_ytd_employee FOREIGN KEY (employee_id)
        REFERENCES tblbo_hr_employees(ID) ON UPDATE CASCADE ON DELETE RESTRICT,
    CONSTRAINT ck_bo_payroll_employee_tax_ytd_amounts CHECK
        (taxable_remuneration_ytd >= 0 AND paye_ytd >= 0 AND uif_employee_ytd >= 0
         AND retirement_contributions_ytd >= 0 AND medical_scheme_fees_ytd >= 0)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;"
            };
            foreach (var sql in statements)
                await DatabaseMigrationService.ExecuteSqlAsync(connection, sql);
        }

        public string ChecksumContent => @"
VERSION: 041
DESCRIPTION: Add employee-specific SARS tax profile and tax-year opening balance tables.
- Tax profile stores SARS tax number, directive reference/amount, additional PAYE,
  medical scheme membership/dependants and monthly retirement contributions.
- YTD stores completed periods, taxable remuneration, PAYE, UIF and supporting
  retirement/medical scheme opening balances for each tax year.
- All employee records reference tblbo_hr_employees and use DefaultConnection.
";
    }
}
