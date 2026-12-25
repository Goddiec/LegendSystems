USE backoffice_auth;

ALTER TABLE tblcompanyprovisioning
    MODIFY COLUMN company_id BIGINT UNSIGNED NULL,
    ADD COLUMN public_id CHAR(36) CHARACTER SET ascii COLLATE ascii_bin NULL,
    ADD COLUMN endpoint_key VARCHAR(320) CHARACTER SET ascii COLLATE ascii_general_ci NULL,
    ADD COLUMN request_json JSON NULL,
    ADD COLUMN stage TINYINT UNSIGNED NOT NULL DEFAULT 0,
    ADD COLUMN started_at DATETIME(6) NULL,
    ADD COLUMN administrator_user_id BIGINT UNSIGNED NULL,
    ADD CONSTRAINT fk_auth_provisioning_administrator FOREIGN KEY (administrator_user_id) REFERENCES tblusers(id),
    ADD UNIQUE KEY uq_auth_provisioning_public_id (public_id),
    ADD UNIQUE KEY uq_auth_provisioning_target (endpoint_key),
    ADD KEY ix_auth_provisioning_queue (status,id);

ALTER TABLE tblcompanies
    ADD COLUMN country_code CHAR(2) CHARACTER SET ascii NULL,
    ADD COLUMN currency_code CHAR(3) CHARACTER SET ascii NULL;

UPDATE tblsystemsettings SET setting_value='7' WHERE setting_key='schema_version' AND setting_value='6';
