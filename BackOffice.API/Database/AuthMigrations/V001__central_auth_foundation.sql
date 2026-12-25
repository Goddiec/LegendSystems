-- Apply once with the schema-specific migration account against backoffice_auth.
-- Operational company migrations must never execute this script.
USE backoffice_auth;

CREATE TABLE tblusers (
    id BIGINT UNSIGNED AUTO_INCREMENT PRIMARY KEY,
    first_name VARCHAR(100) NOT NULL,
    last_name VARCHAR(100) NOT NULL,
    email VARCHAR(254) NOT NULL,
    normalized_email VARCHAR(254) COLLATE utf8mb4_bin NOT NULL,
    phone_number VARCHAR(32) NULL,
    password_hash VARCHAR(512) CHARACTER SET ascii NOT NULL,
    email_verified BOOLEAN NOT NULL DEFAULT FALSE,
    account_status ENUM('PendingVerification','PendingApproval','Active','Suspended','Rejected','Disabled')
        NOT NULL DEFAULT 'PendingVerification',
    mfa_required BOOLEAN NOT NULL DEFAULT FALSE,
    failed_login_attempts INT UNSIGNED NOT NULL DEFAULT 0,
    locked_until DATETIME(6) NULL,
    last_login_at DATETIME(6) NULL,
    approved_at DATETIME(6) NULL,
    approved_by BIGINT UNSIGNED NULL,
    created_at DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
    updated_at DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6) ON UPDATE CURRENT_TIMESTAMP(6),
    UNIQUE KEY uq_auth_users_normalized_email (normalized_email),
    CONSTRAINT ck_auth_users_active_verified CHECK (
        account_status <> 'Active' OR (email_verified = TRUE AND approved_at IS NOT NULL)
    ),
    CONSTRAINT fk_auth_users_approver FOREIGN KEY (approved_by) REFERENCES tblusers(id)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

