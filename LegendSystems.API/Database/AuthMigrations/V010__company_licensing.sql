CREATE TABLE IF NOT EXISTS tblcompanylicences (
    company_id BIGINT UNSIGNED PRIMARY KEY,
    registration_reference CHAR(36) CHARACTER SET ascii NOT NULL UNIQUE,
    subscription_type VARCHAR(16) NOT NULL,
    starts_at DATETIME(6) NOT NULL,
    expires_at DATETIME(6) NULL,
    grace_days SMALLINT UNSIGNED NOT NULL,
    max_users INT UNSIGNED NOT NULL,
    max_stores INT UNSIGNED NOT NULL,
    suspended BOOLEAN NOT NULL DEFAULT FALSE,
    notes VARCHAR(2000) NOT NULL DEFAULT '',
    last_payment_at DATETIME(6) NULL,
    revision BIGINT UNSIGNED NOT NULL DEFAULT 1,
    created_by BIGINT UNSIGNED NOT NULL,
    modified_by BIGINT UNSIGNED NOT NULL,
    created_at DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
    modified_at DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
    FOREIGN KEY (company_id) REFERENCES tblcompanies(id),
    INDEX ix_licence_expiry (expires_at)
) ENGINE=InnoDB;

CREATE TABLE IF NOT EXISTS tblcompanylicensedmodules (
    company_id BIGINT UNSIGNED NOT NULL,
    module_code VARCHAR(32) CHARACTER SET ascii NOT NULL,
    enabled BOOLEAN NOT NULL DEFAULT TRUE,
    PRIMARY KEY(company_id,module_code),
    FOREIGN KEY (company_id) REFERENCES tblcompanylicences(company_id)
) ENGINE=InnoDB;

CREATE TABLE IF NOT EXISTS tblcompanylicencerenewals (
    id BIGINT UNSIGNED AUTO_INCREMENT PRIMARY KEY,
    company_id BIGINT UNSIGNED NOT NULL,
    operation_id CHAR(36) CHARACTER SET ascii NOT NULL,
    subscription_type VARCHAR(16) NOT NULL,
    period_start DATETIME(6) NOT NULL,
    previous_expiry DATETIME(6) NULL,
    new_expiry DATETIME(6) NULL,
    actor_id BIGINT UNSIGNED NOT NULL,
    created_at DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
    UNIQUE KEY uq_licence_renewal(company_id,operation_id),
    FOREIGN KEY (company_id) REFERENCES tblcompanylicences(company_id)
) ENGINE=InnoDB;

CREATE TABLE IF NOT EXISTS tblcompanylicencepayments (
    id BIGINT UNSIGNED AUTO_INCREMENT PRIMARY KEY,
    renewal_id BIGINT UNSIGNED NOT NULL UNIQUE,
    amount DECIMAL(15,2) NOT NULL,
    currency CHAR(3) CHARACTER SET ascii NOT NULL,
    paid_at DATETIME(6) NOT NULL,
    payment_method VARCHAR(60) NOT NULL,
    payment_reference VARCHAR(120) NOT NULL,
    FOREIGN KEY (renewal_id) REFERENCES tblcompanylicencerenewals(id)
) ENGINE=InnoDB;

CREATE TABLE IF NOT EXISTS tblcompanylicenceaudit (
    id BIGINT UNSIGNED AUTO_INCREMENT PRIMARY KEY,
    company_id BIGINT UNSIGNED NOT NULL,
    actor_id BIGINT UNSIGNED NOT NULL,
    action VARCHAR(24) NOT NULL,
    snapshot JSON NOT NULL,
    created_at DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
    INDEX ix_licence_audit_company (company_id,id),
    FOREIGN KEY (company_id) REFERENCES tblcompanylicences(company_id)
) ENGINE=InnoDB;

CREATE TABLE IF NOT EXISTS tblcompanylicencereminders (
    company_id BIGINT UNSIGNED NOT NULL,
    expires_at DATETIME(6) NOT NULL,
    days_before SMALLINT UNSIGNED NOT NULL,
    claimed_at DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
    delivered_at DATETIME(6) NULL,
    PRIMARY KEY(company_id,expires_at,days_before),
    FOREIGN KEY (company_id) REFERENCES tblcompanylicences(company_id)
) ENGINE=InnoDB;
