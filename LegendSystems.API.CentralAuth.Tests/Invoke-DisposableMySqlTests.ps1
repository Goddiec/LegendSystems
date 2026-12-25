#Requires -Version 7.0
[CmdletBinding()]
param([string]$MySqlHome = (Join-Path $env:ProgramFiles 'MySQL\MySQL Server 8.0'),
      [ValidateSet('Debug', 'Release')][string]$Configuration = 'Debug',
      [switch]$MigrationChecksOnly,
      [switch]$IntelligenceChecksOnly,
      [switch]$SupplierReportCheck,
      [switch]$ConfiguredAccountOnly,
      [switch]$BackupChecksOnly,
      [switch]$NamedInstallationAccount,
      [switch]$ReceiptChecksOnly)

$ErrorActionPreference = 'Stop'
if ($BackupChecksOnly -or $NamedInstallationAccount -or $ReceiptChecksOnly) { $ConfiguredAccountOnly = $true }
$fixtureAccount = if ($NamedInstallationAccount) { "installation_fixture" } else { "root" }
$server = Join-Path $MySqlHome 'bin\mysqld.exe'
if (!(Test-Path -LiteralPath $server -PathType Leaf)) { throw 'Supply an installed MySQL 8.0 home.' }

$temp = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\', '/')
$fixture = Join-Path $temp ('backoffice-auth-db-' + [Guid]::NewGuid().ToString('N'))
$data = Join-Path $fixture 'data'
$init = Join-Path $fixture 'initialize.sql'
$log = Join-Path $fixture 'server.log'
$pidFile = Join-Path $fixture 'server.pid'
$process = $null
$previousConnection = $env:BACKOFFICE_CENTRAL_AUTH_TEST_CONNECTION
$previousOwnerConnection = $env:BACKOFFICE_CENTRAL_AUTH_OWNER_TEST_CONNECTION
$previousCompanyConnection = $env:BACKOFFICE_COMPANY_TEST_CONNECTION
$previousMigrationConnection = $env:BACKOFFICE_CENTRAL_AUTH_MIGRATION_TEST_CONNECTION
New-Item -ItemType Directory -Path $data -Force | Out-Null
try {
    $rootPassword = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
    $appPassword = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
    $ownerPassword = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
    $migrationPassword = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
    $companyPassword = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
    $migrations = Join-Path $PSScriptRoot '..\LegendSystems.API\Database\AuthMigrations'
    # The tests execute V009 and later through the real central migration service.
    $migration = (Get-ChildItem -LiteralPath $migrations -Filter 'V*.sql' |
        Where-Object { $_.Name -match '^V00[1-8]__' } |
        Sort-Object Name | ForEach-Object { Get-Content -LiteralPath $_.FullName -Raw }) -join [Environment]::NewLine
    $statements = @(
        "ALTER USER 'root'@'localhost' IDENTIFIED BY '$rootPassword';"
        'CREATE DATABASE backoffice_auth CHARACTER SET utf8mb4;'
    )
    if ($NamedInstallationAccount) {
        $statements += "RENAME USER 'root'@'localhost' TO 'installation_fixture'@'localhost';"
    }
    if (!$ConfiguredAccountOnly) {
    $statements += @(
        "CREATE USER 'auth_fixture'@'127.0.0.1' IDENTIFIED BY '$appPassword';"
        "GRANT SELECT, INSERT, UPDATE, DELETE ON backoffice_auth.* TO 'auth_fixture'@'127.0.0.1';"
    )
    }
    [IO.File]::WriteAllLines($init, [string[]]$statements)

    $initializer = Start-Process -FilePath $server -WindowStyle Hidden -Wait -PassThru -ArgumentList (
        "--no-defaults --initialize-insecure --datadir=`"$data`" --log-error=`"$log`"")
    if ($initializer.ExitCode -ne 0) { throw 'Disposable MySQL data initialization failed.' }

    $portReservation = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
    $portReservation.Start()
    $port = $portReservation.LocalEndpoint.Port
    $portReservation.Stop()
    $process = Start-Process -FilePath $server -WindowStyle Hidden -PassThru -ArgumentList (
        "--no-defaults --datadir=`"$data`" --bind-address=127.0.0.1 --port=$port --mysqlx=OFF --skip-log-bin --init-file=`"$init`" --pid-file=`"$pidFile`" --log-error=`"$log`"")
    $ready = $false
    for ($attempt = 0; $attempt -lt 100 -and !$process.HasExited; $attempt++) {
        if (Select-String -LiteralPath $log -Pattern "ready for connections.*port: $port" -Quiet -ErrorAction SilentlyContinue) {
            $ready = $true
            break
        }
        Start-Sleep -Milliseconds 200
    }
    if (!$ready) {
        # Omit SQL and credentials from diagnostics.
        $codes = @(Select-String -LiteralPath $log -Pattern '\[MY-\d+\]' -AllMatches -ErrorAction SilentlyContinue |
            ForEach-Object { $_.Matches.Value } | Select-Object -Last 8)
        throw "Disposable MySQL failed to start. Diagnostic codes: $($codes -join ' ')."
    }
    Remove-Item -LiteralPath $init
    # Run DDL as an authenticated fixture account so stored objects have a real definer.
    $client = [Diagnostics.ProcessStartInfo]::new((Join-Path $MySqlHome 'bin\mysql.exe'))
    $client.UseShellExecute = $false
    $client.CreateNoWindow = $true
    $client.RedirectStandardInput = $true
    $client.RedirectStandardError = $true
    foreach ($argument in '--no-defaults', '--protocol=TCP', '--host=127.0.0.1', "--port=$port",
            '--connect-timeout=5', ("--user=" + $fixtureAccount), '--batch') {
        $client.ArgumentList.Add($argument)
    }
    $client.Environment['MYSQL_PWD'] = $rootPassword
    $client.Environment['MYSQL_TEST_LOGIN_FILE'] = Join-Path $fixture 'unused-login-path'
    $apply = [Diagnostics.Process]::Start($client)
    $client.Environment.Remove('MYSQL_PWD') | Out-Null
    try {
        $errorOutput = $apply.StandardError.ReadToEndAsync()
        $apply.StandardInput.WriteLine($migration)
        if (!$ConfiguredAccountOnly) {
        $apply.StandardInput.WriteLine(@"
CREATE USER 'auth_migration_fixture'@'127.0.0.1' IDENTIFIED BY '$migrationPassword';
GRANT CREATE, ALTER, INDEX, REFERENCES, SELECT, INSERT, UPDATE ON backoffice_auth.* TO 'auth_migration_fixture'@'127.0.0.1';
CREATE USER 'auth_owner_fixture'@'127.0.0.1' IDENTIFIED BY '$ownerPassword';
GRANT SELECT, INSERT ON backoffice_auth.tblusers TO 'auth_owner_fixture'@'127.0.0.1';
GRANT SELECT ON backoffice_auth.tblroles TO 'auth_owner_fixture'@'127.0.0.1';
GRANT SELECT, INSERT ON backoffice_auth.tbluserroles TO 'auth_owner_fixture'@'127.0.0.1';
GRANT INSERT ON backoffice_auth.tblauthenticationaudit TO 'auth_owner_fixture'@'127.0.0.1';
GRANT SELECT, UPDATE ON backoffice_auth.tblsystemsettings TO 'auth_owner_fixture'@'127.0.0.1';
CREATE DATABASE registry_fixture;
CREATE DATABASE incompatible_fixture;
CREATE TABLE registry_fixture.tblusers (idx BIGINT PRIMARY KEY, username VARCHAR(64), description VARCHAR(64), password VARCHAR(64), blocked BOOLEAN, group_id INT);
CREATE TABLE registry_fixture.tbldescription (Code VARCHAR(8), Description VARCHAR(64));
INSERT INTO registry_fixture.tbldescription VALUES ('001','Fixture description');
CREATE TABLE registry_fixture.tblusergroups (code VARCHAR(8), name VARCHAR(64), viewSales INT, ERPCustomerCategory INT, ERPEditItem INT, ERPEditCustomer INT, ERPEditSupplier INT, ERPEditGL INT, ERPEnableDisableCust INT, ERPUserAccount INT, ERPUserGroups INT, ERPProcessCashbook INT, ERPProcessInventoryJournal INT, ERPFinancialDash INT, ERPCreditNote INT, ERPTaxinvoice INT, ERPPurchaseOrder INT, ERPReports INT, ID INT);
CREATE TABLE registry_fixture.tbluserstores (username VARCHAR(64), store VARCHAR(8));
CREATE TABLE registry_fixture.tblmultistore (code VARCHAR(8), alias VARCHAR(64), description VARCHAR(64));
INSERT INTO registry_fixture.tblmultistore VALUES ('001', 'Assigned', 'Assigned store'), ('002', 'Restricted', 'Restricted store');
INSERT INTO registry_fixture.tblusers VALUES (91,'fixture-erp','ERP fixture',NULL,FALSE,1),(92,'fixture-blocked','Blocked fixture',NULL,TRUE,1),(93,'fixture-new','Second fixture',NULL,FALSE,1);
INSERT INTO registry_fixture.tblusergroups VALUES ('001','Fixture permission group',1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1);
INSERT INTO registry_fixture.tbluserstores VALUES ('fixture-new','001');
ALTER TABLE registry_fixture.tblusers ADD code VARCHAR(8), ADD admin INT DEFAULT 0, ADD explorer INT DEFAULT 0;
UPDATE registry_fixture.tblusers SET code=CAST(idx AS CHAR);
CREATE TABLE registry_fixture.tblparameters (ID BIGINT, CompanyName VARCHAR(64), Store INT);
CREATE TABLE registry_fixture.tblcustomers (ID BIGINT, Code VARCHAR(64), Description VARCHAR(64));
CREATE TABLE registry_fixture.tblsuppliers (ID BIGINT, Code VARCHAR(64), Description VARCHAR(64));
ALTER TABLE registry_fixture.tblusergroups ADD ERPItemCategory INT DEFAULT 1, ADD ERPReportsGeneralLedger INT DEFAULT 1;
CREATE TABLE registry_fixture.tblinventorycategory (code VARCHAR(8), description VARCHAR(64));
CREATE TABLE registry_fixture.tblinventorycategorysub LIKE registry_fixture.tblinventorycategory;
CREATE TABLE registry_fixture.tblinventorycatsublast LIKE registry_fixture.tblinventorycategory;
CREATE TABLE registry_fixture.tblinventorycatsub4th LIKE registry_fixture.tblinventorycategory;
INSERT INTO registry_fixture.tblinventorycategory VALUES ('MAIN','Main fixture');
INSERT INTO registry_fixture.tblinventorycategorysub VALUES ('SUB','Sub fixture');
INSERT INTO registry_fixture.tblinventorycatsublast VALUES ('LAST','Last fixture');
ALTER TABLE registry_fixture.tblinventorycategorysub ADD main VARCHAR(8) DEFAULT '001';
ALTER TABLE registry_fixture.tblinventorycatsublast ADD main VARCHAR(8) DEFAULT '001', ADD sub VARCHAR(8) DEFAULT '00101';
INSERT INTO registry_fixture.tblinventorycatsub4th VALUES ('FOURTH','Fourth fixture');
CREATE TABLE registry_fixture.tbltaxtypes (ID INT, tax_code VARCHAR(8), tax_description VARCHAR(64), tax_value DECIMAL(9,2), tax_type_codes VARCHAR(8));
INSERT INTO registry_fixture.tbltaxtypes VALUES (1,'VAT','Tax fixture',15,'T');
CREATE TABLE registry_fixture.tblgroups (store VARCHAR(8), code VARCHAR(8), description VARCHAR(64));
INSERT INTO registry_fixture.tblgroups VALUES ('001','OK','Allowed group'), ('002','NO','Restricted group');
CREATE TABLE registry_fixture.tblinventory (item_code VARCHAR(20), description_1 VARCHAR(64), description_2 VARCHAR(64), barcode VARCHAR(20));
CREATE TABLE registry_fixture.tblmultistoretrn (store_code VARCHAR(8), item_code VARCHAR(20));
CREATE TABLE registry_fixture.tblrecipelines (ID INT, MainItem VARCHAR(20), ItemCode VARCHAR(20), Quantity DECIMAL(9,2), Cost DECIMAL(9,2), Store VARCHAR(8));
CREATE TABLE registry_fixture.tblpricelist (id INT, code VARCHAR(8), description VARCHAR(64));
INSERT INTO registry_fixture.tblpricelist VALUES (1,'PR1','Price fixture');
INSERT INTO registry_fixture.tblinventory VALUES ('TEST-001','Visible fixture','',''),('TEST-002','Restricted fixture','','');
INSERT INTO registry_fixture.tblmultistoretrn VALUES ('001','TEST-001'),('002','TEST-002');
ALTER TABLE registry_fixture.tblcustomers ADD Store VARCHAR(8), ADD Category VARCHAR(8), ADD Blocked INT,
    ADD Cellphone VARCHAR(20), ADD Tel VARCHAR(20), ADD Email VARCHAR(100), ADD balance DECIMAL(10,2), ADD Creditlimit DECIMAL(10,2),
    ADD SalesRep VARCHAR(20),
    ADD Balance01 DECIMAL(10,2), ADD Balance02 DECIMAL(10,2), ADD Balance03 DECIMAL(10,2),
    ADD Balance04 DECIMAL(10,2), ADD Balance05 DECIMAL(10,2), ADD Balance06 DECIMAL(10,2),
    ADD Balance07 DECIMAL(10,2), ADD Balance08 DECIMAL(10,2), ADD Balance09 DECIMAL(10,2),
    ADD Balance10 DECIMAL(10,2), ADD Balance11 DECIMAL(10,2), ADD Balance12 DECIMAL(10,2),
    ADD Balance13 DECIMAL(10,2), ADD LastBal01 DECIMAL(10,2), ADD LastBal02 DECIMAL(10,2),
    ADD LastBal03 DECIMAL(10,2), ADD LastBal04 DECIMAL(10,2), ADD LastBal05 DECIMAL(10,2),
    ADD LastBal06 DECIMAL(10,2), ADD LastBal07 DECIMAL(10,2), ADD LastBal08 DECIMAL(10,2),
    ADD LastBal09 DECIMAL(10,2), ADD LastBal10 DECIMAL(10,2), ADD LastBal11 DECIMAL(10,2),
    ADD LastBal12 DECIMAL(10,2), ADD LastBal13 DECIMAL(10,2);
ALTER TABLE registry_fixture.tblsuppliers ADD Store VARCHAR(8), ADD Category VARCHAR(8), ADD Blocked INT,
    ADD Contact VARCHAR(64), ADD Telephone VARCHAR(20), ADD Cellphone VARCHAR(20), ADD Email VARCHAR(100),
    ADD Balance DECIMAL(10,2), ADD CreditLimit DECIMAL(10,2), ADD Address1 VARCHAR(64), ADD Address2 VARCHAR(64),
    ADD Address3 VARCHAR(64), ADD Address4 VARCHAR(64), ADD Address5 VARCHAR(64);
CREATE TABLE registry_fixture.tblcustomercategories (cust_cat_code VARCHAR(8), cust_cat_description VARCHAR(64));
CREATE TABLE registry_fixture.tblsuppliercategories (sup_cat_code VARCHAR(8), sup_cat_description VARCHAR(64));
INSERT INTO registry_fixture.tblcustomers (ID, Code, Description, Store) VALUES
    (1,'CUST-001','Allowed customer','001'),(2,'CUST-002','Restricted customer','002');
UPDATE registry_fixture.tblcustomers SET SalesRep='LOOKUP-REP', Balance01=25, Creditlimit=100 WHERE ID=1;
INSERT INTO registry_fixture.tblsuppliers (ID, Code, Description, Store) VALUES
    (1,'SUP-001','Allowed supplier','001'),(2,'SUP-002','Restricted supplier','002');
CREATE TABLE registry_fixture.tblentrytype (Code VARCHAR(8), Description VARCHAR(64));
CREATE TABLE registry_fixture.tblentrytypecat (code VARCHAR(8), entry_code VARCHAR(8), description VARCHAR(64));
CREATE TABLE registry_fixture.tblentrytypesub (code VARCHAR(8), entry_code VARCHAR(8), cat_code VARCHAR(8), description VARCHAR(64));
CREATE TABLE registry_fixture.tblledger (ID INT, Number VARCHAR(8), Store VARCHAR(8), Description VARCHAR(64),
    Category VARCHAR(8), SubCategory VARCHAR(8), LastCategory VARCHAR(8), DefaultTax VARCHAR(8),
    TaxType VARCHAR(8), Blocked INT, SendToStore INT, Status VARCHAR(8),
    BalanceThis01 DECIMAL(10,2), BalanceThis02 DECIMAL(10,2), BalanceThis03 DECIMAL(10,2), BalanceThis04 DECIMAL(10,2), BalanceThis05 DECIMAL(10,2), BalanceThis06 DECIMAL(10,2), BalanceThis07 DECIMAL(10,2), BalanceThis08 DECIMAL(10,2), BalanceThis09 DECIMAL(10,2), BalanceThis10 DECIMAL(10,2), BalanceThis11 DECIMAL(10,2), BalanceThis12 DECIMAL(10,2), BalanceThis13 DECIMAL(10,2), BalanceLast01 DECIMAL(10,2), BalanceLast02 DECIMAL(10,2), BalanceLast03 DECIMAL(10,2), BalanceLast04 DECIMAL(10,2), BalanceLast05 DECIMAL(10,2), BalanceLast06 DECIMAL(10,2), BalanceLast07 DECIMAL(10,2), BalanceLast08 DECIMAL(10,2), BalanceLast09 DECIMAL(10,2), BalanceLast10 DECIMAL(10,2), BalanceLast11 DECIMAL(10,2), BalanceLast12 DECIMAL(10,2), BalanceLast13 DECIMAL(10,2));
INSERT INTO registry_fixture.tblledger (ID, Number, Store, Description, BalanceThis01) VALUES
    (1,'1001000','001','Allowed ledger',25),(2,'1002000','002','Restricted ledger',800);
CREATE TABLE registry_fixture.tblledgertrn (ID INT, Date DATE, Acc VARCHAR(8), Description VARCHAR(64),
    Reference VARCHAR(16), Store VARCHAR(8), Per VARCHAR(2), Amount DECIMAL(10,2));
INSERT INTO registry_fixture.tblledgertrn VALUES
    (1,'2026-01-01','1001000','Allowed activity','A','001','01',25),
    (2,'2026-01-01','1002000','Restricted activity','B','002','01',800);
CREATE TABLE registry_fixture.tbldashboardconfiguration (
    id INT AUTO_INCREMENT PRIMARY KEY, scope_type VARCHAR(10), scope_target VARCHAR(20),
    default_dashboard VARCHAR(50), fallback_dashboard VARCHAR(50), allowed_dashboards JSON,
    remember_last BOOLEAN, inherit_role BOOLEAN, default_period VARCHAR(24), default_store VARCHAR(20),
    refresh_interval INT, dashboard_layout VARCHAR(20), quick_links BOOLEAN, show_alerts BOOLEAN,
    updated_by VARCHAR(64), updated_at DATETIME, UNIQUE KEY(scope_type,scope_target));
CREATE TABLE registry_fixture.tbldashboardconfigurationaudit (
    scope_type VARCHAR(10), scope_target VARCHAR(20), action_name VARCHAR(16),
    configuration_json JSON, changed_by VARCHAR(64), changed_at DATETIME);
ALTER TABLE registry_fixture.tblgroups ADD inventory VARCHAR(8);
UPDATE registry_fixture.tblgroups SET inventory='1001000' WHERE store='001';
ALTER TABLE registry_fixture.tblmultistoretrn ADD group_num VARCHAR(8), ADD qty_adjust_this_01 DECIMAL(10,2) DEFAULT 0,
    ADD t1 INT DEFAULT 0, ADD t2 INT DEFAULT 0, ADD t3 INT DEFAULT 0, ADD t4 INT DEFAULT 0, ADD t5 INT DEFAULT 0, ADD t6 INT DEFAULT 0, ADD t7 INT DEFAULT 0, ADD t8 INT DEFAULT 0, ADD t9 INT DEFAULT 0, ADD t10 INT DEFAULT 0;
UPDATE registry_fixture.tblmultistoretrn SET group_num='OK' WHERE store_code='001';
INSERT INTO registry_fixture.tblledger (ID, Number, Store, Description, BalanceThis01) VALUES (3,'1003000','001','Adjustment contra',0);
UPDATE registry_fixture.tblledger SET Category='B60' WHERE ID=1;
ALTER TABLE registry_fixture.tblledgertrn MODIFY ID INT NOT NULL AUTO_INCREMENT PRIMARY KEY,
    ADD GDC VARCHAR(2), ADD Type VARCHAR(4), ADD Tax DECIMAL(10,2), ADD LinkAcc VARCHAR(8),
    ADD ProductCode VARCHAR(20), ADD qty DECIMAL(10,2);
ALTER TABLE registry_fixture.tblmultistore ADD storeRegion VARCHAR(40), ADD disabled INT DEFAULT 0;
UPDATE registry_fixture.tblmultistore SET storeRegion=IF(code='001','Allowed region','Restricted region');
CREATE TABLE registry_fixture.tblsalesheader (store VARCHAR(8), sale_date DATE, doc_type INT, total_incl DECIMAL(10,2), total_tax DECIMAL(10,2), total_cost DECIMAL(10,2));
INSERT INTO registry_fixture.tblsalesheader VALUES ('001','2026-01-01',1,115,15,30), ('002','2026-01-01',1,920,120,400);
CREATE TABLE registry_fixture.tblsaleslines (doc_number VARCHAR(32), item_code VARCHAR(24), description VARCHAR(64), quantity DECIMAL(10,2),
    sale_date DATE, cost_price DECIMAL(10,2), doc_type INT, store VARCHAR(8));
ALTER TABLE registry_fixture.tblsaleslines ADD incl_line_total DECIMAL(10,2), ADD tax DECIMAL(10,2), ADD type VARCHAR(2);
ALTER TABLE registry_fixture.tblsalesheader ADD doc_number VARCHAR(32), ADD customer VARCHAR(20),
    ADD status VARCHAR(12), ADD reference_1 VARCHAR(32), ADD supplier_num VARCHAR(20), ADD invoice_used INT, ADD import_status INT,
    ADD doc_desc VARCHAR(48), ADD sale_time TIME, ADD disc_percent DECIMAL(9,2), ADD discount DECIMAL(9,2),
    ADD items_total DECIMAL(9,2), ADD delivery_1 VARCHAR(20), ADD delivery_2 VARCHAR(20), ADD delivery_3 VARCHAR(20),
    ADD delivery_4 VARCHAR(20), ADD delivery_5 VARCHAR(20), ADD delivery_date DATE, ADD weight_total DECIMAL(9,2), ADD on_hold INT;
ALTER TABLE registry_fixture.tblsaleslines ADD ID INT NOT NULL AUTO_INCREMENT PRIMARY KEY,
    ADD incl_price DECIMAL(10,2), ADD excl_price DECIMAL(10,2), ADD tax_per DECIMAL(10,2), ADD discount_perc DECIMAL(10,2),
    ADD unit VARCHAR(8), ADD tax_type VARCHAR(8), ADD discount DECIMAL(10,2),
    ADD supplier VARCHAR(20), ADD customer VARCHAR(20);
UPDATE registry_fixture.tblsalesheader SET doc_number='INV-1', customer='CUSTOMER-FIXTURE' WHERE doc_type=1;
INSERT INTO registry_fixture.tblsalesheader (store,sale_date,doc_type,doc_number,doc_desc,supplier_num) VALUES
    ('001','2026-01-01',12,'PO-1','Allowed PO','SUPPLIER-FIXTURE'),('002','2026-01-01',12,'PO-1','Restricted PO','SUPPLIER-FIXTURE');
INSERT INTO registry_fixture.tblsaleslines (doc_number,item_code,description,store,doc_type,type,quantity) VALUES
    ('INV-1','TEST-001','Allowed sales line','001',1,'I',1),('INV-1','TEST-002','Restricted sales line','002',1,'I',1),
    ('PO-1','TEST-001','Allowed purchase line','001',12,'I',1),('PO-1','TEST-002','Restricted purchase line','002',12,'I',1);
UPDATE registry_fixture.tblsaleslines SET supplier='SUPPLIER-FIXTURE' WHERE doc_type=12;
UPDATE registry_fixture.tblsaleslines SET customer='CUSTOMER-FIXTURE', sale_date='2026-01-01', incl_line_total=115, tax=15 WHERE doc_type=1;
CREATE TABLE registry_fixture.tblstorerevenuetargets (code VARCHAR(8), period_01 DECIMAL(10,2));
INSERT INTO registry_fixture.tblstorerevenuetargets VALUES ('001',70),('002',700);
CREATE TABLE registry_fixture.tblledgerparameters (ID INT, StartYear INT, cashbook_last_year DECIMAL(10,2), default_pay VARCHAR(10),
    default_rec VARCHAR(10), cashbookTax VARCHAR(10), cashbookAcc VARCHAR(10), PeriodStart01This DATE, PeriodEnd01This DATE, PeriodDesc01This VARCHAR(30), PeriodStart02This DATE, PeriodEnd02This DATE, PeriodDesc02This VARCHAR(30), PeriodStart03This DATE, PeriodEnd03This DATE, PeriodDesc03This VARCHAR(30), PeriodStart04This DATE, PeriodEnd04This DATE, PeriodDesc04This VARCHAR(30), PeriodStart05This DATE, PeriodEnd05This DATE, PeriodDesc05This VARCHAR(30), PeriodStart06This DATE, PeriodEnd06This DATE, PeriodDesc06This VARCHAR(30), PeriodStart07This DATE, PeriodEnd07This DATE, PeriodDesc07This VARCHAR(30), PeriodStart08This DATE, PeriodEnd08This DATE, PeriodDesc08This VARCHAR(30), PeriodStart09This DATE, PeriodEnd09This DATE, PeriodDesc09This VARCHAR(30), PeriodStart10This DATE, PeriodEnd10This DATE, PeriodDesc10This VARCHAR(30), PeriodStart11This DATE, PeriodEnd11This DATE, PeriodDesc11This VARCHAR(30), PeriodStart12This DATE, PeriodEnd12This DATE, PeriodDesc12This VARCHAR(30), PeriodStart13This DATE, PeriodEnd13This DATE, PeriodDesc13This VARCHAR(30));
INSERT INTO registry_fixture.tblledgerparameters (ID,StartYear,PeriodStart01This,PeriodEnd01This,PeriodDesc01This)
    VALUES(1,2026,'2026-01-01','2026-01-31','Fixture January');
ALTER TABLE registry_fixture.tblledgerparameters ADD CurrentPeriod INT, ADD NumberPeriodsThis INT, ADD NumberPeriodsLast INT, ADD PeriodStart01Last DATE, ADD PeriodEnd01Last DATE, ADD PeriodDesc01Last VARCHAR(45), ADD PeriodStart02Last DATE, ADD PeriodEnd02Last DATE, ADD PeriodDesc02Last VARCHAR(45), ADD PeriodStart03Last DATE, ADD PeriodEnd03Last DATE, ADD PeriodDesc03Last VARCHAR(45), ADD PeriodStart04Last DATE, ADD PeriodEnd04Last DATE, ADD PeriodDesc04Last VARCHAR(45), ADD PeriodStart05Last DATE, ADD PeriodEnd05Last DATE, ADD PeriodDesc05Last VARCHAR(45), ADD PeriodStart06Last DATE, ADD PeriodEnd06Last DATE, ADD PeriodDesc06Last VARCHAR(45), ADD PeriodStart07Last DATE, ADD PeriodEnd07Last DATE, ADD PeriodDesc07Last VARCHAR(45), ADD PeriodStart08Last DATE, ADD PeriodEnd08Last DATE, ADD PeriodDesc08Last VARCHAR(45), ADD PeriodStart09Last DATE, ADD PeriodEnd09Last DATE, ADD PeriodDesc09Last VARCHAR(45), ADD PeriodStart10Last DATE, ADD PeriodEnd10Last DATE, ADD PeriodDesc10Last VARCHAR(45), ADD PeriodStart11Last DATE, ADD PeriodEnd11Last DATE, ADD PeriodDesc11Last VARCHAR(45), ADD PeriodStart12Last DATE, ADD PeriodEnd12Last DATE, ADD PeriodDesc12Last VARCHAR(45), ADD PeriodStart13Last DATE, ADD PeriodEnd13Last DATE, ADD PeriodDesc13Last VARCHAR(45);
UPDATE registry_fixture.tblledgerparameters SET CurrentPeriod=1, NumberPeriodsThis=1, NumberPeriodsLast=1, PeriodStart01Last='2025-01-03',PeriodEnd01Last='2025-02-02',PeriodDesc01Last='Fixture previous';
INSERT INTO registry_fixture.tblsalesheader (store,sale_date,doc_type,total_incl,total_tax,total_cost) VALUES ('001','2025-02-02',1,90,10,0);
CREATE TABLE registry_fixture.tblibt (ItemCode VARCHAR(24), Qty DECIMAL(10,2), StoreFrom VARCHAR(8),
    StoreTo VARCHAR(8), Ref VARCHAR(32), UserID VARCHAR(64), Date DATE, Type INT, Cost DECIMAL(10,2));
CREATE TABLE registry_fixture.tbljournals (ID INT AUTO_INCREMENT PRIMARY KEY, DocNumber VARCHAR(32), Period VARCHAR(2), Date DATE,
    Account VARCHAR(24), Reference VARCHAR(32), Description VARCHAR(64), Contra VARCHAR(24), Store VARCHAR(8), Type INT,
    QtyIn DECIMAL(10,2), QtyOut DECIMAL(10,2), PeriodQty DECIMAL(10,2), Average DECIMAL(10,2), UnitCost DECIMAL(10,2),
    NewQty DECIMAL(10,2), Value DECIMAL(10,2), Debit DECIMAL(10,2), Credit DECIMAL(10,2), GCS VARCHAR(2), TaxType VARCHAR(8),
    Discount DECIMAL(10,2), UserID VARCHAR(64), Status INT DEFAULT 0, CashbookAccount VARCHAR(24), DateCaptured DATE);
INSERT INTO registry_fixture.tblinventory VALUES ('TEST-001','Visible fixture duplicate','','');
ALTER TABLE registry_fixture.tblinventory ADD physical_item INT DEFAULT 1;
ALTER TABLE registry_fixture.tblmultistoretrn ADD opening_qty DECIMAL(10,2) DEFAULT 0, ADD reorder_min DECIMAL(10,2) DEFAULT 0;
ALTER TABLE registry_fixture.tblmultistoretrn ADD qty_buy_this_01 DECIMAL(10,2) DEFAULT 0;
ALTER TABLE registry_fixture.tblmultistoretrn ADD qty_buy_this_02 DECIMAL(10,2) DEFAULT 0;
ALTER TABLE registry_fixture.tblmultistoretrn ADD qty_buy_this_03 DECIMAL(10,2) DEFAULT 0;
ALTER TABLE registry_fixture.tblmultistoretrn ADD qty_buy_this_04 DECIMAL(10,2) DEFAULT 0;
ALTER TABLE registry_fixture.tblmultistoretrn ADD qty_buy_this_05 DECIMAL(10,2) DEFAULT 0;
ALTER TABLE registry_fixture.tblmultistoretrn ADD qty_buy_this_06 DECIMAL(10,2) DEFAULT 0;
ALTER TABLE registry_fixture.tblmultistoretrn ADD qty_buy_this_07 DECIMAL(10,2) DEFAULT 0;
ALTER TABLE registry_fixture.tblmultistoretrn ADD qty_buy_this_08 DECIMAL(10,2) DEFAULT 0;
ALTER TABLE registry_fixture.tblmultistoretrn ADD qty_buy_this_09 DECIMAL(10,2) DEFAULT 0;
ALTER TABLE registry_fixture.tblmultistoretrn ADD qty_buy_this_10 DECIMAL(10,2) DEFAULT 0;
ALTER TABLE registry_fixture.tblmultistoretrn ADD qty_buy_this_11 DECIMAL(10,2) DEFAULT 0;
ALTER TABLE registry_fixture.tblmultistoretrn ADD qty_buy_this_12 DECIMAL(10,2) DEFAULT 0;
ALTER TABLE registry_fixture.tblmultistoretrn ADD qty_buy_this_13 DECIMAL(10,2) DEFAULT 0;
ALTER TABLE registry_fixture.tblmultistoretrn ADD qty_buy_last DECIMAL(10,2) DEFAULT 0;
ALTER TABLE registry_fixture.tblmultistoretrn ADD qty_sell_this_01 DECIMAL(10,2) DEFAULT 0;
ALTER TABLE registry_fixture.tblmultistoretrn ADD qty_sell_this_02 DECIMAL(10,2) DEFAULT 0;
ALTER TABLE registry_fixture.tblmultistoretrn ADD qty_sell_this_03 DECIMAL(10,2) DEFAULT 0;
ALTER TABLE registry_fixture.tblmultistoretrn ADD qty_sell_this_04 DECIMAL(10,2) DEFAULT 0;
ALTER TABLE registry_fixture.tblmultistoretrn ADD qty_sell_this_05 DECIMAL(10,2) DEFAULT 0;
ALTER TABLE registry_fixture.tblmultistoretrn ADD qty_sell_this_06 DECIMAL(10,2) DEFAULT 0;
ALTER TABLE registry_fixture.tblmultistoretrn ADD qty_sell_this_07 DECIMAL(10,2) DEFAULT 0;
ALTER TABLE registry_fixture.tblmultistoretrn ADD qty_sell_this_08 DECIMAL(10,2) DEFAULT 0;
ALTER TABLE registry_fixture.tblmultistoretrn ADD qty_sell_this_09 DECIMAL(10,2) DEFAULT 0;
ALTER TABLE registry_fixture.tblmultistoretrn ADD qty_sell_this_10 DECIMAL(10,2) DEFAULT 0;
ALTER TABLE registry_fixture.tblmultistoretrn ADD qty_sell_this_11 DECIMAL(10,2) DEFAULT 0;
ALTER TABLE registry_fixture.tblmultistoretrn ADD qty_sell_this_12 DECIMAL(10,2) DEFAULT 0;
ALTER TABLE registry_fixture.tblmultistoretrn ADD qty_sell_this_13 DECIMAL(10,2) DEFAULT 0;
ALTER TABLE registry_fixture.tblmultistoretrn ADD qty_sell_last DECIMAL(10,2) DEFAULT 0;
ALTER TABLE registry_fixture.tblmultistoretrn ADD qty_adjust_this_02 DECIMAL(10,2) DEFAULT 0;
ALTER TABLE registry_fixture.tblmultistoretrn ADD qty_adjust_this_03 DECIMAL(10,2) DEFAULT 0;
ALTER TABLE registry_fixture.tblmultistoretrn ADD qty_adjust_this_04 DECIMAL(10,2) DEFAULT 0;
ALTER TABLE registry_fixture.tblmultistoretrn ADD qty_adjust_this_05 DECIMAL(10,2) DEFAULT 0;
ALTER TABLE registry_fixture.tblmultistoretrn ADD qty_adjust_this_06 DECIMAL(10,2) DEFAULT 0;
ALTER TABLE registry_fixture.tblmultistoretrn ADD qty_adjust_this_07 DECIMAL(10,2) DEFAULT 0;
ALTER TABLE registry_fixture.tblmultistoretrn ADD qty_adjust_this_08 DECIMAL(10,2) DEFAULT 0;
ALTER TABLE registry_fixture.tblmultistoretrn ADD qty_adjust_this_09 DECIMAL(10,2) DEFAULT 0;
ALTER TABLE registry_fixture.tblmultistoretrn ADD qty_adjust_this_10 DECIMAL(10,2) DEFAULT 0;
ALTER TABLE registry_fixture.tblmultistoretrn ADD qty_adjust_this_11 DECIMAL(10,2) DEFAULT 0;
ALTER TABLE registry_fixture.tblmultistoretrn ADD qty_adjust_this_12 DECIMAL(10,2) DEFAULT 0;
ALTER TABLE registry_fixture.tblmultistoretrn ADD qty_adjust_this_13 DECIMAL(10,2) DEFAULT 0;
ALTER TABLE registry_fixture.tblmultistoretrn ADD qty_adjust_last DECIMAL(10,2) DEFAULT 0;
UPDATE registry_fixture.tblmultistoretrn SET opening_qty=-4 WHERE store_code='001';
UPDATE registry_fixture.tblmultistoretrn SET opening_qty=50 WHERE store_code='002';
INSERT INTO registry_fixture.tblcustomers (ID,Code,Description,Store) VALUES (51,'CUSTOMER-FIXTURE','Fixture buyer','001'),(52,'CUSTOMER-FIXTURE','Second description','001');
INSERT INTO registry_fixture.tblsalesheader (store,sale_date,doc_type,total_incl,total_tax,total_cost,doc_number,customer) VALUES
    ('001','2026-01-02',210,999,0,0,'PENDING-1','CUSTOMER-FIXTURE'),
    ('002','2026-01-02',2,-115,-15,0,'RETURN-2','CUSTOMER-FIXTURE');
CREATE VIEW registry_fixture.vw_stock_aging AS SELECT store AS StoreCode, total_cost AS InventoryValue FROM registry_fixture.tblsalesheader;
CREATE USER 'registry_fixture'@'127.0.0.1' IDENTIFIED BY '$companyPassword';
GRANT SELECT, INSERT, UPDATE, DELETE ON registry_fixture.* TO 'registry_fixture'@'127.0.0.1';
CREATE USER 'company_migration_fixture'@'127.0.0.1' IDENTIFIED BY '$companyPassword';
GRANT SELECT, CREATE, ALTER ON registry_fixture.* TO 'company_migration_fixture'@'127.0.0.1';
CREATE VIEW registry_fixture.view_stock_on_hand_detailed AS
    SELECT '001' AS store_code,'TEST-001' AS ItemCode,'Fixture inventory' AS Description,
        CAST(10 AS DECIMAL(10,2)) AS AvailableQuantity, 0 AS blocked;
CREATE DATABASE mapping_second;
GRANT SELECT, CREATE, ALTER ON mapping_second.* TO 'company_migration_fixture'@'127.0.0.1';
CREATE TABLE mapping_second.tblusers LIKE registry_fixture.tblusers;
CREATE TABLE mapping_second.tblusergroups LIKE registry_fixture.tblusergroups;
CREATE TABLE mapping_second.tbluserstores LIKE registry_fixture.tbluserstores;
CREATE TABLE mapping_second.tblparameters LIKE registry_fixture.tblparameters;
CREATE TABLE mapping_second.tblcustomers LIKE registry_fixture.tblcustomers;
CREATE TABLE mapping_second.tblsuppliers LIKE registry_fixture.tblsuppliers;
INSERT INTO mapping_second.tblusers SELECT * FROM registry_fixture.tblusers;
INSERT INTO mapping_second.tblusergroups VALUES ('001','Second company permission group',0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,1,0,0);
INSERT INTO mapping_second.tbluserstores VALUES ('fixture-new','002');
CREATE USER 'mapping_second'@'127.0.0.1' IDENTIFIED BY '$companyPassword';
GRANT SELECT, INSERT, UPDATE, DELETE ON mapping_second.* TO 'mapping_second'@'127.0.0.1';
CREATE USER 'incompatible_fixture'@'127.0.0.1' IDENTIFIED BY '$companyPassword';
GRANT SELECT, INSERT, UPDATE, DELETE ON incompatible_fixture.* TO 'incompatible_fixture'@'127.0.0.1';
CREATE USER 'missing_fixture'@'127.0.0.1' IDENTIFIED BY '$companyPassword';
GRANT SELECT, INSERT, UPDATE, DELETE ON missing_fixture.* TO 'missing_fixture'@'127.0.0.1';
"@)
        if ($SupplierReportCheck) {
            $apply.StandardInput.WriteLine(@'
ALTER TABLE registry_fixture.tblsuppliers ADD Address6 VARCHAR(64), ADD TaxCode VARCHAR(10);
ALTER TABLE registry_fixture.tblmultistore ADD address_1 VARCHAR(64), ADD address_2 VARCHAR(64), ADD address_3 VARCHAR(64),
    ADD Info1 VARCHAR(64), ADD Info2 VARCHAR(64), ADD Info3 VARCHAR(64), ADD Info4 VARCHAR(64), ADD Info5 VARCHAR(64);
ALTER TABLE registry_fixture.tblparameters ADD com_logo BLOB;
INSERT INTO registry_fixture.tblparameters (ID, CompanyName, Store) VALUES (1,'Reporting fixture',1);
CREATE TABLE registry_fixture.tblmulticurrency (Code VARCHAR(10), Symbol VARCHAR(5));
INSERT INTO registry_fixture.tblmulticurrency VALUES ('ZAR','R');
ALTER TABLE registry_fixture.tblsalesheader ADD user_id VARCHAR(64), ADD currency_code VARCHAR(10);
ALTER TABLE registry_fixture.tblsaleslines ADD net_mass DECIMAL(10,2), ADD total_incl_disc DECIMAL(10,2);
INSERT INTO registry_fixture.tblsalesheader (store, sale_date, doc_type, doc_number, supplier_num, currency_code, total_incl, total_tax, discount)
VALUES ('001','2026-01-31',10,'PI-1','SUP-001',NULL,115,15,0),
       ('002','2026-01-31',10,'PI-1','SUP-002','ZAR',230,30,0),
       ('001','2026-02-01',10,'PI-2','SUP-001','ZAR',345,45,0);
INSERT INTO registry_fixture.tblsaleslines (store, doc_type, doc_number, item_code, description, quantity, incl_line_total, tax, net_mass)
VALUES ('001',10,'PI-1','TEST-001','Allowed invoice line',2,115,15,1.5),
       ('002',10,'PI-1','TEST-002','Other store invoice line',1,230,30,8),
       ('001',10,'PI-2','TEST-001','Later invoice line',1,345,45,10);
ALTER TABLE registry_fixture.tblledger ADD ViewOrder INT DEFAULT 0, ADD Balance DECIMAL(10,2);
CREATE TABLE registry_fixture.tblsalesman (Code VARCHAR(8), Description VARCHAR(64));
INSERT INTO registry_fixture.tblsalesman VALUES ('001','First'),('002','Second'),('003','Outside range');
CREATE VIEW registry_fixture.view_stock_price AS
SELECT 'A' item_code, 'Allowed' description_1, '001' category_main, 'First' category_name, '001' store_code,
       11.25 selling_incl_1, 0 selling_incl_2, 0 selling_incl_3, 0 selling_incl_4, 0 selling_incl_5,
       0 selling_incl_6, 0 selling_incl_7, 0 selling_incl_8, 0 selling_incl_9, 0 selling_incl_10, 9.50 special_price_incl
UNION ALL SELECT 'B','Restricted','001','First','002',99,0,0,0,0,0,0,0,0,0,0
UNION ALL SELECT 'C','Other category','002','Second','003',88,0,0,0,0,0,0,0,0,0,0;
CREATE VIEW registry_fixture.view_stock_on_hand_detailed AS
SELECT '001' ItemCode, 'One' Description, 'EA' UnitSize, -2 QuantityOnHand, 3 QuantityPO, 1 QuantitySalesOrder,
       0 QuantityUnposted, -1 Balance, '001' store_code, 'First' store_name, 'A' category_main, 'Main' category_name,
       '' barcode, 0 blocked
UNION ALL SELECT '002','Zero','EA',0,0,0,0,0,'003','Third','A','Main','',0
UNION ALL SELECT '001','Restricted','EA',99,0,0,0,99,'002','Second','A','Main','',0;
CREATE TABLE registry_fixture.tblreportsettings (ID INT PRIMARY KEY, report_name VARCHAR(45), `user` VARCHAR(64), date_from DATE, date_to DATE);
INSERT INTO registry_fixture.tblreportsettings VALUES
    (1,'sales_by_itemvx','93','2023-12-01','2023-12-30'),
    (2,'sales_by_itemvx','92','2025-01-01','2025-01-31'),
    (3,'sales_by_itemvx','93','2025-02-28','2025-02-01'),
    (4, 'sales_journalr', '93', '2026-01-01', '2026-01-31'),
    (5, 'sales_journalr', '93', '2026-02-01', '2026-01-31'),
    (6, 'sales_journalr', '92', '2026-02-01', '2026-02-28');
CREATE TABLE registry_fixture.sales_item_fixture (
    id INT PRIMARY KEY, CurrencySymbol VARCHAR(5), doc_number VARCHAR(30), item_code VARCHAR(30),
    Description VARCHAR(60), Quantity DECIMAL(14,4), ExclPrice DECIMAL(14,4), InclPrice DECIMAL(14,4),
    Tax DECIMAL(14,4), ExclusiveTotal DECIMAL(14,4), InclLineTotal DECIMAL(14,4), category VARCHAR(60),
    sale_date DATETIME(6), store VARCHAR(3), StoreDesc VARCHAR(30), doc_type INT, customer VARCHAR(20),
    cost_price DECIMAL(14,4), total_cost DECIMAL(14,4), CustomerCategory VARCHAR(60),
    KEY ix_item_store_date (store, sale_date), KEY ix_item_date (sale_date)
);
CREATE VIEW registry_fixture.view_sales_summary_by_item_category AS SELECT * FROM registry_fixture.sales_item_fixture;
CREATE VIEW registry_fixture.view_sales_summary_by_item AS SELECT * FROM registry_fixture.sales_item_fixture;
INSERT INTO registry_fixture.sales_item_fixture VALUES
 (0,'R','INV-1','0001','Fixture item',3,100,115,45,300,345,'Hardware','2023-12-30 23:59:59.999999','001','First',1,'A',60,180,'Retail'),
 (-1,'R','CN-1','0001','Fixture item',-1,100,115,-15,-100,-115,'Hardware','2023-12-30 00:00:00','001','First',2,'A',50,-50,'Retail'),
 (-2,'R','PRO-1','0002','Zero sales',0,0,0,0,0,0,'Tools','2023-12-30 12:00:00','003','Third',7,'B',0,0,'Wholesale'),
 (-3,'R','PRIVATE','0001','Unassigned',500,100,115,15,50000,57500,'Hardware','2023-12-30 12:00:00','002','Second',1,'A',60,30000,'Retail'),
 (-4,'R','ORDER','0001','Excluded order',500,100,115,15,50000,57500,'Hardware','2023-12-30 12:00:00','001','First',3,'A',60,30000,'Retail');
INSERT INTO registry_fixture.sales_item_fixture
WITH digits AS (SELECT n FROM JSON_TABLE('[0,1,2,3,4,5,6,7,8,9]', '$[*]' COLUMNS(n INT PATH '$')) d),
series AS (SELECT 1+a.n+10*b.n+100*c.n+1000*d.n+10000*e.n AS n FROM digits a CROSS JOIN digits b CROSS JOIN digits c CROSS JOIN digits d CROSS JOIN digits e)
SELECT n,'R',CONCAT('DOC-',n),LPAD(MOD(n,100),4,'0'),CONCAT('Bulk item ',MOD(n,100)),1,10,11.5,1.5,10,11.5,
       IF(MOD(n,4)<2,'Hardware','Tools'),DATE_ADD('2024-01-01', INTERVAL FLOOR((n-1)*730/100000) DAY),
       IF(MOD(n,2)=0,'001','003'),IF(MOD(n,2)=0,'First','Third'),1,'A',6,6,'Retail'
FROM series;
CREATE VIEW registry_fixture.view_sales_journals AS
SELECT 'R' CurrencySymbol, 'CN' doc_number, 2 doc_type, 'Credit note' doc_desc, TIMESTAMP('2026-01-31 23:59:59') sale_date,
       '001' item_code, 'One' description, -1 quantity, 20 cost_price, 115 incl_price, 100 excl_price,
       -15 tax, -115 incl_line_total, -100 exclusive_total, '001' store_code, 'First' store,
       'C001 - Customer' customer, 'Customer' customer_name
UNION ALL SELECT 'R','OTHER',1,'Invoice',DATE('2026-01-31'),'001','One',1,20,115,100,15,115,100,'002','Second','C001 - Customer','Customer'
UNION ALL SELECT 'R','LATER',7,'Proforma',DATE('2026-02-01'),'001','One',1,20,115,100,15,115,100,'003','Third','C001 - Customer','Customer'
UNION ALL SELECT 'R','ORDER',3,'Order',DATE('2026-01-31'),'001','One',1,20,115,100,15,115,100,'003','Third','C001 - Customer','Customer'
UNION ALL SELECT 'R','INV',1,'Invoice',DATE('2026-01-01'),'001','Journal item',3,40,115,100,45,345,300,'003','Third','C001 - Customer','Customer'
UNION ALL SELECT NULL, CONCAT('MIX-', a.n, b.n, c.n), 1, 'Invoice', TIMESTAMP('2026-03-01 23:59:59.999999'),
       '009', NULL, CAST(1.25 AS DECIMAL(22,6)), NULL, 115, 100, 15, 115, 100, '001', 'First', NULL, NULL
FROM JSON_TABLE('[0,1,2,3,4,5,6,7,8,9]', '$[*]' COLUMNS(n INT PATH '$')) a
CROSS JOIN JSON_TABLE('[0,1,2,3,4,5,6,7,8,9]', '$[*]' COLUMNS(n INT PATH '$')) b
CROSS JOIN JSON_TABLE('[0,1,2,3,4,5,6,7,8,9]', '$[*]' COLUMNS(n INT PATH '$')) c;
INSERT INTO registry_fixture.tblentrytype VALUES ('I10','Sales'),('B35','Assets');
UPDATE registry_fixture.tblledger SET Category='I10', BalanceThis01=-25 WHERE Number='1001000';
UPDATE registry_fixture.tblledger SET Category='I10' WHERE Number='1002000';
UPDATE registry_fixture.tblledger SET Category='B35', Balance=40, BalanceThis01=5 WHERE Number='1003000';
UPDATE registry_fixture.tblledgertrn SET GDC='G';
UPDATE registry_fixture.tblledgerparameters
SET StartYear=NULL, PeriodStart13Last='2025-12-01', PeriodEnd13Last='2025-12-31', PeriodDesc13Last='Fixture closing';
INSERT INTO registry_fixture.tblledgertrn (ID, Date, Acc, Store, Amount, GDC) VALUES
    (1001,'2025-12-31','1001000','001',11,'G'),(1002,'2025-12-31','1002000','002',900,'G');
'@)
        }
        }
        $apply.StandardInput.Close()
        $apply.WaitForExit()
        $diagnostic = [regex]::Match($errorOutput.GetAwaiter().GetResult(), 'ERROR (\d+)').Value
        if ($apply.ExitCode -ne 0) { throw "Disposable migration failed. MySQL diagnostic: $diagnostic." }
    }
    catch [System.Management.Automation.MethodInvocationException] {
        if (!$apply.WaitForExit(5000)) { throw }
        $diagnostic = [regex]::Match($errorOutput.GetAwaiter().GetResult(), 'ERROR (\d+)').Value
        throw "Disposable SQL client stopped before fixture setup finished. MySQL diagnostic: $diagnostic."
    }
    finally { $apply.Dispose() }
    if ($ConfiguredAccountOnly) {
        $env:BACKOFFICE_CENTRAL_AUTH_TEST_CONNECTION =
            "Server=127.0.0.1;Port=$port;Database=unused_default;User ID=$fixtureAccount;Password=$rootPassword;Connection Timeout=5"
        $assembly = Join-Path $PSScriptRoot "bin\$Configuration\net9.0\LegendSystems.API.CentralAuth.Tests.dll"
        $backupExecutable = $env:BACKOFFICE_TEST_MYSQL_DUMP
        try {
            $arguments = @('--configured-account-only')
            $env:BACKOFFICE_TEST_MYSQL_DUMP = Join-Path $MySqlHome 'bin\mysqldump.exe'
            if ($BackupChecksOnly) {
                $arguments += '--backup-check-only'
            }
            if ($ReceiptChecksOnly) { $arguments += '--receipt-check-only' }
            dotnet $assembly @arguments
        }
        finally { $env:BACKOFFICE_TEST_MYSQL_DUMP = $backupExecutable }
        if ($LASTEXITCODE -ne 0) { throw 'Configured MySQL account check failed.' }
        return
    }
    $env:BACKOFFICE_CENTRAL_AUTH_TEST_CONNECTION =
        "Server=127.0.0.1;Port=$port;Database=backoffice_auth;User ID=auth_fixture;Password=$appPassword;Connection Timeout=5"
    $env:BACKOFFICE_CENTRAL_AUTH_OWNER_TEST_CONNECTION =
        "Server=127.0.0.1;Port=$port;Database=backoffice_auth;User ID=auth_owner_fixture;Password=$ownerPassword;Connection Timeout=5"
    $env:BACKOFFICE_COMPANY_TEST_CONNECTION =
        "Server=127.0.0.1;Port=$port;Database=registry_fixture;User ID=registry_fixture;Password=$companyPassword"
    $env:BACKOFFICE_CENTRAL_AUTH_MIGRATION_TEST_CONNECTION =
        "Server=127.0.0.1;Port=$port;Database=backoffice_auth;User ID=auth_migration_fixture;Password=$migrationPassword;Connection Timeout=5"
    $assembly = Join-Path $PSScriptRoot "bin\$Configuration\net9.0\LegendSystems.API.CentralAuth.Tests.dll"
    $testArguments = @('--disposable-mysql')
    if ($MigrationChecksOnly) { $testArguments += '--migration-checks-only' }
    if ($IntelligenceChecksOnly) { $testArguments += '--intelligence-checks-only' }
    if ($SupplierReportCheck) { $testArguments += '--supplier-db-report-check' }
    dotnet $assembly @testArguments
    if ($LASTEXITCODE -ne 0) { throw 'Central authentication tests failed.' }
}
finally {
    $env:BACKOFFICE_CENTRAL_AUTH_TEST_CONNECTION = $previousConnection
    $env:BACKOFFICE_CENTRAL_AUTH_OWNER_TEST_CONNECTION = $previousOwnerConnection
    $env:BACKOFFICE_COMPANY_TEST_CONNECTION = $previousCompanyConnection
    $env:BACKOFFICE_CENTRAL_AUTH_MIGRATION_TEST_CONNECTION = $previousMigrationConnection
    if ($process) {
        if ($ready -and !$process.HasExited) {
            $admin = [Diagnostics.ProcessStartInfo]::new((Join-Path $MySqlHome 'bin\mysqladmin.exe'))
            $admin.UseShellExecute = $false
            $admin.CreateNoWindow = $true
            $admin.RedirectStandardError = $true
            foreach ($arg in '--no-defaults', '--protocol=TCP', '--host=127.0.0.1', "--port=$port",
                    '--connect-timeout=3', ("--user=" + $fixtureAccount), 'shutdown') {
                $admin.ArgumentList.Add($arg)
            }
            $admin.Environment['MYSQL_PWD'] = $rootPassword
            $admin.Environment['MYSQL_TEST_LOGIN_FILE'] = Join-Path $fixture 'unused-login-path'
            $shutdown = [Diagnostics.Process]::Start($admin)
            $admin.Environment.Remove('MYSQL_PWD') | Out-Null
            try {
                $null = $shutdown.StandardError.ReadToEnd()
                $shutdown.WaitForExit()
            }
            finally { $shutdown.Dispose() }
        }
        if (Test-Path -LiteralPath $pidFile) {
            $serverPid = (Get-Content -LiteralPath $pidFile -Raw).Trim()
            if ($serverPid -match '^\d+$') {
                $child = Get-CimInstance Win32_Process -Filter "ProcessId=$serverPid" -ErrorAction SilentlyContinue
                if ($child.Name -eq 'mysqld.exe' -and $child.CommandLine.Contains($data)) {
                    Stop-Process -Id $serverPid -ErrorAction SilentlyContinue
                }
            }
        }
        if (!$process.HasExited) {
            Stop-Process -InputObject $process
            $process.WaitForExit()
        }
    }
    $resolved = [IO.Path]::GetFullPath($fixture)
    if ((Split-Path -Parent $resolved) -eq $temp -and
        (Split-Path -Leaf $resolved) -match '^backoffice-auth-db-[a-f0-9]{32}$') {
        for ($retry = 0; $retry -lt 8 -and (Test-Path -LiteralPath $resolved); $retry++) {
            Remove-Item -LiteralPath $resolved -Recurse -Force -ErrorAction SilentlyContinue
            if (Test-Path -LiteralPath $resolved) { Start-Sleep -Milliseconds 300 }
        }
        if (Test-Path -LiteralPath $resolved) { throw 'Disposable MySQL directory could not be removed.' }
    }
}
