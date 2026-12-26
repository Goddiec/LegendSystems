using LegendSystems.API.Database;
using MySqlConnector;

namespace LegendSystems.API.Database.Migrations
{
    public class V011_CreateReceiptAllocations :
        IDatabaseMigration,
        IDatabaseMigrationChecksum
    {
        public string Version => "011";

        public string Description =>
            "Create customer receipt invoice allocation table";

        public async Task UpAsync(MySqlConnection connection)
        {
            await DatabaseMigrationService.ExecuteSqlAsync(
                connection,
                @"
CREATE TABLE IF NOT EXISTS tblreceiptallocations (
    ID INT NOT NULL AUTO_INCREMENT,
    JournalID INT NOT NULL,
    InvoiceNumber VARCHAR(45) NOT NULL,
    CustomerCode VARCHAR(20) NOT NULL,
    Store VARCHAR(3) NOT NULL,
    AllocatedAmount DECIMAL(10,2) NOT NULL DEFAULT 0.00,
    AllocationDate DATE NOT NULL,
    UserID VARCHAR(45) DEFAULT NULL,
    PRIMARY KEY (ID),
    INDEX idx_journal (JournalID),
    INDEX idx_invoice (InvoiceNumber, CustomerCode, Store)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;
");
        }

        public string ChecksumContent => @"
VERSION: 011
DESCRIPTION: Create customer receipt invoice allocation table
TABLES: tblreceiptallocations
OPERATION: CREATE TABLE IF NOT EXISTS
PURPOSE: Link posted customer receipts in tbljournals to one or more customer invoices
LINKING: JournalID references tbljournals.ID; InvoiceNumber + CustomerCode + Store identifies the invoice
";
    }
}
