using LegendSystems.API.Database;
using MySqlConnector;

namespace LegendSystems.API.Database.Migrations
{
    public sealed class V070_AddLocalUsernameToUserCompanies
        : IDatabaseMigration, IDatabaseMigrationChecksum
    {
        public string Version => "070";

        public string Description =>
            "Add local username to central company assignments";

        public async Task UpAsync(MySqlConnection connection)
        {
            const string checkSql = @"
                SELECT COUNT(*)
                FROM INFORMATION_SCHEMA.COLUMNS
                WHERE TABLE_SCHEMA = 'backoffice_auth'
                  AND TABLE_NAME = 'tblusercompanies'
                  AND COLUMN_NAME = 'local_username';";

            await using var command =
                new MySqlCommand(checkSql, connection);

            int columnExists = Convert.ToInt32(
                await command.ExecuteScalarAsync());

            if (columnExists > 0)
                return;

            const string alterSql = @"
                ALTER TABLE backoffice_auth.tblusercompanies
                ADD COLUMN local_username VARCHAR(100) NULL
                AFTER local_user_id;";

            await DatabaseMigrationService.ExecuteSqlAsync(
                connection,
                alterSql);
        }

        public string ChecksumContent => @"
VERSION: 070
DESCRIPTION: Add local username to central company assignments.

DATABASE:
- backoffice_auth

TABLES:
- tblusercompanies

COLUMNS:
- local_username: VARCHAR(100), nullable.

BEHAVIOUR:
- Checks the central authentication database explicitly.
- Adds the column only when it does not already exist.
- Preserves existing user assignments.
- Preserves local_user_id.
- Does not modify individual company tables.
";
    }
}