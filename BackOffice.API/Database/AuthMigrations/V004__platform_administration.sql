USE backoffice_auth;

ALTER TABLE tblusersessions ADD COLUMN platform_mfa_at DATETIME(6) NULL,
    ADD COLUMN last_activity_at DATETIME(6) NULL;
ALTER TABLE tblauthenticationaudit ADD COLUMN outcome VARCHAR(24) CHARACTER SET ascii NOT NULL DEFAULT 'Recorded',
    ADD COLUMN reason VARCHAR(48) CHARACTER SET ascii NULL;
ALTER TABLE tblcompanies ADD COLUMN company_code VARCHAR(64) CHARACTER SET ascii NULL UNIQUE;

CREATE TABLE tblplatformmfa (
    user_id BIGINT UNSIGNED PRIMARY KEY,
    encrypted_secret VARBINARY(64) NULL,
    enabled_at DATETIME(6) NULL,
    last_step BIGINT NULL,
    enrollment_digest BINARY(32) NULL,
    enrollment_until DATETIME(6) NULL,
    enrollment_sent DATETIME(6) NULL,
    failures INT UNSIGNED NOT NULL DEFAULT 0,
    locked_until DATETIME(6) NULL,
    FOREIGN KEY (user_id) REFERENCES tblusers(id)
) ENGINE=InnoDB;

CREATE TABLE tblplatformrecovery (
    user_id BIGINT UNSIGNED NOT NULL,
    digest BINARY(32) NOT NULL,
    consumed_at DATETIME(6) NULL,
    PRIMARY KEY(user_id,digest),
    FOREIGN KEY (user_id) REFERENCES tblusers(id)
) ENGINE=InnoDB;

INSERT INTO tblsystemsettings (setting_key,setting_value) VALUES ('platform_admin_write_lock','1');

CREATE TRIGGER tr_auth_role_insert_revoke AFTER INSERT ON tbluserroles FOR EACH ROW
UPDATE tblusersessions SET revoked_at=UTC_TIMESTAMP(6) WHERE user_id=NEW.user_id AND revoked_at IS NULL;
CREATE TRIGGER tr_auth_role_delete_revoke AFTER DELETE ON tbluserroles FOR EACH ROW
UPDATE tblusersessions SET revoked_at=UTC_TIMESTAMP(6) WHERE user_id=OLD.user_id AND revoked_at IS NULL;

UPDATE tblsystemsettings SET setting_value='4' WHERE setting_key='schema_version' AND setting_value='3';
