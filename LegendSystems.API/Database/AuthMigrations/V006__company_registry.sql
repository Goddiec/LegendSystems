USE backoffice_auth;

ALTER TABLE tblcompanies
    ADD COLUMN trading_name VARCHAR(200) NULL,
    ADD COLUMN registration_number VARCHAR(64) NULL,
    ADD COLUMN tax_number VARCHAR(64) NULL,
    ADD COLUMN contact_email VARCHAR(254) NULL,
    ADD COLUMN contact_telephone VARCHAR(40) NULL,
    ADD COLUMN physical_address VARCHAR(500) NULL,
    ADD COLUMN database_server VARCHAR(253) CHARACTER SET ascii COLLATE ascii_general_ci NOT NULL DEFAULT '',
    ADD COLUMN database_port SMALLINT UNSIGNED NOT NULL DEFAULT 3306,
    ADD COLUMN database_username VARCHAR(96) NULL,
    ADD COLUMN credential_reference VARCHAR(128) CHARACTER SET ascii NULL,
    ADD COLUMN connection_status ENUM('NotTested','Connected','Failed') NOT NULL DEFAULT 'NotTested',
    ADD COLUMN last_connection_success_at DATETIME(6) NULL,
    ADD COLUMN created_by BIGINT UNSIGNED NULL,
    ADD COLUMN modified_at DATETIME(6) NULL,
    ADD COLUMN modified_by BIGINT UNSIGNED NULL,
    DROP INDEX uq_auth_companies_database,
    ADD UNIQUE KEY uq_auth_companies_endpoint (database_server, database_port, database_name),
    ADD CONSTRAINT fk_auth_company_creator FOREIGN KEY (created_by) REFERENCES tblusers(id),
    ADD CONSTRAINT fk_auth_company_modifier FOREIGN KEY (modified_by) REFERENCES tblusers(id);

UPDATE tblsystemsettings SET setting_value='6' WHERE setting_key='schema_version' AND setting_value='5';
