-- Run this read-only generator as a DBA. Fill in the existing account selected
-- by CURRENT_USER() and the exact company schema returned by DATABASE().
-- Review the generated statement before running it in a separate session.
SET @account_user = NULL;
SET @account_host = NULL;
SET @company_schema = NULL;

SELECT CONCAT(
    'GRANT SELECT, CREATE VIEW, DROP ON ',
    '`',
    CASE WHEN @@GLOBAL.partial_revokes
         THEN s.SCHEMA_NAME
         ELSE REPLACE(s.SCHEMA_NAME, '_', CONCAT(CHAR(92), '_')) END,
    '`.* TO ', QUOTE(u.User), '@', QUOTE(u.Host), ';'
) AS review_grant
FROM mysql.user AS u
JOIN information_schema.SCHEMATA AS s ON BINARY s.SCHEMA_NAME = BINARY @company_schema
WHERE BINARY u.User = BINARY @account_user AND BINARY u.Host = BINARY @account_host
  AND u.User REGEXP '^[A-Za-z0-9_.$-]{1,32}$'
  AND u.Host REGEXP '^[A-Za-z0-9_.:%-]{1,255}$'
  AND s.SCHEMA_NAME REGEXP '^[A-Za-z0-9_]{1,64}$'
  AND LOWER(s.SCHEMA_NAME) NOT IN ('mysql','information_schema','performance_schema','sys','backoffice_auth')
  AND u.User NOT IN ('mysql.infoschema','mysql.session','mysql.sys');
