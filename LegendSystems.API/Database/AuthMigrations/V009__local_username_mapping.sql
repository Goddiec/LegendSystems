-- Executed only by CentralAuthMigrationService after checking the column.
ALTER TABLE `tblusercompanies`
ADD COLUMN `local_username` VARCHAR(100) NULL AFTER `local_user_id`;
