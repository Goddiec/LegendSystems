using System.Threading.Tasks;
using LegendSystems.API.Database;
using MySqlConnector;

namespace LegendSystems.API.Database.Migrations
{
    public sealed class V065_AddNotesToBomHeader : IDatabaseMigration, IDatabaseMigrationChecksum
    {
        public string Version => "065";

        public string Description => "Add notes field to BOM header";

        public async Task UpAsync(MySqlConnection connection)
        {
            // Leave the existing column untouched when it is already present.
            bool columnExists = await DatabaseMigrationService.ColumnExistsAsync(
                connection,
                "tblbomheader",
                "notes");

            if (columnExists)
                return;

            try
            {
                await DatabaseMigrationService.ExecuteSqlAsync(connection, @"
                    ALTER TABLE tblbomheader
                    ADD COLUMN notes TEXT NULL AFTER other_cost;");
            }
            catch (MySqlException ex) when (ex.Number == 1060)
            {
                // Another API instance may have added the column after the
                // existence check. Treat duplicate-column as already applied.
            }
        }

        public string ChecksumContent => @"
VERSION: 065
DESCRIPTION: Add notes field to BOM header.

TABLE:
- tblbomheader

COLUMN ADDED:
- notes TEXT NULL AFTER other_cost

BEHAVIOUR:
- Check whether tblbomheader.notes exists in the selected company database.
- Add the column only when it is missing.
- Treat MySQL duplicate-column error 1060 as already applied.
";
    }
}
