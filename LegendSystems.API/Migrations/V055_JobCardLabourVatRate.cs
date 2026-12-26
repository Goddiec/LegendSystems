using LegendSystems.API.Database;
using MySqlConnector;

namespace LegendSystems.API.Database.Migrations
{
    public sealed class V055_JobCardLabourVatRate : IDatabaseMigration, IDatabaseMigrationChecksum
    {
        public string Version => "055";
        public string Description => "alter table tblbo_jobcardlabour";

        public async Task UpAsync(MySqlConnection connection)
        {
            await DatabaseMigrationService.ExecuteSqlAsync(connection, @"
ALTER TABLE tblbo_jobcardlabour
    ADD COLUMN VatRate DECIMAL(9,3) NOT NULL DEFAULT 0 AFTER HourlyRate;");

        }

        public string ChecksumContent => @"
VERSION: 055
DESCRIPTION: alter table tblbo_jobcardlabour
TABLES: tblbo_jobcardlabour
PURPOSE: save jobcard settings
APPROVAL: does not use approvals";
    }
}