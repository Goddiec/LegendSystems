-- Works Admin method change for one already-approved platform owner.
-- Run only with explicit operator approval, on the intended V013 backoffice_auth.
-- Verify this ID is the intended owner before running this complete transaction.
SET @owner_id = 5;
SET @subject = NULL;
START TRANSACTION;

SELECT u.id INTO @subject
FROM tblusers AS u
WHERE DATABASE() = 'backoffice_auth'
    AND u.id = @owner_id AND u.account_status = 'Active' AND u.email_verified
    AND u.approved_at <= UTC_TIMESTAMP(6)
    AND (u.locked_until IS NULL OR u.locked_until <= UTC_TIMESTAMP(6))
    AND EXISTS (SELECT 1 FROM tblsystemsettings
        WHERE setting_key='schema_version' AND setting_value='13')
    AND EXISTS (SELECT 1 FROM tblsystemsettings
        WHERE setting_key='platform_owner_provisioned' AND setting_value='1')
    AND EXISTS (SELECT 1 FROM tbluserroles ur JOIN tblroles r ON r.id=ur.role_id
        WHERE ur.user_id=u.id AND r.name='PlatformOwner')
    AND NOT EXISTS (SELECT 1 FROM tblplatformmfa m WHERE m.user_id=u.id
        AND (m.enabled_at IS NOT NULL OR m.locked_until > UTC_TIMESTAMP(6)))
FOR UPDATE;

INSERT INTO tblplatformemailmfa (user_id, authorized_at)
SELECT @subject, UTC_TIMESTAMP(6) WHERE @subject IS NOT NULL
ON DUPLICATE KEY UPDATE authorized_at=UTC_TIMESTAMP(6), login_digest=NULL,
    login_until=NULL, code_digest=NULL, code_until=NULL;

UPDATE tblplatformmfa
SET encrypted_secret=NULL, enrollment_digest=NULL, enrollment_until=NULL, enrollment_sent=NULL
WHERE user_id=@subject AND enabled_at IS NULL;

UPDATE tblusersessions
SET revoked_at=UTC_TIMESTAMP(6)
WHERE user_id=@subject AND revoked_at IS NULL;

INSERT INTO tblauthenticationaudit (subject_user_id, event_type, outcome, reason)
SELECT @subject, 'PlatformEmailOtpAuthorized', 'Success', 'ApprovedProductionOperator'
WHERE @subject IS NOT NULL;

COMMIT;
SELECT IF(@subject IS NULL, 'REFUSED: owner ineligible; no method changed', 'PASS: email OTP authorized; pending enrollment and sessions invalidated') AS result;
