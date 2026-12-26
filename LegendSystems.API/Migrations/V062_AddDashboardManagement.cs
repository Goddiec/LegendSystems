using System.Threading.Tasks;
using LegendSystems.API.Database;
using MySqlConnector;

namespace LegendSystems.API.Database.Migrations
{
    public sealed class V062_AddDashboardManagement : IDatabaseMigration, IDatabaseMigrationChecksum
    {
        public string Version => "062";

        public string Description => "Add dashboard management configuration and audit tables";

        public async Task UpAsync(MySqlConnection connection)
        {
            await DatabaseMigrationService.ExecuteSqlAsync(connection, @"
CREATE TABLE IF NOT EXISTS tbldashboardconfiguration (
    id BIGINT NOT NULL AUTO_INCREMENT,
    scope_type ENUM('company','role','user') NOT NULL,
    scope_target VARCHAR(64) NOT NULL DEFAULT '0',
    default_dashboard VARCHAR(80) NOT NULL DEFAULT 'Dashboard',
    fallback_dashboard VARCHAR(80) NOT NULL DEFAULT 'Dashboard',
    remember_last TINYINT(1) NOT NULL DEFAULT 0,
    inherit_role TINYINT(1) NOT NULL DEFAULT 1,
    default_period VARCHAR(20) NOT NULL DEFAULT 'this-month',
    default_store VARCHAR(20) NOT NULL DEFAULT '',
    refresh_interval INT NOT NULL DEFAULT 0,
    dashboard_layout VARCHAR(20) NOT NULL DEFAULT 'standard',
    quick_links TINYINT(1) NOT NULL DEFAULT 1,
    show_alerts TINYINT(1) NOT NULL DEFAULT 1,
    updated_by VARCHAR(100) NOT NULL DEFAULT '',
    updated_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
    PRIMARY KEY (id),
    UNIQUE KEY uq_dashboard_scope (scope_type, scope_target)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;");

            await DatabaseMigrationService.ExecuteSqlAsync(connection, @"
CREATE TABLE IF NOT EXISTS tbldashboardconfigurationaudit (
    id BIGINT NOT NULL AUTO_INCREMENT,
    scope_type ENUM('company','role','user') NOT NULL,
    scope_target VARCHAR(64) NOT NULL DEFAULT '0',
    action_name VARCHAR(30) NOT NULL,
    configuration_json LONGTEXT NULL,
    changed_by VARCHAR(100) NOT NULL DEFAULT '',
    changed_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
    PRIMARY KEY (id),
    KEY ix_dashboard_audit_changed_at (changed_at),
    KEY ix_dashboard_audit_scope (scope_type, scope_target)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;");
        }

        public string ChecksumContent => @"
VERSION: 062
DESCRIPTION: Add dashboard management configuration and audit tables.

TABLES CREATED:
- tbldashboardconfiguration
- tbldashboardconfigurationaudit

FEATURES:
- Store company, role and individual-user dashboard configuration.
- Store default and fallback dashboards.
- Store remember-last-page and role-inheritance settings.
- Store default reporting period, store, refresh interval and layout.
- Store quick-link and alert preferences.
- Audit dashboard configuration changes with the configuration JSON snapshot.
- Use IF NOT EXISTS so the migration is safe when the tables already exist.
";
    }
}
