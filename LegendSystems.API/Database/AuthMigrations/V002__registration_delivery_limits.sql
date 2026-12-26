-- Apply after V001 only to the approved central authentication schema.
USE backoffice_auth;
ALTER TABLE tblemailverification
    ADD COLUMN is_resend BOOLEAN NOT NULL DEFAULT FALSE,
    ADD INDEX ix_auth_email_digest (user_id, code_digest),
    ADD INDEX ix_auth_email_resends (user_id, is_resend, created_at);
UPDATE tblsystemsettings SET setting_value = '2'
    WHERE setting_key = 'schema_version' AND setting_value = '1';
