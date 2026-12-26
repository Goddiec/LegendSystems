using MySqlConnector;

namespace LegendSystems.API.Database.Migrations
{
    public class V006_ModifyMigrationTestDescription :
        IDatabaseMigration,
        IDatabaseMigrationChecksum
    {
        public string Version => "006";

        public string Description =>
            "Modify migration test description column";

        public async Task UpAsync(MySqlConnection connection)
        {
            const string sql = @"
                ALTER TABLE tblmigration_test
                MODIFY COLUMN description VARCHAR(500) DEFAULT NULL;";

            await DatabaseMigrationService.ExecuteSqlAsync(
                connection, sql);
        }

        public string ChecksumContent => @"
    VERSION: 006
    DESCRIPTION: Modify migration test description column
    OPERATION: ALTER TABLE
    TABLE: tblmigration_test
    COLUMN: description VARCHAR(500) DEFAULT NULL
";
    }
}