CREATE TABLE IF NOT EXISTS tblsubscriptionpackages (
    id BIGINT UNSIGNED AUTO_INCREMENT PRIMARY KEY,
    name VARCHAR(100) NOT NULL UNIQUE,
    description VARCHAR(500) NOT NULL,
    monthly DECIMAL(15,2) NOT NULL,
    annual DECIMAL(15,2) NOT NULL,
    currency CHAR(3) NOT NULL,
    max_users INT UNSIGNED NOT NULL,
    max_stores INT UNSIGNED NOT NULL,
    trial_days SMALLINT UNSIGNED NOT NULL,
    grace_days SMALLINT UNSIGNED NOT NULL,
    active BOOLEAN NOT NULL,
    revision BIGINT UNSIGNED NOT NULL
) ENGINE=InnoDB;
CREATE TABLE IF NOT EXISTS tblsubscriptionpackagemodules (
    package_id BIGINT UNSIGNED NOT NULL,
    module_code VARCHAR(32) CHARACTER SET ascii NOT NULL,
    enabled BOOLEAN NOT NULL,
    PRIMARY KEY(package_id,module_code),
    FOREIGN KEY(package_id) REFERENCES tblsubscriptionpackages(id)
) ENGINE=InnoDB;
CREATE TABLE IF NOT EXISTS tblsubscriptionpackageaudit (
    id BIGINT UNSIGNED AUTO_INCREMENT PRIMARY KEY,
    package_id BIGINT UNSIGNED NOT NULL,
    actor_id BIGINT UNSIGNED NOT NULL,
    snapshot JSON NOT NULL,
    created_at DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
    FOREIGN KEY(package_id) REFERENCES tblsubscriptionpackages(id),
    INDEX(package_id,id)
) ENGINE=InnoDB;
CREATE TABLE IF NOT EXISTS tblcompanylicencepackages (
    company_id BIGINT UNSIGNED PRIMARY KEY,
    package_id BIGINT UNSIGNED NOT NULL,
    monthly DECIMAL(15,2) NOT NULL,
    annual DECIMAL(15,2) NOT NULL,
    currency CHAR(3) NOT NULL,
    effective_at DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
    FOREIGN KEY(company_id) REFERENCES tblcompanylicences(company_id),
    FOREIGN KEY(package_id) REFERENCES tblsubscriptionpackages(id)
) ENGINE=InnoDB;
CREATE TABLE IF NOT EXISTS tblcompanylicensingpreferences (
    id TINYINT UNSIGNED PRIMARY KEY,
    warning_days SMALLINT UNSIGNED NOT NULL,
    renewal_contact VARCHAR(200) NOT NULL,
    payment_instructions VARCHAR(1000) NOT NULL,
    email_days JSON NULL
) ENGINE=InnoDB;
