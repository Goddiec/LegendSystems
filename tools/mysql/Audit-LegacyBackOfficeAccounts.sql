-- Read-only inventory for a DBA. Run with visibility into all schemas and
-- accounts. Review both result sets and external application dependencies.
SET @legacy_accounts = JSON_ARRAY(
    'backoffice_auth_app', 'backoffice_auth_migrator', 'backoffice_auth_operator',
    'backoffice_auth_test', 'backoffice_company_migrator', 'backoffice_intelligence_demo',
    'backoffice_migration', 'backoffice_test', 'bo_operational', 'bo_provisioner'
);

SELECT u.User, u.Host, u.account_locked,
       CONCAT('SHOW GRANTS FOR ', QUOTE(u.User), '@', QUOTE(u.Host), ';') AS review_grants
FROM mysql.user AS u
WHERE JSON_CONTAINS(@legacy_accounts, JSON_QUOTE(u.User))
ORDER BY u.User, u.Host;

WITH object_definers AS (
    SELECT 'VIEW' AS object_type, TABLE_SCHEMA AS object_schema, TABLE_NAME AS object_name, DEFINER
    FROM information_schema.VIEWS
    UNION ALL
    SELECT ROUTINE_TYPE, ROUTINE_SCHEMA, ROUTINE_NAME, DEFINER FROM information_schema.ROUTINES
    UNION ALL
    SELECT 'TRIGGER', TRIGGER_SCHEMA, TRIGGER_NAME, DEFINER FROM information_schema.TRIGGERS
    UNION ALL
    SELECT 'EVENT', EVENT_SCHEMA, EVENT_NAME, DEFINER FROM information_schema.EVENTS
)
SELECT u.User, u.Host, d.object_type, d.object_schema, d.object_name
FROM mysql.user AS u
JOIN object_definers AS d ON BINARY d.DEFINER = BINARY CONCAT(u.User, '@', u.Host)
WHERE JSON_CONTAINS(@legacy_accounts, JSON_QUOTE(u.User))
ORDER BY u.User, u.Host, d.object_schema, d.object_type, d.object_name;

SELECT PROCESSLIST_USER AS connected_user, PROCESSLIST_HOST AS client_host, COUNT(*) AS open_sessions
FROM performance_schema.threads
WHERE JSON_CONTAINS(@legacy_accounts, JSON_QUOTE(PROCESSLIST_USER))
GROUP BY PROCESSLIST_USER, PROCESSLIST_HOST;

-- Inventory alone cannot establish that an account is unused. After migrating
-- definers and reviewing application, deployment, scheduled job and backup
-- settings, an authorized DBA can retire one exact account at a time.
-- ALTER USER 'reviewed_application_account'@'reviewed_host' ACCOUNT LOCK;
-- After monitoring and verifying rollback readiness, review separately:
-- DROP USER 'reviewed_application_account'@'reviewed_host';

-- Enter the installation account username after confirming it from secure
-- configuration. All host variants of that username are excluded. Leave NULL
-- to suppress retirement statements. These statements are output for review.
SET @installation_account = NULL;

WITH object_definers AS (
    SELECT DEFINER FROM information_schema.VIEWS
    UNION ALL SELECT DEFINER FROM information_schema.ROUTINES
    UNION ALL SELECT DEFINER FROM information_schema.TRIGGERS
    UNION ALL SELECT DEFINER FROM information_schema.EVENTS
)
SELECT u.User, u.Host,
       CONCAT('ALTER USER ', QUOTE(u.User), '@', QUOTE(u.Host), ' ACCOUNT LOCK;') AS review_lock,
       CONCAT('DROP USER ', QUOTE(u.User), '@', QUOTE(u.Host), ';') AS review_removal
FROM mysql.user AS u
WHERE NULLIF(TRIM(@installation_account), '') IS NOT NULL
  AND BINARY u.User <> BINARY @installation_account
  AND JSON_CONTAINS(@legacy_accounts, JSON_QUOTE(u.User))
  AND NOT EXISTS (
      SELECT 1 FROM object_definers AS d
      WHERE BINARY d.DEFINER = BINARY CONCAT(u.User, '@', u.Host)
  )
  AND NOT EXISTS (
      SELECT 1 FROM performance_schema.threads AS t
      WHERE BINARY t.PROCESSLIST_USER = BINARY u.User
  )
ORDER BY u.User, u.Host;