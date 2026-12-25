using System.Threading.Tasks;
using LegendSystems.API.Database;
using MySqlConnector;

namespace LegendSystems.API.Database.Migrations
{
    public sealed class V063_AddAllowedDashboards : IDatabaseMigration, IDatabaseMigrationChecksum
    {
        public string Version => "063";
        public string Description => "Add dashboard access assignments to dashboard configuration";

        public async Task UpAsync(MySqlConnection connection)
        {
            await DatabaseMigrationService.ExecuteSqlAsync(connection, @"
ALTER TABLE tbldashboardconfiguration
    ADD COLUMN allowed_dashboards LONGTEXT NULL AFTER fallback_dashboard;");

            await DatabaseMigrationService.ExecuteSqlAsync(connection, @"
UPDATE tbldashboardconfiguration
SET allowed_dashboards=JSON_ARRAY('Dashboard')
WHERE allowed_dashboards IS NULL OR TRIM(allowed_dashboards)='';");
        }

        public string ChecksumContent => @"
VERSION: 063
DESCRIPTION: Add dashboard access assignments to dashboard configuration.

- Adds allowed_dashboards JSON text to store explicitly assigned dashboards.
- Defaults existing configurations to the Welcome Dashboard only.
- Existing ERP permission checks remain mandatory and are not granted by assignment.
";
    }
}
