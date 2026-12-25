using LegendSystems.API.Database;
using MySqlConnector;

namespace LegendSystems.API.Database.Migrations;

public sealed class V079_CreateEmailSettings
    : IDatabaseMigration, IDatabaseMigrationChecksum
{
    public string Version => "079";

    public string Description =>
        "Create company email settings table";

    private const string Sql = @"
        CREATE TABLE IF NOT EXISTS `tblemailsettings` (
            `id` INT NOT NULL AUTO_INCREMENT,
            `email_enabled` TINYINT(1) NOT NULL DEFAULT '0',
            `sender_name` VARCHAR(200) DEFAULT '',
            `from_email` VARCHAR(255) DEFAULT '',
            `smtp_server` VARCHAR(255) DEFAULT '',
            `smtp_port` INT NOT NULL DEFAULT '587',
            `smtp_username` VARCHAR(255) DEFAULT '',
            `smtp_password` TEXT,
            `smtp_encryption` VARCHAR(20) NOT NULL DEFAULT 'STARTTLS',
            `default_subject` VARCHAR(500) DEFAULT '',
            `default_body` TEXT,
            `updated_by` VARCHAR(100) DEFAULT '',
            `updated_at` DATETIME DEFAULT CURRENT_TIMESTAMP
                ON UPDATE CURRENT_TIMESTAMP,
            PRIMARY KEY (`id`)
        ) ENGINE=InnoDB
          DEFAULT CHARSET=utf8mb4
          COLLATE=utf8mb4_0900_ai_ci;
    ";

    public string ChecksumContent => Sql;

    public Task UpAsync(MySqlConnection connection)
        => DatabaseMigrationService.ExecuteSqlAsync(
            connection, Sql);
}