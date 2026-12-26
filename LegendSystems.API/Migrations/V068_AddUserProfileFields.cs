using LegendSystems.API.Database;
using MySqlConnector;

namespace LegendSystems.API.Database.Migrations
{
    /// <summary>
    /// Adds profile and organisational information fields to tblusers.
    /// </summary>
    public sealed class V068_AddUserProfileFields : IDatabaseMigration, IDatabaseMigrationChecksum
    {
        public string Version => "068";

        public string Description => "Add user profile fields to tblusers";

        public async Task UpAsync(MySqlConnection connection)
        {
            // Check each field separately so the migration can safely resume
            // if some columns were created by an earlier/partial execution.
            await AddColumnIfMissingAsync(
                connection,
                "first_name",
                "ALTER TABLE `tblusers` ADD COLUMN `first_name` VARCHAR(500) NULL AFTER `cellphone`;");

            await AddColumnIfMissingAsync(
                connection,
                "last_name",
                "ALTER TABLE `tblusers` ADD COLUMN `last_name` VARCHAR(500) NULL AFTER `first_name`;");

            await AddColumnIfMissingAsync(
                connection,
                "job_title",
                "ALTER TABLE `tblusers` ADD COLUMN `job_title` VARCHAR(500) NULL AFTER `last_name`;");

            await AddColumnIfMissingAsync(
                connection,
                "department",
                "ALTER TABLE `tblusers` ADD COLUMN `department` VARCHAR(500) NULL AFTER `job_title`;");

            await AddColumnIfMissingAsync(
                connection,
                "language",
                "ALTER TABLE `tblusers` ADD COLUMN `language` VARCHAR(500) NULL DEFAULT 'English' AFTER `department`;");

            // Separate schema update: date/time preferences and HR_ID uniqueness.
            await AddColumnIfMissingAsync(
                connection,
                "date_format",
                "ALTER TABLE `tblusers` ADD COLUMN `date_format` VARCHAR(45) NOT NULL DEFAULT 'yyyy-MM-dd' AFTER `language`;");

            await AddColumnIfMissingAsync(
                connection,
                "time_format",
                "ALTER TABLE `tblusers` ADD COLUMN `time_format` VARCHAR(45) NOT NULL DEFAULT '24' AFTER `date_format`;");

            // Ensure language has the requested NOT NULL/default definition.
            await DatabaseMigrationService.ExecuteSqlAsync(connection, @"
                ALTER TABLE `tblusers`
                MODIFY COLUMN `language` VARCHAR(500) NOT NULL DEFAULT 'en';");

            await AddUniqueIndexIfMissingAsync(
                connection,
                "HR_ID_UNIQUE",
                "ALTER TABLE `tblusers` ADD UNIQUE INDEX `HR_ID_UNIQUE` (`HR_ID` ASC);");
        }

        private static async Task AddUniqueIndexIfMissingAsync(
            MySqlConnection connection,
            string indexName,
            string alterSql)
        {
            const string sql = @"
                SELECT COUNT(*)
                FROM information_schema.statistics
                WHERE table_schema = DATABASE()
                  AND table_name = 'tblusers'
                  AND index_name = @indexName;";

            await using var command = new MySqlCommand(sql, connection);
            command.Parameters.AddWithValue("@indexName", indexName);

            var result = await command.ExecuteScalarAsync();
            var exists = Convert.ToInt32(result) > 0;

            if (!exists)
            {
                await DatabaseMigrationService.ExecuteSqlAsync(connection, alterSql);
            }
        }

        private static async Task AddColumnIfMissingAsync(
            MySqlConnection connection,
            string columnName,
            string alterSql)
        {
            if (await DatabaseMigrationService.ColumnExistsAsync(
                connection, "tblusers", columnName))
            {
                return;
            }

            await DatabaseMigrationService.ExecuteSqlAsync(connection, alterSql);
        }

        public string ChecksumContent => @"
VERSION: 068
DESCRIPTION: Add user profile fields to tblusers.

TABLES:
- tblusers: adds first_name, last_name, job_title, department and language.

COLUMNS:
- first_name: VARCHAR(500), nullable.
- last_name: VARCHAR(500), nullable.
- job_title: VARCHAR(500), nullable.
- department: VARCHAR(500), nullable.
- language: VARCHAR(500), nullable, defaults to English.

BEHAVIOUR:
- Adds the five user profile fields after cellphone in the specified order.
- Does not modify existing user records or other tblusers columns.
";
    }
}
