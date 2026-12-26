using LegendSystems.API.Database;
using MySqlConnector;

namespace LegendSystems.API.Migrations
{
    public class V040_AddSouthAfricanPayrollStatutory : IDatabaseMigration, IDatabaseMigrationChecksum
    {
        public string Version => "040";
        public string Description => "Add age-based PAYE rebates and seed South African 2026/27 PAYE, UIF and SDL statutory values";

        public async Task UpAsync(MySqlConnection connection)
        {
            var statements = new[]
            {
                @"
CREATE TABLE IF NOT EXISTS tblbo_payroll_tax_rebates
(
    ID BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
    tax_table_id BIGINT UNSIGNED NOT NULL,
    age_from TINYINT UNSIGNED NOT NULL,
    age_to TINYINT UNSIGNED NULL,
    rebate_amount DECIMAL(18,2) NOT NULL,
    PRIMARY KEY (ID),
    UNIQUE KEY uq_bo_payroll_tax_rebate_age (tax_table_id, age_from),
    CONSTRAINT fk_bo_payroll_tax_rebate_table FOREIGN KEY (tax_table_id)
      REFERENCES tblbo_payroll_tax_tables(ID) ON UPDATE CASCADE ON DELETE RESTRICT,
    CONSTRAINT ck_bo_payroll_tax_rebate_age CHECK (age_to IS NULL OR age_to >= age_from)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;",
                @"
INSERT INTO tblbo_payroll_tax_tables
(tax_year,tax_table_name,effective_from,effective_to,is_active,source_reference)
VALUES
('2027','SARS Individual Tax Table 2026/27','2026-03-01','2027-02-28',1,
 'https://www.sars.gov.za/guide-for-employers-in-respect-of-employees-tax-2027/')
ON DUPLICATE KEY UPDATE
 effective_from=VALUES(effective_from), effective_to=VALUES(effective_to),
 is_active=1, source_reference=VALUES(source_reference);",
                @"
INSERT INTO tblbo_payroll_tax_brackets
(tax_table_id,bracket_order,income_from,income_to,base_tax,marginal_rate,rebate_amount)
SELECT t.ID, v.bracket_order, v.income_from, v.income_to, v.base_tax, v.marginal_rate, 0
FROM tblbo_payroll_tax_tables t
JOIN (
 SELECT 1 bracket_order, 0.00 income_from, 245100.00 income_to, 0.00 base_tax, 0.180000 marginal_rate UNION ALL
 SELECT 2, 245100.00, 383100.00, 44118.00, 0.260000 UNION ALL
 SELECT 3, 383100.00, 530200.00, 79998.00, 0.310000 UNION ALL
 SELECT 4, 530200.00, 695800.00, 125599.00, 0.360000 UNION ALL
 SELECT 5, 695800.00, 887000.00, 185215.00, 0.390000 UNION ALL
 SELECT 6, 887000.00, 1878600.00, 259783.00, 0.410000 UNION ALL
 SELECT 7, 1878600.00, NULL, 666339.00, 0.450000
) v ON 1=1
WHERE t.tax_year='2027' AND t.tax_table_name='SARS Individual Tax Table 2026/27'
ON DUPLICATE KEY UPDATE
 income_from=VALUES(income_from), income_to=VALUES(income_to),
 base_tax=VALUES(base_tax), marginal_rate=VALUES(marginal_rate), rebate_amount=0;",
                @"
INSERT INTO tblbo_payroll_tax_rebates (tax_table_id,age_from,age_to,rebate_amount)
SELECT ID,0,64,17820.00 FROM tblbo_payroll_tax_tables
WHERE tax_year='2027' AND tax_table_name='SARS Individual Tax Table 2026/27'
ON DUPLICATE KEY UPDATE age_to=VALUES(age_to),rebate_amount=VALUES(rebate_amount);",
                @"
INSERT INTO tblbo_payroll_tax_rebates (tax_table_id,age_from,age_to,rebate_amount)
SELECT ID,65,74,27585.00 FROM tblbo_payroll_tax_tables
WHERE tax_year='2027' AND tax_table_name='SARS Individual Tax Table 2026/27'
ON DUPLICATE KEY UPDATE age_to=VALUES(age_to),rebate_amount=VALUES(rebate_amount);",
                @"
INSERT INTO tblbo_payroll_tax_rebates (tax_table_id,age_from,age_to,rebate_amount)
SELECT ID,75,NULL,30834.00 FROM tblbo_payroll_tax_tables
WHERE tax_year='2027' AND tax_table_name='SARS Individual Tax Table 2026/27'
ON DUPLICATE KEY UPDATE age_to=VALUES(age_to),rebate_amount=VALUES(rebate_amount);",
                @"
INSERT INTO tblbo_payroll_statutory_rates
(rate_code,rate_name,tax_year,effective_from,effective_to,employee_rate,employer_rate,earnings_ceiling,fixed_amount,calculation_basis,is_enabled,source_reference)
VALUES
('UIF','Unemployment Insurance Fund','2027','2026-03-01','2027-02-28',0.010000,0.010000,17712.00,NULL,'MONTHLY_REMUNERATION_CEILING',1,
 'https://www.sars.gov.za/types-of-tax/unemployment-insurance-fund/'),
('SDL','Skills Development Levy','2027','2026-03-01','2027-02-28',NULL,0.010000,NULL,500000.00,'ANNUAL_PAYROLL_THRESHOLD',1,
 'https://www.sars.gov.za/types-of-tax/skills-development-levy/')
ON DUPLICATE KEY UPDATE
 rate_name=VALUES(rate_name),employee_rate=VALUES(employee_rate),employer_rate=VALUES(employer_rate),
 earnings_ceiling=VALUES(earnings_ceiling),fixed_amount=VALUES(fixed_amount),
 calculation_basis=VALUES(calculation_basis),is_enabled=1,source_reference=VALUES(source_reference);"
            };

            foreach (var sql in statements)
                await DatabaseMigrationService.ExecuteSqlAsync(connection, sql);
        }

        public string ChecksumContent => @"
VERSION: 040
DESCRIPTION: Seed official SARS 2026/27 individual income tax brackets and rebates, plus UIF and SDL rates.
TABLES:
- tblbo_payroll_tax_rebates
DATA:
- Tax year 2027 (1 March 2026 to 28 February 2027)
- PAYE brackets and age-based rebates from SARS Employer Guide for Employees' Tax 2027
- UIF employee 1%, employer 1%, monthly remuneration ceiling R17,712
- SDL employer 1%, annual payroll exemption threshold R500,000
All seeded records retain their official source reference.
";
    }
}
