using LegendSystems.API.Database;
using MySqlConnector;

namespace LegendSystems.API.Database.Migrations
{
    public sealed class V043_AddHrEmployeeBankDetails : IDatabaseMigration, IDatabaseMigrationChecksum
    {
        public string Version => "043";
        public string Description => "Add employee bank details for payroll payment preparation";

        public async Task UpAsync(MySqlConnection connection)
        {
            const string sql = @"
CREATE TABLE IF NOT EXISTS tblbo_hr_employee_bank_details
(
    ID BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
    employee_id BIGINT UNSIGNED NOT NULL,
    bank_name VARCHAR(100) NULL,
    account_holder VARCHAR(150) NULL,
    account_number VARCHAR(50) NULL,
    branch_code VARCHAR(20) NULL,
    account_type VARCHAR(30) NULL,
    created_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
    updated_at DATETIME NULL ON UPDATE CURRENT_TIMESTAMP,
    PRIMARY KEY (ID),
    UNIQUE KEY uq_bo_hr_employee_bank_details_employee (employee_id),
    KEY ix_bo_hr_employee_bank_details_bank (bank_name),
    CONSTRAINT fk_bo_hr_employee_bank_details_employee
        FOREIGN KEY (employee_id) REFERENCES tblbo_hr_employees(ID)
        ON UPDATE CASCADE ON DELETE RESTRICT
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;";
            await DatabaseMigrationService.ExecuteSqlAsync(connection, sql);
        }

        public string ChecksumContent => @"
VERSION: 043
DESCRIPTION: Add one-to-one employee bank details for payroll payment preparation.
TABLE: tblbo_hr_employee_bank_details
FIELDS: bank_name, account_holder, account_number, branch_code, account_type.
";
    }
}
