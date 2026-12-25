using System;
using System.Diagnostics.Metrics;

namespace LegendSystems.API.UnsedClasses
{
    public class dataprocessing
    {
        string text_1 = @$"CREATE DATABASE IF NOT EXISTS `dataprocessingcentre`
  CHARACTER SET utf8mb4
  COLLATE utf8mb4_unicode_ci;

USE `dataprocessingcentre`;

CREATE TABLE IF NOT EXISTS `tblcompanies` (
    `idx` BIGINT NOT NULL AUTO_INCREMENT,
    `company_name` VARCHAR(150) NOT NULL,
    `host` VARCHAR(255) NOT NULL,
    `db` VARCHAR(128) NOT NULL,
    `username` VARCHAR(128) NOT NULL,
    `password` TEXT NOT NULL COMMENT 'Encrypted using the existing BackOffice legacy password encryption key.',
    `port` INT UNSIGNED NOT NULL DEFAULT 3306,
    `prefix` VARCHAR(50) NULL,
    `country` VARCHAR(100) NULL,
    `currencyCode` VARCHAR(12) NULL,
    `is_enabled` TINYINT(1) NOT NULL DEFAULT 0,
    `created_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
    `updated_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
    PRIMARY KEY (`idx`),
    UNIQUE KEY `uq_tblcompanies_db` (`db`),
    KEY `ix_tblcompanies_enabled` (`is_enabled`, `idx`)
) ENGINE=InnoDB;

CREATE TABLE IF NOT EXISTS `tblprocessinglogs` (
    `idx` BIGINT NOT NULL AUTO_INCREMENT,
    `company_id` BIGINT NOT NULL,
    `company_name` VARCHAR(150) NOT NULL,
    `database_name` VARCHAR(128) NOT NULL,
    `document_type` VARCHAR(50) NOT NULL,
    `document_number` VARCHAR(100) NULL,
    `status` ENUM('Started','Succeeded','Failed','Skipped') NOT NULL,
    `message` TEXT NULL,
    `started_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
    `completed_at` DATETIME NULL,
    `duration_ms` BIGINT NULL,
    PRIMARY KEY (`idx`),
    KEY `ix_processinglogs_company_date` (`company_id`, `started_at`),
    KEY `ix_processinglogs_status_date` (`status`, `started_at`)
) ENGINE=InnoDB;

CREATE TABLE IF NOT EXISTS `tblprocessingstatus` (
    `company_id` BIGINT NOT NULL,
    `company_name` VARCHAR(150) NOT NULL,
    `database_name` VARCHAR(128) NOT NULL,
    `current_status` VARCHAR(30) NOT NULL DEFAULT 'Idle',
    `last_started_at` DATETIME NULL,
    `last_completed_at` DATETIME NULL,
    `last_success_at` DATETIME NULL,
    `last_error` TEXT NULL,
    `processed_count` BIGINT NOT NULL DEFAULT 0,
    `failed_count` BIGINT NOT NULL DEFAULT 0,
    `updated_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
    PRIMARY KEY (`company_id`)
) ENGINE=InnoDB;

-- Add each company only after confirming its host, database and credentials.
-- Keep is_enabled = 0 until the transaction processor has been tested.
-- The password column must contain a value encrypted with the existing
-- BackOffice LegacyPasswordDecryptor format; do not store plaintext passwords.";




        //<!-- CRM -->
        //<!--<div class="menu-group">

        //    <button class="nav-item menu-toggle" type="button"
        //            data-menu="crm" data-permission="ERPCRM" aria-expanded="false">

        //        <span class="nav-icon">▤</span>
        //        <span>CRM</span>
        //        <span class="menu-arrow">›</span>

        //    </button>

        //    <div class="submenu" id="crm">

        //        <button class="submenu-item" type="button" data-crm-page="Customer Lifecycle" data-crm-url="crm/lifecycle.html">Customer Lifecycle</button>
        //        <button class="submenu-item" type="button" data-crm-page="Leads">Leads</button>
        //        <button class="submenu-item" type="button" data-crm-page="Accounts">Accounts</button>
        //        <button class="submenu-item" type="button" data-crm-page="Contacts">Contacts</button>
        //        <button class="submenu-item" type="button" data-crm-page="Opportunities">Opportunities</button>
        //        <button class="submenu-item" type="button" data-crm-page="Activities">Activities &amp; Tasks</button>
        //        <button class="submenu-item" type="button" data-crm-page="Campaigns">Campaigns</button>
        //        <button class="submenu-item" type="button" data-crm-page="Cases">Cases &amp; Support</button>
        //        <button class="submenu-item" type="button" data-crm-page="Journey Builder">Journey Builder</button>
        //        <button class="submenu-item" type="button" data-crm-page="Touchpoints">Customer Touchpoints</button>
        //        <button class="submenu-item" type="button" data-crm-page="Knowledge Base">Knowledge Base</button>
        //        <button class="submenu-item" type="button" data-crm-page="Surveys &amp; Feedback">Surveys &amp; Feedback</button>
        //        <button class="submenu-item" type="button" data-crm-page="Loyalty &amp; Rewards">Loyalty &amp; Rewards</button>
        //        <button class="submenu-item" type="button" data-crm-page="Contracts &amp; Renewals">Contracts &amp; Renewals</button>
        //        <button class="submenu-item" type="button" data-crm-page="CRM Reports">CRM Reports</button>
        //        <button class="submenu-item" type="button" data-crm-page="CRM Settings">CRM Settings</button>

        //    </div>
        //</div>-->


//        ALTER TABLE tblbomheader
//ADD COLUMN notes TEXT NULL AFTER other_cost;


        
                //<!-- HR -->
                //<div class="menu-group">

                //    <button class="nav-item menu-toggle" type="button"
                //            data-menu="humanresources" aria-expanded="false">

                //        <span class="nav-icon">▤</span>
                //        <span>Human Resources</span>
                //        <span class="menu-arrow">›</span>

                //    </button>

                //    <div class="submenu" id="humanresources">

                //        <button class="submenu-item" type="button" data-page="Employee" data-permission="ERPProcurementManagement">Employee Management</button>
                //        <button class="submenu-item" type="button" data-page="Payroll Management" data-permission="ERPRemoveOnHold">Payroll Management</button>
                //        <!--<button class="submenu-item" type="button" data-page="Leave Management">Leave Management</button>-->
                //        <button class="submenu-item" type="button" data-page="Self Service" data-permission="ERPAirTime">Employee Self Service</button>

                //    </div>
                //</div>


    }




}
