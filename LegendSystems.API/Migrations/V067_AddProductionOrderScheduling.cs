using LegendSystems.API.Database;
using MySqlConnector;

namespace LegendSystems.API.Database.Migrations
{
    /// <summary>
    /// Production order scheduling with multiple BOMs and immutable component snapshots.
    /// All schedule timestamps are stored in UTC.
    /// </summary>
    public sealed class V067_AddProductionOrderScheduling : IDatabaseMigration, IDatabaseMigrationChecksum
    {
        public string Version => "067";
        public string Description => "Add production order scheduling, multiple BOMs and component snapshots";

        public async Task UpAsync(MySqlConnection connection)
        {
            await DatabaseMigrationService.ExecuteSqlAsync(connection, @"
CREATE TABLE IF NOT EXISTS tblproductionheader
(
    ID BIGINT NOT NULL AUTO_INCREMENT,
    production_no VARCHAR(30) NOT NULL,
    store VARCHAR(3) NOT NULL,
    order_type VARCHAR(30) NOT NULL DEFAULT 'Make to Stock',
    source_reference VARCHAR(100) NULL,
    planned_quantity DECIMAL(19,4) NOT NULL DEFAULT 0,
    planned_start_utc DATETIME NOT NULL,
    expected_completion_utc DATETIME NOT NULL,
    actual_start_utc DATETIME NULL,
    actual_completion_utc DATETIME NULL,
    status VARCHAR(20) NOT NULL DEFAULT 'Draft',
    priority VARCHAR(20) NOT NULL DEFAULT 'Normal',
    scheduling_method VARCHAR(12) NOT NULL DEFAULT 'Forward',
    assigned_to VARCHAR(100) NULL,
    notes TEXT NULL,
    created_by VARCHAR(100) NULL,
    created_at_utc DATETIME NOT NULL DEFAULT (UTC_TIMESTAMP()),
    updated_at_utc DATETIME NOT NULL DEFAULT (UTC_TIMESTAMP()),
    PRIMARY KEY (ID),
    UNIQUE KEY uq_production_no (production_no),
    KEY ix_production_status_due (status, expected_completion_utc),
    KEY ix_production_store_start (store, planned_start_utc)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;");

            await DatabaseMigrationService.ExecuteSqlAsync(connection, @"
CREATE TABLE IF NOT EXISTS tblproductionboms
(
    ID BIGINT NOT NULL AUTO_INCREMENT,
    production_id BIGINT NOT NULL,
    bom_code VARCHAR(50) NOT NULL,
    finished_item VARCHAR(45) NOT NULL,
    finished_description VARCHAR(500) NULL,
    output_unit VARCHAR(20) NULL,
    batch_quantity DECIMAL(19,4) NOT NULL,
    bom_description VARCHAR(500) NULL,
    created_at_utc DATETIME NOT NULL DEFAULT (UTC_TIMESTAMP()),
    PRIMARY KEY (ID),
    UNIQUE KEY uq_production_bom (production_id, bom_code),
    KEY ix_productionboms_bom (bom_code),
    CONSTRAINT fk_productionboms_header
        FOREIGN KEY (production_id) REFERENCES tblproductionheader(ID)
        ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;");

            await DatabaseMigrationService.ExecuteSqlAsync(connection, @"
CREATE TABLE IF NOT EXISTS tblproductionlines
(
    ID BIGINT NOT NULL AUTO_INCREMENT,
    production_bom_id BIGINT NOT NULL,
    line_num INT NOT NULL DEFAULT 0,
    item_code VARCHAR(45) NOT NULL,
    description VARCHAR(500) NULL,
    unit VARCHAR(20) NULL,
    bom_quantity DECIMAL(19,4) NOT NULL DEFAULT 0,
    required_quantity DECIMAL(19,4) NOT NULL DEFAULT 0,
    issued_quantity DECIMAL(19,4) NOT NULL DEFAULT 0,
    actual_quantity DECIMAL(19,4) NOT NULL DEFAULT 0,
    average_cost DECIMAL(19,4) NOT NULL DEFAULT 0,
    last_cost DECIMAL(19,4) NOT NULL DEFAULT 0,
    PRIMARY KEY (ID),
    KEY ix_productionlines_bom (production_bom_id),
    KEY ix_productionlines_item (item_code),
    CONSTRAINT fk_productionlines_bom
        FOREIGN KEY (production_bom_id) REFERENCES tblproductionboms(ID)
        ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;");

            await DatabaseMigrationService.ExecuteSqlAsync(connection, @"
CREATE TABLE IF NOT EXISTS tblproductionnotifications
(
    ID BIGINT NOT NULL AUTO_INCREMENT,
    production_id BIGINT NOT NULL,
    notification_type VARCHAR(30) NOT NULL,
    message VARCHAR(500) NOT NULL,
    created_at_utc DATETIME NOT NULL DEFAULT (UTC_TIMESTAMP()),
    PRIMARY KEY (ID),
    UNIQUE KEY uq_production_notification (production_id, notification_type),
    CONSTRAINT fk_productionnotifications_header
        FOREIGN KEY (production_id) REFERENCES tblproductionheader(ID)
        ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;");
        }

        public string ChecksumContent => @"
VERSION: 067
DESCRIPTION: Production order scheduling, multiple BOMs and component snapshots.

TABLES:
- tblproductionheader: production order, store, planned start, expected completion,
  actual start/completion, status, priority, forward/backward scheduling method, assignee and audit fields.
- tblproductionboms: multiple BOMs attached to one production order and output quantity.
- tblproductionlines: immutable snapshot of BOM component requirements and costs.
- tblproductionnotifications: deduplicated production schedule notification events.

BEHAVIOUR:
- All schedule timestamps are stored in UTC.
- One production order can contain multiple BOMs.
- BOM components are snapshotted when each BOM is attached.
- Header deletion cascades to its BOMs, lines and notification events.
- No inventory quantities or financial transactions are posted by this migration.
";
    }
}
