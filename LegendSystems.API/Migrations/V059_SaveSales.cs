using System.Threading.Tasks;
using LegendSystems.API.Database;
using MySqlConnector;

namespace LegendSystems.API.Database.Migrations
{
    public sealed class V059_SaveSales : IDatabaseMigration, IDatabaseMigrationChecksum
    {
        public string Version => "059";

        public string Description => "Create saved sales and held transaction tables";

        public async Task UpAsync(MySqlConnection connection)
        {
            await DatabaseMigrationService.ExecuteSqlAsync(connection, @"
CREATE TABLE IF NOT EXISTS tblsavesale (
    ID BIGINT NOT NULL AUTO_INCREMENT,

    SaveReference VARCHAR(30) NOT NULL,
    SaveName VARCHAR(150) NOT NULL,

    Store VARCHAR(3) NOT NULL,
    Username VARCHAR(45) NULL,

    CustomerCode VARCHAR(100) NULL,
    CustomerName VARCHAR(200) NULL,

    SalesRepCode VARCHAR(100) NULL,
    SalesRepName VARCHAR(200) NULL,

    PriceRegime VARCHAR(50) NULL,
    TaxCode VARCHAR(30) NULL,
    VATPercent DECIMAL(8,4) NOT NULL DEFAULT 0.0000,

    SubTotal DECIMAL(18,2) NOT NULL DEFAULT 0.00,
    DiscountAmount DECIMAL(18,2) NOT NULL DEFAULT 0.00,
    VATAmount DECIMAL(18,2) NOT NULL DEFAULT 0.00,
    TotalAmount DECIMAL(18,2) NOT NULL DEFAULT 0.00,

    Status VARCHAR(20) NOT NULL DEFAULT 'HELD',

    CreatedBy VARCHAR(45) NULL,
    UpdatedBy VARCHAR(45) NULL,

    CreatedAt DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
    UpdatedAt DATETIME NULL DEFAULT NULL ON UPDATE CURRENT_TIMESTAMP,

    PRIMARY KEY (ID),

    UNIQUE KEY UX_tblsavesale_reference (SaveReference),

    KEY IX_tblsavesale_store_status (Store, Status),
    KEY IX_tblsavesale_store_name (Store, SaveName),
    KEY IX_tblsavesale_customer (Store, CustomerCode),
    KEY IX_tblsavesale_created (Store, CreatedAt),
    KEY IX_tblsavesale_username (Username)

) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;");

            await DatabaseMigrationService.ExecuteSqlAsync(connection, @"
CREATE TABLE IF NOT EXISTS tblsavesaleline (
    ID BIGINT NOT NULL AUTO_INCREMENT,

    SaveSaleID BIGINT NOT NULL,

    LineNumber INT NOT NULL DEFAULT 0,

    ItemCode VARCHAR(100) NOT NULL,
    Description VARCHAR(500) NULL,

    Quantity DECIMAL(18,4) NOT NULL DEFAULT 0.0000,
    UnitPrice DECIMAL(18,4) NOT NULL DEFAULT 0.0000,

    DiscountPercent DECIMAL(8,4) NOT NULL DEFAULT 0.0000,
    DiscountAmount DECIMAL(18,2) NOT NULL DEFAULT 0.00,

    TaxCode VARCHAR(30) NULL,
    VATPercent DECIMAL(8,4) NOT NULL DEFAULT 0.0000,
    VATAmount DECIMAL(18,2) NOT NULL DEFAULT 0.00,

    LineSubTotal DECIMAL(18,2) NOT NULL DEFAULT 0.00,
    LineTotal DECIMAL(18,2) NOT NULL DEFAULT 0.00,

    CreatedAt DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,

    PRIMARY KEY (ID),

    KEY IX_tblsavesaleline_savesale (SaveSaleID),
    KEY IX_tblsavesaleline_item (ItemCode),

    CONSTRAINT FK_tblsavesaleline_savesale
        FOREIGN KEY (SaveSaleID)
        REFERENCES tblsavesale(ID)
        ON UPDATE CASCADE
        ON DELETE CASCADE

) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;");
        }

        public string ChecksumContent => @"
VERSION: 059
DESCRIPTION: Saved sales and held transaction tables.

TABLES:
- tblsavesale
- tblsavesaleline

FEATURES:
- Save an incomplete POS transaction.
- Save cashier-defined sale name/reference.
- Store customer details.
- Store sales representative details.
- Store price regime and tax configuration.
- Store sale totals.
- Store transaction lines.
- Resume saved transactions.
- Update existing held transactions.
- Delete held transactions.
- Complete held transactions when invoiced.

NOTES:
- Saved sales remain separate from completed sales.
- Status defaults to HELD.
- Sale lines are deleted automatically when the saved sale is deleted.
- Saving a sale must update the existing saved sale rather than create duplicates when resuming.
- Inventory should not be deducted when saving or resuming a sale.
- Inventory deduction should occur only when the sale is completed/invoiced.
";
    }
}