USE backoffice_auth;

CREATE TABLE tblcompanysessions (
    id CHAR(36) CHARACTER SET ascii COLLATE ascii_bin PRIMARY KEY,
    parent_session_id BIGINT UNSIGNED NOT NULL,
    user_id BIGINT UNSIGNED NOT NULL,
    company_id BIGINT UNSIGNED NOT NULL,
    local_user_id BIGINT UNSIGNED NOT NULL,
    expires_at DATETIME(6) NOT NULL,
    revoked_at DATETIME(6) NULL,
    KEY ix_auth_company_session_assignment (user_id,company_id),
    KEY ix_auth_company_session_company (company_id),
    KEY ix_auth_company_session_parent (parent_session_id),
    FOREIGN KEY (parent_session_id) REFERENCES tblusersessions(id),
    FOREIGN KEY (user_id,company_id) REFERENCES tblusercompanies(user_id,company_id)
) ENGINE=InnoDB;

CREATE TRIGGER tr_auth_assignment_revoke_company_sessions AFTER UPDATE ON tblusercompanies FOR EACH ROW
UPDATE tblcompanysessions SET revoked_at=UTC_TIMESTAMP(6)
WHERE user_id=NEW.user_id AND company_id=NEW.company_id AND revoked_at IS NULL
    AND (OLD.local_user_id<>NEW.local_user_id OR (OLD.is_active AND NOT NEW.is_active));

CREATE TRIGGER tr_auth_company_revoke_company_sessions AFTER UPDATE ON tblcompanies FOR EACH ROW
UPDATE tblcompanysessions SET revoked_at=UTC_TIMESTAMP(6)
WHERE company_id=NEW.id AND revoked_at IS NULL AND
    (NEW.status<>'Active' OR OLD.database_name<>NEW.database_name OR OLD.database_server<>NEW.database_server
     OR OLD.database_port<>NEW.database_port OR NOT (OLD.database_username <=> NEW.database_username)
     OR NOT (OLD.credential_reference <=> NEW.credential_reference));

UPDATE tblsystemsettings SET setting_value='8' WHERE setting_key='schema_version' AND setting_value='7';
