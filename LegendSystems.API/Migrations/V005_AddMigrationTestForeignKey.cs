using MySqlConnector;

namespace LegendSystems.API.Database.Migrations
{
    public class V005_AddMigrationTestForeignKey :
        IDatabaseMigration,
        IDatabaseMigrationChecksum
    {
        public string Version => "005";

        public string Description =>
            "Create migration test details table with foreign key";

        public async Task UpAsync(MySqlConnection connection)
        {
            if (!await DatabaseMigrationService.TableExistsAsync(
                connection, "tblmigration_test_details"))
            {
                const string sql = @"
                    CREATE TABLE tblmigration_test_details
                    (
                        id INT NOT NULL AUTO_INCREMENT,
                        migration_test_id INT NOT NULL,
                        detail VARCHAR(255) DEFAULT NULL,
                        PRIMARY KEY (id),
                        INDEX idx_migration_test_id (migration_test_id),
                        CONSTRAINT fk_migration_test_details
                            FOREIGN KEY (migration_test_id)
                            REFERENCES tblmigration_test(id)
                            ON UPDATE CASCADE
                            ON DELETE RESTRICT
                    ) ENGINE=InnoDB;";

                await DatabaseMigrationService.ExecuteSqlAsync(
                    connection, sql);
            }
        }

        public string ChecksumContent => @"
    VERSION: 005
    DESCRIPTION: Create migration test details table with foreign key
    OPERATION: CREATE TABLE
    TABLE: tblmigration_test_details
    COLUMNS:
        id INT AUTO_INCREMENT PRIMARY KEY
        migration_test_id INT NOT NULL
        detail VARCHAR(255) NULL
    INDEX: idx_migration_test_id (migration_test_id)
    FOREIGN KEY: fk_migration_test_details
        REFERENCES tblmigration_test(id)
        ON UPDATE CASCADE
        ON DELETE RESTRICT
";
    }
}