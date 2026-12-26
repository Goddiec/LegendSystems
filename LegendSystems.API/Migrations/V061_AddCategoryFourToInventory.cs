using System.Threading.Tasks;
using LegendSystems.API.Database;
using MySqlConnector;

namespace LegendSystems.API.Database.Migrations
{
    public sealed class V061_AddCategoryFourToInventory : IDatabaseMigration, IDatabaseMigrationChecksum
    {
        public string Version => "061";

        public string Description => "Add fourth category to inventory (safe if already present)";

        public async Task UpAsync(MySqlConnection connection)
        {
            // Check the selected company database. This makes the migration safe
            // when cate_Four was added manually or by an earlier deployment.
            const string columnExistsSql = @"
                SELECT COUNT(*)
                FROM information_schema.COLUMNS
                WHERE TABLE_SCHEMA = DATABASE()
                  AND TABLE_NAME = 'tblinventory'
                  AND COLUMN_NAME = 'cate_Four';";

            await using (var checkCommand = new MySqlCommand(columnExistsSql, connection))
            {
                var result = await checkCommand.ExecuteScalarAsync();
                var columnExists = System.Convert.ToInt32(result) > 0;

                if (columnExists)
                {
                    // Column is already present; allow the migration runner
                    // to complete and record version 061.
                    return;
                }
            }

            try
            {
                await DatabaseMigrationService.ExecuteSqlAsync(connection, @"
                    ALTER TABLE tblinventory
                    ADD COLUMN cate_Four VARCHAR(4) NULL DEFAULT '001';");
            }
            catch (MySqlException ex) when (ex.Number == 1060)
            {
                // Another application instance may have added the column
                // after the information_schema check. Ignore only this case.
            }
        }

        public string ChecksumContent => @"
VERSION: 061
DESCRIPTION: Add fourth category to inventory (safe if already present).

TABLE:
- tblinventory

COLUMN:
- cate_Four VARCHAR(4) NULL DEFAULT '001'

BEHAVIOUR:
- Check the selected company database for cate_Four.
- Add the column only when it does not already exist.
- Treat MySQL duplicate-column error 1060 as already applied.
- Allow the migration runner to record version 061 after successful completion.
";
    }
}
