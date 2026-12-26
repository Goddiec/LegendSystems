using LegendSystems.API.Database;
using MySqlConnector;

namespace LegendSystems.API.Database.Migrations
{
    public sealed class V072_AddUserRegionalSettings
        : IDatabaseMigration, IDatabaseMigrationChecksum
    {
        public string Version => "072";
        public string Description => "Add user regional settings";

        private const string LanguageSql = @"
ALTER TABLE `tblusers`
MODIFY COLUMN `language` VARCHAR(500) NULL DEFAULT 'en';";

        private const string DateFormatSql = @"
ALTER TABLE `tblusers`
ADD COLUMN `date_format` VARCHAR(45) NULL DEFAULT 'yyyy-MM-dd'
AFTER `language`;";

        private const string TimeFormatSql = @"
ALTER TABLE `tblusers`
ADD COLUMN `time_format` VARCHAR(45) NULL DEFAULT '24'
AFTER `date_format`;";

        private const string ColumnExistsSql = @"
SELECT COUNT(*)
FROM INFORMATION_SCHEMA.COLUMNS
WHERE TABLE_SCHEMA = DATABASE()
  AND TABLE_NAME = 'tblusers'
  AND COLUMN_NAME = @column;";

        public async Task UpAsync(MySqlConnection connection)
        {
            await DatabaseMigrationService.ExecuteSqlAsync(connection, LanguageSql);

            if (!await ColumnExistsAsync(connection, "date_format"))
                await DatabaseMigrationService.ExecuteSqlAsync(connection, DateFormatSql);

            if (!await ColumnExistsAsync(connection, "time_format"))
                await DatabaseMigrationService.ExecuteSqlAsync(connection, TimeFormatSql);
        }

        private static async Task<bool> ColumnExistsAsync(
            MySqlConnection connection, string column)
        {
            using var command = new MySqlCommand(ColumnExistsSql, connection);
            command.Parameters.AddWithValue("@column", column);
            return System.Convert.ToInt64(await command.ExecuteScalarAsync()) > 0;
        }

        public string ChecksumContent =>
            LanguageSql + "\n" + DateFormatSql + "\n" + TimeFormatSql + "\n" + ColumnExistsSql;
    }
}
