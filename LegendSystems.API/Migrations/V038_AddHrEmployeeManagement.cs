using LegendSystems.API.Database;
using MySqlConnector;

namespace LegendSystems.API.Database.Migrations
{
    public class V038_AddHrEmployeeManagement :
        IDatabaseMigration,
        IDatabaseMigrationChecksum
    {
        public string Version => "038";
        public string Description => "Add HR employee management, departments, positions, employment records and employee documents";

        public async Task UpAsync(MySqlConnection connection)
        {
            var statements = new[]
            {
                @"
CREATE TABLE IF NOT EXISTS tblbo_hr_departments
(
    ID BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
    department_code VARCHAR(30) NOT NULL,
    department_name VARCHAR(120) NOT NULL,
    department_head_employee_id BIGINT UNSIGNED NULL,
    description VARCHAR(500) NULL,
    is_active TINYINT(1) NOT NULL DEFAULT 1,
    created_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
    updated_at DATETIME NULL ON UPDATE CURRENT_TIMESTAMP,
    PRIMARY KEY (ID),
    UNIQUE KEY uq_bo_hr_department_code (department_code),
    UNIQUE KEY uq_bo_hr_department_name (department_name),
    KEY ix_bo_hr_departments_active (is_active),
    KEY ix_bo_hr_departments_head (department_head_employee_id)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;",
                @"
CREATE TABLE IF NOT EXISTS tblbo_hr_employees
(
    ID BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
    employee_number VARCHAR(40) NOT NULL,
    first_name VARCHAR(100) NOT NULL,
    middle_name VARCHAR(100) NULL,
    surname VARCHAR(100) NOT NULL,
    preferred_name VARCHAR(100) NULL,
    date_of_birth DATE NULL,
    gender VARCHAR(30) NULL,
    identity_number VARCHAR(80) NULL,
    nationality VARCHAR(80) NULL,
    marital_status VARCHAR(30) NULL,
    mobile_number VARCHAR(40) NULL,
    alternative_number VARCHAR(40) NULL,
    personal_email VARCHAR(190) NULL,
    residential_address VARCHAR(500) NULL,
    emergency_contact_name VARCHAR(150) NULL,
    emergency_contact_number VARCHAR(40) NULL,
    emergency_contact_relationship VARCHAR(80) NULL,
    is_active TINYINT(1) NOT NULL DEFAULT 1,
    created_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
    updated_at DATETIME NULL ON UPDATE CURRENT_TIMESTAMP,
    PRIMARY KEY (ID),
    UNIQUE KEY uq_bo_hr_employee_number (employee_number),
    UNIQUE KEY uq_bo_hr_employee_identity (identity_number),
    UNIQUE KEY uq_bo_hr_employee_personal_email (personal_email),
    KEY ix_bo_hr_employee_name (surname, first_name),
    KEY ix_bo_hr_employee_mobile (mobile_number),
    KEY ix_bo_hr_employee_active (is_active)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;",
                @"
CREATE TABLE IF NOT EXISTS tblbo_hr_positions
(
    ID BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
    position_code VARCHAR(30) NOT NULL,
    department_id BIGINT UNSIGNED NOT NULL,
    position_title VARCHAR(150) NOT NULL,
    description VARCHAR(500) NULL,
    is_active TINYINT(1) NOT NULL DEFAULT 1,
    created_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
    updated_at DATETIME NULL ON UPDATE CURRENT_TIMESTAMP,
    PRIMARY KEY (ID),
    UNIQUE KEY uq_bo_hr_position_code (position_code),
    UNIQUE KEY uq_bo_hr_position_department_title (department_id, position_title),
    KEY ix_bo_hr_positions_department (department_id),
    KEY ix_bo_hr_positions_active (is_active),
    CONSTRAINT fk_bo_hr_positions_department
        FOREIGN KEY (department_id)
        REFERENCES tblbo_hr_departments (ID)
        ON UPDATE CASCADE ON DELETE RESTRICT
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;",
                @"
CREATE TABLE IF NOT EXISTS tblbo_hr_employments
(
    ID BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
    employee_id BIGINT UNSIGNED NOT NULL,
    department_id BIGINT UNSIGNED NOT NULL,
    position_id BIGINT UNSIGNED NULL,
    employment_type ENUM('Permanent','Contract','Temporary','Casual','Intern') NOT NULL DEFAULT 'Permanent',
    employment_status ENUM('Active','On Leave','Inactive') NOT NULL DEFAULT 'Active',
    start_date DATE NOT NULL,
    end_date DATE NULL,
    reporting_manager_employee_id BIGINT UNSIGNED NULL,
    work_location VARCHAR(150) NULL,
    cost_centre VARCHAR(80) NULL,
    probation_end_date DATE NULL,
    work_email VARCHAR(190) NULL,
    is_primary TINYINT(1) NOT NULL DEFAULT 1,
    created_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
    updated_at DATETIME NULL ON UPDATE CURRENT_TIMESTAMP,
    PRIMARY KEY (ID),
    UNIQUE KEY uq_bo_hr_employment_work_email (work_email),
    KEY ix_bo_hr_employments_employee (employee_id),
    KEY ix_bo_hr_employments_department_status (department_id, employment_status),
    KEY ix_bo_hr_employments_position (position_id),
    KEY ix_bo_hr_employments_manager (reporting_manager_employee_id),
    KEY ix_bo_hr_employments_dates (start_date, end_date),
    KEY ix_bo_hr_employments_primary (employee_id, is_primary),
    CONSTRAINT fk_bo_hr_employments_employee
        FOREIGN KEY (employee_id)
        REFERENCES tblbo_hr_employees (ID)
        ON UPDATE CASCADE ON DELETE RESTRICT,
    CONSTRAINT fk_bo_hr_employments_department
        FOREIGN KEY (department_id)
        REFERENCES tblbo_hr_departments (ID)
        ON UPDATE CASCADE ON DELETE RESTRICT,
    CONSTRAINT fk_bo_hr_employments_position
        FOREIGN KEY (position_id)
        REFERENCES tblbo_hr_positions (ID)
        ON UPDATE CASCADE ON DELETE SET NULL,
    CONSTRAINT fk_bo_hr_employments_manager
        FOREIGN KEY (reporting_manager_employee_id)
        REFERENCES tblbo_hr_employees (ID)
        ON UPDATE CASCADE ON DELETE SET NULL,
    CONSTRAINT ck_bo_hr_employment_dates
        CHECK (end_date IS NULL OR end_date >= start_date)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;",
                @"
CREATE TABLE IF NOT EXISTS tblbo_hr_employee_documents
(
    ID BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
    employee_id BIGINT UNSIGNED NOT NULL,
    document_name VARCHAR(255) NOT NULL,
    document_type VARCHAR(100) NOT NULL,
    file_name VARCHAR(255) NOT NULL,
    file_path VARCHAR(1000) NOT NULL,
    mime_type VARCHAR(120) NULL,
    file_size_bytes BIGINT UNSIGNED NULL,
    uploaded_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
    expiry_date DATE NULL,
    document_status ENUM('Current','Expiring','Expired','Archived') NOT NULL DEFAULT 'Current',
    notes VARCHAR(500) NULL,
    PRIMARY KEY (ID),
    UNIQUE KEY uq_bo_hr_employee_document_file (employee_id, file_name),
    KEY ix_bo_hr_employee_documents_type (employee_id, document_type),
    KEY ix_bo_hr_employee_documents_expiry (expiry_date),
    KEY ix_bo_hr_employee_documents_status (document_status),
    CONSTRAINT fk_bo_hr_employee_documents_employee
        FOREIGN KEY (employee_id)
        REFERENCES tblbo_hr_employees (ID)
        ON UPDATE CASCADE ON DELETE RESTRICT
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;",
                @"
ALTER TABLE tblbo_hr_departments
    ADD CONSTRAINT fk_bo_hr_departments_head
    FOREIGN KEY (department_head_employee_id)
    REFERENCES tblbo_hr_employees (ID)
    ON UPDATE CASCADE ON DELETE SET NULL;",
                @"
CREATE OR REPLACE VIEW vwbo_hr_employee_directory AS
SELECT
    e.ID AS employee_id,
    e.employee_number,
    e.first_name,
    e.middle_name,
    e.surname,
    CONCAT_WS(' ', e.first_name, NULLIF(e.middle_name, ''), e.surname) AS employee_name,
    e.personal_email,
    e.mobile_number,
    em.work_email,
    d.department_code,
    d.department_name,
    p.position_code,
    p.position_title,
    em.employment_type,
    em.employment_status,
    em.start_date,
    em.end_date,
    em.work_location,
    em.cost_centre,
    em.reporting_manager_employee_id
FROM tblbo_hr_employees e
LEFT JOIN tblbo_hr_employments em
    ON em.employee_id = e.ID AND em.is_primary = 1
LEFT JOIN tblbo_hr_departments d
    ON d.ID = em.department_id
LEFT JOIN tblbo_hr_positions p
    ON p.ID = em.position_id;"
            };

            foreach (var sql in statements)
            {
                await DatabaseMigrationService.ExecuteSqlAsync(connection, sql);
            }
        }

        public string ChecksumContent => @"
V038_AddHrEmployeeManagement
Creates HR department, employee, position, employment and employee document tables,
including unique constraints, indexes and foreign key relationships.
Also creates vwbo_hr_employee_directory for employee directory queries.
All HR tables use the tblbo_hr_ prefix and BIGINT UNSIGNED primary/foreign keys.
";
    }
}