CREATE TABLE tblcompanies (
    id BIGINT UNSIGNED AUTO_INCREMENT PRIMARY KEY,
    company_name VARCHAR(200) NOT NULL,
    database_name VARCHAR(64) CHARACTER SET ascii COLLATE ascii_general_ci NOT NULL,
    status ENUM('Pending','Active','Suspended','Failed') NOT NULL DEFAULT 'Pending',
    created_at DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
    UNIQUE KEY uq_auth_companies_database (database_name),
    CONSTRAINT ck_auth_companies_database CHECK (
        database_name REGEXP '^[A-Za-z0-9_]{1,64}$'
        AND LOWER(database_name) NOT IN ('backoffice_auth','mysql','information_schema','performance_schema','sys')
    )
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

CREATE TABLE tblusercompanies (
    user_id BIGINT UNSIGNED NOT NULL,
    company_id BIGINT UNSIGNED NOT NULL,
    local_user_id BIGINT UNSIGNED NOT NULL,
    local_username VARCHAR(100) NULL,
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    assigned_at DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
    PRIMARY KEY (user_id, company_id),
    UNIQUE KEY uq_auth_company_local_user (company_id, local_user_id),
    CONSTRAINT ck_auth_local_user CHECK (local_user_id > 0),
    FOREIGN KEY (user_id) REFERENCES tblusers(id),
    FOREIGN KEY (company_id) REFERENCES tblcompanies(id)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

CREATE TABLE tblroles (
    id SMALLINT UNSIGNED AUTO_INCREMENT PRIMARY KEY,
    name VARCHAR(40) CHARACTER SET ascii COLLATE ascii_bin NOT NULL UNIQUE
) ENGINE=InnoDB;

CREATE TABLE tbluserroles (
    user_id BIGINT UNSIGNED NOT NULL,
    role_id SMALLINT UNSIGNED NOT NULL,
    assigned_at DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
    PRIMARY KEY (user_id, role_id),
    FOREIGN KEY (user_id) REFERENCES tblusers(id),
    FOREIGN KEY (role_id) REFERENCES tblroles(id)
) ENGINE=InnoDB;

CREATE TABLE tblemailverification (
    id BIGINT UNSIGNED AUTO_INCREMENT PRIMARY KEY,
    user_id BIGINT UNSIGNED NOT NULL,
    code_digest BINARY(32) NOT NULL,
    attempts SMALLINT UNSIGNED NOT NULL DEFAULT 0,
    created_at DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
    expires_at DATETIME(6) NOT NULL,
    consumed_at DATETIME(6) NULL,
    KEY ix_auth_email_recent (user_id, created_at),
    FOREIGN KEY (user_id) REFERENCES tblusers(id)
) ENGINE=InnoDB;

CREATE TABLE tblpasswordreset (
    id BIGINT UNSIGNED AUTO_INCREMENT PRIMARY KEY,
    user_id BIGINT UNSIGNED NOT NULL,
    token_digest BINARY(32) NOT NULL UNIQUE,
    expires_at DATETIME(6) NOT NULL,
    consumed_at DATETIME(6) NULL,
    FOREIGN KEY (user_id) REFERENCES tblusers(id)
) ENGINE=InnoDB;

CREATE TABLE tblusersessions (
    id BIGINT UNSIGNED AUTO_INCREMENT PRIMARY KEY,
    user_id BIGINT UNSIGNED NOT NULL,
    created_at DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
    expires_at DATETIME(6) NOT NULL,
    revoked_at DATETIME(6) NULL,
    KEY ix_auth_sessions_user (user_id, revoked_at),
    FOREIGN KEY (user_id) REFERENCES tblusers(id)
) ENGINE=InnoDB;

CREATE TABLE tblrefreshtokens (
    id BIGINT UNSIGNED AUTO_INCREMENT PRIMARY KEY,
    session_id BIGINT UNSIGNED NOT NULL,
    token_digest BINARY(32) NOT NULL UNIQUE,
    created_at DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
    expires_at DATETIME(6) NOT NULL,
    rotated_at DATETIME(6) NULL,
    revoked_at DATETIME(6) NULL,
    FOREIGN KEY (session_id) REFERENCES tblusersessions(id),
    KEY ix_auth_refresh_session (session_id)
) ENGINE=InnoDB;

CREATE TABLE tblauthenticationaudit (
    id BIGINT UNSIGNED AUTO_INCREMENT PRIMARY KEY,
    actor_user_id BIGINT UNSIGNED NULL,
    subject_user_id BIGINT UNSIGNED NULL,
    event_type VARCHAR(64) CHARACTER SET ascii NOT NULL,
    occurred_at DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
    FOREIGN KEY (actor_user_id) REFERENCES tblusers(id),
    FOREIGN KEY (subject_user_id) REFERENCES tblusers(id),
    KEY ix_auth_audit_occurred (occurred_at)
) ENGINE=InnoDB;

CREATE TABLE tblcompanyprovisioning (
    id BIGINT UNSIGNED AUTO_INCREMENT PRIMARY KEY,
    company_id BIGINT UNSIGNED NOT NULL,
    requested_by BIGINT UNSIGNED NOT NULL,
    status ENUM('Pending','Running','Succeeded','Failed') NOT NULL DEFAULT 'Pending',
    failure_code VARCHAR(64) CHARACTER SET ascii NULL,
    created_at DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
    finished_at DATETIME(6) NULL,
    FOREIGN KEY (company_id) REFERENCES tblcompanies(id),
    FOREIGN KEY (requested_by) REFERENCES tblusers(id)
) ENGINE=InnoDB;

CREATE TABLE tblsystemsettings (
    setting_key VARCHAR(96) CHARACTER SET ascii COLLATE ascii_bin PRIMARY KEY,
    setting_value VARCHAR(255) NOT NULL,
    updated_at DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6) ON UPDATE CURRENT_TIMESTAMP(6)
) ENGINE=InnoDB;

START TRANSACTION;
INSERT INTO tblroles (name) VALUES ('PlatformOwner'), ('PlatformAdmin');
INSERT INTO tblsystemsettings (setting_key, setting_value)
VALUES ('platform_owner_provisioned', '0'), ('schema_version', '1');
COMMIT;
