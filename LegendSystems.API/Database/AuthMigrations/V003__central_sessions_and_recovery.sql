-- Apply explicitly after V002 against backoffice_auth only.
USE backoffice_auth;
ALTER TABLE tblusersessions
    ADD COLUMN access_digest BINARY(32) NULL UNIQUE,
    ADD COLUMN access_expires_at DATETIME(6) NULL;
ALTER TABLE tblpasswordreset
    ADD COLUMN created_at DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
    ADD COLUMN attempts SMALLINT UNSIGNED NOT NULL DEFAULT 0,
    ADD INDEX ix_auth_reset_recent (user_id, created_at);
CREATE TRIGGER tr_auth_revoke_sessions_on_security_change
AFTER UPDATE ON tblusers FOR EACH ROW
UPDATE tblusersessions SET revoked_at = UTC_TIMESTAMP(6)
    WHERE user_id = NEW.id AND revoked_at IS NULL
      AND ((OLD.account_status <> NEW.account_status AND NEW.account_status <> 'Active')
           OR (OLD.email_verified AND NOT NEW.email_verified)
           OR BINARY OLD.password_hash <> BINARY NEW.password_hash);
CREATE TRIGGER tr_auth_audit_session_revocation_on_account_change
AFTER UPDATE ON tblusers FOR EACH ROW
INSERT INTO tblauthenticationaudit (subject_user_id, event_type, occurred_at)
    SELECT NEW.id, 'SessionsRevokedAfterAccountChange', UTC_TIMESTAMP(6)
    WHERE (OLD.account_status <> NEW.account_status AND NEW.account_status <> 'Active')
       OR (OLD.email_verified AND NOT NEW.email_verified);
UPDATE tblsystemsettings SET setting_value = '3'
    WHERE setting_key = 'schema_version' AND setting_value = '2';
