using LegendSystems.API.Database;
using MySqlConnector;

namespace LegendSystems.API.Database.Migrations
{
    public class V013_AddAccountsReceivableIndexes :
        IDatabaseMigration,
        IDatabaseMigrationChecksum
    {
        public string Version => "013";

        public string Description =>
            "Add store region column";

        public async Task UpAsync(MySqlConnection connection)
        {
            const string sql = @"
ALTER TABLE `tblmultistore`
ADD COLUMN `storeRegion` VARCHAR(45) NULL DEFAULT 'Gauteng'
AFTER `estimated_cost`;";

            await DatabaseMigrationService.ExecuteSqlAsync(
                connection, sql);
        }

        public string ChecksumContent => @"
VERSION: 013
DESCRIPTION: Add store region column
TABLE: tblmultistore
OPERATION: ADD COLUMN storeRegion VARCHAR(45) NULL DEFAULT 'Gauteng'
";
    }
}