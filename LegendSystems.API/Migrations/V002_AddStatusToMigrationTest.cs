using MySqlConnector;

namespace LegendSystems.API.Database.Migrations
{
    public class V002_AddStatusToMigrationTest :
    IDatabaseMigration,
    IDatabaseMigrationChecksum
    {
        public string Version => "002";

        public string Description =>
            "Add status column to migration test table";

        public async Task UpAsync(MySqlConnection connection)
        {
            if (!await DatabaseMigrationService.ColumnExistsAsync(
                connection, "tblmigration_test", "status"))
            {
                const string sql = @"
                    ALTER TABLE tblmigration_test
                    ADD COLUMN status VARCHAR(30) DEFAULT 'Active';";

                await DatabaseMigrationService.ExecuteSqlAsync(
                    connection, sql);
            }
        }

        public string ChecksumContent => @"
    VERSION: 002
    DESCRIPTION: Add status column to migration test table
    OPERATION: ALTER TABLE
    TABLE: tblmigration_test
    COLUMN: status VARCHAR(30) DEFAULT 'Active'
";
    }
}