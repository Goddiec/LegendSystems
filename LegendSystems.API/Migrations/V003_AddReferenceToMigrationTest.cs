using MySqlConnector;

namespace LegendSystems.API.Database.Migrations
{
    public class V003_AddReferenceToMigrationTest :
        IDatabaseMigration,
        IDatabaseMigrationChecksum
    {
        public string Version => "003";

        public string Description =>
            "Add reference column to migration test table";

        public async Task UpAsync(MySqlConnection connection)
        {
            if (!await DatabaseMigrationService.ColumnExistsAsync(
                connection, "tblmigration_test", "reference"))
            {
                const string sql = @"
                    ALTER TABLE tblmigration_test
                    ADD COLUMN reference VARCHAR(100) DEFAULT NULL;";

                await DatabaseMigrationService.ExecuteSqlAsync(
                    connection, sql);
            }
        }

        public string ChecksumContent => @"
    VERSION: 003
    DESCRIPTION: Add reference column to migration test table
    OPERATION: ALTER TABLE
    TABLE: tblmigration_test
    COLUMN: reference VARCHAR(100) DEFAULT NULL
";
    }
}