using MySqlConnector;

namespace LegendSystems.API.Database.Migrations
{
    public class V008_UpdateMigrationTestData :
        IDatabaseMigration,
        IDatabaseMigrationChecksum
    {
        public string Version => "008";

        public string Description =>
            "Verify migration test data status";

        public async Task UpAsync(MySqlConnection connection)
        {
            const string sql = @"
                UPDATE tblmigration_test
                SET status = 'Verified'
                WHERE status = 'Active';";

            await DatabaseMigrationService.ExecuteSqlAsync(
                connection, sql);
        }

        public string ChecksumContent => @"
    VERSION: 008
    DESCRIPTION: Verify migration test data status
    OPERATION: UPDATE
    TABLE: tblmigration_test
    SET: status = 'Verified'
    WHERE: status = 'Active'
";
    }
}