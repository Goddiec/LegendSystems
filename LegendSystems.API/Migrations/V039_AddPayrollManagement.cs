using LegendSystems.API.Database;
using MySqlConnector;

namespace LegendSystems.API.Database.Migrations
{
    public class V039_AddPayrollManagement :
        IDatabaseMigration,
        IDatabaseMigrationChecksum
    {
        public string Version => "039";

        public string Description =>
            "Add payroll settings, components, employee salary history, payroll periods, runs, results, payslips and configurable statutory tables";

        public async Task UpAsync(MySqlConnection connection)
        {
            var statements = new[]
            {
                @"
CREATE TABLE IF NOT EXISTS tblbo_payroll_settings
(
    ID BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
    default_pay_frequency ENUM('Monthly','Fortnightly','Weekly') NOT NULL DEFAULT 'Monthly',
    payroll_clearing_account VARCHAR(80) NULL,
    salaries_expense_account VARCHAR(80) NULL,
    paye_liability_account VARCHAR(80) NULL,
    uif_employee_liability_account VARCHAR(80) NULL,
    uif_employer_liability_account VARCHAR(80) NULL,
    sdl_liability_account VARCHAR(80) NULL,
    default_pay_day TINYINT UNSIGNED NULL,
    is_active TINYINT(1) NOT NULL DEFAULT 1,
    created_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
    updated_at DATETIME NULL ON UPDATE CURRENT_TIMESTAMP,
    PRIMARY KEY (ID),
    CONSTRAINT ck_bo_payroll_settings_pay_day
        CHECK (default_pay_day IS NULL OR default_pay_day BETWEEN 1 AND 31)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;",
                @"
CREATE TABLE IF NOT EXISTS tblbo_payroll_components
(
    ID BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
    component_code VARCHAR(40) NOT NULL,
    component_name VARCHAR(150) NOT NULL,
    component_category ENUM('Earning','Deduction','EmployerContribution') NOT NULL,
    calculation_method ENUM('FixedAmount','Percentage','Manual','Statutory') NOT NULL DEFAULT 'Manual',
    default_value DECIMAL(18,4) NULL,
    percentage_basis ENUM('BasicSalary','GrossEarnings','TaxableIncome','FixedBase') NULL,
    is_taxable TINYINT(1) NOT NULL DEFAULT 0,
    affects_paye TINYINT(1) NOT NULL DEFAULT 0,
    affects_uif TINYINT(1) NOT NULL DEFAULT 0,
    affects_sdl TINYINT(1) NOT NULL DEFAULT 0,
    is_statutory TINYINT(1) NOT NULL DEFAULT 0,
    gl_account_code VARCHAR(80) NULL,
    is_enabled TINYINT(1) NOT NULL DEFAULT 1,
    display_order INT NOT NULL DEFAULT 0,
    created_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
    updated_at DATETIME NULL ON UPDATE CURRENT_TIMESTAMP,
    PRIMARY KEY (ID),
    UNIQUE KEY uq_bo_payroll_component_code (component_code),
    UNIQUE KEY uq_bo_payroll_component_name (component_name),
    KEY ix_bo_payroll_component_category (component_category, is_enabled)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;",
                @"
CREATE TABLE IF NOT EXISTS tblbo_payroll_employee_salary
(
    ID BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
    employee_id BIGINT UNSIGNED NOT NULL,
    pay_frequency ENUM('Monthly','Fortnightly','Weekly') NOT NULL DEFAULT 'Monthly',
    basic_salary DECIMAL(18,2) NOT NULL DEFAULT 0,
    effective_from DATE NOT NULL,
    effective_to DATE NULL,
    record_status ENUM('Active','Superseded','Cancelled') NOT NULL DEFAULT 'Active',
    notes VARCHAR(500) NULL,
    created_by VARCHAR(120) NULL,
    created_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
    updated_at DATETIME NULL ON UPDATE CURRENT_TIMESTAMP,
    PRIMARY KEY (ID),
    UNIQUE KEY uq_bo_payroll_salary_employee_effective (employee_id, effective_from),
    KEY ix_bo_payroll_salary_employee_dates (employee_id, effective_from, effective_to),
    KEY ix_bo_payroll_salary_status (record_status),
    CONSTRAINT fk_bo_payroll_salary_employee
        FOREIGN KEY (employee_id)
        REFERENCES tblbo_hr_employees (ID)
        ON UPDATE CASCADE ON DELETE RESTRICT,
    CONSTRAINT ck_bo_payroll_salary_amount CHECK (basic_salary >= 0),
    CONSTRAINT ck_bo_payroll_salary_dates
        CHECK (effective_to IS NULL OR effective_to >= effective_from)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;",
                @"
CREATE TABLE IF NOT EXISTS tblbo_payroll_employee_components
(
    ID BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
    employee_id BIGINT UNSIGNED NOT NULL,
    component_id BIGINT UNSIGNED NOT NULL,
    calculation_method ENUM('FixedAmount','Percentage','Manual','Statutory') NOT NULL,
    amount_or_rate DECIMAL(18,4) NOT NULL DEFAULT 0,
    effective_from DATE NOT NULL,
    effective_to DATE NULL,
    is_active TINYINT(1) NOT NULL DEFAULT 1,
    notes VARCHAR(500) NULL,
    created_by VARCHAR(120) NULL,
    created_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
    updated_at DATETIME NULL ON UPDATE CURRENT_TIMESTAMP,
    PRIMARY KEY (ID),
    UNIQUE KEY uq_bo_payroll_employee_component_start (employee_id, component_id, effective_from),
    KEY ix_bo_payroll_employee_components_dates (employee_id, effective_from, effective_to),
    KEY ix_bo_payroll_employee_components_component (component_id, is_active),
    CONSTRAINT fk_bo_payroll_employee_component_employee
        FOREIGN KEY (employee_id)
        REFERENCES tblbo_hr_employees (ID)
        ON UPDATE CASCADE ON DELETE RESTRICT,
    CONSTRAINT fk_bo_payroll_employee_component_component
        FOREIGN KEY (component_id)
        REFERENCES tblbo_payroll_components (ID)
        ON UPDATE CASCADE ON DELETE RESTRICT,
    CONSTRAINT ck_bo_payroll_employee_component_dates
        CHECK (effective_to IS NULL OR effective_to >= effective_from)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;",
                @"
CREATE TABLE IF NOT EXISTS tblbo_payroll_periods
(
    ID BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
    period_code VARCHAR(30) NOT NULL,
    period_name VARCHAR(100) NOT NULL,
    pay_frequency ENUM('Monthly','Fortnightly','Weekly') NOT NULL,
    period_start DATE NOT NULL,
    period_end DATE NOT NULL,
    pay_date DATE NOT NULL,
    period_status ENUM('Open','Processing','Closed') NOT NULL DEFAULT 'Open',
    created_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
    updated_at DATETIME NULL ON UPDATE CURRENT_TIMESTAMP,
    PRIMARY KEY (ID),
    UNIQUE KEY uq_bo_payroll_period_code (period_code),
    UNIQUE KEY uq_bo_payroll_period_frequency_dates (pay_frequency, period_start, period_end),
    KEY ix_bo_payroll_period_pay_date (pay_date),
    KEY ix_bo_payroll_period_status (period_status),
    CONSTRAINT ck_bo_payroll_period_dates CHECK (period_end >= period_start)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;",
                @"
CREATE TABLE IF NOT EXISTS tblbo_payroll_runs
(
    ID BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
    run_number VARCHAR(40) NOT NULL,
    period_id BIGINT UNSIGNED NOT NULL,
    run_description VARCHAR(255) NULL,
    department_id BIGINT UNSIGNED NULL,
    run_status ENUM('Draft','Pending Approval','Approved','Processed','Cancelled') NOT NULL DEFAULT 'Draft',
    employee_count INT UNSIGNED NOT NULL DEFAULT 0,
    gross_total DECIMAL(18,2) NOT NULL DEFAULT 0,
    employee_deductions_total DECIMAL(18,2) NOT NULL DEFAULT 0,
    employer_contributions_total DECIMAL(18,2) NOT NULL DEFAULT 0,
    net_total DECIMAL(18,2) NOT NULL DEFAULT 0,
    created_by VARCHAR(120) NULL,
    approved_by VARCHAR(120) NULL,
    approved_at DATETIME NULL,
    processed_by VARCHAR(120) NULL,
    processed_at DATETIME NULL,
    journal_reference VARCHAR(80) NULL,
    created_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
    updated_at DATETIME NULL ON UPDATE CURRENT_TIMESTAMP,
    PRIMARY KEY (ID),
    UNIQUE KEY uq_bo_payroll_run_number (run_number),
    KEY ix_bo_payroll_run_period_status (period_id, run_status),
    KEY ix_bo_payroll_run_department (department_id),
    CONSTRAINT fk_bo_payroll_run_period
        FOREIGN KEY (period_id)
        REFERENCES tblbo_payroll_periods (ID)
        ON UPDATE CASCADE ON DELETE RESTRICT,
    CONSTRAINT fk_bo_payroll_run_department
        FOREIGN KEY (department_id)
        REFERENCES tblbo_hr_departments (ID)
        ON UPDATE CASCADE ON DELETE SET NULL
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;",
                @"
CREATE TABLE IF NOT EXISTS tblbo_payroll_run_employees
(
    ID BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
    payroll_run_id BIGINT UNSIGNED NOT NULL,
    employee_id BIGINT UNSIGNED NOT NULL,
    employee_number VARCHAR(40) NOT NULL,
    employee_name VARCHAR(300) NOT NULL,
    department_name VARCHAR(120) NULL,
    position_title VARCHAR(150) NULL,
    pay_frequency ENUM('Monthly','Fortnightly','Weekly') NOT NULL,
    basic_salary DECIMAL(18,2) NOT NULL DEFAULT 0,
    gross_earnings DECIMAL(18,2) NOT NULL DEFAULT 0,
    employee_deductions DECIMAL(18,2) NOT NULL DEFAULT 0,
    employer_contributions DECIMAL(18,2) NOT NULL DEFAULT 0,
    net_pay DECIMAL(18,2) NOT NULL DEFAULT 0,
    calculation_status ENUM('Pending','Calculated','Error','Excluded') NOT NULL DEFAULT 'Pending',
    calculation_message VARCHAR(1000) NULL,
    created_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
    PRIMARY KEY (ID),
    UNIQUE KEY uq_bo_payroll_run_employee (payroll_run_id, employee_id),
    KEY ix_bo_payroll_run_employee_employee (employee_id),
    CONSTRAINT fk_bo_payroll_run_employee_run
        FOREIGN KEY (payroll_run_id)
        REFERENCES tblbo_payroll_runs (ID)
        ON UPDATE CASCADE ON DELETE RESTRICT,
    CONSTRAINT fk_bo_payroll_run_employee_hr
        FOREIGN KEY (employee_id)
        REFERENCES tblbo_hr_employees (ID)
        ON UPDATE CASCADE ON DELETE RESTRICT
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;",
                @"
CREATE TABLE IF NOT EXISTS tblbo_payroll_run_lines
(
    ID BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
    run_employee_id BIGINT UNSIGNED NOT NULL,
    component_id BIGINT UNSIGNED NULL,
    component_code VARCHAR(40) NOT NULL,
    component_name VARCHAR(150) NOT NULL,
    component_category ENUM('Earning','Deduction','EmployerContribution') NOT NULL,
    calculation_method VARCHAR(30) NULL,
    quantity DECIMAL(18,4) NULL,
    rate DECIMAL(18,4) NULL,
    line_amount DECIMAL(18,2) NOT NULL DEFAULT 0,
    is_taxable TINYINT(1) NOT NULL DEFAULT 0,
    affects_paye TINYINT(1) NOT NULL DEFAULT 0,
    affects_uif TINYINT(1) NOT NULL DEFAULT 0,
    affects_sdl TINYINT(1) NOT NULL DEFAULT 0,
    line_notes VARCHAR(500) NULL,
    created_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
    PRIMARY KEY (ID),
    KEY ix_bo_payroll_run_line_employee (run_employee_id),
    KEY ix_bo_payroll_run_line_component (component_id),
    CONSTRAINT fk_bo_payroll_run_line_employee
        FOREIGN KEY (run_employee_id)
        REFERENCES tblbo_payroll_run_employees (ID)
        ON UPDATE CASCADE ON DELETE RESTRICT,
    CONSTRAINT fk_bo_payroll_run_line_component
        FOREIGN KEY (component_id)
        REFERENCES tblbo_payroll_components (ID)
        ON UPDATE CASCADE ON DELETE SET NULL
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;",
                @"
CREATE TABLE IF NOT EXISTS tblbo_payroll_payslips
(
    ID BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
    run_employee_id BIGINT UNSIGNED NOT NULL,
    payslip_number VARCHAR(50) NOT NULL,
    file_name VARCHAR(255) NULL,
    file_path VARCHAR(1000) NULL,
    generated_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
    generated_by VARCHAR(120) NULL,
    PRIMARY KEY (ID),
    UNIQUE KEY uq_bo_payroll_payslip_employee (run_employee_id),
    UNIQUE KEY uq_bo_payroll_payslip_number (payslip_number),
    CONSTRAINT fk_bo_payroll_payslip_run_employee
        FOREIGN KEY (run_employee_id)
        REFERENCES tblbo_payroll_run_employees (ID)
        ON UPDATE CASCADE ON DELETE RESTRICT
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;",
                @"
CREATE TABLE IF NOT EXISTS tblbo_payroll_tax_tables
(
    ID BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
    tax_year VARCHAR(20) NOT NULL,
    tax_table_name VARCHAR(150) NOT NULL,
    effective_from DATE NOT NULL,
    effective_to DATE NULL,
    is_active TINYINT(1) NOT NULL DEFAULT 1,
    source_reference VARCHAR(500) NULL,
    created_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
    PRIMARY KEY (ID),
    UNIQUE KEY uq_bo_payroll_tax_table_year_name (tax_year, tax_table_name),
    KEY ix_bo_payroll_tax_table_dates (effective_from, effective_to, is_active),
    CONSTRAINT ck_bo_payroll_tax_table_dates
        CHECK (effective_to IS NULL OR effective_to >= effective_from)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;",
                @"
CREATE TABLE IF NOT EXISTS tblbo_payroll_tax_brackets
(
    ID BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
    tax_table_id BIGINT UNSIGNED NOT NULL,
    bracket_order INT UNSIGNED NOT NULL,
    income_from DECIMAL(18,2) NOT NULL,
    income_to DECIMAL(18,2) NULL,
    base_tax DECIMAL(18,2) NOT NULL DEFAULT 0,
    marginal_rate DECIMAL(9,6) NOT NULL,
    rebate_amount DECIMAL(18,2) NOT NULL DEFAULT 0,
    created_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
    PRIMARY KEY (ID),
    UNIQUE KEY uq_bo_payroll_tax_bracket_order (tax_table_id, bracket_order),
    KEY ix_bo_payroll_tax_bracket_income (tax_table_id, income_from, income_to),
    CONSTRAINT fk_bo_payroll_tax_bracket_table
        FOREIGN KEY (tax_table_id)
        REFERENCES tblbo_payroll_tax_tables (ID)
        ON UPDATE CASCADE ON DELETE RESTRICT,
    CONSTRAINT ck_bo_payroll_tax_bracket_income
        CHECK (income_to IS NULL OR income_to >= income_from),
    CONSTRAINT ck_bo_payroll_tax_bracket_rate
        CHECK (marginal_rate >= 0 AND marginal_rate <= 1)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;",
                @"
CREATE TABLE IF NOT EXISTS tblbo_payroll_statutory_rates
(
    ID BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
    rate_code VARCHAR(40) NOT NULL,
    rate_name VARCHAR(150) NOT NULL,
    tax_year VARCHAR(20) NOT NULL,
    effective_from DATE NOT NULL,
    effective_to DATE NULL,
    employee_rate DECIMAL(9,6) NULL,
    employer_rate DECIMAL(9,6) NULL,
    earnings_ceiling DECIMAL(18,2) NULL,
    fixed_amount DECIMAL(18,2) NULL,
    calculation_basis VARCHAR(100) NULL,
    is_enabled TINYINT(1) NOT NULL DEFAULT 1,
    source_reference VARCHAR(500) NULL,
    created_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
    updated_at DATETIME NULL ON UPDATE CURRENT_TIMESTAMP,
    PRIMARY KEY (ID),
    UNIQUE KEY uq_bo_payroll_statutory_rate_effective (rate_code, tax_year, effective_from),
    KEY ix_bo_payroll_statutory_rate_dates (rate_code, effective_from, effective_to, is_enabled),
    CONSTRAINT ck_bo_payroll_statutory_rate_dates
        CHECK (effective_to IS NULL OR effective_to >= effective_from)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;"
            };

            foreach (var sql in statements)
            {
                await DatabaseMigrationService.ExecuteSqlAsync(connection, sql);
            }
        }

        public string ChecksumContent => @"
VERSION: 039
DESCRIPTION: Add BackOffice payroll management foundation.

TABLES:
- tblbo_payroll_settings
- tblbo_payroll_components
- tblbo_payroll_employee_salary
- tblbo_payroll_employee_components
- tblbo_payroll_periods
- tblbo_payroll_runs
- tblbo_payroll_run_employees
- tblbo_payroll_run_lines
- tblbo_payroll_payslips
- tblbo_payroll_tax_tables
- tblbo_payroll_tax_brackets
- tblbo_payroll_statutory_rates

DESIGN:
- All payroll tables use the unique tblbo_payroll_ prefix.
- Employee records reference tblbo_hr_employees.
- Salary and employee component values are effective-dated.
- Payroll run employee and line tables preserve calculation snapshots.
- Tax brackets and statutory rates are configurable and are not seeded
  with unverified rates.
- Payroll endpoints will use BackOffice.API DefaultConnection.
";
    }
}
