using MySqlConnector;

namespace LegendSystems.API.Database.Migrations
{
    public class V001_CreateMigrationTest :
    IDatabaseMigration,
    IDatabaseMigrationChecksum
    {
        public string Version => "001";

        public string Description =>
            "Create database migration test table";

        public async Task UpAsync(MySqlConnection connection)
        {
            const string sql = @"
                CREATE TABLE IF NOT EXISTS tblmigration_test
                (
                    id INT NOT NULL AUTO_INCREMENT,
                    description VARCHAR(255) DEFAULT NULL,
                    created_at DATETIME DEFAULT CURRENT_TIMESTAMP,
                    PRIMARY KEY (id)
                ) ENGINE=InnoDB;";

            await DatabaseMigrationService.ExecuteSqlAsync(
                connection, sql);
        }

        public string ChecksumContent => @"
    VERSION: 001
    DESCRIPTION: Create database migration test table
    OPERATION: CREATE TABLE
    TABLE: tblmigration_test
    COLUMNS:
        id INT AUTO_INCREMENT PRIMARY KEY
        description VARCHAR(255) NULL
        created_at DATETIME DEFAULT CURRENT_TIMESTAMP
";
    }
}