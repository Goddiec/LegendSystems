using LegendSystems.API.Database;
using MySqlConnector;

namespace LegendSystems.API.Database.Migrations
{
    public sealed class V046_AddEmployeeUserAssignment : IDatabaseMigration, IDatabaseMigrationChecksum
    {
        public string Version => "046";

        public string Description => "Add unique BackOffice user-to-HR employee assignment";

        public async Task UpAsync(MySqlConnection connection)
        {
            // HR_ID stores tblbo_hr_employees.employee_number.
            // NULL means that a BackOffice user has not been assigned to an employee.
            // MySQL permits multiple NULL values in a unique index.

            const string duplicateCheckSql = @"
SELECT COUNT(*)
FROM
(
    SELECT TRIM(HR_ID) AS employee_number
    FROM tblusers
    WHERE NULLIF(TRIM(IFNULL(HR_ID, '')), '') IS NOT NULL
    GROUP BY TRIM(HR_ID)
    HAVING COUNT(*) > 1
) AS duplicate_assignments;";

            await using (var duplicateCheck = new MySqlCommand(duplicateCheckSql, connection))
            {
                var duplicateCount = Convert.ToInt32(
                    await duplicateCheck.ExecuteScalarAsync());

                if (duplicateCount > 0)
                {
                    throw new InvalidOperationException(
                        "Migration 046 cannot continue because one or more employee numbers " +
                        "are assigned to multiple BackOffice users in tblusers.HR_ID. " +
                        "Resolve the duplicate assignments, then run the migration again.");
                }
            }

            // Normalize legacy empty strings before enforcing uniqueness.
            const string normalizeSql = @"
UPDATE tblusers
SET HR_ID = NULL
WHERE TRIM(IFNULL(HR_ID, '')) = '';";

            await DatabaseMigrationService.ExecuteSqlAsync(connection, normalizeSql);

            // Ensure HR_ID is nullable so unassigned users can all have NULL.
            const string modifyColumnSql = @"
ALTER TABLE tblusers
    MODIFY HR_ID VARCHAR(45) NULL DEFAULT NULL;";

            await DatabaseMigrationService.ExecuteSqlAsync(connection, modifyColumnSql);

            // Add the unique index only when it does not already exist.
            const string indexExistsSql = @"
SELECT COUNT(*)
FROM information_schema.statistics
WHERE table_schema = DATABASE()
  AND table_name = 'tblusers'
  AND index_name = 'UX_tblusers_HR_ID';";

            int indexExists;
            await using (var indexCheck = new MySqlCommand(indexExistsSql, connection))
            {
                indexExists = Convert.ToInt32(await indexCheck.ExecuteScalarAsync());
            }

            if (indexExists == 0)
            {
                const string createIndexSql = @"
CREATE UNIQUE INDEX UX_tblusers_HR_ID
ON tblusers (HR_ID);";

                await DatabaseMigrationService.ExecuteSqlAsync(connection, createIndexSql);
            }
        }

        public string ChecksumContent => @"
VERSION: 046
DESCRIPTION: Unique BackOffice user-to-HR employee assignment.
- Uses tblusers.HR_ID to store tblbo_hr_employees.employee_number.
- Converts legacy blank HR_ID values to NULL for unassigned accounts.
- Keeps HR_ID nullable so multiple unassigned BackOffice users are supported.
- Checks for duplicate employee assignments before enforcing uniqueness.
- Adds UX_tblusers_HR_ID to prevent one employee number being linked to multiple users.
- Does not create, delete or modify BackOffice login accounts.
";
    }
}
