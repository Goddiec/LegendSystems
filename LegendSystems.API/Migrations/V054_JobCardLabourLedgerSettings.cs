using LegendSystems.API.Database;
using MySqlConnector;

namespace LegendSystems.API.Database.Migrations
{
    public sealed class V054_JobCardLabourLedgerSettings : IDatabaseMigration, IDatabaseMigrationChecksum
    {
        public string Version => "054";
        public string Description => "Create service job cards with approval workflow linkage";

        public async Task UpAsync(MySqlConnection connection)
        {
            await DatabaseMigrationService.ExecuteSqlAsync(connection, @"
CREATE TABLE IF NOT EXISTS tblbo_jobcardsettings
(
    Store VARCHAR(3) NOT NULL,
    LabourLedgerAccount VARCHAR(50) NOT NULL,
    UpdatedBy VARCHAR(100) NULL,
    UpdatedAt DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
    PRIMARY KEY (Store),
    KEY IX_tblbo_jobcardsettings_LabourLedgerAccount (LabourLedgerAccount)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;");

        }

        public string ChecksumContent => @"
VERSION: 054
DESCRIPTION: Create service job cards Settings Table
TABLES: tblbo_jobcardsettings
PURPOSE: save jobcard settings
APPROVAL: does not use approvals";
    }
}
