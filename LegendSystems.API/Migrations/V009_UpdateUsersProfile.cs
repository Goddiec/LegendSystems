
using LegendSystems.API.Database;
using MySqlConnector;

namespace LegendSystems.API.Database.Migrations
{
    public class V009_UpdateUsersProfile :
        IDatabaseMigration,
        IDatabaseMigrationChecksum
    {
        public string Version => "009";

        public string Description =>
            "Add profile fields to tblusers";

        public async Task UpAsync(MySqlConnection connection)
        {
            if (!await DatabaseMigrationService.ColumnExistsAsync(
                connection, "tblusers", "first_name"))
            {
                await DatabaseMigrationService.ExecuteSqlAsync(
                    connection,
                    "ALTER TABLE tblusers ADD COLUMN first_name VARCHAR(100) DEFAULT NULL;");
            }

            if (!await DatabaseMigrationService.ColumnExistsAsync(
                connection, "tblusers", "last_name"))
            {
                await DatabaseMigrationService.ExecuteSqlAsync(
                    connection,
                    "ALTER TABLE tblusers ADD COLUMN last_name VARCHAR(100) DEFAULT NULL;");
            }

            if (!await DatabaseMigrationService.ColumnExistsAsync(
                connection, "tblusers", "job_title"))
            {
                await DatabaseMigrationService.ExecuteSqlAsync(
                    connection,
                    "ALTER TABLE tblusers ADD COLUMN job_title VARCHAR(150) DEFAULT NULL;");
            }

            if (!await DatabaseMigrationService.ColumnExistsAsync(
                connection, "tblusers", "department"))
            {
                await DatabaseMigrationService.ExecuteSqlAsync(
                    connection,
                    "ALTER TABLE tblusers ADD COLUMN department VARCHAR(150) DEFAULT NULL;");
            }

            if (!await DatabaseMigrationService.ColumnExistsAsync(
                connection, "tblusers", "language"))
            {
                await DatabaseMigrationService.ExecuteSqlAsync(
                    connection,
                    "ALTER TABLE tblusers ADD COLUMN language VARCHAR(10) NOT NULL DEFAULT 'en';");
            }

            if (!await DatabaseMigrationService.ColumnExistsAsync(
                connection, "tblusers", "date_format"))
            {
                await DatabaseMigrationService.ExecuteSqlAsync(
                    connection,
                    "ALTER TABLE tblusers ADD COLUMN date_format VARCHAR(30) NOT NULL DEFAULT 'yyyy-MM-dd';");
            }

            if (!await DatabaseMigrationService.ColumnExistsAsync(
                connection, "tblusers", "time_format"))
            {
                await DatabaseMigrationService.ExecuteSqlAsync(
                    connection,
                    "ALTER TABLE tblusers ADD COLUMN time_format VARCHAR(5) NOT NULL DEFAULT '24';");
            }

            
        }

        public string ChecksumContent => @"
    VERSION: 009
    DESCRIPTION: Add profile fields to tblusers
    OPERATION: ALTER TABLE
    TABLE: tblusers
    ADD:
        first_name VARCHAR(100) NULL
        last_name VARCHAR(100) NULL
        job_title VARCHAR(150) NULL
        department VARCHAR(150) NULL
        language VARCHAR(10) NOT NULL DEFAULT 'en'
        date_format VARCHAR(30) NOT NULL DEFAULT 'yyyy-MM-dd'
        time_format VARCHAR(5) NOT NULL DEFAULT '24'
";
    }
}
