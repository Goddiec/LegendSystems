using System.Threading.Tasks;
using LegendSystems.API.Database;
using MySqlConnector;

namespace LegendSystems.API.Database.Migrations
{
    public sealed class V058_ServiceBooking : IDatabaseMigration, IDatabaseMigrationChecksum
    {
        public string Version => "058";

        public string Description => "Create service booking, scheduling and job tracking tables";

        public async Task UpAsync(MySqlConnection connection)
        {
            await DatabaseMigrationService.ExecuteSqlAsync(connection, @"
CREATE TABLE IF NOT EXISTS tblservicetype (
    ID INT NOT NULL AUTO_INCREMENT,
    ServiceCode VARCHAR(30) NOT NULL,
    ServiceName VARCHAR(100) NOT NULL,
    Description VARCHAR(500) NULL,
    DefaultDurationMinutes INT NOT NULL DEFAULT 60,
    DefaultEstimatedAmount DECIMAL(18,2) NOT NULL DEFAULT 0.00,
    IsActive TINYINT(1) NOT NULL DEFAULT 1,
    DisplayOrder INT NOT NULL DEFAULT 0,
    CreatedAt DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
    UpdatedAt DATETIME NULL DEFAULT NULL ON UPDATE CURRENT_TIMESTAMP,
    PRIMARY KEY (ID),
    UNIQUE KEY UX_tblservicetype_code (ServiceCode),
    KEY IX_tblservicetype_active_order (IsActive, DisplayOrder)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;");

            await DatabaseMigrationService.ExecuteSqlAsync(connection, @"
CREATE TABLE IF NOT EXISTS tblservicebookingsequence (
    Store VARCHAR(3) NOT NULL,
    BookingYear SMALLINT NOT NULL,
    LastNumber INT NOT NULL DEFAULT 0,
    UpdatedAt DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
    PRIMARY KEY (Store, BookingYear)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;");

            await DatabaseMigrationService.ExecuteSqlAsync(connection, @"
CREATE TABLE IF NOT EXISTS tblservicebooking (
    ID BIGINT NOT NULL AUTO_INCREMENT,
    BookingNo VARCHAR(30) NOT NULL,
    Store VARCHAR(3) NOT NULL,

    CustomerID INT NULL,
    CustomerCode VARCHAR(100) NOT NULL,
    CustomerName VARCHAR(200) NULL,
    ContactName VARCHAR(120) NULL,
    ContactPhone VARCHAR(40) NULL,
    ContactEmail VARCHAR(500) NULL,

    ServiceTypeID INT NULL,
    ServiceTitle VARCHAR(150) NOT NULL,
    ServiceLocation VARCHAR(30) NOT NULL DEFAULT 'WORKSHOP',
    SiteAddress VARCHAR(500) NULL,

    AssetType VARCHAR(50) NULL,
    AssetDescription VARCHAR(180) NULL,
    AssetReference VARCHAR(100) NULL,

    TechnicianID BIGINT UNSIGNED NULL,
    TechnicianCode VARCHAR(40) NULL,
    TechnicianName VARCHAR(250) NULL,

    BookingStatus VARCHAR(25) NOT NULL DEFAULT 'PENDING',
    Priority VARCHAR(15) NOT NULL DEFAULT 'NORMAL',
    AppointmentDate DATE NOT NULL,
    StartTime TIME NOT NULL,
    DurationMinutes INT NOT NULL DEFAULT 60,
    EstimatedAmount DECIMAL(18,2) NOT NULL DEFAULT 0.00,
    ActualAmount DECIMAL(18,2) NOT NULL DEFAULT 0.00,
    CurrencyCode VARCHAR(3) NOT NULL DEFAULT 'ZAR',

    JobDescription TEXT NULL,
    CustomerInstructions TEXT NULL,
    InternalNotes TEXT NULL,
    CancellationReason VARCHAR(500) NULL,

    ConfirmedAt DATETIME NULL,
    StartedAt DATETIME NULL,
    CompletedAt DATETIME NULL,
    CancelledAt DATETIME NULL,

    CreatedBy VARCHAR(45) NULL,
    UpdatedBy VARCHAR(45) NULL,
    CreatedAt DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
    UpdatedAt DATETIME NULL DEFAULT NULL ON UPDATE CURRENT_TIMESTAMP,
    IsDeleted TINYINT(1) NOT NULL DEFAULT 0,

    PRIMARY KEY (ID),
    UNIQUE KEY UX_tblservicebooking_bookingno (BookingNo),
    KEY IX_tblservicebooking_store_date (Store, AppointmentDate, StartTime),
    KEY IX_tblservicebooking_customer (Store, CustomerCode, AppointmentDate),
    KEY IX_tblservicebooking_customer_id (CustomerID),
    KEY IX_tblservicebooking_technician (Store, TechnicianCode, AppointmentDate, StartTime),
    KEY IX_tblservicebooking_technician_id (TechnicianID),
    KEY IX_tblservicebooking_status (Store, BookingStatus, AppointmentDate),
    KEY IX_tblservicebooking_asset (AssetReference),
    KEY IX_tblservicebooking_service_type (ServiceTypeID),

    CONSTRAINT FK_tblservicebooking_customer
        FOREIGN KEY (CustomerID) REFERENCES tblcustomers(ID)
        ON UPDATE CASCADE ON DELETE SET NULL,
    CONSTRAINT FK_tblservicebooking_technician
        FOREIGN KEY (TechnicianID) REFERENCES tblbo_hr_employees(ID)
        ON UPDATE CASCADE ON DELETE SET NULL,
    CONSTRAINT FK_tblservicebooking_servicetype
        FOREIGN KEY (ServiceTypeID) REFERENCES tblservicetype(ID)
        ON UPDATE CASCADE ON DELETE SET NULL
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;");

            await DatabaseMigrationService.ExecuteSqlAsync(connection, @"
CREATE TABLE IF NOT EXISTS tblservicebookingchecklist (
    ID BIGINT NOT NULL AUTO_INCREMENT,
    BookingID BIGINT NOT NULL,
    SequenceNo INT NOT NULL DEFAULT 0,
    ChecklistItem VARCHAR(300) NOT NULL,
    IsCompleted TINYINT(1) NOT NULL DEFAULT 0,
    CompletedBy VARCHAR(45) NULL,
    CompletedAt DATETIME NULL,
    Notes VARCHAR(500) NULL,
    CreatedAt DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
    PRIMARY KEY (ID),
    KEY IX_tblservicebookingchecklist_booking (BookingID, SequenceNo),
    CONSTRAINT FK_tblservicebookingchecklist_booking
        FOREIGN KEY (BookingID) REFERENCES tblservicebooking(ID)
        ON UPDATE CASCADE ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;");

            await DatabaseMigrationService.ExecuteSqlAsync(connection, @"
CREATE TABLE IF NOT EXISTS tblservicebookingparts (
    ID BIGINT NOT NULL AUTO_INCREMENT,
    BookingID BIGINT NOT NULL,
    ProductCode VARCHAR(100) NOT NULL,
    Description VARCHAR(255) NOT NULL,
    Quantity DECIMAL(18,4) NOT NULL DEFAULT 1.0000,
    UnitCost DECIMAL(18,4) NOT NULL DEFAULT 0.0000,
    LineTotal DECIMAL(18,2) NOT NULL DEFAULT 0.00,
    PartStatus VARCHAR(20) NOT NULL DEFAULT 'REQUESTED',
    Notes VARCHAR(500) NULL,
    CreatedBy VARCHAR(45) NULL,
    CreatedAt DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
    PRIMARY KEY (ID),
    KEY IX_tblservicebookingparts_booking (BookingID),
    KEY IX_tblservicebookingparts_product (ProductCode),
    CONSTRAINT FK_tblservicebookingparts_booking
        FOREIGN KEY (BookingID) REFERENCES tblservicebooking(ID)
        ON UPDATE CASCADE ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;");

            await DatabaseMigrationService.ExecuteSqlAsync(connection, @"
CREATE TABLE IF NOT EXISTS tblservicebookinghistory (
    ID BIGINT NOT NULL AUTO_INCREMENT,
    BookingID BIGINT NOT NULL,
    ActivityType VARCHAR(40) NOT NULL,
    PreviousValue TEXT NULL,
    NewValue TEXT NULL,
    ActivityDescription VARCHAR(1000) NULL,
    PerformedBy VARCHAR(45) NULL,
    PerformedAt DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
    PRIMARY KEY (ID),
    KEY IX_tblservicebookinghistory_booking (BookingID, PerformedAt),
    CONSTRAINT FK_tblservicebookinghistory_booking
        FOREIGN KEY (BookingID) REFERENCES tblservicebooking(ID)
        ON UPDATE CASCADE ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;");

            await DatabaseMigrationService.ExecuteSqlAsync(connection, @"
CREATE TABLE IF NOT EXISTS tblservicebookingattachments (
    ID BIGINT NOT NULL AUTO_INCREMENT,
    BookingID BIGINT NOT NULL,
    OriginalFileName VARCHAR(255) NOT NULL,
    StoredFileName VARCHAR(255) NOT NULL,
    RelativePath VARCHAR(700) NOT NULL,
    ContentType VARCHAR(120) NULL,
    FileSize BIGINT NOT NULL DEFAULT 0,
    Description VARCHAR(500) NULL,
    UploadedBy VARCHAR(45) NULL,
    UploadedAt DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
    PRIMARY KEY (ID),
    KEY IX_tblservicebookingattachments_booking (BookingID, UploadedAt),
    CONSTRAINT FK_tblservicebookingattachments_booking
        FOREIGN KEY (BookingID) REFERENCES tblservicebooking(ID)
        ON UPDATE CASCADE ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;");

            await DatabaseMigrationService.ExecuteSqlAsync(connection, @"
INSERT INTO tblservicetype
    (ServiceCode, ServiceName, Description, DefaultDurationMinutes, DisplayOrder)
VALUES
    ('GENERAL', 'General Service', 'General inspection and servicing', 120, 1),
    ('REPAIR', 'Repairs', 'Fault diagnosis and repair work', 120, 2),
    ('DIAGNOSTIC', 'Diagnostics', 'Diagnostic inspection and fault finding', 60, 3),
    ('INSTALL', 'Installation', 'Installation of equipment or components', 180, 4),
    ('MAINTENANCE', 'Maintenance', 'Scheduled preventative maintenance', 120, 5),
    ('INSPECTION', 'Inspection', 'Condition and compliance inspection', 60, 6),
    ('OTHER', 'Other', 'Other service requirements', 60, 7)
ON DUPLICATE KEY UPDATE
    ServiceName = VALUES(ServiceName),
    Description = VALUES(Description),
    DefaultDurationMinutes = VALUES(DefaultDurationMinutes),
    DisplayOrder = VALUES(DisplayOrder);");
        }

        public string ChecksumContent => @"
VERSION: 058
DESCRIPTION: Service booking, scheduling and job tracking foundation.
TABLES: tblservicetype, tblservicebookingsequence, tblservicebooking,
        tblservicebookingchecklist, tblservicebookingparts,
        tblservicebookinghistory, tblservicebookingattachments.
FEATURES:
- Store-aware booking records with customer and technician master-record references.
- Customer, technician and service type foreign keys with safe SET NULL deletion behavior.
- Per-store, per-year booking number sequence storage.
- Service checklist, parts/materials, activity history and attachment metadata.
- Calendar, customer, technician, status, service type and asset lookup indexes.
- Seed standard service types without overwriting existing IDs.
NOTES:
- CustomerCode is retained as a snapshot and supports the existing tblcustomers.Code length.
- TechnicianCode and TechnicianName are retained as booking-time snapshots; TechnicianID links to tblbo_hr_employees.ID.
- CustomerName and contact fields are snapshots so historical booking details remain available.
- Booking does not deduct inventory. Parts are recorded as requested and stock movement must occur through the ERP inventory issue process.
- Appointment overlap prevention must be enforced by the API in a transaction; indexes alone do not prevent overlapping time ranges.
";
    }
}
