USE backoffice_auth;

START TRANSACTION;

UPDATE tblusercompanies
SET local_username = 'admin'
WHERE user_id = 5
AND company_id IN (1, 2);

COMMIT;