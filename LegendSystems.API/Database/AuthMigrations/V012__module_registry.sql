CREATE TABLE IF NOT EXISTS tblmodulecategories (
    id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
    category_name VARCHAR(100) NOT NULL UNIQUE,
    display_order INT NOT NULL DEFAULT 0
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

CREATE TABLE IF NOT EXISTS tblmodules (
    id BIGINT NOT NULL AUTO_INCREMENT,
    module_code VARCHAR(32) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
    module_name VARCHAR(150) NOT NULL,
    description VARCHAR(500) NULL,
    category_id BIGINT NULL,
    display_order INT NOT NULL DEFAULT 0,
    is_active TINYINT(1) NOT NULL DEFAULT 1,
    created_at DATETIME DEFAULT CURRENT_TIMESTAMP,
    updated_at DATETIME DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
    PRIMARY KEY (id),
    UNIQUE KEY uq_module_code (module_code),
    FOREIGN KEY (category_id) REFERENCES tblmodulecategories(id)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

INSERT INTO tblmodulecategories (category_name, display_order) VALUES
('Core ERP',10),('Operations',20),('Finance & Analytics',30),('Communication',40)
ON DUPLICATE KEY UPDATE id=id;

INSERT INTO tblmodules (module_code,module_name,category_id,display_order)
SELECT 'inventory','Inventory',id,10 FROM tblmodulecategories WHERE category_name='Core ERP'
ON DUPLICATE KEY UPDATE tblmodules.id=tblmodules.id;

INSERT INTO tblmodules (module_code,module_name,category_id,display_order)
SELECT 'customers','Customers',id,20 FROM tblmodulecategories WHERE category_name='Core ERP'
ON DUPLICATE KEY UPDATE tblmodules.id=tblmodules.id;

INSERT INTO tblmodules (module_code,module_name,category_id,display_order)
SELECT 'suppliers','Suppliers',id,30 FROM tblmodulecategories WHERE category_name='Core ERP'
ON DUPLICATE KEY UPDATE tblmodules.id=tblmodules.id;

INSERT INTO tblmodules (module_code,module_name,category_id,display_order)
SELECT 'accounting','Accounting',id,40 FROM tblmodulecategories WHERE category_name='Core ERP'
ON DUPLICATE KEY UPDATE tblmodules.id=tblmodules.id;

INSERT INTO tblmodules (module_code,module_name,category_id,display_order)
SELECT 'pos','Point of Sale',id,50 FROM tblmodulecategories WHERE category_name='Operations'
ON DUPLICATE KEY UPDATE tblmodules.id=tblmodules.id;

INSERT INTO tblmodules (module_code,module_name,category_id,display_order)
SELECT 'stores','Multi-store',id,60 FROM tblmodulecategories WHERE category_name='Operations'
ON DUPLICATE KEY UPDATE tblmodules.id=tblmodules.id;

INSERT INTO tblmodules (module_code,module_name,category_id,display_order)
SELECT 'manufacturing','Manufacturing',id,70 FROM tblmodulecategories WHERE category_name='Operations'
ON DUPLICATE KEY UPDATE tblmodules.id=tblmodules.id;

INSERT INTO tblmodules (module_code,module_name,category_id,display_order)
SELECT 'procurement','Procurement',id,80 FROM tblmodulecategories WHERE category_name='Operations'
ON DUPLICATE KEY UPDATE tblmodules.id=tblmodules.id;

INSERT INTO tblmodules (module_code,module_name,category_id,display_order)
SELECT 'treasury','Treasury',id,90 FROM tblmodulecategories WHERE category_name='Finance & Analytics'
ON DUPLICATE KEY UPDATE tblmodules.id=tblmodules.id;

INSERT INTO tblmodules (module_code,module_name,category_id,display_order)
SELECT 'reporting','Reporting',id,100 FROM tblmodulecategories WHERE category_name='Finance & Analytics'
ON DUPLICATE KEY UPDATE tblmodules.id=tblmodules.id;

INSERT INTO tblmodules (module_code,module_name,category_id,display_order)
SELECT 'ai','Artificial Intelligence',id,110 FROM tblmodulecategories WHERE category_name='Finance & Analytics'
ON DUPLICATE KEY UPDATE tblmodules.id=tblmodules.id;

INSERT INTO tblmodules (module_code,module_name,category_id,display_order)
SELECT 'whatsapp','WhatsApp',id,120 FROM tblmodulecategories WHERE category_name='Communication'
ON DUPLICATE KEY UPDATE tblmodules.id=tblmodules.id;

