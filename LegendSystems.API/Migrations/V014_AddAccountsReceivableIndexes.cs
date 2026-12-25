
using LegendSystems.API.Database;
using MySqlConnector;

namespace LegendSystems.API.Database.Migrations
{
    public class V014_AddCrmTables :
        IDatabaseMigration,
        IDatabaseMigrationChecksum
    {
        public string Version => "014";

        public string Description =>
            "Create CRM foundation tables";

        public async Task UpAsync(MySqlConnection connection)
        {
            var statements = new[]
            {
                // 1. CRM LEAD SOURCES
                @"
CREATE TABLE IF NOT EXISTS `tblcrmlead_sources` (
    `ID` BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
    `source_name` VARCHAR(100) NOT NULL,
    `description` VARCHAR(255) DEFAULT NULL,
    `is_active` TINYINT(1) NOT NULL DEFAULT 1,
    `created_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
    PRIMARY KEY (`ID`),
    UNIQUE KEY `uq_crm_source_name` (`source_name`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;",

                // 2. CRM LEAD STATUSES
                @"
CREATE TABLE IF NOT EXISTS `tblcrmlead_statuses` (
    `ID` BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
    `status_name` VARCHAR(50) NOT NULL,
    `description` VARCHAR(255) DEFAULT NULL,
    `sequence_no` INT NOT NULL DEFAULT 0,
    `is_terminal` TINYINT(1) NOT NULL DEFAULT 0,
    `is_active` TINYINT(1) NOT NULL DEFAULT 1,
    `created_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
    PRIMARY KEY (`ID`),
    UNIQUE KEY `uq_crm_lead_status_name` (`status_name`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;",

                // 3. CRM ACCOUNTS
                @"
CREATE TABLE IF NOT EXISTS `tblcrmaccounts` (
    `ID` BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,

    `account_number` VARCHAR(50) DEFAULT NULL,
    `account_name` VARCHAR(200) NOT NULL,
    `legal_name` VARCHAR(200) DEFAULT NULL,
    `account_type` VARCHAR(50) NOT NULL DEFAULT 'Business',
    `industry` VARCHAR(100) DEFAULT NULL,

    `website` VARCHAR(255) DEFAULT NULL,
    `email` VARCHAR(150) DEFAULT NULL,
    `telephone` VARCHAR(50) DEFAULT NULL,
    `mobile` VARCHAR(50) DEFAULT NULL,

    `tax_number` VARCHAR(100) DEFAULT NULL,
    `registration_number` VARCHAR(100) DEFAULT NULL,

    `address_line1` VARCHAR(200) DEFAULT NULL,
    `address_line2` VARCHAR(200) DEFAULT NULL,
    `city` VARCHAR(100) DEFAULT NULL,
    `province` VARCHAR(100) DEFAULT NULL,
    `postal_code` VARCHAR(30) DEFAULT NULL,
    `country` VARCHAR(100) DEFAULT 'South Africa',

    `customer_code` VARCHAR(50) DEFAULT NULL,
    `store` VARCHAR(20) DEFAULT NULL,

    `account_owner` VARCHAR(100) DEFAULT NULL,
    `account_status` VARCHAR(30) NOT NULL DEFAULT 'Active',

    `description` TEXT DEFAULT NULL,

    `created_by` VARCHAR(100) DEFAULT NULL,
    `created_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
    `modified_by` VARCHAR(100) DEFAULT NULL,
    `modified_at` DATETIME DEFAULT NULL,

    `is_deleted` TINYINT(1) NOT NULL DEFAULT 0,

    PRIMARY KEY (`ID`),
    UNIQUE KEY `uq_crm_account_number` (`account_number`),
    UNIQUE KEY `uq_crm_erp_customer` (`customer_code`, `store`),
    KEY `idx_crm_account_name` (`account_name`),
    KEY `idx_crm_account_owner` (`account_owner`),
    KEY `idx_crm_account_status` (`account_status`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;",

                // 4. CRM CONTACTS
                @"
CREATE TABLE IF NOT EXISTS `tblcrmcontacts` (
    `ID` BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,

    `account_id` BIGINT UNSIGNED DEFAULT NULL,

    `first_name` VARCHAR(100) NOT NULL,
    `last_name` VARCHAR(100) DEFAULT NULL,
    `job_title` VARCHAR(100) DEFAULT NULL,
    `department` VARCHAR(100) DEFAULT NULL,

    `email` VARCHAR(150) DEFAULT NULL,
    `telephone` VARCHAR(50) DEFAULT NULL,
    `mobile` VARCHAR(50) DEFAULT NULL,

    `contact_type` VARCHAR(50) DEFAULT 'Primary',
    `preferred_contact_method` VARCHAR(30) DEFAULT NULL,

    `is_primary` TINYINT(1) NOT NULL DEFAULT 0,
    `contact_status` VARCHAR(30) NOT NULL DEFAULT 'Active',

    `description` TEXT DEFAULT NULL,

    `created_by` VARCHAR(100) DEFAULT NULL,
    `created_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
    `modified_by` VARCHAR(100) DEFAULT NULL,
    `modified_at` DATETIME DEFAULT NULL,

    `is_deleted` TINYINT(1) NOT NULL DEFAULT 0,

    PRIMARY KEY (`ID`),
    KEY `idx_crm_contact_account` (`account_id`),
    KEY `idx_crm_contact_name` (`last_name`, `first_name`),
    KEY `idx_crm_contact_email` (`email`),

    CONSTRAINT `fk_crm_contact_account`
        FOREIGN KEY (`account_id`)
        REFERENCES `tblcrmaccounts` (`ID`)
        ON DELETE RESTRICT
        ON UPDATE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;",

                // 5. CRM LEADS
                @"
CREATE TABLE IF NOT EXISTS `tblcrmleads` (
    `ID` BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,

    `lead_number` VARCHAR(50) DEFAULT NULL,

    `company_name` VARCHAR(200) DEFAULT NULL,
    `first_name` VARCHAR(100) NOT NULL,
    `last_name` VARCHAR(100) DEFAULT NULL,
    `job_title` VARCHAR(100) DEFAULT NULL,

    `email` VARCHAR(150) DEFAULT NULL,
    `telephone` VARCHAR(50) DEFAULT NULL,
    `mobile` VARCHAR(50) DEFAULT NULL,
    `website` VARCHAR(255) DEFAULT NULL,

    `industry` VARCHAR(100) DEFAULT NULL,

    `address_line1` VARCHAR(200) DEFAULT NULL,
    `city` VARCHAR(100) DEFAULT NULL,
    `province` VARCHAR(100) DEFAULT NULL,
    `postal_code` VARCHAR(30) DEFAULT NULL,
    `country` VARCHAR(100) DEFAULT 'South Africa',

    `source_id` BIGINT UNSIGNED DEFAULT NULL,
    `status_id` BIGINT UNSIGNED NOT NULL,

    `assigned_to` VARCHAR(100) DEFAULT NULL,
    `store` VARCHAR(20) DEFAULT NULL,

    `estimated_value` DECIMAL(18,2) NOT NULL DEFAULT 0.00,
    `lead_score` INT NOT NULL DEFAULT 0,

    `expected_purchase_date` DATE DEFAULT NULL,
    `last_contact_date` DATETIME DEFAULT NULL,
    `next_followup_date` DATETIME DEFAULT NULL,

    `description` TEXT DEFAULT NULL,
    `disqualification_reason` VARCHAR(255) DEFAULT NULL,

    `converted_account_id` BIGINT UNSIGNED DEFAULT NULL,
    `converted_contact_id` BIGINT UNSIGNED DEFAULT NULL,
    `converted_at` DATETIME DEFAULT NULL,

    `created_by` VARCHAR(100) DEFAULT NULL,
    `created_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
    `modified_by` VARCHAR(100) DEFAULT NULL,
    `modified_at` DATETIME DEFAULT NULL,

    `is_deleted` TINYINT(1) NOT NULL DEFAULT 0,

    PRIMARY KEY (`ID`),
    UNIQUE KEY `uq_crm_lead_number` (`lead_number`),

    KEY `idx_crm_lead_company` (`company_name`),
    KEY `idx_crm_lead_status` (`status_id`),
    KEY `idx_crm_lead_source` (`source_id`),
    KEY `idx_crm_lead_owner` (`assigned_to`),
    KEY `idx_crm_lead_store` (`store`),
    KEY `idx_crm_lead_followup` (`next_followup_date`),
    KEY `idx_crm_lead_email` (`email`),

    CONSTRAINT `fk_crm_lead_source`
        FOREIGN KEY (`source_id`)
        REFERENCES `tblcrmlead_sources` (`ID`)
        ON DELETE RESTRICT
        ON UPDATE CASCADE,

    CONSTRAINT `fk_crm_lead_status`
        FOREIGN KEY (`status_id`)
        REFERENCES `tblcrmlead_statuses` (`ID`)
        ON DELETE RESTRICT
        ON UPDATE CASCADE,

    CONSTRAINT `fk_crm_lead_converted_account`
        FOREIGN KEY (`converted_account_id`)
        REFERENCES `tblcrmaccounts` (`ID`)
        ON DELETE RESTRICT
        ON UPDATE CASCADE,

    CONSTRAINT `fk_crm_lead_converted_contact`
        FOREIGN KEY (`converted_contact_id`)
        REFERENCES `tblcrmcontacts` (`ID`)
        ON DELETE RESTRICT
        ON UPDATE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;",

                // 6. CRM LEAD HISTORY
                @"
CREATE TABLE IF NOT EXISTS `tblcrmlead_history` (
    `ID` BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,

    `lead_id` BIGINT UNSIGNED NOT NULL,

    `old_status_id` BIGINT UNSIGNED DEFAULT NULL,
    `new_status_id` BIGINT UNSIGNED DEFAULT NULL,

    `old_owner` VARCHAR(100) DEFAULT NULL,
    `new_owner` VARCHAR(100) DEFAULT NULL,

    `change_type` VARCHAR(50) NOT NULL,
    `change_reason` VARCHAR(500) DEFAULT NULL,

    `changed_by` VARCHAR(100) DEFAULT NULL,
    `changed_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,

    PRIMARY KEY (`ID`),

    KEY `idx_crm_lead_history_lead` (`lead_id`),
    KEY `idx_crm_lead_history_date` (`changed_at`),

    CONSTRAINT `fk_crm_lead_history_lead`
        FOREIGN KEY (`lead_id`)
        REFERENCES `tblcrmleads` (`ID`)
        ON DELETE RESTRICT
        ON UPDATE CASCADE,

    CONSTRAINT `fk_crm_lead_history_old_status`
        FOREIGN KEY (`old_status_id`)
        REFERENCES `tblcrmlead_statuses` (`ID`)
        ON DELETE RESTRICT
        ON UPDATE CASCADE,

    CONSTRAINT `fk_crm_lead_history_new_status`
        FOREIGN KEY (`new_status_id`)
        REFERENCES `tblcrmlead_statuses` (`ID`)
        ON DELETE RESTRICT
        ON UPDATE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;",

                // 7. CRM LEAD CONVERSIONS
                @"
CREATE TABLE IF NOT EXISTS `tblcrmlead_conversions` (
    `ID` BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,

    `lead_id` BIGINT UNSIGNED NOT NULL,

    `account_id` BIGINT UNSIGNED NOT NULL,
    `contact_id` BIGINT UNSIGNED NOT NULL,

    `opportunity_id` BIGINT UNSIGNED DEFAULT NULL,

    `create_erp_customer` TINYINT(1) NOT NULL DEFAULT 0,
    `erp_customer_code` VARCHAR(50) DEFAULT NULL,
    `erp_store` VARCHAR(20) DEFAULT NULL,

    `conversion_notes` TEXT DEFAULT NULL,

    `converted_by` VARCHAR(100) DEFAULT NULL,
    `converted_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,

    PRIMARY KEY (`ID`),

    UNIQUE KEY `uq_crm_lead_conversion` (`lead_id`),
    KEY `idx_crm_conversion_account` (`account_id`),
    KEY `idx_crm_conversion_contact` (`contact_id`),

    CONSTRAINT `fk_crm_conversion_lead`
        FOREIGN KEY (`lead_id`)
        REFERENCES `tblcrmleads` (`ID`)
        ON DELETE RESTRICT
        ON UPDATE CASCADE,

    CONSTRAINT `fk_crm_conversion_account`
        FOREIGN KEY (`account_id`)
        REFERENCES `tblcrmaccounts` (`ID`)
        ON DELETE RESTRICT
        ON UPDATE CASCADE,

    CONSTRAINT `fk_crm_conversion_contact`
        FOREIGN KEY (`contact_id`)
        REFERENCES `tblcrmcontacts` (`ID`)
        ON DELETE RESTRICT
        ON UPDATE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;",

                // 8. DEFAULT LEAD SOURCES
                @"
INSERT IGNORE INTO `tblcrmlead_sources`
(`source_name`, `description`)
VALUES
('Website', 'Website enquiry'),
('Referral', 'Customer or business referral'),
('Walk-in', 'Walk-in enquiry'),
('Telephone', 'Telephone enquiry'),
('Email', 'Email enquiry'),
('Social Media', 'Social media enquiry'),
('Trade Show', 'Trade show or exhibition'),
('Existing Customer', 'Existing ERP customer'),
('Cold Calling', 'Outbound sales activity'),
('Other', 'Other lead source');",

                // 9. DEFAULT LEAD STATUSES
                @"
INSERT IGNORE INTO `tblcrmlead_statuses`
(`status_name`, `description`, `sequence_no`, `is_terminal`)
VALUES
('New', 'Newly captured lead', 1, 0),
('Contacted', 'Initial contact has been made', 2, 0),
('Working', 'Sales representative is actively working the lead', 3, 0),
('Qualified', 'Lead meets qualification requirements', 4, 0),
('Nurture', 'Lead requires future follow-up', 5, 0),
('Disqualified', 'Lead does not meet qualification requirements', 6, 1),
('Converted', 'Lead successfully converted', 7, 1);"
            };

            foreach (var sql in statements)
            {
                await DatabaseMigrationService.ExecuteSqlAsync(
                    connection, sql);
            }
        }

        public string ChecksumContent => @"
VERSION: 014
DESCRIPTION: Create CRM foundation tables

TABLES:
- tblcrmlead_sources
- tblcrmlead_statuses
- tblcrmaccounts
- tblcrmcontacts
- tblcrmleads
- tblcrmlead_history
- tblcrmlead_conversions

OPERATIONS:
- Create CRM foundation tables
- Add primary keys and indexes
- Add foreign key relationships
- Insert default CRM lead sources
- Insert default CRM lead statuses
";
    }
}
