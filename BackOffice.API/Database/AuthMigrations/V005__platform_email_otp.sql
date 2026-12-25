CREATE TABLE tblplatformemailmfa (
    user_id BIGINT UNSIGNED PRIMARY KEY,
    authorized_at DATETIME(6) NULL,
    login_digest BINARY(32) NULL,
    login_until DATETIME(6) NULL,
    code_digest BINARY(32) NULL,
    code_until DATETIME(6) NULL,
    attempts INT UNSIGNED NOT NULL DEFAULT 0,
    sent_times JSON NULL,
    FOREIGN KEY (user_id) REFERENCES tblusers(id)
) ENGINE=InnoDB;

ALTER TABLE tblusersessions ADD COLUMN platform_email_mfa BOOLEAN NOT NULL DEFAULT FALSE;

UPDATE tblsystemsettings SET setting_value='5' WHERE setting_key='schema_version' AND setting_value='4';
