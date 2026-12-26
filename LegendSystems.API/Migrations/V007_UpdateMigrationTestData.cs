using MySqlConnector;

namespace LegendSystems.API.Database.Migrations
{
    public class V007_UpdateMigrationTestData :
        IDatabaseMigration,
        IDatabaseMigrationChecksum
    {
        public string Version => "007";

        public string Description =>
            "Update migration test records status to Verified";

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
    VERSION: 007
    DESCRIPTION: Update migration test records status to Verified
    OPERATION: UPDATE
    TABLE: tblmigration_test
    SET: status = 'Verified'
    WHERE: status = 'Active'
";
    }
}