using LegendSystems.API.Database;
using MySqlConnector;

namespace LegendSystems.API.Database.Migrations
{
    public sealed class V056_LearningCentre : IDatabaseMigration, IDatabaseMigrationChecksum
    {
        public string Version => "056";
        public string Description => "create learning centre tables and sample resources";

        public async Task UpAsync(MySqlConnection connection)
        {
            await DatabaseMigrationService.ExecuteSqlAsync(connection, @"
CREATE TABLE IF NOT EXISTS tbllearningcategory (
    category_id BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
    category_code VARCHAR(50) NOT NULL,
    category_name VARCHAR(120) NOT NULL,
    description VARCHAR(500) NULL,
    icon VARCHAR(50) NULL,
    display_order INT NOT NULL DEFAULT 0,
    is_active TINYINT(1) NOT NULL DEFAULT 1,
    created_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
    updated_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
    PRIMARY KEY (category_id),
    UNIQUE KEY uq_learning_category_code (category_code),
    KEY ix_learning_category_active_order (is_active, display_order)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci");

            await DatabaseMigrationService.ExecuteSqlAsync(connection, @"
CREATE TABLE IF NOT EXISTS tbllearningresource (
    resource_id BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
    category_id BIGINT UNSIGNED NOT NULL,
    resource_code VARCHAR(60) NOT NULL,
    title VARCHAR(200) NOT NULL,
    summary VARCHAR(1000) NULL,
    resource_type ENUM('GUIDE','PDF','VIDEO','IMAGE','LINK','CHECKLIST') NOT NULL DEFAULT 'GUIDE',
    content_html LONGTEXT NULL,
    file_name VARCHAR(255) NULL,
    file_path VARCHAR(1000) NULL,
    external_url VARCHAR(1000) NULL,
    mime_type VARCHAR(150) NULL,
    file_size_bytes BIGINT UNSIGNED NULL,
    estimated_minutes SMALLINT UNSIGNED NULL,
    difficulty ENUM('BEGINNER','INTERMEDIATE','ADVANCED') NOT NULL DEFAULT 'BEGINNER',
    version_no VARCHAR(30) NOT NULL DEFAULT '1.0',
    is_published TINYINT(1) NOT NULL DEFAULT 0,
    is_featured TINYINT(1) NOT NULL DEFAULT 0,
    display_order INT NOT NULL DEFAULT 0,
    created_by VARCHAR(100) NULL,
    updated_by VARCHAR(100) NULL,
    published_at DATETIME NULL,
    created_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
    updated_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
    PRIMARY KEY (resource_id),
    UNIQUE KEY uq_learning_resource_code (resource_code),
    KEY ix_learning_resource_category_published (category_id, is_published, display_order),
    CONSTRAINT fk_learning_resource_category
        FOREIGN KEY (category_id) REFERENCES tbllearningcategory(category_id)
        ON UPDATE CASCADE ON DELETE RESTRICT
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci");

            await DatabaseMigrationService.ExecuteSqlAsync(connection, @"
CREATE TABLE IF NOT EXISTS tbllearningroleaccess (
    access_id BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
    resource_id BIGINT UNSIGNED NOT NULL,
    role_code VARCHAR(100) NOT NULL,
    can_view TINYINT(1) NOT NULL DEFAULT 1,
    can_download TINYINT(1) NOT NULL DEFAULT 0,
    granted_by VARCHAR(100) NULL,
    created_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
    PRIMARY KEY (access_id),
    UNIQUE KEY uq_learning_resource_role (resource_id, role_code),
    KEY ix_learning_role_access (role_code, can_view),
    CONSTRAINT fk_learning_access_resource
        FOREIGN KEY (resource_id) REFERENCES tbllearningresource(resource_id)
        ON UPDATE CASCADE ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci");

            await DatabaseMigrationService.ExecuteSqlAsync(connection, @"
CREATE TABLE IF NOT EXISTS tbllearningprogress (
    progress_id BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
    resource_id BIGINT UNSIGNED NOT NULL,
    user_id VARCHAR(100) NOT NULL,
    status ENUM('NOT_STARTED','IN_PROGRESS','COMPLETED') NOT NULL DEFAULT 'NOT_STARTED',
    progress_percent TINYINT UNSIGNED NOT NULL DEFAULT 0,
    last_position_seconds INT UNSIGNED NULL,
    started_at DATETIME NULL,
    completed_at DATETIME NULL,
    last_accessed_at DATETIME NULL,
    updated_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
    PRIMARY KEY (progress_id),
    UNIQUE KEY uq_learning_progress_user_resource (user_id, resource_id),
    KEY ix_learning_progress_user_status (user_id, status),
    CONSTRAINT fk_learning_progress_resource
        FOREIGN KEY (resource_id) REFERENCES tbllearningresource(resource_id)
        ON UPDATE CASCADE ON DELETE CASCADE,
    CONSTRAINT chk_learning_progress_percent CHECK (progress_percent <= 100)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci");

            await DatabaseMigrationService.ExecuteSqlAsync(connection, @"
INSERT INTO tbllearningcategory
(category_code, category_name, description, icon, display_order, is_active)
VALUES
('GETTING_STARTED','Getting Started','First login, navigation, workspace and permissions.','book-open',1,1),
('SALES_CUSTOMERS','Sales & Customers','Customer maintenance, quotations, orders and invoices.','users',2,1),
('INVENTORY','Inventory & Products','Product setup, stock enquiries, movements and counts.','boxes',3,1),
('PURCHASING','Purchasing','Supplier purchasing, purchase orders and goods receipts.','truck',4,1),
('FINANCE','Finance','Cashbook, payments, receipts and financial controls.','wallet',5,1),
('REPORTS','Reports & Insights','Report filters, interpretation and exports.','chart-column',6,1)
ON DUPLICATE KEY UPDATE
category_name=VALUES(category_name), description=VALUES(description),
icon=VALUES(icon), display_order=VALUES(display_order), is_active=VALUES(is_active)");

            await DatabaseMigrationService.ExecuteSqlAsync(connection, @"
INSERT INTO tbllearningresource
(category_id, resource_code, title, summary, resource_type, external_url, estimated_minutes, difficulty, is_published, is_featured, display_order, published_at)
SELECT category_id, 'GUIDE-START-001', 'Your first day in BackOffice ERP',
'Understand the workspace, navigation, permissions and common actions.',
'GUIDE', NULL, 5, 'BEGINNER', 1, 1, 1, NOW()
FROM tbllearningcategory WHERE category_code='GETTING_STARTED'
ON DUPLICATE KEY UPDATE title=VALUES(title), summary=VALUES(summary), is_published=1");

            await DatabaseMigrationService.ExecuteSqlAsync(connection, @"
INSERT INTO tbllearningresource
(category_id, resource_code, title, summary, resource_type, external_url, estimated_minutes, difficulty, is_published, is_featured, display_order, published_at)
SELECT category_id, 'VIDEO-PUR-001', 'Create a purchase order and receive stock (Odoo example)',
'External ERP demonstration of purchase order creation, receiving stock and checking quantities.',
'VIDEO', 'https://www.youtube.com/watch?v=Sein_qkEp8g', 18, 'BEGINNER', 1, 1, 2, NOW()
FROM tbllearningcategory WHERE category_code='PURCHASING'
ON DUPLICATE KEY UPDATE title=VALUES(title), summary=VALUES(summary), external_url=VALUES(external_url), is_published=1");

            await DatabaseMigrationService.ExecuteSqlAsync(connection, @"
INSERT INTO tbllearningresource
(category_id, resource_code, title, summary, resource_type, external_url, estimated_minutes, difficulty, is_published, is_featured, display_order, published_at)
SELECT category_id, 'VIDEO-PUR-002', 'Purchase order, receipt and supplier invoice (Odoo 19 example)',
'External end-to-end purchasing demonstration from RFQ and purchase order to receipt and supplier invoice.',
'VIDEO', 'https://www.youtube.com/watch?v=bq69yB4bArM', 6, 'BEGINNER', 1, 0, 3, NOW()
FROM tbllearningcategory WHERE category_code='PURCHASING'
ON DUPLICATE KEY UPDATE title=VALUES(title), summary=VALUES(summary), external_url=VALUES(external_url), is_published=1");

            await DatabaseMigrationService.ExecuteSqlAsync(connection, @"
INSERT INTO tbllearningresource
(category_id, resource_code, title, summary, resource_type, external_url, estimated_minutes, difficulty, is_published, is_featured, display_order, published_at)
SELECT category_id, 'VIDEO-SALES-001', 'Sales order processing (SAP example)',
'External training course covering sales order processing and sales document structure.',
'VIDEO', 'https://www.classcentral.com/course/youtube-sap-s-4hana-sd-training-sales-order-processing-sap-s4-hana-sd-videos-119029', 41, 'INTERMEDIATE', 1, 0, 1, NOW()
FROM tbllearningcategory WHERE category_code='SALES_CUSTOMERS'
ON DUPLICATE KEY UPDATE title=VALUES(title), summary=VALUES(summary), external_url=VALUES(external_url), is_published=1");

            await DatabaseMigrationService.ExecuteSqlAsync(connection, @"
INSERT INTO tbllearningresource
(category_id, resource_code, title, summary, resource_type, external_url, estimated_minutes, difficulty, is_published, is_featured, display_order, published_at)
SELECT category_id, 'VIDEO-INV-001', 'Inventory management training course outline (SAP PDF)',
'Reference course outline covering goods receipts, stock transfers, physical inventory and goods issues.',
'LINK', 'https://cdn.training.sap.com/cdn/course-pdf/S4510_EN_Col26_CO_A4.pdf/G/EN/S4510/026', 30, 'INTERMEDIATE', 1, 0, 1, NOW()
FROM tbllearningcategory WHERE category_code='INVENTORY'
ON DUPLICATE KEY UPDATE title=VALUES(title), summary=VALUES(summary), external_url=VALUES(external_url), is_published=1");

            await DatabaseMigrationService.ExecuteSqlAsync(connection, @"
INSERT INTO tbllearningroleaccess (resource_id, role_code, can_view, can_download)
SELECT r.resource_id, roles.role_code, 1, 0
FROM tbllearningresource r
CROSS JOIN (
    SELECT 'STANDARD_USER' AS role_code
    UNION ALL SELECT 'ADMINISTRATOR'
) roles
WHERE 1 = 1
ON DUPLICATE KEY UPDATE can_view=VALUES(can_view), can_download=VALUES(can_download)");

        }

        public string ChecksumContent => @"
VERSION: 056
DESCRIPTION: create learning centre tables and sample resources
TABLES: tbllearningcategory, tbllearningresource, tbllearningroleaccess, tbllearningprogress
PURPOSE: create BackOffice ERP Learning Centre with categories, learning resources, role-based access and sample training resources
APPROVAL: does not use approvals";
    }
}
