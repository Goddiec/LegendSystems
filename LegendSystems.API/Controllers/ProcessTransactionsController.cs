using LegendSystems.API.DataProcessing;
using LegendSystems.API.DataProcessing.DTOs;
using LegendSystems.API.DTOs;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;

using System;
using System.Diagnostics.Metrics;
using System.Reflection.Emit;
using System.Runtime.ConstrainedExecution;
using static System.Runtime.InteropServices.JavaScript.JSType;

namespace LegendSystems.API.Controllers
{
    [ApiController]
    [Route("api/transactions")]
    public class ProcessTransactionsController : ControllerBase
    {
        private readonly TransactionProcessingDbContextFactory _dbFactory;
        private readonly ILogger<ProcessTransactionsController> _logger;

        public ProcessTransactionsController(
            TransactionProcessingDbContextFactory dbFactory,
            ILogger<ProcessTransactionsController> logger)
        {
            _dbFactory = dbFactory;
            _logger = logger;
        }

        [NonAction]
        private async Task<bool> HasEnoughStockAsync(TransactionProcessingDbContext db, string sale_num, string store)
        {
            _logger.LogInformation("1");
            var lines = await db.Database
                .SqlQueryRaw<InvoiceLineDto>(
                    @"SELECT 0 As Value, ID, discount, isSpecial, discount_perc, doc_number, item_code, description, serialNumber, unit, sum(quantity) As quantity, sum(excl_price) As excl_price, sum(incl_price) As incl_price, sum(tax) As tax, sum(tax_per) As tax_per, sum(incl_line_total) As incl_line_total, store, deposit, total_incl_disc, sale_date, deliver, cost_price, tax_type, rep_code, doc_type, sale_time, customer, category, lot_item, period, type, net_mass, status, link, link_qty, DI, ho_sales, qty_left, DocLinked, main_item, IF(supplier IS NULL, '', supplier) AS supplier, IF(edit_date IS NULL, sale_date, edit_date) AS edit_date, IF(edit_time IS NULL, sale_time, edit_time) AS edit_time, smart, int_line_excl, int_line_incl, int_line_tax, int_line_total, exchange_rate_line, commission_item, commission_per, com_group 
                        FROM tblsaleslines 
                        WHERE doc_number = @num GROUP BY item_code",
                    new MySqlParameter("@num", sale_num))
                .ToListAsync();
            _logger.LogInformation("2");

            foreach (var line in lines)
            {
                var stock = await db.Database
                    .SqlQueryRaw<StockCheckDto>(
                        @"SELECT 
                                l.doc_number,
                                0 AS Value,
                                i.physical_item AS PhysicalItem,
                                IFNULL(
                                    (opening_qty
                                    + qty_adjust_last
                                    + qty_buy_last
                                    + qty_buy_this_01 + qty_buy_this_02 + qty_buy_this_03
                                    + qty_buy_this_04 + qty_buy_this_05 + qty_buy_this_06
                                    + qty_buy_this_07 + qty_buy_this_08 + qty_buy_this_09
                                    + qty_buy_this_10 + qty_buy_this_11 + qty_buy_this_12
                                    + qty_buy_this_13
                                    + qty_adjust_this_01 + qty_adjust_this_02 + qty_adjust_this_03
                                    + qty_adjust_this_04 + qty_adjust_this_05 + qty_adjust_this_06
                                    + qty_adjust_this_07 + qty_adjust_this_08 + qty_adjust_this_09
                                    + qty_adjust_this_10 + qty_adjust_this_11 + qty_adjust_this_12
                                    + qty_adjust_this_13)
                                    -
                                    (qty_sell_this_01 + qty_sell_this_02 + qty_sell_this_03
                                    + qty_sell_this_04 + qty_sell_this_05 + qty_sell_this_06
                                    + qty_sell_this_07 + qty_sell_this_08 + qty_sell_this_09
                                    + qty_sell_this_10 + qty_sell_this_11 + qty_sell_this_12
                                    + qty_sell_this_13 + qty_sell_last),
                                0) AS OnHand
                            FROM tblmultistoretrn m
                            JOIN tblinventory i 
                                ON m.item_code = i.item_code
                            JOIN (
                                    SELECT doc_number, item_code
                                    FROM tblsaleslines
                                    WHERE doc_number = @num
                                    AND doc_type IN (1,2,7)
                                    GROUP BY doc_number, item_code
                                 ) l
                                ON m.item_code = l.item_code
                            WHERE m.item_code = @item
                            AND m.store_code = @store",
                        new MySqlParameter("@item", line.item_code),
                        new MySqlParameter("@store", line.store),
                        new MySqlParameter("@num", line.doc_number)
                    )
                    .SingleAsync();
                _logger.LogInformation("3");

                //SERVICE ITEM - ALWAYS ALLOW
                if (stock.PhysicalItem == 0)
                    continue;
                _logger.LogInformation("4");

                //PHYSICAL ITEM WITH NOT ENOUGH STOCK
                if (stock.OnHand < line.quantity)
                    return false;
            }

            _logger.LogInformation("5");
            return true;
        }

        private async Task<List<string>> ItemsHasEnoughStockAsync(TransactionProcessingDbContext db, string sale_num, string store)
        {
            List<string> insufficientItems = new List<string>();

            _logger.LogInformation("Checking enough stock");

            var lines = await db.Database
                .SqlQueryRaw<InvoiceLineDto>(
                @"SELECT 0 As Value, ID, discount, isSpecial, discount_perc, doc_number, item_code, description, serialNumber, unit, 
          SUM(quantity) As quantity, SUM(excl_price) As excl_price, SUM(incl_price) As incl_price, SUM(tax) As tax, 
          SUM(tax_per) As tax_per, SUM(incl_line_total) As incl_line_total, store, deposit, total_incl_disc, sale_date, 
          deliver, cost_price, tax_type, rep_code, doc_type, sale_time, customer, category, lot_item, period, type, 
          net_mass, status, link, link_qty, DI, ho_sales, qty_left, DocLinked, main_item, IF(supplier IS NULL, '', supplier) AS supplier, IF(edit_date IS NULL, sale_date, edit_date) AS edit_date, IF(edit_time IS NULL, sale_time, edit_time) AS edit_time, 
          smart, int_line_excl, int_line_incl, int_line_tax, int_line_total, exchange_rate_line, commission_item, 
          commission_per, com_group
          FROM tblsaleslines
          WHERE doc_number = @num AND doc_type IN (1, 7)
          GROUP BY item_code ORDER BY ID",
                new MySqlParameter("@num", sale_num))
                .ToListAsync();

            foreach (var line in lines)
            {
                var stock = await db.Database
                    .SqlQueryRaw<StockCheckDto>(
                    @"SELECT 
                l.doc_number,
                0 AS Value,
                i.physical_item AS PhysicalItem,
                IFNULL(
                    (opening_qty
                    + qty_adjust_last
                    + qty_buy_last
                    + qty_buy_this_01 + qty_buy_this_02 + qty_buy_this_03
                    + qty_buy_this_04 + qty_buy_this_05 + qty_buy_this_06
                    + qty_buy_this_07 + qty_buy_this_08 + qty_buy_this_09
                    + qty_buy_this_10 + qty_buy_this_11 + qty_buy_this_12
                    + qty_buy_this_13
                    + qty_adjust_this_01 + qty_adjust_this_02 + qty_adjust_this_03
                    + qty_adjust_this_04 + qty_adjust_this_05 + qty_adjust_this_06
                    + qty_adjust_this_07 + qty_adjust_this_08 + qty_adjust_this_09
                    + qty_adjust_this_10 + qty_adjust_this_11 + qty_adjust_this_12
                    + qty_adjust_this_13)
                    -
                    (qty_sell_this_01 + qty_sell_this_02 + qty_sell_this_03
                    + qty_sell_this_04 + qty_sell_this_05 + qty_sell_this_06
                    + qty_sell_this_07 + qty_sell_this_08 + qty_sell_this_09
                    + qty_sell_this_10 + qty_sell_this_11 + qty_sell_this_12
                    + qty_sell_this_13 + qty_sell_last),
                0) AS OnHand
              FROM tblmultistoretrn m
              JOIN tblinventory i ON m.item_code = i.item_code
              JOIN (
                    SELECT doc_number, item_code
                    FROM tblsaleslines
                    WHERE doc_number = @num
                    AND doc_type IN (1, 7)
                    GROUP BY doc_number, item_code
              ) l ON m.item_code = l.item_code
              WHERE m.item_code = @item
              AND m.store_code = @store",
                    new MySqlParameter("@item", line.item_code),
                    new MySqlParameter("@store", line.store),
                    new MySqlParameter("@num", line.doc_number))
                    .SingleAsync();

                if (stock.PhysicalItem == 0)
                    continue;

                if (stock.OnHand < line.quantity)
                {
                    insufficientItems.Add($"{line.item_code} for Store: {line.store} (Need {line.quantity:N2}, Have {stock.OnHand:N2})");
                }
            }

            return insufficientItems;
        }

        private async Task EnsureCustomerExistsAsync(TransactionProcessingDbContext db, string customerCode, string store)
        {
            var exists = await db.Database
                .SqlQueryRaw<int>(
                    @"SELECT 0 As Value, COUNT(*) FROM tblcustomers WHERE Code=@code AND Store = @store",
                    new MySqlParameter("@code", customerCode),
                    new MySqlParameter("@store", store))
                .SingleAsync();

            if (exists == 0)
            {
                // Create missing customer
                await db.Database.ExecuteSqlRawAsync(
                    @"INSERT INTO tblcustomers (Code, Description, Category, Store, TaxCode)
                                    VALUES (@code, 'MISSING CUSTOMER', '001', @store, '001')",
                    new MySqlParameter("@code", customerCode),
                    new MySqlParameter("@store", store));
            }
        }

        private async Task<GroupLedgerAccountsDto> LoadGroupLedgerAccountsAsync(TransactionProcessingDbContext db, string store)
        {
            _logger.LogInformation("1a");
            var group = await db.Database
                .SqlQueryRaw<GroupLedgerAccountsDto>(
                    @"SELECT
                countvar,
                purvar,
                cash,
                voucher,
                credit_card,
                debit_ard   AS debit_card,
                cheque,
                cashup_variance,
                stock_variance,
                cash_drop,
                discount_account,
                snap_scan_account,
                zapper_account,
                fnbqr_account,
                tax_control,
                customer_control,
                supplier_control
              FROM tblgroups
              WHERE code = @store
                AND store = @store
              LIMIT 1",
                    new MySqlParameter("@store", store))
                .SingleOrDefaultAsync();

            if (group == null)
                throw new Exception($"Ledger group not found for store {store}");

            return group;
            _logger.LogInformation("1b");
        }

        [HttpPost("invoice/post")]
        public async Task<IActionResult> PostInvoiceBatch([FromBody] PostTransProcessRequestDto req)
        {
            var logs = new List<ProcessLogDto>();

            _logger.LogInformation("Invoice batch processing started");
            AddLog(logs, "INFO", "START", "Invoice batch processing started", 0);

            var company = Request.Headers["X-Company"].ToString();

            await using var db = await _dbFactory.CreateAsync(company, HttpContext.RequestAborted);

            _logger.LogInformation($"Checking negative stock policy {company}");
            AddLog(logs, "INFO", "CONFIG", "Checking negative stock policy", 5);

            var allowNegativeStock = await db.Database
                .SqlQueryRaw<int>(
                    "SELECT negative_stock As Value FROM tblparameters LIMIT 1")
                .SingleAsync();

            bool canGoNegative = allowNegativeStock == 1;

            _logger.LogInformation("Loading ledger periods");
            AddLog(logs, "INFO", "LEDGER", "Loading ledger periods", 10);

            var ledgerPeriodRow = await db.Database
            .SqlQueryRaw<LedgerPeriodDbDto>(
                @"SELECT
                    PeriodStart01This, PeriodEnd01This,
                    PeriodStart02This, PeriodEnd02This,
                    PeriodStart03This, PeriodEnd03This,
                    PeriodStart04This, PeriodEnd04This,
                    PeriodStart05This, PeriodEnd05This,
                    PeriodStart06This, PeriodEnd06This,
                    PeriodStart07This, PeriodEnd07This,
                    PeriodStart08This, PeriodEnd08This,
                    PeriodStart09This, PeriodEnd09This,
                    PeriodStart10This, PeriodEnd10This,
                    PeriodStart11This, PeriodEnd11This,
                    PeriodStart12This, PeriodEnd12This,
                    PeriodStart13This, PeriodEnd13This,

                    PeriodStart01Last, PeriodEnd01Last,
                    PeriodStart02Last, PeriodEnd02Last,
                    PeriodStart03Last, PeriodEnd03Last,
                    PeriodStart04Last, PeriodEnd04Last,
                    PeriodStart05Last, PeriodEnd05Last,
                    PeriodStart06Last, PeriodEnd06Last,
                    PeriodStart07Last, PeriodEnd07Last,
                    PeriodStart08Last, PeriodEnd08Last,
                    PeriodStart09Last, PeriodEnd09Last,
                    PeriodStart10Last, PeriodEnd10Last,
                    PeriodStart11Last, PeriodEnd11Last,
                    PeriodStart12Last, PeriodEnd12Last,
                    PeriodStart13Last, PeriodEnd13Last
                  FROM tblledgerparameters
                  LIMIT 1")
            .SingleAsync();

            var periods = LedgerPeriodDtoMapper.ToApplicationDto(ledgerPeriodRow);

            _logger.LogInformation("Loading unposted invoices");
            AddLog(logs, "INFO", "INVOICE", "Loading unposted invoices", 15);

            var invoices = await db.Database
                .SqlQueryRaw<TransProcessingDto>(
                    @"SELECT '0000000' As tax_control, s.ID, s.doc_number, s.till_num, s.user_id, s.shift_num, s.doc_type, s.doc_desc, s.sale_date, s.sale_time, s.total_incl, s.disc_percent, s.discount, s.total_tax, s.change_amnt, s.customer, s.sales_code, s.total_tender, s.cash, s.credit_card, s.debit_card, s.cheque, s.voucher, s.account, s.snap_scan, s.zapper, s.extra, s.offline_card, s.fnb_qr, s.round_variance, s.eft, s.CC_detail, s.DC_detail, s.CQ_detail, s.import_status, s.cashed_up, s.store, s.delivery_1, s.delivery_2, s.delivery_3, s.delivery_4, s.delivery_5, s.contact_name, s.customer_VAT_reg, s.delivery_status, s.delivery_date, s.total_cost, s.supplier_num, s.reference_1, IF(s.reference_2 IS NULL, '', s.reference_2) AS reference_2, s.printed, s.deliveryTel, s.disc_per, s.excl_invoice, s.tax_code, s.discount_per, s.Over_Tendered, s.Paid, s.DI, s.crm, s.isSpecial, s.date_edit, s.time_edit, s.gl_num, s.on_hold, s.delivery_notes, s.ho_sales, s.approved, s.weight_total, s.currency_code, s.exchange_rate, s.invoice_used, s.count_num, IF(s.Reprinted_By IS NULL, '', s.Reprinted_By) As Reprinted_By, s.view_quote, s.items_total, s.to_till, s.to_till1, s.to_till2, s.to_till3, s.to_till4, s.to_till5, s.status, s.error_send, s.int_tax, s.int_total, s.int_pay, s.open_status, s.smart_invoice, s.smart_invoice_number, s.sdcId, s.rcptSign, s.mrcNo, s.vsdcRcptPbctDate, s.export_flag, s.export_country, s.export_currency, s.export_rate, s.mtv_flag, s.lpo_number, s.commecial_invoice, s.zm_tax_code, CASE WHEN m.alias IS NULL THEN m.description ELSE m.alias END As store_name 
                      FROM tblsalesheader s JOIN tblmultistore m ON s.store=m.code WHERE import_status = 0 AND doc_type IN (1, 2, 7)")
                .ToListAsync();

            if (!invoices.Any())
            {
                _logger.LogInformation(DateTime.Now + $" ******** ({company}) No invoices to process! ********");
                return Ok(logs);
            }

            foreach (var inv in invoices)
            {
                _logger.LogInformation($"Processing invoice {inv.doc_number} | Store {inv.store}");
                AddLog(logs, "INFO", "INVOICE", $"Processing invoice {inv.doc_number} | Store {inv.store}", 20);
                await using var tx = await db.Database.BeginTransactionAsync();

                try
                {
                    _logger.LogInformation($"Checking stock for invoice {inv.doc_number}");
                    AddLog(logs, "INFO", "STOCK", $"Checking stock for invoice {inv.doc_number}", 25);
                    //Stock check
                    if (!canGoNegative)
                    {
                        _logger.LogInformation($"Insufficient stock for invoice {inv.doc_number}");
                        AddLog(logs, "WARNING", "STOCK", $"Insufficient stock for invoice {inv.doc_number}", 30);
                        var ok = await HasEnoughStockAsync(db, inv.doc_number, inv.store);

                        if (!ok)
                        {
                            var failedItems = await ItemsHasEnoughStockAsync(db, inv.doc_number, inv.store);

                            if (failedItems.Any())
                            {
                                var message = "Insufficient stock for items:\n" + string.Join("\n", failedItems);

                                AddLog(logs, "WARNING", "STOCK", message, 32);
                            }
                            await tx.RollbackAsync();
                            _logger.LogInformation($"Failed to process document {inv.doc_number}");
                            AddLog(logs, "ERROR", "FAILED", $"Failed to process document {inv.doc_number}", 100);
                            continue;
                        }
                    }

                    _logger.LogInformation($"Posting ledger entries for invoice {inv.doc_number}");
                    AddLog(logs, "INFO", "LEDGER", $"Posting ledger entries for invoice {inv.doc_number}", 40);
                    var ledgerAccounts = await LoadGroupLedgerAccountsAsync(db, inv.store);

                    var countvar = ledgerAccounts.countvar;
                    var purvar = ledgerAccounts.purvar;
                    var cash = ledgerAccounts.cash;
                    var voucher = ledgerAccounts.voucher;
                    var credit_card = ledgerAccounts.credit_card;
                    var debit_card = ledgerAccounts.debit_card;
                    var cheque = ledgerAccounts.cheque;
                    var cashup_variance = ledgerAccounts.cashup_variance;
                    var stock_variance = ledgerAccounts.stock_variance;
                    var cash_drop = ledgerAccounts.cash_drop;
                    var discount_account = ledgerAccounts.discount_account;
                    var snap_scan = ledgerAccounts.snap_scan_account;
                    var zapper = ledgerAccounts.zapper_account;
                    var fnb_qr = ledgerAccounts.fnbqr_account;
                    var TaxControlAcc = ledgerAccounts.tax_control;
                    var CustomerControlAcc = ledgerAccounts.customer_control;

                    // Resolve ledger period
                    var month = LedgerPeriodTransResolver.Resolve(inv.sale_date, periods, req.IsLastYear);
                    string month_per = month.ToString("D2");
                    var glColumn = req.IsLastYear ? "BalanceLast" : "BalanceThis";
                    var cuColumn = req.IsLastYear ? "LastBal" : "Balance";
                    var cuSaleColumn = req.IsLastYear ? "LastSalesBal" : "SalesBal";
                    var suColumn = req.IsLastYear ? "LastBalance" : "Balance";
                    var qtySellColumn = "qty_sell_this_";
                    var amtSellColumn = "amnt_sell_this_";
                    var saleManColumn = "BalanceThis";

                    if (Convert.ToDecimal(inv.total_tax) != Convert.ToDecimal(0))
                    {
                        _logger.LogInformation($"Posting tax transaction for invoice {inv.doc_number}");
                        AddLog(logs, "INFO", "TAX", $"Posting tax transaction for invoice {inv.doc_number}", 50);
                        await db.Database.ExecuteSqlRawAsync(
                       $@"INSERT INTO tblledgertrn (POSReference, GDC, Acc, Per, Date, Type, Reference, Amount, Tax, Description, Store, LinkAcc, ExchangeRate)
                                            VALUES (@POSReference, 'G', @Acc, @Per, @Date, @Type, @Reference, @Amount, 0.00, @Description, @Store, @LinkAcc, @ExchangeRate)",
                            new MySqlParameter("@POSReference", inv.reference_1),
                            new MySqlParameter("@Acc", TaxControlAcc),
                            new MySqlParameter("@Per", month_per),
                            new MySqlParameter("@Date", inv.sale_date),
                            new MySqlParameter("@Type", inv.doc_type),
                            new MySqlParameter("@Reference", inv.doc_number),
                            new MySqlParameter("@Amount", -inv.total_tax),
                            new MySqlParameter("@Description", "Tax entry " + inv.doc_desc),
                            new MySqlParameter("@Store", inv.store),
                            new MySqlParameter("@LinkAcc", ""),
                            new MySqlParameter("@ExchangeRate", inv.exchange_rate)
                        );

                        if (TaxControlAcc.Substring(TaxControlAcc.Length - 3) != "000")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -inv.total_tax),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", TaxControlAcc.Remove(4) + "000"));

                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -inv.total_tax),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", TaxControlAcc));
                        }
                        else
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                 $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                 new MySqlParameter("@amt", -inv.total_tax),
                                 new MySqlParameter("@store", inv.store),
                                 new MySqlParameter("@num", TaxControlAcc));
                        }

                        await db.Database.ExecuteSqlRawAsync(
                      $@"INSERT INTO tblledgertrn (POSReference, GDC, Acc, Per, Date, Type, Reference, Amount, Tax, Description, Store, LinkAcc, TaxReport, ExchangeRate)
                                           VALUES (@POSReference, 'C', @Acc, @Per, @Date, @Type, @Reference, @Amount, @Tax, @Description, @Store, @LinkAcc, @TaxReport, @ExchangeRate)",
                           new MySqlParameter("@POSReference", inv.reference_1),
                           new MySqlParameter("@Acc", inv.customer),
                           new MySqlParameter("@Per", month_per),
                           new MySqlParameter("@Date", inv.sale_date),
                           new MySqlParameter("@Type", inv.doc_type),
                           new MySqlParameter("@Reference", inv.doc_number),
                           new MySqlParameter("@Amount", inv.total_incl),
                           new MySqlParameter("@Tax", inv.total_tax),
                           new MySqlParameter("@Description", inv.doc_desc + " - " + inv.doc_number),
                           new MySqlParameter("@Store", inv.store),
                           new MySqlParameter("@LinkAcc", ""),
                           new MySqlParameter("@TaxReport", "1"),
                           new MySqlParameter("@ExchangeRate", inv.exchange_rate)
                       );

                        await db.Database.ExecuteSqlRawAsync(
                      $@"INSERT INTO tbltaxtrans (tax_date, sale_date, sale_time, tax_type, trans_type, account, reference, description, exclusive_amnt, inclusive_amnt, tax_amnt, store, exchange_rate)
                                          VALUES (CURDATE(), @sale_date, @sale_time, @tax_type, @trans_type, @account, @reference, @description, @exclusive_amnt, @inclusive_amnt, @tax_amnt, @store, @exchange_rate)",
                           new MySqlParameter("@sale_date", inv.sale_date),
                           new MySqlParameter("@sale_time", inv.sale_time),
                           new MySqlParameter("@tax_type", inv.tax_code),
                           new MySqlParameter("@trans_type", inv.doc_type),
                           new MySqlParameter("@account", inv.customer),
                           new MySqlParameter("@reference", inv.doc_number),
                           new MySqlParameter("@description", inv.doc_desc + " - " + inv.doc_number),
                           new MySqlParameter("@exclusive_amnt", inv.total_incl - inv.total_tax),
                           new MySqlParameter("@inclusive_amnt", inv.total_incl),
                           new MySqlParameter("@tax_amnt", inv.total_tax),
                           new MySqlParameter("@store", inv.store),
                           new MySqlParameter("@exchange_rate", inv.exchange_rate)
                       );
                    }

                    if (CustomerControlAcc.Substring(CustomerControlAcc.Length - 3) != "000")
                    {
                        await db.Database.ExecuteSqlRawAsync(
                            $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                            new MySqlParameter("@amt", inv.total_incl),
                            new MySqlParameter("@store", inv.store),
                            new MySqlParameter("@num", CustomerControlAcc.Remove(4) + "000"));

                        await db.Database.ExecuteSqlRawAsync(
                            $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                            new MySqlParameter("@amt", inv.total_incl),
                            new MySqlParameter("@store", inv.store),
                            new MySqlParameter("@num", CustomerControlAcc));
                    }
                    else
                    {
                        await db.Database.ExecuteSqlRawAsync(
                             $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                             new MySqlParameter("@amt", inv.total_incl),
                             new MySqlParameter("@store", inv.store),
                             new MySqlParameter("@num", CustomerControlAcc));
                    }

                    // ================= INVOICE LINES =====================
                    var lines = await db.Database
                        .SqlQueryRaw<InvoicePostingLineDto>(
                            @"
                        SELECT IF(s.pay_type IS NULL, '', s.pay_type) As pay_type, s.sale_time, IF(s.edit_date IS NULL, s.sale_date, s.edit_date) As edit_date, IF(s.edit_time IS NULL, s.sale_time, s.edit_time) As edit_time, s.int_line_excl, s.int_line_incl, s.int_line_tax, s.int_line_total, s.exchange_rate_line, s.unit, s.type, s.tax_type, s.total_incl_disc, s.tax_per, IF(s.supplier IS NULL, '', s.supplier) As supplier, s.store, s.status, s.smart, s.sale_date, s.serialNumber, s.qty_left, s.rep_code, s.period, s.net_mass, s.main_item, s.link, s.link_qty, s.lot_item, s.isSpecial, s.incl_price, s.ho_sales, s.excl_price, s.doc_type, s.doc_number, s.discount_perc, s.discount, s.deposit, s.deliver, s.customer, s.cost_price, s.commission_per, s.commission_item, s.com_group, s.category, s.ID, s.DI, IFNULL(s.DocLinked, '') AS DocLinked, TRIM(s.item_code) AS item_code,
                            CASE WHEN m.store_code IS NULL THEN s.store ELSE m.store_code END AS store_code,
                            CASE WHEN m.group_num IS NULL THEN '000' ELSE m.group_num END AS group_num,
                            (((s.incl_line_total - s.tax)
                              - ((h.discount_per / 100) * (s.incl_line_total - s.tax)))
                              * h.exchange_rate) AS total_after_disc,
                            (s.incl_line_total * h.exchange_rate) AS incl_line_total,
                            (s.tax * h.exchange_rate) AS Tax,
                            ((m.cost_this_13 * s.quantity) * h.exchange_rate) AS cost_this_13,
                            s.quantity,
                            g.sales,
                            g.inventory,
                            g.cos,
                            g.countvar,
                            g.purvar,
                            g.customer_control,
                            g.tax_control,
                            s.description,
                            i.category_main,
                            0 AS QtyOnHand,
                            '0000000' As grn_control,
                            '0000000' As supplier_control
                        FROM tblsaleslines s
                        JOIN tblsalesheader h ON s.doc_number = h.doc_number
                        LEFT JOIN tblmultistoretrn m ON s.item_code = m.item_code AND m.store_code = s.store
                        LEFT JOIN tblinventory i ON s.item_code = i.item_code
                        LEFT JOIN tblgroups g ON m.group_num = g.Code AND g.store = s.store
                        WHERE s.doc_number = @doc
                          AND s.store = @store
                          AND s.item_code <> '.'",
                            new MySqlParameter("@doc", inv.doc_number),
                            new MySqlParameter("@store", inv.store)
                        )
                        .ToListAsync();
                    foreach (var line in lines)
                    {
                        //================= SALES LEDGER =================
                        if (line.type == "G")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                            $@"INSERT INTO tblledgertrn (POSReference, GDC, Acc, Per, Date, Type, Reference, Amount, Tax, Description, Store, LinkAcc, ExchangeRate)
                                                     VALUES (@POSReference, 'G', @Acc, @Per, @Date, @Type, @Reference, @Amount, @Tax, @Description, @Store, @LinkAcc, @ExchangeRate)",
                            new MySqlParameter("@POSReference", inv.reference_1),
                            new MySqlParameter("@Acc", line.item_code),
                            new MySqlParameter("@Per", month_per),
                            new MySqlParameter("@Date", inv.sale_date),
                            new MySqlParameter("@Type", "100"),
                            new MySqlParameter("@Reference", line.doc_number),
                            new MySqlParameter("@Amount", -(line.incl_line_total - line.tax)),
                            new MySqlParameter("@Tax", line.tax),
                            new MySqlParameter("@Description", line.description + " - " + line.doc_number),
                            new MySqlParameter("@Store", inv.store),
                            new MySqlParameter("@LinkAcc", ""),
                            new MySqlParameter("@ExchangeRate", line.exchange_rate_line)
                        );
                            if (line.item_code.Substring(line.item_code.Length - 3) != "000")
                            {
                                await db.Database.ExecuteSqlRawAsync(
                                    $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                    new MySqlParameter("@amt", -(line.incl_line_total - line.tax)),
                                    new MySqlParameter("@store", inv.store),
                                    new MySqlParameter("@num", line.item_code.Remove(4) + "000"));

                                await db.Database.ExecuteSqlRawAsync(
                                    $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                    new MySqlParameter("@amt", -(line.incl_line_total - line.tax)),
                                    new MySqlParameter("@store", inv.store),
                                    new MySqlParameter("@num", line.item_code));
                            }
                            else
                            {
                                await db.Database.ExecuteSqlRawAsync(
                                     $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                     new MySqlParameter("@amt", -(line.incl_line_total - line.tax)),
                                     new MySqlParameter("@store", inv.store),
                                     new MySqlParameter("@num", line.item_code));
                            }
                        }
                        else
                        {
                            if (line.doc_type == "1" || line.doc_type == "7")//TAX INVOICE
                            {
                                await db.Database.ExecuteSqlRawAsync(
                            $@"INSERT INTO tblledgertrn (POSReference, GDC, Acc, Per, Date, Type, Reference, Amount, Tax, Description, Store, LinkAcc, ExchangeRate)
                                                 VALUES (@POSReference, 'G', @Acc, @Per, @Date, @Type, @Reference, @Amount, @Tax, @Description, @Store, @LinkAcc, @ExchangeRate)",
                            new MySqlParameter("@POSReference", inv.reference_1),
                            new MySqlParameter("@Acc", line.cos),
                            new MySqlParameter("@Per", month_per),
                            new MySqlParameter("@Date", inv.sale_date),
                            new MySqlParameter("@Type", "100"),
                            new MySqlParameter("@Reference", line.doc_number),
                            new MySqlParameter("@Amount", line.cost_this_13),
                            new MySqlParameter("@Tax", "0.00"),
                            new MySqlParameter("@Description", line.description + " - " + line.item_code),
                            new MySqlParameter("@Store", inv.store),
                            new MySqlParameter("@LinkAcc", line.inventory),
                            new MySqlParameter("@ExchangeRate", inv.exchange_rate)
                        );

                                if (line.cos.Substring(line.cos.Length - 3) != "000")
                                {
                                    await db.Database.ExecuteSqlRawAsync(
                                        $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                        new MySqlParameter("@amt", line.cost_this_13),
                                        new MySqlParameter("@store", inv.store),
                                        new MySqlParameter("@num", line.cos.Remove(4) + "000"));

                                    await db.Database.ExecuteSqlRawAsync(
                                        $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                        new MySqlParameter("@amt", line.cost_this_13),
                                        new MySqlParameter("@store", inv.store),
                                        new MySqlParameter("@num", line.cos));
                                }
                                else
                                {
                                    await db.Database.ExecuteSqlRawAsync(
                                         $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                         new MySqlParameter("@amt", line.cost_this_13),
                                         new MySqlParameter("@store", inv.store),
                                         new MySqlParameter("@num", line.cos));
                                }

                                await db.Database.ExecuteSqlRawAsync(
                                $@"INSERT INTO tblledgertrn (POSReference, GDC, Acc, Per, Date, Type, Reference, Amount, Tax, Description, Store, LinkAcc, ExchangeRate)
                                                     VALUES (@POSReference, 'G', @Acc, @Per, @Date, @Type, @Reference, @Amount, @Tax, @Description, @Store, @LinkAcc, @ExchangeRate)",
                                new MySqlParameter("@POSReference", inv.reference_1),
                                new MySqlParameter("@Acc", line.inventory),
                                new MySqlParameter("@Per", month_per),
                                new MySqlParameter("@Date", inv.sale_date),
                                new MySqlParameter("@Type", "100"),
                                new MySqlParameter("@Reference", line.doc_number),
                                new MySqlParameter("@Amount", -line.cost_this_13),
                                new MySqlParameter("@Tax", "0.00"),
                                new MySqlParameter("@Description", line.description + " - " + line.item_code),
                                new MySqlParameter("@Store", inv.store),
                                new MySqlParameter("@LinkAcc", line.cos),
                                new MySqlParameter("@ExchangeRate", inv.exchange_rate)
                            );

                                if (line.inventory.Substring(line.inventory.Length - 3) != "000")
                                {
                                    await db.Database.ExecuteSqlRawAsync(
                                        $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                        new MySqlParameter("@amt", -line.cost_this_13),
                                        new MySqlParameter("@store", inv.store),
                                        new MySqlParameter("@num", line.inventory.Remove(4) + "000"));

                                    await db.Database.ExecuteSqlRawAsync(
                                        $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                        new MySqlParameter("@amt", -line.cost_this_13),
                                        new MySqlParameter("@store", inv.store),
                                        new MySqlParameter("@num", line.inventory));
                                }
                                else
                                {
                                    await db.Database.ExecuteSqlRawAsync(
                                         $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                         new MySqlParameter("@amt", -line.cost_this_13),
                                         new MySqlParameter("@store", inv.store),
                                         new MySqlParameter("@num", line.inventory));
                                }

                                await db.Database.ExecuteSqlRawAsync(
                            $@"INSERT INTO tblledgertrn (POSReference, GDC, Acc, Per, Date, Type, Reference, Amount, Tax, Description, Store, LinkAcc, ExchangeRate)
                                                 VALUES (@POSReference, 'G', @Acc, @Per, @Date, @Type, @Reference, @Amount, @Tax, @Description, @Store, @LinkAcc, @ExchangeRate)",
                            new MySqlParameter("@POSReference", inv.reference_1),
                            new MySqlParameter("@Acc", line.sales),
                            new MySqlParameter("@Per", month_per),
                            new MySqlParameter("@Date", inv.sale_date),
                            new MySqlParameter("@Type", "100"),
                            new MySqlParameter("@Reference", line.doc_number),
                            new MySqlParameter("@Amount", -line.total_after_disc),
                            new MySqlParameter("@Tax", "0.00"),
                            new MySqlParameter("@Description", line.description + " - " + line.doc_number),
                            new MySqlParameter("@Store", inv.store),
                            new MySqlParameter("@LinkAcc", CustomerControlAcc),
                            new MySqlParameter("@ExchangeRate", inv.exchange_rate)
                        );

                                if (line.sales.Substring(line.sales.Length - 3) != "000")
                                {
                                    await db.Database.ExecuteSqlRawAsync(
                                        $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                        new MySqlParameter("@amt", -line.total_after_disc),
                                        new MySqlParameter("@store", inv.store),
                                        new MySqlParameter("@num", line.sales.Remove(4) + "000"));

                                    await db.Database.ExecuteSqlRawAsync(
                                        $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                        new MySqlParameter("@amt", -line.total_after_disc),
                                        new MySqlParameter("@store", inv.store),
                                        new MySqlParameter("@num", line.sales));
                                }
                                else
                                {
                                    await db.Database.ExecuteSqlRawAsync(
                                         $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                         new MySqlParameter("@amt", -line.total_after_disc),
                                         new MySqlParameter("@store", inv.store),
                                         new MySqlParameter("@num", line.sales));
                                }
                            }//END OF TAX INVOICE
                            else if (line.doc_type == "2")//CREDIT NOTE
                            {
                                await db.Database.ExecuteSqlRawAsync(
                            $@"INSERT INTO tblledgertrn (POSReference, GDC, Acc, Per, Date, Type, Reference, Amount, Tax, Description, Store, LinkAcc, ExchangeRate)
                                                 VALUES (@POSReference, 'G', @Acc, @Per, @Date, @Type, @Reference, @Amount, @Tax, @Description, @Store, @LinkAcc, @ExchangeRate)",
                            new MySqlParameter("@POSReference", inv.reference_1),
                            new MySqlParameter("@Acc", line.cos),
                            new MySqlParameter("@Per", month_per),
                            new MySqlParameter("@Date", inv.sale_date),
                            new MySqlParameter("@Type", "100"),
                            new MySqlParameter("@Reference", line.doc_number),
                            new MySqlParameter("@Amount", line.cost_this_13),
                            new MySqlParameter("@Tax", "0.00"),
                            new MySqlParameter("@Description", line.description + " - " + line.item_code),
                            new MySqlParameter("@Store", inv.store),
                            new MySqlParameter("@LinkAcc", line.inventory),
                            new MySqlParameter("@ExchangeRate", inv.exchange_rate)
                        );

                                if (line.cos.Substring(line.cos.Length - 3) != "000")
                                {
                                    await db.Database.ExecuteSqlRawAsync(
                                        $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                        new MySqlParameter("@amt", line.cost_this_13),
                                        new MySqlParameter("@store", inv.store),
                                        new MySqlParameter("@num", line.cos.Remove(4) + "000"));

                                    await db.Database.ExecuteSqlRawAsync(
                                        $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                        new MySqlParameter("@amt", line.cost_this_13),
                                        new MySqlParameter("@store", inv.store),
                                        new MySqlParameter("@num", line.cos));
                                }
                                else
                                {
                                    await db.Database.ExecuteSqlRawAsync(
                                         $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                         new MySqlParameter("@amt", line.cost_this_13),
                                         new MySqlParameter("@store", inv.store),
                                         new MySqlParameter("@num", line.cos));
                                }

                                await db.Database.ExecuteSqlRawAsync(
                            $@"INSERT INTO tblledgertrn (POSReference, GDC, Acc, Per, Date, Type, Reference, Amount, Tax, Description, Store, LinkAcc, ExchangeRate)
                                                 VALUES (@POSReference, 'G', @Acc, @Per, @Date, @Type, @Reference, @Amount, @Tax, @Description, @Store, @LinkAcc, @ExchangeRate)",
                            new MySqlParameter("@POSReference", inv.reference_1),
                            new MySqlParameter("@Acc", line.inventory),
                            new MySqlParameter("@Per", month_per),
                            new MySqlParameter("@Date", inv.sale_date),
                            new MySqlParameter("@Type", "100"),
                            new MySqlParameter("@Reference", line.doc_number),
                            new MySqlParameter("@Amount", -line.cost_this_13),
                            new MySqlParameter("@Tax", "0.00"),
                            new MySqlParameter("@Description", line.description + " - " + line.item_code),
                            new MySqlParameter("@Store", inv.store),
                            new MySqlParameter("@LinkAcc", line.cos),
                            new MySqlParameter("@ExchangeRate", inv.exchange_rate)
                        );

                                if (line.inventory.Substring(line.inventory.Length - 3) != "000")
                                {
                                    await db.Database.ExecuteSqlRawAsync(
                                        $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                        new MySqlParameter("@amt", -line.cost_this_13),
                                        new MySqlParameter("@store", inv.store),
                                        new MySqlParameter("@num", line.inventory.Remove(4) + "000"));

                                    await db.Database.ExecuteSqlRawAsync(
                                        $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                        new MySqlParameter("@amt", -line.cost_this_13),
                                        new MySqlParameter("@store", inv.store),
                                        new MySqlParameter("@num", line.inventory));
                                }
                                else
                                {
                                    await db.Database.ExecuteSqlRawAsync(
                                         $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                         new MySqlParameter("@amt", -line.cost_this_13),
                                         new MySqlParameter("@store", inv.store),
                                         new MySqlParameter("@num", line.inventory));
                                }

                                await db.Database.ExecuteSqlRawAsync(
                             $@"INSERT INTO tblledgertrn (POSReference, GDC, Acc, Per, Date, Type, Reference, Amount, Tax, Description, Store, LinkAcc, ExchangeRate)
                                                  VALUES (@POSReference, 'G', @Acc, @Per, @Date, @Type, @Reference, @Amount, @Tax, @Description, @Store, @LinkAcc, @ExchangeRate)",
                             new MySqlParameter("@POSReference", inv.reference_1),
                             new MySqlParameter("@Acc", line.sales),
                             new MySqlParameter("@Per", month_per),
                             new MySqlParameter("@Date", inv.sale_date),
                             new MySqlParameter("@Type", "102"),
                             new MySqlParameter("@Reference", line.doc_number),
                             new MySqlParameter("@Amount", -line.total_after_disc),
                             new MySqlParameter("@Tax", "0.00"),
                             new MySqlParameter("@Description", line.description + " - " + line.doc_number),
                             new MySqlParameter("@Store", inv.store),
                             new MySqlParameter("@LinkAcc", CustomerControlAcc),
                             new MySqlParameter("@ExchangeRate", inv.exchange_rate)
                         );

                                if (line.sales.Substring(line.sales.Length - 3) != "000")
                                {
                                    await db.Database.ExecuteSqlRawAsync(
                                        $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                        new MySqlParameter("@amt", -line.total_after_disc),
                                        new MySqlParameter("@store", inv.store),
                                        new MySqlParameter("@num", line.sales.Remove(4) + "000"));

                                    await db.Database.ExecuteSqlRawAsync(
                                        $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                        new MySqlParameter("@amt", -line.total_after_disc),
                                        new MySqlParameter("@store", inv.store),
                                        new MySqlParameter("@num", line.sales));
                                }
                                else
                                {
                                    await db.Database.ExecuteSqlRawAsync(
                                         $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                         new MySqlParameter("@amt", -line.total_after_disc),
                                         new MySqlParameter("@store", inv.store),
                                         new MySqlParameter("@num", line.sales));
                                }
                            }//END OF CREDIT NOTE
                        }
                    }

                    var total_money = ((((inv.cash - inv.change_amnt) + inv.credit_card + inv.debit_card + inv.cheque + inv.voucher + inv.account + inv.snap_scan + inv.zapper + inv.extra + inv.offline_card + inv.fnb_qr + inv.eft) + inv.discount) * inv.exchange_rate);
                    var cashAmnt = (inv.cash - inv.change_amnt);
                    await db.Database.ExecuteSqlRawAsync(
                                         $@"UPDATE tblcustomers SET Status=0, t1=0, t2=0, t3=0, t4=0, t5=0, t6=0, t7=0, t8=0, t9=0, t10=0, {cuColumn}{month_per} = {cuColumn}{month_per} + @amt, {cuSaleColumn}{month_per} = {cuSaleColumn}{month_per} + @amt WHERE Code=@num AND Store=@store;",
                                         new MySqlParameter("@amt", total_money),
                                         new MySqlParameter("@store", inv.store),
                                         new MySqlParameter("@num", inv.customer));

                    if (Convert.ToDecimal(cashAmnt) > Convert.ToDecimal(0))
                    {
                        await db.Database.ExecuteSqlRawAsync(
                             $@"INSERT INTO tblledgertrn (POSReference, GDC, Acc, Per, Date,Type, Reference, Amount, Tax, Description, Store, LinkAcc, ExchangeRate)
                                                  VALUES (@POSReference, 'G', @Acc, @Per, @Date, @Type, @Reference, @Amount, @Tax, @Description, @Store, @LinkAcc, @ExchangeRate)",
                             new MySqlParameter("@POSReference", inv.reference_1),
                             new MySqlParameter("@Acc", cash),
                             new MySqlParameter("@Per", month_per),
                             new MySqlParameter("@Date", inv.sale_date),
                             new MySqlParameter("@Type", inv.doc_type),
                             new MySqlParameter("@Reference", inv.doc_number),
                             new MySqlParameter("@Amount", cashAmnt),
                             new MySqlParameter("@Tax", "0.00"),
                             new MySqlParameter("@Description", "Receipt Store - " + inv.store + " - " + inv.store_name),
                             new MySqlParameter("@Store", inv.store),
                             new MySqlParameter("@LinkAcc", CustomerControlAcc),
                             new MySqlParameter("@ExchangeRate", inv.exchange_rate)
                         );

                        if (cash.Substring(cash.Length - 3) != "000")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", cashAmnt),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", cash.Remove(4) + "000"));

                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", cashAmnt),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", cash));
                        }
                        else
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                 $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                 new MySqlParameter("@amt", cashAmnt),
                                 new MySqlParameter("@store", inv.store),
                                 new MySqlParameter("@num", cash));
                        }

                        await db.Database.ExecuteSqlRawAsync(
                             $@"INSERT INTO tblledgertrn (POSReference, GDC, Acc, Per, Date,Type, Reference, Amount, Tax, Description, Store, LinkAcc, ExchangeRate)
                                                  VALUES (@POSReference, 'C', @Acc, @Per, @Date, @Type, @Reference, @Amount, @Tax, @Description, @Store, @LinkAcc, @ExchangeRate)",
                             new MySqlParameter("@POSReference", inv.reference_1),
                             new MySqlParameter("@Acc", inv.customer),
                             new MySqlParameter("@Per", month_per),
                             new MySqlParameter("@Date", inv.sale_date),
                             new MySqlParameter("@Type", inv.doc_type),
                             new MySqlParameter("@Reference", inv.doc_number),
                             new MySqlParameter("@Amount", -(cashAmnt + inv.discount)),
                             new MySqlParameter("@Tax", "0.00"),
                             new MySqlParameter("@Description", "DC Receipt " + inv.store_name),
                             new MySqlParameter("@Store", inv.store),
                             new MySqlParameter("@LinkAcc", cash),
                             new MySqlParameter("@ExchangeRate", inv.exchange_rate)
                         );

                        if (CustomerControlAcc.Substring(CustomerControlAcc.Length - 3) != "000")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -cashAmnt),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", CustomerControlAcc.Remove(4) + "000"));

                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -cashAmnt),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", CustomerControlAcc));
                        }
                        else
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                 $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                 new MySqlParameter("@amt", -cashAmnt),
                                 new MySqlParameter("@store", inv.store),
                                 new MySqlParameter("@num", CustomerControlAcc));
                        }

                        await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblcustomers SET Status=0, t1=0, t2=0, t3=0, t4=0, t5=0, t6=0, t7=0, t8=0, t9=0, t10=0, {cuColumn}{month_per} = {cuColumn}{month_per} + @amt WHERE Code=@num AND Store=@store;",
                                new MySqlParameter("@amt", -cashAmnt),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", inv.customer));
                    }

                    if (Convert.ToDecimal(inv.snap_scan) > Convert.ToDecimal(0))
                    {
                        await db.Database.ExecuteSqlRawAsync(
                             $@"INSERT INTO tblledgertrn (POSReference, GDC, Acc, Per, Date,Type, Reference, Amount, Tax, Description, Store, LinkAcc, ExchangeRate)
                                                  VALUES (@POSReference, 'G', @Acc, @Per, @Date, @Type, @Reference, @Amount, @Tax, @Description, @Store, @LinkAcc, @ExchangeRate)",
                             new MySqlParameter("@POSReference", inv.reference_1),
                             new MySqlParameter("@Acc", snap_scan),
                             new MySqlParameter("@Per", month_per),
                             new MySqlParameter("@Date", inv.sale_date),
                             new MySqlParameter("@Type", inv.doc_type),
                             new MySqlParameter("@Reference", inv.doc_number),
                             new MySqlParameter("@Amount", inv.snap_scan),
                             new MySqlParameter("@Tax", "0.00"),
                             new MySqlParameter("@Description", "Receipt Store - " + inv.store + " - " + inv.store_name),
                             new MySqlParameter("@Store", inv.store),
                             new MySqlParameter("@LinkAcc", CustomerControlAcc),
                             new MySqlParameter("@ExchangeRate", inv.exchange_rate)
                         );

                        if (snap_scan.Substring(snap_scan.Length - 3) != "000")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", inv.snap_scan),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", snap_scan.Remove(4) + "000"));

                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", inv.snap_scan),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", snap_scan));
                        }
                        else
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                 $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                 new MySqlParameter("@amt", inv.snap_scan),
                                 new MySqlParameter("@store", inv.store),
                                 new MySqlParameter("@num", snap_scan));
                        }

                        await db.Database.ExecuteSqlRawAsync(
                             $@"INSERT INTO tblledgertrn (POSReference, GDC, Acc, Per, Date,Type, Reference, Amount, Tax, Description, Store, LinkAcc, ExchangeRate)
                                                  VALUES (@POSReference, 'C', @Acc, @Per, @Date, @Type, @Reference, @Amount, @Tax, @Description, @Store, @LinkAcc, @ExchangeRate)",
                             new MySqlParameter("@POSReference", inv.reference_1),
                             new MySqlParameter("@Acc", inv.customer),
                             new MySqlParameter("@Per", month_per),
                             new MySqlParameter("@Date", inv.sale_date),
                             new MySqlParameter("@Type", inv.doc_type),
                             new MySqlParameter("@Reference", inv.doc_number),
                             new MySqlParameter("@Amount", -(inv.snap_scan + inv.discount)),
                             new MySqlParameter("@Tax", "0.00"),
                             new MySqlParameter("@Description", "Receipt Store - " + inv.store + " - " + inv.store_name),
                             new MySqlParameter("@Store", inv.store),
                             new MySqlParameter("@LinkAcc", snap_scan),
                             new MySqlParameter("@ExchangeRate", inv.exchange_rate)
                         );

                        if (CustomerControlAcc.Substring(CustomerControlAcc.Length - 3) != "000")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -(inv.snap_scan + inv.discount)),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", CustomerControlAcc.Remove(4) + "000"));

                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -(inv.snap_scan + inv.discount)),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", CustomerControlAcc));
                        }
                        else
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                 $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                 new MySqlParameter("@amt", -(inv.snap_scan + inv.discount)),
                                 new MySqlParameter("@store", inv.store),
                                 new MySqlParameter("@num", CustomerControlAcc));
                        }
                    }

                    if (Convert.ToDecimal(inv.credit_card) > Convert.ToDecimal(0))
                    {
                        await db.Database.ExecuteSqlRawAsync(
                             $@"INSERT INTO tblledgertrn (POSReference, GDC, Acc, Per, Date,Type, Reference, Amount, Tax, Description, Store, LinkAcc, ExchangeRate)
                                                  VALUES (@POSReference, 'G', @Acc, @Per, @Date, @Type, @Reference, @Amount, @Tax, @Description, @Store, @LinkAcc, @ExchangeRate)",
                             new MySqlParameter("@POSReference", inv.reference_1),
                             new MySqlParameter("@Acc", credit_card),
                             new MySqlParameter("@Per", month_per),
                             new MySqlParameter("@Date", inv.sale_date),
                             new MySqlParameter("@Type", inv.doc_type),
                             new MySqlParameter("@Reference", inv.doc_number),
                             new MySqlParameter("@Amount", inv.credit_card),
                             new MySqlParameter("@Tax", "0.00"),
                             new MySqlParameter("@Description", "Receipt Store - " + inv.store + " - " + inv.store_name),
                             new MySqlParameter("@Store", inv.store),
                             new MySqlParameter("@LinkAcc", CustomerControlAcc),
                             new MySqlParameter("@ExchangeRate", inv.exchange_rate)
                         );

                        if (credit_card.Substring(credit_card.Length - 3) != "000")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", inv.credit_card),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", credit_card.Remove(4) + "000"));

                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", inv.credit_card),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", credit_card));
                        }
                        else
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                 $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                 new MySqlParameter("@amt", inv.credit_card),
                                 new MySqlParameter("@store", inv.store),
                                 new MySqlParameter("@num", credit_card));
                        }

                        await db.Database.ExecuteSqlRawAsync(
                             $@"INSERT INTO tblledgertrn (POSReference, GDC, Acc, Per, Date,Type, Reference, Amount, Tax, Description, Store, LinkAcc, ExchangeRate)
                                                  VALUES (@POSReference, 'C', @Acc, @Per, @Date, @Type, @Reference, @Amount, @Tax, @Description, @Store, @LinkAcc, @ExchangeRate)",
                             new MySqlParameter("@POSReference", inv.reference_1),
                             new MySqlParameter("@Acc", inv.customer),
                             new MySqlParameter("@Per", month_per),
                             new MySqlParameter("@Date", inv.sale_date),
                             new MySqlParameter("@Type", inv.doc_type),
                             new MySqlParameter("@Reference", inv.doc_number),
                             new MySqlParameter("@Amount", -(inv.credit_card + inv.discount)),
                             new MySqlParameter("@Tax", "0.00"),
                             new MySqlParameter("@Description", "Receipt Store - " + inv.store + " - " + inv.store_name),
                             new MySqlParameter("@Store", inv.store),
                             new MySqlParameter("@LinkAcc", credit_card),
                             new MySqlParameter("@ExchangeRate", inv.exchange_rate)
                         );

                        if (CustomerControlAcc.Substring(CustomerControlAcc.Length - 3) != "000")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -(inv.credit_card + inv.discount)),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", CustomerControlAcc.Remove(4) + "000"));

                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -(inv.credit_card + inv.discount)),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", CustomerControlAcc));
                        }
                        else
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                 $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                 new MySqlParameter("@amt", -(inv.credit_card + inv.discount)),
                                 new MySqlParameter("@store", inv.store),
                                 new MySqlParameter("@num", CustomerControlAcc));
                        }
                    }

                    if (Convert.ToDecimal(inv.debit_card) > Convert.ToDecimal(0))
                    {
                        await db.Database.ExecuteSqlRawAsync(
                             $@"INSERT INTO tblledgertrn (POSReference, GDC, Acc, Per, Date,Type, Reference, Amount, Tax, Description, Store, LinkAcc, ExchangeRate)
                                                  VALUES (@POSReference, 'G', @Acc, @Per, @Date, @Type, @Reference, @Amount, @Tax, @Description, @Store, @LinkAcc, @ExchangeRate)",
                             new MySqlParameter("@POSReference", inv.reference_1),
                             new MySqlParameter("@Acc", debit_card),
                             new MySqlParameter("@Per", month_per),
                             new MySqlParameter("@Date", inv.sale_date),
                             new MySqlParameter("@Type", inv.doc_type),
                             new MySqlParameter("@Reference", inv.doc_number),
                             new MySqlParameter("@Amount", inv.debit_card),
                             new MySqlParameter("@Tax", "0.00"),
                             new MySqlParameter("@Description", "Receipt Store - " + inv.store + " - " + inv.store_name),
                             new MySqlParameter("@Store", inv.store),
                             new MySqlParameter("@LinkAcc", CustomerControlAcc),
                             new MySqlParameter("@ExchangeRate", inv.exchange_rate)
                         );

                        if (debit_card.Substring(debit_card.Length - 3) != "000")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", inv.debit_card),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", debit_card.Remove(4) + "000"));

                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", inv.debit_card),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", debit_card));
                        }
                        else
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                 $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                 new MySqlParameter("@amt", inv.debit_card),
                                 new MySqlParameter("@store", inv.store),
                                 new MySqlParameter("@num", debit_card));
                        }

                        await db.Database.ExecuteSqlRawAsync(
                             $@"INSERT INTO tblledgertrn (POSReference, GDC, Acc, Per, Date,Type, Reference, Amount, Tax, Description, Store, LinkAcc, ExchangeRate)
                                                  VALUES (@POSReference, 'C', @Acc, @Per, @Date, @Type, @Reference, @Amount, @Tax, @Description, @Store, @LinkAcc, @ExchangeRate)",
                             new MySqlParameter("@POSReference", inv.reference_1),
                             new MySqlParameter("@Acc", inv.customer),
                             new MySqlParameter("@Per", month_per),
                             new MySqlParameter("@Date", inv.sale_date),
                             new MySqlParameter("@Type", inv.doc_type),
                             new MySqlParameter("@Reference", inv.doc_number),
                             new MySqlParameter("@Amount", -(inv.debit_card + inv.discount)),
                             new MySqlParameter("@Tax", "0.00"),
                             new MySqlParameter("@Description", "Receipt Store - " + inv.store + " - " + inv.store_name),
                             new MySqlParameter("@Store", inv.store),
                             new MySqlParameter("@LinkAcc", debit_card),
                             new MySqlParameter("@ExchangeRate", inv.exchange_rate)
                         );

                        if (CustomerControlAcc.Substring(CustomerControlAcc.Length - 3) != "000")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -(inv.debit_card + inv.discount)),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", CustomerControlAcc.Remove(4) + "000"));

                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -(inv.debit_card + inv.discount)),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", CustomerControlAcc));
                        }
                        else
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                 $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                 new MySqlParameter("@amt", -(inv.debit_card + inv.discount)),
                                 new MySqlParameter("@store", inv.store),
                                 new MySqlParameter("@num", CustomerControlAcc));
                        }
                    }

                    if (Convert.ToDecimal(inv.cheque) > Convert.ToDecimal(0))
                    {
                        await db.Database.ExecuteSqlRawAsync(
                             $@"INSERT INTO tblledgertrn (POSReference, GDC, Acc, Per, Date,Type, Reference, Amount, Tax, Description, Store, LinkAcc, ExchangeRate)
                                                  VALUES (@POSReference, 'G', @Acc, @Per, @Date, @Type, @Reference, @Amount, @Tax, @Description, @Store, @LinkAcc, @ExchangeRate)",
                             new MySqlParameter("@POSReference", inv.reference_1),
                             new MySqlParameter("@Acc", cheque),
                             new MySqlParameter("@Per", month_per),
                             new MySqlParameter("@Date", inv.sale_date),
                             new MySqlParameter("@Type", inv.doc_type),
                             new MySqlParameter("@Reference", inv.doc_number),
                             new MySqlParameter("@Amount", inv.cheque),
                             new MySqlParameter("@Tax", "0.00"),
                             new MySqlParameter("@Description", "Receipt Store - " + inv.store + " - " + inv.store_name),
                             new MySqlParameter("@Store", inv.store),
                             new MySqlParameter("@LinkAcc", CustomerControlAcc),
                             new MySqlParameter("@ExchangeRate", inv.exchange_rate)
                         );

                        if (cheque.Substring(cheque.Length - 3) != "000")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", inv.cheque),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", cheque.Remove(4) + "000"));

                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", inv.cheque),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", cheque));
                        }
                        else
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                 $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                 new MySqlParameter("@amt", inv.cheque),
                                 new MySqlParameter("@store", inv.store),
                                 new MySqlParameter("@num", cheque));
                        }

                        await db.Database.ExecuteSqlRawAsync(
                             $@"INSERT INTO tblledgertrn (POSReference, GDC, Acc, Per, Date,Type, Reference, Amount, Tax, Description, Store, LinkAcc, ExchangeRate)
                                                  VALUES (@POSReference, 'C', @Acc, @Per, @Date, @Type, @Reference, @Amount, @Tax, @Description, @Store, @LinkAcc, @ExchangeRate)",
                             new MySqlParameter("@POSReference", inv.reference_1),
                             new MySqlParameter("@Acc", inv.customer),
                             new MySqlParameter("@Per", month_per),
                             new MySqlParameter("@Date", inv.sale_date),
                             new MySqlParameter("@Type", inv.doc_type),
                             new MySqlParameter("@Reference", inv.doc_number),
                             new MySqlParameter("@Amount", -(inv.cheque + inv.discount)),
                             new MySqlParameter("@Tax", "0.00"),
                             new MySqlParameter("@Description", "Receipt Store - " + inv.store + " - " + inv.store_name),
                             new MySqlParameter("@Store", inv.store),
                             new MySqlParameter("@LinkAcc", cheque),
                             new MySqlParameter("@ExchangeRate", inv.exchange_rate)
                         );

                        if (CustomerControlAcc.Substring(CustomerControlAcc.Length - 3) != "000")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -(inv.cheque + inv.discount)),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", CustomerControlAcc.Remove(4) + "000"));

                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -(inv.cheque + inv.discount)),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", CustomerControlAcc));
                        }
                        else
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                 $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                 new MySqlParameter("@amt", -(inv.cheque + inv.discount)),
                                 new MySqlParameter("@store", inv.store),
                                 new MySqlParameter("@num", CustomerControlAcc));
                        }
                    }

                    if (Convert.ToDecimal(inv.voucher) > Convert.ToDecimal(0))
                    {
                        await db.Database.ExecuteSqlRawAsync(
                             $@"INSERT INTO tblledgertrn (POSReference, GDC, Acc, Per, Date,Type, Reference, Amount, Tax, Description, Store, LinkAcc, ExchangeRate)
                                                  VALUES (@POSReference, 'G', @Acc, @Per, @Date, @Type, @Reference, @Amount, @Tax, @Description, @Store, @LinkAcc, @ExchangeRate)",
                             new MySqlParameter("@POSReference", inv.reference_1),
                             new MySqlParameter("@Acc", voucher),
                             new MySqlParameter("@Per", month_per),
                             new MySqlParameter("@Date", inv.sale_date),
                             new MySqlParameter("@Type", inv.doc_type),
                             new MySqlParameter("@Reference", inv.doc_number),
                             new MySqlParameter("@Amount", inv.voucher),
                             new MySqlParameter("@Tax", "0.00"),
                             new MySqlParameter("@Description", "Receipt Store - " + inv.store + " - " + inv.store_name),
                             new MySqlParameter("@Store", inv.store),
                             new MySqlParameter("@LinkAcc", CustomerControlAcc),
                             new MySqlParameter("@ExchangeRate", inv.exchange_rate)
                         );

                        if (voucher.Substring(voucher.Length - 3) != "000")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", inv.voucher),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", voucher.Remove(4) + "000"));

                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", inv.voucher),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", voucher));
                        }
                        else
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                 $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                 new MySqlParameter("@amt", inv.voucher),
                                 new MySqlParameter("@store", inv.store),
                                 new MySqlParameter("@num", voucher));
                        }

                        await db.Database.ExecuteSqlRawAsync(
                             $@"INSERT INTO tblledgertrn (POSReference, GDC, Acc, Per, Date,Type, Reference, Amount, Tax, Description, Store, LinkAcc, ExchangeRate)
                                                  VALUES (@POSReference, 'C', @Acc, @Per, @Date, @Type, @Reference, @Amount, @Tax, @Description, @Store, @LinkAcc, @ExchangeRate)",
                             new MySqlParameter("@POSReference", inv.reference_1),
                             new MySqlParameter("@Acc", inv.customer),
                             new MySqlParameter("@Per", month_per),
                             new MySqlParameter("@Date", inv.sale_date),
                             new MySqlParameter("@Type", inv.doc_type),
                             new MySqlParameter("@Reference", inv.doc_number),
                             new MySqlParameter("@Amount", -(inv.voucher + inv.discount)),
                             new MySqlParameter("@Tax", "0.00"),
                             new MySqlParameter("@Description", "Receipt Store - " + inv.store + " - " + inv.store_name),
                             new MySqlParameter("@Store", inv.store),
                             new MySqlParameter("@LinkAcc", voucher),
                             new MySqlParameter("@ExchangeRate", inv.exchange_rate)
                         );

                        if (CustomerControlAcc.Substring(CustomerControlAcc.Length - 3) != "000")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -(inv.voucher + inv.discount)),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", CustomerControlAcc.Remove(4) + "000"));

                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -(inv.voucher + inv.discount)),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", CustomerControlAcc));
                        }
                        else
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                 $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                 new MySqlParameter("@amt", -(inv.voucher + inv.discount)),
                                 new MySqlParameter("@store", inv.store),
                                 new MySqlParameter("@num", CustomerControlAcc));
                        }
                    }

                    if (Convert.ToDecimal(inv.zapper) > Convert.ToDecimal(0))
                    {
                        await db.Database.ExecuteSqlRawAsync(
                             $@"INSERT INTO tblledgertrn (POSReference, GDC, Acc, Per, Date,Type, Reference, Amount, Tax, Description, Store, LinkAcc, ExchangeRate)
                                                  VALUES (@POSReference, 'G', @Acc, @Per, @Date, @Type, @Reference, @Amount, @Tax, @Description, @Store, @LinkAcc, @ExchangeRate)",
                             new MySqlParameter("@POSReference", inv.reference_1),
                             new MySqlParameter("@Acc", zapper),
                             new MySqlParameter("@Per", month_per),
                             new MySqlParameter("@Date", inv.sale_date),
                             new MySqlParameter("@Type", inv.doc_type),
                             new MySqlParameter("@Reference", inv.doc_number),
                             new MySqlParameter("@Amount", inv.zapper),
                             new MySqlParameter("@Tax", "0.00"),
                             new MySqlParameter("@Description", "Receipt Store - " + inv.store + " - " + inv.store_name),
                             new MySqlParameter("@Store", inv.store),
                             new MySqlParameter("@LinkAcc", CustomerControlAcc),
                             new MySqlParameter("@ExchangeRate", inv.exchange_rate)
                         );

                        if (zapper.Substring(zapper.Length - 3) != "000")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", inv.zapper),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", zapper.Remove(4) + "000"));

                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", inv.zapper),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", zapper));
                        }
                        else
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                 $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                 new MySqlParameter("@amt", inv.zapper),
                                 new MySqlParameter("@store", inv.store),
                                 new MySqlParameter("@num", zapper));
                        }

                        await db.Database.ExecuteSqlRawAsync(
                             $@"INSERT INTO tblledgertrn (POSReference, GDC, Acc, Per, Date,Type, Reference, Amount, Tax, Description, Store, LinkAcc, ExchangeRate)
                                                  VALUES (@POSReference, 'C', @Acc, @Per, @Date, @Type, @Reference, @Amount, @Tax, @Description, @Store, @LinkAcc, @ExchangeRate)",
                             new MySqlParameter("@POSReference", inv.reference_1),
                             new MySqlParameter("@Acc", inv.customer),
                             new MySqlParameter("@Per", month_per),
                             new MySqlParameter("@Date", inv.sale_date),
                             new MySqlParameter("@Type", inv.doc_type),
                             new MySqlParameter("@Reference", inv.doc_number),
                             new MySqlParameter("@Amount", -(inv.zapper + inv.discount)),
                             new MySqlParameter("@Tax", "0.00"),
                             new MySqlParameter("@Description", "Receipt Store - " + inv.store + " - " + inv.store_name),
                             new MySqlParameter("@Store", inv.store),
                             new MySqlParameter("@LinkAcc", zapper),
                             new MySqlParameter("@ExchangeRate", inv.exchange_rate)
                         );

                        if (CustomerControlAcc.Substring(CustomerControlAcc.Length - 3) != "000")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -(inv.zapper + inv.discount)),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", CustomerControlAcc.Remove(4) + "000"));

                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -(inv.zapper + inv.discount)),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", CustomerControlAcc));
                        }
                        else
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                 $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                 new MySqlParameter("@amt", -(inv.zapper + inv.discount)),
                                 new MySqlParameter("@store", inv.store),
                                 new MySqlParameter("@num", CustomerControlAcc));
                        }
                    }

                    if (Convert.ToDecimal(inv.fnb_qr) > Convert.ToDecimal(0))
                    {
                        await db.Database.ExecuteSqlRawAsync(
                             $@"INSERT INTO tblledgertrn (POSReference, GDC, Acc, Per, Date,Type, Reference, Amount, Tax, Description, Store, LinkAcc, ExchangeRate)
                                                  VALUES (@POSReference, 'G', @Acc, @Per, @Date, @Type, @Reference, @Amount, @Tax, @Description, @Store, @LinkAcc, @ExchangeRate)",
                             new MySqlParameter("@POSReference", inv.reference_1),
                             new MySqlParameter("@Acc", fnb_qr),
                             new MySqlParameter("@Per", month_per),
                             new MySqlParameter("@Date", inv.sale_date),
                             new MySqlParameter("@Type", inv.doc_type),
                             new MySqlParameter("@Reference", inv.doc_number),
                             new MySqlParameter("@Amount", inv.fnb_qr),
                             new MySqlParameter("@Tax", "0.00"),
                             new MySqlParameter("@Description", "Receipt Store - " + inv.store + " - " + inv.store_name),
                             new MySqlParameter("@Store", inv.store),
                             new MySqlParameter("@LinkAcc", CustomerControlAcc),
                             new MySqlParameter("@ExchangeRate", inv.exchange_rate)
                         );

                        if (fnb_qr.Substring(fnb_qr.Length - 3) != "000")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", inv.fnb_qr),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", fnb_qr.Remove(4) + "000"));

                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", inv.fnb_qr),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", fnb_qr));
                        }
                        else
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                 $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                 new MySqlParameter("@amt", inv.fnb_qr),
                                 new MySqlParameter("@store", inv.store),
                                 new MySqlParameter("@num", fnb_qr));
                        }

                        await db.Database.ExecuteSqlRawAsync(
                             $@"INSERT INTO tblledgertrn (POSReference, GDC, Acc, Per, Date,Type, Reference, Amount, Tax, Description, Store, LinkAcc, ExchangeRate)
                                                  VALUES (@POSReference, 'C', @Acc, @Per, @Date, @Type, @Reference, @Amount, @Tax, @Description, @Store, @LinkAcc, @ExchangeRate)",
                             new MySqlParameter("@POSReference", inv.reference_1),
                             new MySqlParameter("@Acc", inv.customer),
                             new MySqlParameter("@Per", month_per),
                             new MySqlParameter("@Date", inv.sale_date),
                             new MySqlParameter("@Type", inv.doc_type),
                             new MySqlParameter("@Reference", inv.doc_number),
                             new MySqlParameter("@Amount", -(inv.fnb_qr + inv.discount)),
                             new MySqlParameter("@Tax", "0.00"),
                             new MySqlParameter("@Description", "Receipt Store - " + inv.store + " - " + inv.store_name),
                             new MySqlParameter("@Store", inv.store),
                             new MySqlParameter("@LinkAcc", fnb_qr),
                             new MySqlParameter("@ExchangeRate", inv.exchange_rate)
                         );

                        if (CustomerControlAcc.Substring(CustomerControlAcc.Length - 3) != "000")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -(inv.fnb_qr + inv.discount)),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", CustomerControlAcc.Remove(4) + "000"));

                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -(inv.fnb_qr + inv.discount)),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", CustomerControlAcc));
                        }
                        else
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                 $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                 new MySqlParameter("@amt", -(inv.fnb_qr + inv.discount)),
                                 new MySqlParameter("@store", inv.store),
                                 new MySqlParameter("@num", CustomerControlAcc));
                        }
                    }

                    //CREDIT NOTE PAYMENTS
                    if (Convert.ToDecimal(cashAmnt) < Convert.ToDecimal(0))
                    {
                        await db.Database.ExecuteSqlRawAsync(
                             $@"INSERT INTO tblledgertrn (POSReference, GDC, Acc, Per, Date,Type, Reference, Amount, Tax, Description, Store, LinkAcc, ExchangeRate)
                                                  VALUES (@POSReference, 'G', @Acc, @Per, @Date, @Type, @Reference, @Amount, @Tax, @Description, @Store, @LinkAcc, @ExchangeRate)",
                             new MySqlParameter("@POSReference", inv.reference_1),
                             new MySqlParameter("@Acc", cash),
                             new MySqlParameter("@Per", month_per),
                             new MySqlParameter("@Date", inv.sale_date),
                             new MySqlParameter("@Type", inv.doc_type),
                             new MySqlParameter("@Reference", inv.doc_number),
                             new MySqlParameter("@Amount", cashAmnt),
                             new MySqlParameter("@Tax", "0.00"),
                             new MySqlParameter("@Description", "Receipt Store - " + inv.store + " - " + inv.store_name),
                             new MySqlParameter("@Store", inv.store),
                             new MySqlParameter("@LinkAcc", CustomerControlAcc),
                             new MySqlParameter("@ExchangeRate", inv.exchange_rate)
                         );

                        if (cash.Substring(cash.Length - 3) != "000")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", cashAmnt),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", cash.Remove(4) + "000"));

                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", cashAmnt),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", cash));
                        }
                        else
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                 $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                 new MySqlParameter("@amt", cashAmnt),
                                 new MySqlParameter("@store", inv.store),
                                 new MySqlParameter("@num", cash));
                        }

                        await db.Database.ExecuteSqlRawAsync(
                             $@"INSERT INTO tblledgertrn (POSReference, GDC, Acc, Per, Date,Type, Reference, Amount, Tax, Description, Store, LinkAcc, ExchangeRate)
                                                  VALUES (@POSReference, 'C', @Acc, @Per, @Date, @Type, @Reference, @Amount, @Tax, @Description, @Store, @LinkAcc, @ExchangeRate)",
                             new MySqlParameter("@POSReference", inv.reference_1),
                             new MySqlParameter("@Acc", inv.customer),
                             new MySqlParameter("@Per", month_per),
                             new MySqlParameter("@Date", inv.sale_date),
                             new MySqlParameter("@Type", inv.doc_type),
                             new MySqlParameter("@Reference", inv.doc_number),
                             new MySqlParameter("@Amount", -(cashAmnt + inv.discount)),
                             new MySqlParameter("@Tax", "0.00"),
                             new MySqlParameter("@Description", "DC Receipt " + inv.store_name),
                             new MySqlParameter("@Store", inv.store),
                             new MySqlParameter("@LinkAcc", cash),
                             new MySqlParameter("@ExchangeRate", inv.exchange_rate)
                         );

                        if (CustomerControlAcc.Substring(CustomerControlAcc.Length - 3) != "000")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -cashAmnt),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", CustomerControlAcc.Remove(4) + "000"));

                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -cashAmnt),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", CustomerControlAcc));
                        }
                        else
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                 $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                 new MySqlParameter("@amt", -cashAmnt),
                                 new MySqlParameter("@store", inv.store),
                                 new MySqlParameter("@num", CustomerControlAcc));
                        }

                        await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblcustomers SET Status=0, t1=0, t2=0, t3=0, t4=0, t5=0, t6=0, t7=0, t8=0, t9=0, t10=0, {cuColumn}{month_per} = {cuColumn}{month_per} + @amt WHERE Code=@num AND Store=@store;",
                                new MySqlParameter("@amt", -cashAmnt),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", inv.customer));
                    }

                    if (Convert.ToDecimal(inv.snap_scan) < Convert.ToDecimal(0))
                    {
                        await db.Database.ExecuteSqlRawAsync(
                             $@"INSERT INTO tblledgertrn (POSReference, GDC, Acc, Per, Date,Type, Reference, Amount, Tax, Description, Store, LinkAcc, ExchangeRate)
                                                  VALUES (@POSReference, 'G', @Acc, @Per, @Date, @Type, @Reference, @Amount, @Tax, @Description, @Store, @LinkAcc, @ExchangeRate)",
                             new MySqlParameter("@POSReference", inv.reference_1),
                             new MySqlParameter("@Acc", snap_scan),
                             new MySqlParameter("@Per", month_per),
                             new MySqlParameter("@Date", inv.sale_date),
                             new MySqlParameter("@Type", inv.doc_type),
                             new MySqlParameter("@Reference", inv.doc_number),
                             new MySqlParameter("@Amount", inv.snap_scan),
                             new MySqlParameter("@Tax", "0.00"),
                             new MySqlParameter("@Description", "Receipt Store - " + inv.store + " - " + inv.store_name),
                             new MySqlParameter("@Store", inv.store),
                             new MySqlParameter("@LinkAcc", CustomerControlAcc),
                             new MySqlParameter("@ExchangeRate", inv.exchange_rate)
                         );

                        if (snap_scan.Substring(snap_scan.Length - 3) != "000")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", inv.snap_scan),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", snap_scan.Remove(4) + "000"));

                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", inv.snap_scan),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", snap_scan));
                        }
                        else
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                 $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                 new MySqlParameter("@amt", inv.snap_scan),
                                 new MySqlParameter("@store", inv.store),
                                 new MySqlParameter("@num", snap_scan));
                        }

                        await db.Database.ExecuteSqlRawAsync(
                             $@"INSERT INTO tblledgertrn (POSReference, GDC, Acc, Per, Date,Type, Reference, Amount, Tax, Description, Store, LinkAcc, ExchangeRate)
                                                  VALUES (@POSReference, 'C', @Acc, @Per, @Date, @Type, @Reference, @Amount, @Tax, @Description, @Store, @LinkAcc, @ExchangeRate)",
                             new MySqlParameter("@POSReference", inv.reference_1),
                             new MySqlParameter("@Acc", inv.customer),
                             new MySqlParameter("@Per", month_per),
                             new MySqlParameter("@Date", inv.sale_date),
                             new MySqlParameter("@Type", inv.doc_type),
                             new MySqlParameter("@Reference", inv.doc_number),
                             new MySqlParameter("@Amount", -(inv.snap_scan + inv.discount)),
                             new MySqlParameter("@Tax", "0.00"),
                             new MySqlParameter("@Description", "Receipt Store - " + inv.store + " - " + inv.store_name),
                             new MySqlParameter("@Store", inv.store),
                             new MySqlParameter("@LinkAcc", snap_scan),
                             new MySqlParameter("@ExchangeRate", inv.exchange_rate)
                         );

                        if (CustomerControlAcc.Substring(CustomerControlAcc.Length - 3) != "000")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -(inv.snap_scan + inv.discount)),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", CustomerControlAcc.Remove(4) + "000"));

                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -(inv.snap_scan + inv.discount)),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", CustomerControlAcc));
                        }
                        else
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                 $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                 new MySqlParameter("@amt", -(inv.snap_scan + inv.discount)),
                                 new MySqlParameter("@store", inv.store),
                                 new MySqlParameter("@num", CustomerControlAcc));
                        }
                    }

                    if (Convert.ToDecimal(inv.credit_card) < Convert.ToDecimal(0))
                    {
                        await db.Database.ExecuteSqlRawAsync(
                             $@"INSERT INTO tblledgertrn (POSReference, GDC, Acc, Per, Date,Type, Reference, Amount, Tax, Description, Store, LinkAcc, ExchangeRate)
                                                  VALUES (@POSReference, 'G', @Acc, @Per, @Date, @Type, @Reference, @Amount, @Tax, @Description, @Store, @LinkAcc, @ExchangeRate)",
                             new MySqlParameter("@POSReference", inv.reference_1),
                             new MySqlParameter("@Acc", credit_card),
                             new MySqlParameter("@Per", month_per),
                             new MySqlParameter("@Date", inv.sale_date),
                             new MySqlParameter("@Type", inv.doc_type),
                             new MySqlParameter("@Reference", inv.doc_number),
                             new MySqlParameter("@Amount", inv.credit_card),
                             new MySqlParameter("@Tax", "0.00"),
                             new MySqlParameter("@Description", "Receipt Store - " + inv.store + " - " + inv.store_name),
                             new MySqlParameter("@Store", inv.store),
                             new MySqlParameter("@LinkAcc", CustomerControlAcc),
                             new MySqlParameter("@ExchangeRate", inv.exchange_rate)
                         );

                        if (credit_card.Substring(credit_card.Length - 3) != "000")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", inv.credit_card),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", credit_card.Remove(4) + "000"));

                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", inv.credit_card),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", credit_card));
                        }
                        else
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                 $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                 new MySqlParameter("@amt", inv.credit_card),
                                 new MySqlParameter("@store", inv.store),
                                 new MySqlParameter("@num", credit_card));
                        }

                        await db.Database.ExecuteSqlRawAsync(
                             $@"INSERT INTO tblledgertrn (POSReference, GDC, Acc, Per, Date,Type, Reference, Amount, Tax, Description, Store, LinkAcc, ExchangeRate)
                                                  VALUES (@POSReference, 'C', @Acc, @Per, @Date, @Type, @Reference, @Amount, @Tax, @Description, @Store, @LinkAcc, @ExchangeRate)",
                             new MySqlParameter("@POSReference", inv.reference_1),
                             new MySqlParameter("@Acc", inv.customer),
                             new MySqlParameter("@Per", month_per),
                             new MySqlParameter("@Date", inv.sale_date),
                             new MySqlParameter("@Type", inv.doc_type),
                             new MySqlParameter("@Reference", inv.doc_number),
                             new MySqlParameter("@Amount", -(inv.credit_card + inv.discount)),
                             new MySqlParameter("@Tax", "0.00"),
                             new MySqlParameter("@Description", "Receipt Store - " + inv.store + " - " + inv.store_name),
                             new MySqlParameter("@Store", inv.store),
                             new MySqlParameter("@LinkAcc", credit_card),
                             new MySqlParameter("@ExchangeRate", inv.exchange_rate)
                         );

                        if (CustomerControlAcc.Substring(CustomerControlAcc.Length - 3) != "000")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -(inv.credit_card + inv.discount)),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", CustomerControlAcc.Remove(4) + "000"));

                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -(inv.credit_card + inv.discount)),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", CustomerControlAcc));
                        }
                        else
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                 $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                 new MySqlParameter("@amt", -(inv.credit_card + inv.discount)),
                                 new MySqlParameter("@store", inv.store),
                                 new MySqlParameter("@num", CustomerControlAcc));
                        }
                    }

                    if (Convert.ToDecimal(inv.debit_card) < Convert.ToDecimal(0))
                    {
                        await db.Database.ExecuteSqlRawAsync(
                             $@"INSERT INTO tblledgertrn (POSReference, GDC, Acc, Per, Date,Type, Reference, Amount, Tax, Description, Store, LinkAcc, ExchangeRate)
                                                  VALUES (@POSReference, 'G', @Acc, @Per, @Date, @Type, @Reference, @Amount, @Tax, @Description, @Store, @LinkAcc, @ExchangeRate)",
                             new MySqlParameter("@POSReference", inv.reference_1),
                             new MySqlParameter("@Acc", debit_card),
                             new MySqlParameter("@Per", month_per),
                             new MySqlParameter("@Date", inv.sale_date),
                             new MySqlParameter("@Type", inv.doc_type),
                             new MySqlParameter("@Reference", inv.doc_number),
                             new MySqlParameter("@Amount", inv.debit_card),
                             new MySqlParameter("@Tax", "0.00"),
                             new MySqlParameter("@Description", "Receipt Store - " + inv.store + " - " + inv.store_name),
                             new MySqlParameter("@Store", inv.store),
                             new MySqlParameter("@LinkAcc", CustomerControlAcc),
                             new MySqlParameter("@ExchangeRate", inv.exchange_rate)
                         );

                        if (debit_card.Substring(debit_card.Length - 3) != "000")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", inv.debit_card),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", debit_card.Remove(4) + "000"));

                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", inv.debit_card),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", debit_card));
                        }
                        else
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                 $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                 new MySqlParameter("@amt", inv.debit_card),
                                 new MySqlParameter("@store", inv.store),
                                 new MySqlParameter("@num", debit_card));
                        }

                        await db.Database.ExecuteSqlRawAsync(
                             $@"INSERT INTO tblledgertrn (POSReference, GDC, Acc, Per, Date,Type, Reference, Amount, Tax, Description, Store, LinkAcc, ExchangeRate)
                                                  VALUES (@POSReference, 'C', @Acc, @Per, @Date, @Type, @Reference, @Amount, @Tax, @Description, @Store, @LinkAcc, @ExchangeRate)",
                             new MySqlParameter("@POSReference", inv.reference_1),
                             new MySqlParameter("@Acc", inv.customer),
                             new MySqlParameter("@Per", month_per),
                             new MySqlParameter("@Date", inv.sale_date),
                             new MySqlParameter("@Type", inv.doc_type),
                             new MySqlParameter("@Reference", inv.doc_number),
                             new MySqlParameter("@Amount", -(inv.debit_card + inv.discount)),
                             new MySqlParameter("@Tax", "0.00"),
                             new MySqlParameter("@Description", "Receipt Store - " + inv.store + " - " + inv.store_name),
                             new MySqlParameter("@Store", inv.store),
                             new MySqlParameter("@LinkAcc", debit_card),
                             new MySqlParameter("@ExchangeRate", inv.exchange_rate)
                         );

                        if (CustomerControlAcc.Substring(CustomerControlAcc.Length - 3) != "000")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -(inv.debit_card + inv.discount)),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", CustomerControlAcc.Remove(4) + "000"));

                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -(inv.debit_card + inv.discount)),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", CustomerControlAcc));
                        }
                        else
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                 $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                 new MySqlParameter("@amt", -(inv.debit_card + inv.discount)),
                                 new MySqlParameter("@store", inv.store),
                                 new MySqlParameter("@num", CustomerControlAcc));
                        }
                    }

                    if (Convert.ToDecimal(inv.cheque) < Convert.ToDecimal(0))
                    {
                        await db.Database.ExecuteSqlRawAsync(
                             $@"INSERT INTO tblledgertrn (POSReference, GDC, Acc, Per, Date,Type, Reference, Amount, Tax, Description, Store, LinkAcc, ExchangeRate)
                                                  VALUES (@POSReference, 'G', @Acc, @Per, @Date, @Type, @Reference, @Amount, @Tax, @Description, @Store, @LinkAcc, @ExchangeRate)",
                             new MySqlParameter("@POSReference", inv.reference_1),
                             new MySqlParameter("@Acc", cheque),
                             new MySqlParameter("@Per", month_per),
                             new MySqlParameter("@Date", inv.sale_date),
                             new MySqlParameter("@Type", inv.doc_type),
                             new MySqlParameter("@Reference", inv.doc_number),
                             new MySqlParameter("@Amount", inv.cheque),
                             new MySqlParameter("@Tax", "0.00"),
                             new MySqlParameter("@Description", "Receipt Store - " + inv.store + " - " + inv.store_name),
                             new MySqlParameter("@Store", inv.store),
                             new MySqlParameter("@LinkAcc", CustomerControlAcc),
                             new MySqlParameter("@ExchangeRate", inv.exchange_rate)
                         );

                        if (cheque.Substring(cheque.Length - 3) != "000")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", inv.cheque),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", cheque.Remove(4) + "000"));

                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", inv.cheque),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", cheque));
                        }
                        else
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                 $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                 new MySqlParameter("@amt", inv.cheque),
                                 new MySqlParameter("@store", inv.store),
                                 new MySqlParameter("@num", cheque));
                        }

                        await db.Database.ExecuteSqlRawAsync(
                             $@"INSERT INTO tblledgertrn (POSReference, GDC, Acc, Per, Date,Type, Reference, Amount, Tax, Description, Store, LinkAcc, ExchangeRate)
                                                  VALUES (@POSReference, 'C', @Acc, @Per, @Date, @Type, @Reference, @Amount, @Tax, @Description, @Store, @LinkAcc, @ExchangeRate)",
                             new MySqlParameter("@POSReference", inv.reference_1),
                             new MySqlParameter("@Acc", inv.customer),
                             new MySqlParameter("@Per", month_per),
                             new MySqlParameter("@Date", inv.sale_date),
                             new MySqlParameter("@Type", inv.doc_type),
                             new MySqlParameter("@Reference", inv.doc_number),
                             new MySqlParameter("@Amount", -(inv.cheque + inv.discount)),
                             new MySqlParameter("@Tax", "0.00"),
                             new MySqlParameter("@Description", "Receipt Store - " + inv.store + " - " + inv.store_name),
                             new MySqlParameter("@Store", inv.store),
                             new MySqlParameter("@LinkAcc", cheque),
                             new MySqlParameter("@ExchangeRate", inv.exchange_rate)
                         );

                        if (CustomerControlAcc.Substring(CustomerControlAcc.Length - 3) != "000")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -(inv.cheque + inv.discount)),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", CustomerControlAcc.Remove(4) + "000"));

                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -(inv.cheque + inv.discount)),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", CustomerControlAcc));
                        }
                        else
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                 $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                 new MySqlParameter("@amt", -(inv.cheque + inv.discount)),
                                 new MySqlParameter("@store", inv.store),
                                 new MySqlParameter("@num", CustomerControlAcc));
                        }
                    }

                    if (Convert.ToDecimal(inv.voucher) < Convert.ToDecimal(0))
                    {
                        await db.Database.ExecuteSqlRawAsync(
                             $@"INSERT INTO tblledgertrn (POSReference, GDC, Acc, Per, Date,Type, Reference, Amount, Tax, Description, Store, LinkAcc, ExchangeRate)
                                                  VALUES (@POSReference, 'G', @Acc, @Per, @Date, @Type, @Reference, @Amount, @Tax, @Description, @Store, @LinkAcc, @ExchangeRate)",
                             new MySqlParameter("@POSReference", inv.reference_1),
                             new MySqlParameter("@Acc", voucher),
                             new MySqlParameter("@Per", month_per),
                             new MySqlParameter("@Date", inv.sale_date),
                             new MySqlParameter("@Type", inv.doc_type),
                             new MySqlParameter("@Reference", inv.doc_number),
                             new MySqlParameter("@Amount", inv.voucher),
                             new MySqlParameter("@Tax", "0.00"),
                             new MySqlParameter("@Description", "Receipt Store - " + inv.store + " - " + inv.store_name),
                             new MySqlParameter("@Store", inv.store),
                             new MySqlParameter("@LinkAcc", CustomerControlAcc),
                             new MySqlParameter("@ExchangeRate", inv.exchange_rate)
                         );

                        if (voucher.Substring(voucher.Length - 3) != "000")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", inv.voucher),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", voucher.Remove(4) + "000"));

                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", inv.voucher),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", voucher));
                        }
                        else
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                 $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                 new MySqlParameter("@amt", inv.voucher),
                                 new MySqlParameter("@store", inv.store),
                                 new MySqlParameter("@num", voucher));
                        }

                        await db.Database.ExecuteSqlRawAsync(
                             $@"INSERT INTO tblledgertrn (POSReference, GDC, Acc, Per, Date,Type, Reference, Amount, Tax, Description, Store, LinkAcc, ExchangeRate)
                                                  VALUES (@POSReference, 'C', @Acc, @Per, @Date, @Type, @Reference, @Amount, @Tax, @Description, @Store, @LinkAcc, @ExchangeRate)",
                             new MySqlParameter("@POSReference", inv.reference_1),
                             new MySqlParameter("@Acc", inv.customer),
                             new MySqlParameter("@Per", month_per),
                             new MySqlParameter("@Date", inv.sale_date),
                             new MySqlParameter("@Type", inv.doc_type),
                             new MySqlParameter("@Reference", inv.doc_number),
                             new MySqlParameter("@Amount", -(inv.voucher + inv.discount)),
                             new MySqlParameter("@Tax", "0.00"),
                             new MySqlParameter("@Description", "Receipt Store - " + inv.store + " - " + inv.store_name),
                             new MySqlParameter("@Store", inv.store),
                             new MySqlParameter("@LinkAcc", voucher),
                             new MySqlParameter("@ExchangeRate", inv.exchange_rate)
                         );

                        if (CustomerControlAcc.Substring(CustomerControlAcc.Length - 3) != "000")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -(inv.voucher + inv.discount)),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", CustomerControlAcc.Remove(4) + "000"));

                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -(inv.voucher + inv.discount)),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", CustomerControlAcc));
                        }
                        else
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                 $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                 new MySqlParameter("@amt", -(inv.voucher + inv.discount)),
                                 new MySqlParameter("@store", inv.store),
                                 new MySqlParameter("@num", CustomerControlAcc));
                        }
                    }

                    if (Convert.ToDecimal(inv.zapper) < Convert.ToDecimal(0))
                    {
                        await db.Database.ExecuteSqlRawAsync(
                             $@"INSERT INTO tblledgertrn (POSReference, GDC, Acc, Per, Date,Type, Reference, Amount, Tax, Description, Store, LinkAcc, ExchangeRate)
                                                  VALUES (@POSReference, 'G', @Acc, @Per, @Date, @Type, @Reference, @Amount, @Tax, @Description, @Store, @LinkAcc, @ExchangeRate)",
                             new MySqlParameter("@POSReference", inv.reference_1),
                             new MySqlParameter("@Acc", zapper),
                             new MySqlParameter("@Per", month_per),
                             new MySqlParameter("@Date", inv.sale_date),
                             new MySqlParameter("@Type", inv.doc_type),
                             new MySqlParameter("@Reference", inv.doc_number),
                             new MySqlParameter("@Amount", inv.zapper),
                             new MySqlParameter("@Tax", "0.00"),
                             new MySqlParameter("@Description", "Receipt Store - " + inv.store + " - " + inv.store_name),
                             new MySqlParameter("@Store", inv.store),
                             new MySqlParameter("@LinkAcc", CustomerControlAcc),
                             new MySqlParameter("@ExchangeRate", inv.exchange_rate)
                         );

                        if (zapper.Substring(zapper.Length - 3) != "000")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", inv.zapper),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", zapper.Remove(4) + "000"));

                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", inv.zapper),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", zapper));
                        }
                        else
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                 $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                 new MySqlParameter("@amt", inv.zapper),
                                 new MySqlParameter("@store", inv.store),
                                 new MySqlParameter("@num", zapper));
                        }

                        await db.Database.ExecuteSqlRawAsync(
                             $@"INSERT INTO tblledgertrn (POSReference, GDC, Acc, Per, Date,Type, Reference, Amount, Tax, Description, Store, LinkAcc, ExchangeRate)
                                                  VALUES (@POSReference, 'C', @Acc, @Per, @Date, @Type, @Reference, @Amount, @Tax, @Description, @Store, @LinkAcc, @ExchangeRate)",
                             new MySqlParameter("@POSReference", inv.reference_1),
                             new MySqlParameter("@Acc", inv.customer),
                             new MySqlParameter("@Per", month_per),
                             new MySqlParameter("@Date", inv.sale_date),
                             new MySqlParameter("@Type", inv.doc_type),
                             new MySqlParameter("@Reference", inv.doc_number),
                             new MySqlParameter("@Amount", -(inv.zapper + inv.discount)),
                             new MySqlParameter("@Tax", "0.00"),
                             new MySqlParameter("@Description", "Receipt Store - " + inv.store + " - " + inv.store_name),
                             new MySqlParameter("@Store", inv.store),
                             new MySqlParameter("@LinkAcc", zapper),
                             new MySqlParameter("@ExchangeRate", inv.exchange_rate)
                         );

                        if (CustomerControlAcc.Substring(CustomerControlAcc.Length - 3) != "000")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -(inv.zapper + inv.discount)),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", CustomerControlAcc.Remove(4) + "000"));

                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -(inv.zapper + inv.discount)),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", CustomerControlAcc));
                        }
                        else
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                 $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                 new MySqlParameter("@amt", -(inv.zapper + inv.discount)),
                                 new MySqlParameter("@store", inv.store),
                                 new MySqlParameter("@num", CustomerControlAcc));
                        }
                    }

                    if (Convert.ToDecimal(inv.fnb_qr) < Convert.ToDecimal(0))
                    {
                        await db.Database.ExecuteSqlRawAsync(
                             $@"INSERT INTO tblledgertrn (POSReference, GDC, Acc, Per, Date,Type, Reference, Amount, Tax, Description, Store, LinkAcc, ExchangeRate)
                                                  VALUES (@POSReference, 'G', @Acc, @Per, @Date, @Type, @Reference, @Amount, @Tax, @Description, @Store, @LinkAcc, @ExchangeRate)",
                             new MySqlParameter("@POSReference", inv.reference_1),
                             new MySqlParameter("@Acc", fnb_qr),
                             new MySqlParameter("@Per", month_per),
                             new MySqlParameter("@Date", inv.sale_date),
                             new MySqlParameter("@Type", inv.doc_type),
                             new MySqlParameter("@Reference", inv.doc_number),
                             new MySqlParameter("@Amount", inv.fnb_qr),
                             new MySqlParameter("@Tax", "0.00"),
                             new MySqlParameter("@Description", "Receipt Store - " + inv.store + " - " + inv.store_name),
                             new MySqlParameter("@Store", inv.store),
                             new MySqlParameter("@LinkAcc", CustomerControlAcc),
                             new MySqlParameter("@ExchangeRate", inv.exchange_rate)
                         );

                        if (fnb_qr.Substring(fnb_qr.Length - 3) != "000")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", inv.fnb_qr),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", fnb_qr.Remove(4) + "000"));

                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", inv.fnb_qr),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", fnb_qr));
                        }
                        else
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                 $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                 new MySqlParameter("@amt", inv.fnb_qr),
                                 new MySqlParameter("@store", inv.store),
                                 new MySqlParameter("@num", fnb_qr));
                        }

                        await db.Database.ExecuteSqlRawAsync(
                             $@"INSERT INTO tblledgertrn (POSReference, GDC, Acc, Per, Date,Type, Reference, Amount, Tax, Description, Store, LinkAcc, ExchangeRate)
                                                  VALUES (@POSReference, 'C', @Acc, @Per, @Date, @Type, @Reference, @Amount, @Tax, @Description, @Store, @LinkAcc, @ExchangeRate)",
                             new MySqlParameter("@POSReference", inv.reference_1),
                             new MySqlParameter("@Acc", inv.customer),
                             new MySqlParameter("@Per", month_per),
                             new MySqlParameter("@Date", inv.sale_date),
                             new MySqlParameter("@Type", inv.doc_type),
                             new MySqlParameter("@Reference", inv.doc_number),
                             new MySqlParameter("@Amount", -(inv.fnb_qr + inv.discount)),
                             new MySqlParameter("@Tax", "0.00"),
                             new MySqlParameter("@Description", "Receipt Store - " + inv.store + " - " + inv.store_name),
                             new MySqlParameter("@Store", inv.store),
                             new MySqlParameter("@LinkAcc", fnb_qr),
                             new MySqlParameter("@ExchangeRate", inv.exchange_rate)
                         );

                        if (CustomerControlAcc.Substring(CustomerControlAcc.Length - 3) != "000")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -(inv.fnb_qr + inv.discount)),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", CustomerControlAcc.Remove(4) + "000"));

                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -(inv.fnb_qr + inv.discount)),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", CustomerControlAcc));
                        }
                        else
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                 $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                 new MySqlParameter("@amt", -(inv.fnb_qr + inv.discount)),
                                 new MySqlParameter("@store", inv.store),
                                 new MySqlParameter("@num", CustomerControlAcc));
                        }
                    }

                    _logger.LogInformation($"Updating inventory quantities for invoice {inv.doc_number}");
                    AddLog(logs, "INFO", "INVENTORY", $"Updating inventory quantities for invoice {inv.doc_number}", 70);
                    //UPDATING INVENTORY QTY START HERE
                    var line_qty = await db.Database
                    .SqlQueryRaw<InvoiceLineSaleDto>(
                        @"SELECT l.doc_number, h.Store, trim(l.item_code) As item_code, l.Description, ((m.cost_this_13*l.Quantity)*h.exchange_rate) As 'Cost', i.lot_item, (incl_line_total*h.exchange_rate) as incl_line_total, CASE WHEN i.lot_item=1 THEN Quantity*Units ELSE Quantity END As Quantity, CASE WHEN t.SubItem IS NULL THEN '' ELSE t.SubItem END As SubItem, CASE WHEN t.Units IS NULL THEN 1 ELSE t.Units END As Units, i.recipe_item, l.quantity as sell_qty, i.physical_item, IFNULL(l.DocLinked, '') AS DocLinked  
                                FROM tblsaleslines l 
                                JOIN tblsalesheader h ON l.doc_number=h.doc_number 
                                JOIN tblmultistoretrn m ON l.item_code=m.item_code AND m.store_code=@store 
                                JOIN tblinventory i  ON l.item_code=i.item_code LEFT 
                                JOIN tbllots t ON l.item_code=t.MainItem 
                                WHERE h.doc_number=@doc AND h.Store=@store;",
                        new MySqlParameter("@doc", inv.doc_number),
                        new MySqlParameter("@store", inv.store)
                    )
                    .ToListAsync();
                    foreach (var l in line_qty)
                    {
                        if (l.lot_item == 1)
                        {

                        }
                        else if (l.recipe_item == 1)
                        {

                        }
                        else
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblmultistoretrn SET  t1=0, t2=0, t3=0, t4=0, t5=0, t6=0, t7=0, t8=0, t9=0, t10=0, t11=0, t12=0, t13=0, t14=0, t15=0, t16=0, t17=0, t18=0, t19=0, t20=0, t21=0, t22=0, t23=0, t24=0, t25=0, t26=0, t27=0, t28=0, t29=0, t30=0, t31=0, t32=0, t33=0, t34=0, t35=0, t36=0, t37=0, t38=0, t39=0, t40=0, t41=0, t42=0, t43=0, t44=0, t45=0, t46=0, t47=0, t48=0, t49=0, t50=0, status=0, {qtySellColumn}{month_per} = {qtySellColumn}{month_per} + @qty, {amtSellColumn}{month_per} = {amtSellColumn}{month_per} + @amt, last_sale_date=@sale_date WHERE item_code=@num AND store_code=@store;",
                                new MySqlParameter("@amt", l.incl_line_total),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", l.item_code),
                                new MySqlParameter("@qty", l.Quantity),
                                new MySqlParameter("@sale_date", inv.sale_date));
                        }
                    }

                    // Mark invoice posted
                    string machineName = Environment.MachineName;
                    string userName = Environment.UserName;
                    string processingId = $"{machineName}-{userName}";

                    await db.Database.ExecuteSqlRawAsync(
                        @"UPDATE tblsalesheader SET import_status = 2, processing_machine=@machine, processing_time=CURTIME(), processing_date=CURDATE() WHERE doc_number = @num",
                        new MySqlParameter("@num", inv.doc_number),
                        new MySqlParameter("@machine", processingId));

                    await db.Database.ExecuteSqlRawAsync(
                                      $@"UPDATE tblsalesman SET {saleManColumn}{month_per} = {saleManColumn}{month_per} + @amt WHERE Code=@num;",
                                      new MySqlParameter("@amt", inv.total_incl),
                                      new MySqlParameter("@num", inv.sales_code));

                    await db.Database.ExecuteSqlRawAsync(
                                 $@"INSERT INTO tblupdatedcustomers (code, store)
                                                             VALUES (@code, @store)",
                                 new MySqlParameter("@code", inv.customer),
                                 new MySqlParameter("@store", inv.store)
                             );

                    // Remove the document from the unposted queue after successful processing
                    await db.Database.ExecuteSqlRawAsync(
                        @"DELETE FROM tblunposted WHERE number = @doc",
                        new MySqlParameter("@doc", inv.doc_number));

                    await tx.CommitAsync();

                    _logger.LogInformation($"Invoice {inv.doc_number} posted successfully");
                    AddLog(logs, "SUCCESS", "COMPLETE", $"Invoice {inv.doc_number} posted successfully", 100);
                }
                catch (Exception ex)
                {
                    await tx.RollbackAsync();

                    logs.Add(new ProcessLogDto
                    {
                        Time = DateTime.Now,
                        Message = ex.Message
                    });

                    _logger.LogError($"Invoice {inv.doc_number} failed: {ex.Message}");
                    AddLog(logs, "ERROR", "FAILED", $"Invoice {inv.doc_number} failed: {ex.Message}", 100);
                }
            }

            return Ok(logs);
        }

        [HttpPost("grn/post")]
        public async Task<IActionResult> PostGRNBatch([FromBody] PostTransProcessRequestDto req)
        {
            var logs = new List<ProcessLogDto>();

            AddLog(logs, "INFO", "START", "GRN batch processing started", 0);

            var company = Request.Headers["X-Company"].ToString();

            await using var db = await _dbFactory.CreateAsync(company, HttpContext.RequestAborted);

            AddLog(logs, "INFO", "DATABASE", $"Connected to company database {company}", 5);

            AddLog(logs, "INFO", "CONFIG", "Loading ledger periods", 10);
            // Load ledger periods

            var ledgerPeriodRow = await db.Database
            .SqlQueryRaw<LedgerPeriodDbDto>(
                @"SELECT
                    PeriodStart01This, PeriodEnd01This,
                    PeriodStart02This, PeriodEnd02This,
                    PeriodStart03This, PeriodEnd03This,
                    PeriodStart04This, PeriodEnd04This,
                    PeriodStart05This, PeriodEnd05This,
                    PeriodStart06This, PeriodEnd06This,
                    PeriodStart07This, PeriodEnd07This,
                    PeriodStart08This, PeriodEnd08This,
                    PeriodStart09This, PeriodEnd09This,
                    PeriodStart10This, PeriodEnd10This,
                    PeriodStart11This, PeriodEnd11This,
                    PeriodStart12This, PeriodEnd12This,
                    PeriodStart13This, PeriodEnd13This,

                    PeriodStart01Last, PeriodEnd01Last,
                    PeriodStart02Last, PeriodEnd02Last,
                    PeriodStart03Last, PeriodEnd03Last,
                    PeriodStart04Last, PeriodEnd04Last,
                    PeriodStart05Last, PeriodEnd05Last,
                    PeriodStart06Last, PeriodEnd06Last,
                    PeriodStart07Last, PeriodEnd07Last,
                    PeriodStart08Last, PeriodEnd08Last,
                    PeriodStart09Last, PeriodEnd09Last,
                    PeriodStart10Last, PeriodEnd10Last,
                    PeriodStart11Last, PeriodEnd11Last,
                    PeriodStart12Last, PeriodEnd12Last,
                    PeriodStart13Last, PeriodEnd13Last
                  FROM tblledgerparameters
                  LIMIT 1")
            .SingleAsync();

            var periods = LedgerPeriodDtoMapper.ToApplicationDto(ledgerPeriodRow);

            AddLog(logs, "INFO", "LOAD", "Loading unposted GRN documents", 15);
            // Load unposted invoices
            var invoices = await db.Database
                .SqlQueryRaw<TransProcessingDto>(
                    @"SELECT s.ID, s.doc_number, s.till_num, s.user_id, s.shift_num, s.doc_type, s.doc_desc, s.sale_date, s.sale_time, g.tax_control, s.total_incl, s.disc_percent, s.discount, s.total_tax, s.change_amnt, s.customer, s.sales_code, s.total_tender, s.cash, s.credit_card, s.debit_card, s.cheque, s.voucher, s.account, s.snap_scan, s.zapper, s.extra, s.offline_card, s.fnb_qr, s.round_variance, s.eft, s.CC_detail, s.DC_detail, s.CQ_detail, s.import_status, s.cashed_up, s.store, s.delivery_1, s.delivery_2, s.delivery_3, s.delivery_4, s.delivery_5, s.contact_name, s.customer_VAT_reg, s.delivery_status, s.delivery_date, s.total_cost, s.supplier_num, s.reference_1, s.reference_2, s.printed, s.deliveryTel, s.disc_per, s.excl_invoice, s.tax_code, s.discount_per, s.Over_Tendered, s.Paid, s.DI, s.crm, s.isSpecial, IFNULL(s.date_edit, '2000-01-01') AS date_edit, IFNULL(s.time_edit, '00:00:00') AS time_edit, s.gl_num, s.on_hold, s.delivery_notes, s.ho_sales, s.approved, s.weight_total, s.currency_code, s.exchange_rate, s.invoice_used, s.count_num, IFNULL(s.Reprinted_By, '') AS Reprinted_By, s.view_quote, s.items_total, s.to_till, s.to_till1, s.to_till2, s.to_till3, s.to_till4, s.to_till5, s.status, s.error_send, s.int_tax, s.int_total, s.int_pay, s.open_status, s.smart_invoice, s.smart_invoice_number, s.sdcId, s.rcptSign, s.mrcNo, s.vsdcRcptPbctDate, s.export_flag, s.export_country, s.export_currency, s.export_rate, s.mtv_flag, s.lpo_number, s.commecial_invoice, s.zm_tax_code, CASE WHEN m.alias IS NULL THEN m.description ELSE m.alias END As store_name 
                      FROM tblsalesheader s JOIN tblgroups g ON s.store=g.code AND g.store=s.store
                      JOIN tblmultistore m ON s.store=m.code WHERE import_status = 0 AND doc_type IN (13);")
                .ToListAsync();

            if (!invoices.Any())
                return Ok("No invoices to process");
            //return Ok(logs);

            foreach (var inv in invoices)
            {
                await using var tx = await db.Database.BeginTransactionAsync();
                AddLog(logs, "INFO", "GRN", $"Processing GRN {inv.doc_number} | Store {inv.store}", 20);
                try
                {
                    //Check if the customer exists
                    //await EnsureCustomerExistsAsync(db, inv.customer, inv.store);
                    AddLog(logs, "INFO", "LEDGER", $"Loading ledger accounts for store {inv.store}", 30);
                    var ledgerAccounts = await LoadGroupLedgerAccountsAsync(db, inv.store);

                    var countvar = ledgerAccounts.countvar;
                    var purvar = ledgerAccounts.purvar;
                    var cash = ledgerAccounts.cash;
                    var voucher = ledgerAccounts.voucher;
                    var credit_card = ledgerAccounts.credit_card;
                    var debit_card = ledgerAccounts.debit_card;
                    var cheque = ledgerAccounts.cheque;
                    var cashup_variance = ledgerAccounts.cashup_variance;
                    var stock_variance = ledgerAccounts.stock_variance;
                    var cash_drop = ledgerAccounts.cash_drop;
                    var discount_account = ledgerAccounts.discount_account;
                    var snap_scan = ledgerAccounts.snap_scan_account;
                    var zapper = ledgerAccounts.zapper_account;
                    var fnb_qr = ledgerAccounts.fnbqr_account;
                    var TaxControlAcc = ledgerAccounts.tax_control;
                    var CustomerControlAcc = ledgerAccounts.customer_control;

                    // Resolve ledger period
                    var month = LedgerPeriodTransResolver.Resolve(inv.sale_date, periods, req.IsLastYear);
                    string month_per = month.ToString("D2");
                    var glColumn = req.IsLastYear ? "BalanceLast" : "BalanceThis";
                    var cuColumn = req.IsLastYear ? "LastBal" : "Balance";
                    var cuSaleColumn = req.IsLastYear ? "LastSalesBal" : "SalesBal";
                    var suColumn = req.IsLastYear ? "LastBalance" : "Balance";
                    var qtySellColumn = "qty_sell_this_";
                    var amtSellColumn = "amnt_sell_this_";
                    var saleManColumn = "BalanceThis";
                    var itmBuyColumn = "qty_buy_this_";
                    var itmCosColumn = "cost_this_";

                    AddLog(logs, "INFO", "LINES", $"Loading GRN lines for {inv.doc_number}", 40);
                    var lines = await db.Database
                        .SqlQueryRaw<InvoicePostingLineDto>(
                            @"SELECT CASE WHEN s.pay_type IS NULL THEN '' END As pay_type, s.sale_time, CASE WHEN s.edit_date IS NULL THEN '2000-01-01' ELSE s.edit_date END AS edit_date, CASE WHEN s.edit_time IS NULL THEN '00:00:00' ELSE s.edit_time END AS edit_time, s.int_line_excl, s.int_line_incl, s.int_line_tax, s.int_line_total, s.exchange_rate_line, s.unit, s.type, s.tax_type, s.total_incl_disc, s.tax_per, s.supplier, s.store, s.status, s.smart, s.sale_date, s.serialNumber, s.qty_left, s.rep_code, s.period, s.net_mass, s.main_item, s.link, s.link_qty, s.lot_item, s.isSpecial, s.incl_price, s.ho_sales, s.excl_price, s.doc_type, s.doc_number, s.discount_perc, s.discount, s.deposit, s.deliver, s.customer, s.cost_price, s.commission_per, s.commission_item, s.com_group, IFNULL(s.category, '') AS category, s.ID, s.DI, IFNULL(s.DocLinked, '') AS DocLinked, TRIM(s.item_code) AS item_code,
    CASE WHEN m.store_code IS NULL THEN s.store ELSE m.store_code END AS store_code,
    CASE WHEN m.group_num IS NULL THEN '000' ELSE m.group_num END AS group_num,
    (((s.incl_line_total - s.tax)
      - ((h.discount_per / 100) * (s.incl_line_total - s.tax)))
      * h.exchange_rate) AS total_after_disc,
    (s.incl_line_total * h.exchange_rate) AS incl_line_total,
    (s.tax * h.exchange_rate) AS Tax,
    s.quantity,
    g.sales,
    g.inventory,
    g.cos,
    g.countvar,
    g.purvar,
    g.customer_control, g.supplier_control, 
    g.tax_control, g.grn_control,
    s.description,
    i.category_main,
	((opening_qty + qty_buy_this_01 + qty_buy_this_02 + qty_buy_this_03 + qty_buy_this_04 + qty_buy_this_05 + qty_buy_this_06 + qty_buy_this_07 + qty_buy_this_08 + qty_buy_this_09 + qty_buy_this_10 + qty_buy_this_11 + qty_buy_this_12 + qty_buy_this_13 + qty_buy_last + qty_adjust_this_01 + qty_adjust_this_02 + qty_adjust_this_03 + qty_adjust_this_04 + qty_adjust_this_05 + qty_adjust_this_06 + qty_adjust_this_07 + qty_adjust_this_08 + qty_adjust_this_09 + qty_adjust_this_10 + qty_adjust_this_11 + qty_adjust_this_12 + qty_adjust_this_13 + qty_adjust_last)-(qty_sell_this_01 + qty_sell_this_02 + qty_sell_this_03 + qty_sell_this_04 + qty_sell_this_05 + qty_sell_this_06 + qty_sell_this_07 + qty_sell_this_08 + qty_sell_this_09 + qty_sell_this_10 + qty_sell_this_11 + qty_sell_this_12 + qty_sell_this_13 + qty_sell_last)) As QtyOnHand, cost_this_13
FROM tblsaleslines s
JOIN tblsalesheader h ON s.doc_number = h.doc_number
LEFT JOIN tblmultistoretrn m ON s.item_code = m.item_code AND m.store_code = s.store
LEFT JOIN tblinventory i ON s.item_code = i.item_code
LEFT JOIN tblgroups g ON m.group_num = g.Code AND g.store = s.store
								WHERE h.import_status=0 AND h.doc_type IN(13) AND s.type='I' AND s.item_code NOT IN ('.') AND s.doc_number=@doc ORDER BY s.ID;",
                            new MySqlParameter("@doc", inv.doc_number)
                        )
                        .ToListAsync();
                    foreach (var line in lines)
                    {
                        if (line.type == "I")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                            $@"INSERT INTO tblledgertrn (GDC,Acc,Per,Date,Type,Reference,Amount,Tax,Description,Store,LinkAcc, POSReference)
                                                        VALUES ('G',@Acc,@Per,@Date,@Type,@Reference,@Amount,@Tax,@Description,@Store,@LinkAcc, @POSReference)",
                                new MySqlParameter("@Acc", line.inventory),
                                new MySqlParameter("@Per", month_per),
                                new MySqlParameter("@Date", inv.sale_date),
                                new MySqlParameter("@Type", "12"),
                                new MySqlParameter("@Reference", inv.doc_number),
                                new MySqlParameter("@Amount", line.incl_line_total - line.tax),
                                new MySqlParameter("@Tax", "0.00"),
                                new MySqlParameter("@Description", line.description),
                                new MySqlParameter("@Store", line.store),
                                new MySqlParameter("@LinkAcc", line.grn_control),
                                new MySqlParameter("@POSReference", inv.reference_1)
                            );

                            if (line.inventory.Substring(line.inventory.Length - 3) != "000")
                            {
                                await db.Database.ExecuteSqlRawAsync(
                                    $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                    new MySqlParameter("@amt", line.incl_line_total - line.tax),
                                    new MySqlParameter("@store", inv.store),
                                    new MySqlParameter("@num", line.inventory.Remove(4) + "000"));

                                await db.Database.ExecuteSqlRawAsync(
                                    $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                    new MySqlParameter("@amt", line.incl_line_total - line.tax),
                                    new MySqlParameter("@store", inv.store),
                                    new MySqlParameter("@num", line.inventory));
                            }
                            else
                            {
                                await db.Database.ExecuteSqlRawAsync(
                                     $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                     new MySqlParameter("@amt", line.incl_line_total - line.tax),
                                     new MySqlParameter("@store", inv.store),
                                     new MySqlParameter("@num", line.inventory));
                            }

                            await db.Database.ExecuteSqlRawAsync(
                        $@"INSERT INTO tblledgertrn (GDC,Acc,Per,Date,Type,Reference,Amount,Tax,Description,Store,LinkAcc, POSReference)
                                              VALUES ('G',@Acc,@Per,@Date,@Type,@Reference,@Amount,@Tax,@Description,@Store,@LinkAcc, @POSReference)",
                             new MySqlParameter("@Acc", line.grn_control),
                             new MySqlParameter("@Per", month_per),
                             new MySqlParameter("@Date", inv.sale_date),
                             new MySqlParameter("@Type", "12"),
                             new MySqlParameter("@Reference", inv.doc_number),
                             new MySqlParameter("@Amount", -(line.incl_line_total - line.tax)),
                             new MySqlParameter("@Tax", "0.00"),
                             new MySqlParameter("@Description", line.description),
                             new MySqlParameter("@Store", line.store),
                             new MySqlParameter("@LinkAcc", line.inventory),
                             new MySqlParameter("@POSReference", inv.reference_1)
                         );

                            if (line.grn_control.Substring(line.grn_control.Length - 3) != "000")
                            {
                                await db.Database.ExecuteSqlRawAsync(
                                    $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                    new MySqlParameter("@amt", -(line.incl_line_total - line.tax)),
                                    new MySqlParameter("@store", inv.store),
                                    new MySqlParameter("@num", line.grn_control.Remove(4) + "000"));

                                await db.Database.ExecuteSqlRawAsync(
                                    $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                    new MySqlParameter("@amt", -(line.incl_line_total - line.tax)),
                                    new MySqlParameter("@store", inv.store),
                                    new MySqlParameter("@num", line.grn_control));
                            }
                            else
                            {
                                await db.Database.ExecuteSqlRawAsync(
                                     $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                     new MySqlParameter("@amt", -(line.incl_line_total - line.tax)),
                                     new MySqlParameter("@store", inv.store),
                                     new MySqlParameter("@num", line.grn_control));
                            }

                            decimal avg_cost;
                            if (Convert.ToDecimal(line.QtyOnHand) > Convert.ToDecimal(0))
                            {
                                avg_cost = ((Convert.ToDecimal(line.cost_this_13) * Convert.ToDecimal(line.QtyOnHand)) + (Convert.ToDecimal(line.excl_price) * Convert.ToDecimal(line.quantity))) / (Convert.ToDecimal(line.QtyOnHand) + Convert.ToDecimal(line.quantity));
                            }
                            else
                            {
                                avg_cost = Convert.ToDecimal(line.excl_price);
                            }

                            AddLog(logs, "INFO", "INVENTORY", $"Updating inventory for item {line.item_code}", 60);
                            await db.Database.ExecuteSqlRawAsync(
                                     $@"UPDATE tblmultistoretrn SET {itmBuyColumn}{month_per} = {itmBuyColumn}{month_per} + @qty, {itmCosColumn}{month_per} = {itmCosColumn}{month_per} + @cost, last_purchase_date=@lastpur, last_purchase_amnt=@lastpuramnt, cost_this_13=@avg, status=0, t1=0, t2=0, t3=0, t4=0, t5=0, t6=0, t7=0, t8=0, t9=0, t10=0, t11=0, t12=0, t13=0, t14=0, t15=0, t16=0, t17=0, t18=0, t19=0, t20=0, t21=0, t22=0, t23=0, t24=0, t25=0, t26=0, t27=0, t28=0, t29=0, t30=0, t31=0, t32=0, t33=0, t34=0, t35=0, t36=0, t37=0, t38=0, t39=0, t40=0, t41=0, t42=0, t43=0, t44=0, t45=0, t46=0, t47=0, t48=0, t49=0, t50=0 WHERE item_code=@num AND store_code=@store;",
                                     new MySqlParameter("@qty", line.quantity),
                                     new MySqlParameter("@cost", line.excl_price),
                                     new MySqlParameter("@lastpur", inv.sale_date),
                                     new MySqlParameter("@store", inv.store),
                                     new MySqlParameter("@avg", avg_cost),
                                     new MySqlParameter("@num", line.item_code),
                                     new MySqlParameter("@lastpuramnt", line.excl_price));
                        }
                        else if (line.type == "G")
                        {
                            AddLog(logs, "INFO", "LEDGER", $"Posting ledger entries for item {line.item_code}", 65);
                            await db.Database.ExecuteSqlRawAsync(
                            $@"INSERT INTO tblledgertrn (GDC,Acc,Per,Date,Type,Reference,Amount,Tax,Description,Store,LinkAcc, POSReference)
                                                        VALUES ('G',@Acc,@Per,@Date,@Type,@Reference,@Amount,@Tax,@Description,@Store,@LinkAcc, @POSReference)",
                                new MySqlParameter("@Acc", line.item_code),
                                new MySqlParameter("@Per", month_per),
                                new MySqlParameter("@Date", inv.sale_date),
                                new MySqlParameter("@Type", "12"),
                                new MySqlParameter("@Reference", inv.doc_number),
                                new MySqlParameter("@Amount", line.incl_line_total - line.tax),
                                new MySqlParameter("@Tax", "0.00"),
                                new MySqlParameter("@Description", line.description),
                                new MySqlParameter("@Store", line.store),
                                new MySqlParameter("@LinkAcc", line.supplier_control),
                                new MySqlParameter("@POSReference", inv.reference_1)
                            );

                            AddLog(logs, "INFO", "COSTING", $"Updating average cost for item {line.item_code}", 75);
                            if (line.item_code.Substring(line.item_code.Length - 3) != "000")
                            {
                                await db.Database.ExecuteSqlRawAsync(
                                    $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                    new MySqlParameter("@amt", (line.incl_line_total - line.tax)),
                                    new MySqlParameter("@store", inv.store),
                                    new MySqlParameter("@num", line.item_code.Remove(4) + "000"));

                                await db.Database.ExecuteSqlRawAsync(
                                    $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                    new MySqlParameter("@amt", (line.incl_line_total - line.tax)),
                                    new MySqlParameter("@store", inv.store),
                                    new MySqlParameter("@num", line.item_code));
                            }
                            else
                            {
                                await db.Database.ExecuteSqlRawAsync(
                                     $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                     new MySqlParameter("@amt", (line.incl_line_total - line.tax)),
                                     new MySqlParameter("@store", inv.store),
                                     new MySqlParameter("@num", line.item_code));
                            }
                        }
                    }

                    // Mark invoice posted
                    AddLog(logs, "INFO", "STATUS", $"Marking GRN {inv.doc_number} as posted", 90);
                    await db.Database.ExecuteSqlRawAsync(
                        @"UPDATE tblsalesheader SET import_status = 2 WHERE doc_number = @num",
                        new MySqlParameter("@num", inv.doc_number));

                    await tx.CommitAsync();

                    AddLog(logs, "SUCCESS", "COMPLETE", $"GRN {inv.doc_number} posted successfully", 100);
                }
                catch (Exception ex)
                {
                    await tx.RollbackAsync();

                    AddLog(logs, "ERROR", "FAILED", $"GRN {inv.doc_number} failed: {ex.Message}", 100);
                }
            }

            return Ok(logs);
        }

        [HttpPost("supplier-invoice/post")]
        public async Task<IActionResult> PostSupplierInvoiceBatch([FromBody] PostTransProcessRequestDto req)
        {
            var logs = new List<ProcessLogDto>();

            AddLog(logs, "INFO", "START", "Supplier invoice batch processing started", 0);
            var company = Request.Headers["X-Company"].ToString();

            await using var db = await _dbFactory.CreateAsync(company, HttpContext.RequestAborted);
            //  await using var db = _dbFactory.Create();

            AddLog(logs, "INFO", "CONFIG", "Loading ledger periods", 10);
            // Load ledger periods

            var ledgerPeriodRow = await db.Database
            .SqlQueryRaw<LedgerPeriodDbDto>(
                @"SELECT
                    PeriodStart01This, PeriodEnd01This,
                    PeriodStart02This, PeriodEnd02This,
                    PeriodStart03This, PeriodEnd03This,
                    PeriodStart04This, PeriodEnd04This,
                    PeriodStart05This, PeriodEnd05This,
                    PeriodStart06This, PeriodEnd06This,
                    PeriodStart07This, PeriodEnd07This,
                    PeriodStart08This, PeriodEnd08This,
                    PeriodStart09This, PeriodEnd09This,
                    PeriodStart10This, PeriodEnd10This,
                    PeriodStart11This, PeriodEnd11This,
                    PeriodStart12This, PeriodEnd12This,
                    PeriodStart13This, PeriodEnd13This,

                    PeriodStart01Last, PeriodEnd01Last,
                    PeriodStart02Last, PeriodEnd02Last,
                    PeriodStart03Last, PeriodEnd03Last,
                    PeriodStart04Last, PeriodEnd04Last,
                    PeriodStart05Last, PeriodEnd05Last,
                    PeriodStart06Last, PeriodEnd06Last,
                    PeriodStart07Last, PeriodEnd07Last,
                    PeriodStart08Last, PeriodEnd08Last,
                    PeriodStart09Last, PeriodEnd09Last,
                    PeriodStart10Last, PeriodEnd10Last,
                    PeriodStart11Last, PeriodEnd11Last,
                    PeriodStart12Last, PeriodEnd12Last,
                    PeriodStart13Last, PeriodEnd13Last
                  FROM tblledgerparameters
                  LIMIT 1")
            .SingleAsync();

            var periods = LedgerPeriodDtoMapper.ToApplicationDto(ledgerPeriodRow);

            AddLog(logs, "INFO", "LOAD", "Loading unposted supplier invoices", 15);
            // Load unposted invoices
            var invoices = await db.Database
                .SqlQueryRaw<TransProcessingDto>(
                    @"SELECT s.ID, s.doc_number, s.till_num, s.user_id, s.shift_num, s.doc_type, s.doc_desc, s.sale_date, s.sale_time, g.tax_control, s.total_incl, s.disc_percent, s.discount, s.total_tax, s.change_amnt, s.customer, s.sales_code, s.total_tender, s.cash, s.credit_card, s.debit_card, s.cheque, s.voucher, s.account, s.snap_scan, s.zapper, s.extra, s.offline_card, s.fnb_qr, s.round_variance, s.eft, s.CC_detail, s.DC_detail, s.CQ_detail, s.import_status, s.cashed_up, s.store, s.delivery_1, s.delivery_2, s.delivery_3, s.delivery_4, s.delivery_5, s.contact_name, s.customer_VAT_reg, s.delivery_status, s.delivery_date, s.total_cost, s.supplier_num, s.reference_1, s.reference_2, s.printed, s.deliveryTel, s.disc_per, s.excl_invoice, s.tax_code, s.discount_per, s.Over_Tendered, s.Paid, s.DI, s.crm, s.isSpecial, IFNULL(s.date_edit, '') AS date_edit, IFNULL(s.time_edit, '') AS time_edit, s.gl_num, s.on_hold, s.delivery_notes, s.ho_sales, s.approved, s.weight_total, s.currency_code, s.exchange_rate, s.invoice_used, s.count_num, IFNULL(s.Reprinted_By, '') AS Reprinted_By, s.view_quote, s.items_total, s.to_till, s.to_till1, s.to_till2, s.to_till3, s.to_till4, s.to_till5, s.status, s.error_send, s.int_tax, s.int_total, s.int_pay, s.open_status, s.smart_invoice, s.smart_invoice_number, s.sdcId, s.rcptSign, s.mrcNo, s.vsdcRcptPbctDate, s.export_flag, s.export_country, s.export_currency, s.export_rate, s.mtv_flag, s.lpo_number, s.commecial_invoice, s.zm_tax_code, CASE WHEN m.alias IS NULL THEN m.description ELSE m.alias END As store_name 
                      FROM tblsalesheader s JOIN tblgroups g ON s.store=g.code AND g.store=s.store
                      JOIN tblmultistore m ON s.store=m.code WHERE import_status = 0 AND doc_type IN (10);")
                .ToListAsync();

            if (!invoices.Any())
                return Ok("No invoices to process");

            foreach (var inv in invoices)
            {
                AddLog(logs, "INFO", "INVOICE", $"Processing supplier invoice {inv.doc_number}", 20);
                await using var tx = await db.Database.BeginTransactionAsync();

                try
                {
                    //Check if the customer exists
                    //await EnsureCustomerExistsAsync(db, inv.customer, inv.store);
                    AddLog(logs, "INFO", "LEDGER", $"Loading ledger accounts for store {inv.store}", 30);
                    var ledgerAccounts = await LoadGroupLedgerAccountsAsync(db, inv.store);

                    var countvar = ledgerAccounts.countvar;
                    var purvar = ledgerAccounts.purvar;
                    var cash = ledgerAccounts.cash;
                    var voucher = ledgerAccounts.voucher;
                    var credit_card = ledgerAccounts.credit_card;
                    var debit_card = ledgerAccounts.debit_card;
                    var cheque = ledgerAccounts.cheque;
                    var cashup_variance = ledgerAccounts.cashup_variance;
                    var stock_variance = ledgerAccounts.stock_variance;
                    var cash_drop = ledgerAccounts.cash_drop;
                    var discount_account = ledgerAccounts.discount_account;
                    var snap_scan = ledgerAccounts.snap_scan_account;
                    var zapper = ledgerAccounts.zapper_account;
                    var fnb_qr = ledgerAccounts.fnbqr_account;
                    var TaxControlAcc = ledgerAccounts.tax_control;
                    var CustomerControlAcc = ledgerAccounts.customer_control;

                    // Resolve ledger period
                    var month = LedgerPeriodTransResolver.Resolve(inv.sale_date, periods, req.IsLastYear);
                    string month_per = month.ToString("D2");
                    var glColumn = req.IsLastYear ? "BalanceLast" : "BalanceThis";
                    var cuColumn = req.IsLastYear ? "LastBal" : "Balance";
                    var cuSaleColumn = req.IsLastYear ? "LastSalesBal" : "SalesBal";
                    var suColumn = req.IsLastYear ? "LastBalance" : "Balance";
                    var spPurColumn = req.IsLastYear ? "LastPurchBal" : "PurchBal";
                    var qtySellColumn = "qty_sell_this_";
                    var amtSellColumn = "amnt_sell_this_";
                    var saleManColumn = "BalanceThis";
                    var itmBuyColumn = "qty_buy_this_";
                    var itmCosColumn = "cost_this_";

                    AddLog(logs, "INFO", "LINES", $"Loading lines for invoice {inv.doc_number}", 40);
                    var lines = await db.Database
                        .SqlQueryRaw<InvoicePostingLineDto>(
                            @"SELECT CASE WHEN s.pay_type IS NULL THEN '' END As pay_type, s.sale_time, CASE WHEN s.edit_date IS NULL THEN '2000-01-01' ELSE s.edit_date END AS edit_date, CASE WHEN s.edit_time IS NULL THEN '00:00:00' ELSE s.edit_time END AS edit_time, s.int_line_excl, s.int_line_incl, s.int_line_tax, s.int_line_total, s.exchange_rate_line, s.unit, s.type, s.tax_type, s.total_incl_disc, s.tax_per, s.supplier, s.store, s.status, s.smart, s.sale_date, s.serialNumber, s.qty_left, s.rep_code, s.period, s.net_mass, s.main_item, s.link, s.link_qty, s.lot_item, s.isSpecial, s.incl_price, s.ho_sales, s.excl_price, s.doc_type, s.doc_number, s.discount_perc, s.discount, s.deposit, s.deliver, s.customer, s.cost_price, s.commission_per, s.commission_item, s.com_group, IFNULL(s.category, '') AS category, s.ID, s.DI, IFNULL(s.DocLinked, '') AS DocLinked, TRIM(s.item_code) AS item_code,
    CASE WHEN m.store_code IS NULL THEN s.store ELSE m.store_code END AS store_code,
    CASE WHEN m.group_num IS NULL THEN '000' ELSE m.group_num END AS group_num,
    (((s.incl_line_total - s.tax)
      - ((h.discount_per / 100) * (s.incl_line_total - s.tax)))
      * h.exchange_rate) AS total_after_disc,
    (s.incl_line_total * h.exchange_rate) AS incl_line_total,
    (s.tax * h.exchange_rate) AS Tax,
    s.quantity,
    g.sales,
    g.inventory,
    g.cos,
    g.countvar,
    g.purvar,
    g.customer_control, g.supplier_control, 
    g.tax_control, g.grn_control,
    s.description,
    i.category_main,
	((opening_qty + qty_buy_this_01 + qty_buy_this_02 + qty_buy_this_03 + qty_buy_this_04 + qty_buy_this_05 + qty_buy_this_06 + qty_buy_this_07 + qty_buy_this_08 + qty_buy_this_09 + qty_buy_this_10 + qty_buy_this_11 + qty_buy_this_12 + qty_buy_this_13 + qty_buy_last + qty_adjust_this_01 + qty_adjust_this_02 + qty_adjust_this_03 + qty_adjust_this_04 + qty_adjust_this_05 + qty_adjust_this_06 + qty_adjust_this_07 + qty_adjust_this_08 + qty_adjust_this_09 + qty_adjust_this_10 + qty_adjust_this_11 + qty_adjust_this_12 + qty_adjust_this_13 + qty_adjust_last)-(qty_sell_this_01 + qty_sell_this_02 + qty_sell_this_03 + qty_sell_this_04 + qty_sell_this_05 + qty_sell_this_06 + qty_sell_this_07 + qty_sell_this_08 + qty_sell_this_09 + qty_sell_this_10 + qty_sell_this_11 + qty_sell_this_12 + qty_sell_this_13 + qty_sell_last)) As QtyOnHand, cost_this_13
FROM tblsaleslines s
JOIN tblsalesheader h ON s.doc_number = h.doc_number
LEFT JOIN tblmultistoretrn m ON s.item_code = m.item_code AND m.store_code = s.store
LEFT JOIN tblinventory i ON s.item_code = i.item_code
LEFT JOIN tblgroups g ON m.group_num = g.Code AND g.store = s.store
								WHERE h.import_status=0 AND h.doc_type IN(10) AND s.doc_number=@doc ORDER BY s.ID;",
                            new MySqlParameter("@doc", inv.doc_number)
                        )
                        .ToListAsync();
                    foreach (var line in lines)
                    {
                        AddLog(logs, "INFO", "LEDGER", $"Posting ledger entries for item {line.item_code}", 60);
                        if (line.type == "I")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                            $@"INSERT INTO tblledgertrn (GDC,Acc,Per,Date,Type,Reference,Amount,Tax,Description,Store,LinkAcc,POSReference)
                                                        VALUES ('G',@Acc,@Per,@Date,@Type,@Reference,@Amount,@Tax,@Description,@Store,@LinkAcc,@POSReference)",
                                new MySqlParameter("@Acc", line.grn_control),
                                new MySqlParameter("@Per", month_per),
                                new MySqlParameter("@Date", inv.sale_date),
                                new MySqlParameter("@Type", "200"),
                                new MySqlParameter("@Reference", inv.doc_number),
                                new MySqlParameter("@Amount", line.incl_line_total - line.tax),
                                new MySqlParameter("@Tax", "0.00"),
                                new MySqlParameter("@Description", line.description),
                                new MySqlParameter("@Store", line.store),
                                new MySqlParameter("@LinkAcc", line.supplier_control),
                                new MySqlParameter("@POSReference", inv.reference_1)
                            );

                            if (line.grn_control.Substring(line.grn_control.Length - 3) != "000")
                            {
                                await db.Database.ExecuteSqlRawAsync(
                                    $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                    new MySqlParameter("@amt", line.incl_line_total - line.tax),
                                    new MySqlParameter("@store", inv.store),
                                    new MySqlParameter("@num", line.grn_control.Remove(4) + "000"));

                                await db.Database.ExecuteSqlRawAsync(
                                    $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                    new MySqlParameter("@amt", line.incl_line_total - line.tax),
                                    new MySqlParameter("@store", inv.store),
                                    new MySqlParameter("@num", line.grn_control));
                            }
                            else
                            {
                                await db.Database.ExecuteSqlRawAsync(
                                     $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                     new MySqlParameter("@amt", line.incl_line_total - line.tax),
                                     new MySqlParameter("@store", inv.store),
                                     new MySqlParameter("@num", line.grn_control));
                            }

                            if (line.supplier_control.Substring(line.supplier_control.Length - 3) != "000")
                            {
                                await db.Database.ExecuteSqlRawAsync(
                                    $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                    new MySqlParameter("@amt", -line.incl_line_total),
                                    new MySqlParameter("@store", inv.store),
                                    new MySqlParameter("@num", line.supplier_control.Remove(4) + "000"));

                                await db.Database.ExecuteSqlRawAsync(
                                    $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                    new MySqlParameter("@amt", -line.incl_line_total),
                                    new MySqlParameter("@store", inv.store),
                                    new MySqlParameter("@num", line.supplier_control));
                            }
                            else
                            {
                                await db.Database.ExecuteSqlRawAsync(
                                     $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                     new MySqlParameter("@amt", -line.incl_line_total),
                                     new MySqlParameter("@store", inv.store),
                                     new MySqlParameter("@num", line.supplier_control));
                            }
                        }
                        else if (line.type == "G")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                            $@"INSERT INTO tblledgertrn (GDC,Acc,Per,Date,Type,Reference,Amount,Tax,Description,Store,LinkAcc, POSReference)
                                                        VALUES ('G',@Acc,@Per,@Date,@Type,@Reference,@Amount,@Tax,@Description,@Store,@LinkAcc, @POSReference)",
                                new MySqlParameter("@Acc", line.item_code),
                                new MySqlParameter("@Per", month_per),
                                new MySqlParameter("@Date", inv.sale_date),
                                new MySqlParameter("@Type", "200"),
                                new MySqlParameter("@Reference", inv.doc_number),
                                new MySqlParameter("@Amount", line.incl_line_total - line.tax),
                                new MySqlParameter("@Tax", "0.00"),
                                new MySqlParameter("@Description", line.description),
                                new MySqlParameter("@Store", line.store),
                                new MySqlParameter("@LinkAcc", line.supplier_control),
                                new MySqlParameter("@POSReference", inv.reference_1)
                            );

                            if (line.item_code.Substring(line.item_code.Length - 3) != "000")
                            {
                                await db.Database.ExecuteSqlRawAsync(
                                    $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                    new MySqlParameter("@amt", (line.incl_line_total - line.tax)),
                                    new MySqlParameter("@store", inv.store),
                                    new MySqlParameter("@num", line.item_code.Remove(4) + "000"));

                                await db.Database.ExecuteSqlRawAsync(
                                    $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                    new MySqlParameter("@amt", (line.incl_line_total - line.tax)),
                                    new MySqlParameter("@store", inv.store),
                                    new MySqlParameter("@num", line.item_code));
                            }
                            else
                            {
                                await db.Database.ExecuteSqlRawAsync(
                                     $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                     new MySqlParameter("@amt", (line.incl_line_total - line.tax)),
                                     new MySqlParameter("@store", inv.store),
                                     new MySqlParameter("@num", line.item_code));
                            }

                            if (line.supplier_control.Substring(line.supplier_control.Length - 3) != "000")
                            {
                                await db.Database.ExecuteSqlRawAsync(
                                    $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                    new MySqlParameter("@amt", -line.incl_line_total),
                                    new MySqlParameter("@store", inv.store),
                                    new MySqlParameter("@num", line.supplier_control.Remove(4) + "000"));

                                await db.Database.ExecuteSqlRawAsync(
                                    $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                    new MySqlParameter("@amt", -line.incl_line_total),
                                    new MySqlParameter("@store", inv.store),
                                    new MySqlParameter("@num", line.supplier_control));
                            }
                            else
                            {
                                await db.Database.ExecuteSqlRawAsync(
                                     $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                     new MySqlParameter("@amt", -line.incl_line_total),
                                     new MySqlParameter("@store", inv.store),
                                     new MySqlParameter("@num", line.supplier_control));
                            }
                        }
                    }

                    AddLog(logs, "INFO", "SUPPLIER", $"Updating supplier balance for {inv.supplier_num}", 70);
                    await db.Database.ExecuteSqlRawAsync(
                        $@"INSERT INTO tblledgertrn (GDC,Acc,Per,Date,Type,Reference,Amount,Tax,Description,Store,LinkAcc,POSReference, TaxReport)
                                            VALUES ('S',@Acc,@Per,@Date,@Type,@Reference,@Amount,@Tax,@Description,@Store,@LinkAcc,@POSReference, @TaxReport)",
                            new MySqlParameter("@Acc", inv.supplier_num),
                            new MySqlParameter("@Per", month_per),
                            new MySqlParameter("@Date", inv.sale_date),
                            new MySqlParameter("@Type", "200"),
                            new MySqlParameter("@Reference", inv.doc_number),
                            new MySqlParameter("@Amount", -inv.total_incl + inv.discount),
                            new MySqlParameter("@Tax", inv.total_tax),
                            new MySqlParameter("@Description", "Supplier Invoice - " + inv.reference_1),
                            new MySqlParameter("@Store", inv.store),
                            new MySqlParameter("@LinkAcc", ""),
                            new MySqlParameter("@POSReference", inv.reference_1),
                            new MySqlParameter("@TaxReport", 1)
                        );

                    await db.Database.ExecuteSqlRawAsync(
                        $@"UPDATE tblsuppliers SET {suColumn}{month_per} = {suColumn}{month_per} + @amt, {spPurColumn}{month_per} = {spPurColumn}{month_per} + @puramt WHERE Code=@num AND Store=@store;",
                        new MySqlParameter("@amt", -(inv.total_incl + inv.discount)),
                        new MySqlParameter("@puramt", -(inv.total_incl + inv.discount)),
                        new MySqlParameter("@store", inv.store),
                        new MySqlParameter("@num", inv.supplier_num));

                    AddLog(logs, "INFO", "TAX", $"Posting tax transaction for invoice {inv.doc_number}", 80);
                    await db.Database.ExecuteSqlRawAsync(
                       $@"INSERT INTO tbltaxtrans (tax_date, sale_date, sale_time, tax_type, trans_type, account, reference, description, exclusive_amnt, inclusive_amnt, tax_amnt, store)
                                           VALUES (CURDATE(), @sale_date, @sale_time, @tax_type, @trans_type, @account, @reference, @description, @exclusive_amnt, @inclusive_amnt, @tax_amnt, @store)",
                           new MySqlParameter("@sale_date", inv.sale_date),
                           new MySqlParameter("@sale_time", inv.sale_time),
                           new MySqlParameter("@tax_type", inv.tax_code),
                           new MySqlParameter("@trans_type", inv.doc_type),
                           new MySqlParameter("@account", inv.supplier_num),
                           new MySqlParameter("@reference", inv.doc_number),
                           new MySqlParameter("@description", inv.doc_desc + " - " + inv.doc_number),
                           new MySqlParameter("@exclusive_amnt", inv.total_incl - inv.total_tax),
                           new MySqlParameter("@inclusive_amnt", inv.total_incl),
                           new MySqlParameter("@tax_amnt", inv.total_tax),
                           new MySqlParameter("@store", inv.store)
                       );

                    if (Convert.ToDecimal(inv.total_tax) != Convert.ToDecimal(0))
                    {
                        await db.Database.ExecuteSqlRawAsync(
                     $@"INSERT INTO tblledgertrn (GDC,Acc,Per,Date,Type,Reference,Amount,Tax,Description,Store,LinkAcc,POSReference)
                                               VALUES ('G',@Acc,@Per,@Date,@Type,@Reference,@Amount,@Tax,@Description,@Store,@LinkAcc,@POSReference)",
                         new MySqlParameter("@Acc", inv.tax_control),
                         new MySqlParameter("@Per", month_per),
                         new MySqlParameter("@Date", inv.sale_date),
                         new MySqlParameter("@Type", "200"),
                         new MySqlParameter("@Reference", "ZContras - " + inv.doc_number),
                         new MySqlParameter("@Amount", inv.total_tax),
                         new MySqlParameter("@Tax", 0),
                         new MySqlParameter("@Description", "Tax entry Supplier Invoice - " + inv.doc_number),
                         new MySqlParameter("@Store", inv.store),
                         new MySqlParameter("@LinkAcc", ""),
                         new MySqlParameter("@POSReference", inv.reference_1)
                     );

                        if (inv.tax_control.Substring(inv.tax_control.Length - 3) != "000")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", inv.total_tax),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", inv.tax_control.Remove(4) + "000"));

                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", inv.total_tax),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", inv.tax_control));
                        }
                        else
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                 $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                 new MySqlParameter("@amt", inv.total_tax),
                                 new MySqlParameter("@store", inv.store),
                                 new MySqlParameter("@num", inv.tax_control));
                        }
                    }

                    AddLog(logs, "INFO", "STATUS", $"Marking invoice {inv.doc_number} as posted", 90);
                    // Mark invoice posted
                    await db.Database.ExecuteSqlRawAsync(
                    @"UPDATE tblsalesheader SET import_status = 2 WHERE doc_number = @num",
                    new MySqlParameter("@num", inv.doc_number));

                    await tx.CommitAsync();
                    AddLog(logs, "SUCCESS", "COMPLETE", $"Supplier invoice {inv.doc_number} posted successfully", 100);
                }
                catch (Exception ex)
                {
                    await tx.RollbackAsync();

                    AddLog(logs, "ERROR", "ROLLBACK", $"Transaction rolled back for invoice {inv.doc_number}", 100);
                }
            }

            return Ok(logs);
        }

        [HttpPost("return-debit/post")]
        public async Task<IActionResult> PostReturnDebitBatch([FromBody] PostTransProcessRequestDto req)
        {
            var logs = new List<ProcessLogDto>();

            AddLog(logs, "INFO", "START", "Return & Debit batch processing started", 0);
            var company = Request.Headers["X-Company"].ToString();

            await using var db = await _dbFactory.CreateAsync(company, HttpContext.RequestAborted);
            AddLog(logs, "INFO", "DATABASE", $"Connected to company database {company}", 5);

            AddLog(logs, "INFO", "CONFIG", "Loading ledger periods", 10);
            // Load ledger periods

            var ledgerPeriodRow = await db.Database
            .SqlQueryRaw<LedgerPeriodDbDto>(
                @"SELECT
                    PeriodStart01This, PeriodEnd01This,
                    PeriodStart02This, PeriodEnd02This,
                    PeriodStart03This, PeriodEnd03This,
                    PeriodStart04This, PeriodEnd04This,
                    PeriodStart05This, PeriodEnd05This,
                    PeriodStart06This, PeriodEnd06This,
                    PeriodStart07This, PeriodEnd07This,
                    PeriodStart08This, PeriodEnd08This,
                    PeriodStart09This, PeriodEnd09This,
                    PeriodStart10This, PeriodEnd10This,
                    PeriodStart11This, PeriodEnd11This,
                    PeriodStart12This, PeriodEnd12This,
                    PeriodStart13This, PeriodEnd13This,

                    PeriodStart01Last, PeriodEnd01Last,
                    PeriodStart02Last, PeriodEnd02Last,
                    PeriodStart03Last, PeriodEnd03Last,
                    PeriodStart04Last, PeriodEnd04Last,
                    PeriodStart05Last, PeriodEnd05Last,
                    PeriodStart06Last, PeriodEnd06Last,
                    PeriodStart07Last, PeriodEnd07Last,
                    PeriodStart08Last, PeriodEnd08Last,
                    PeriodStart09Last, PeriodEnd09Last,
                    PeriodStart10Last, PeriodEnd10Last,
                    PeriodStart11Last, PeriodEnd11Last,
                    PeriodStart12Last, PeriodEnd12Last,
                    PeriodStart13Last, PeriodEnd13Last
                  FROM tblledgerparameters
                  LIMIT 1")
            .SingleAsync();

            var periods = LedgerPeriodDtoMapper.ToApplicationDto(ledgerPeriodRow);

            AddLog(logs, "INFO", "LOAD", "Loading Return & Debit documents", 15);
            // Load unposted invoices
            var invoices = await db.Database
                .SqlQueryRaw<TransProcessingDto>(
                    @"SELECT s.ID, s.doc_number, s.till_num, s.user_id, s.shift_num, s.doc_type, s.doc_desc, s.sale_date, s.sale_time, g.tax_control, s.total_incl, s.disc_percent, s.discount, s.total_tax, s.change_amnt, s.customer, s.sales_code, s.total_tender, s.cash, s.credit_card, s.debit_card, s.cheque, s.voucher, s.account, s.snap_scan, s.zapper, s.extra, s.offline_card, s.fnb_qr, s.round_variance, s.eft, s.CC_detail, s.DC_detail, s.CQ_detail, s.import_status, s.cashed_up, s.store, s.delivery_1, s.delivery_2, s.delivery_3, s.delivery_4, s.delivery_5, s.contact_name, s.customer_VAT_reg, s.delivery_status, s.delivery_date, s.total_cost, s.supplier_num, s.reference_1, s.reference_2, s.printed, s.deliveryTel, s.disc_per, s.excl_invoice, s.tax_code, s.discount_per, s.Over_Tendered, s.Paid, s.DI, s.crm, s.isSpecial, s.date_edit, s.time_edit, s.gl_num, s.on_hold, s.delivery_notes, s.ho_sales, s.approved, s.weight_total, s.currency_code, s.exchange_rate, s.invoice_used, s.count_num, IFNULL(s.Reprinted_By, '') AS Reprinted_By, s.view_quote, s.items_total, s.to_till, s.to_till1, s.to_till2, s.to_till3, s.to_till4, s.to_till5, s.status, s.error_send, s.int_tax, s.int_total, s.int_pay, s.open_status, s.smart_invoice, s.smart_invoice_number, s.sdcId, s.rcptSign, s.mrcNo, s.vsdcRcptPbctDate, s.export_flag, s.export_country, s.export_currency, s.export_rate, s.mtv_flag, s.lpo_number, s.commecial_invoice, s.zm_tax_code, CASE WHEN m.alias IS NULL THEN m.description ELSE m.alias END As store_name 
                      FROM tblsalesheader s JOIN tblgroups g ON s.store=g.code AND g.store=s.store
                      JOIN tblmultistore m ON s.store=m.code WHERE import_status = 0 AND doc_type IN (11);")
                .ToListAsync();

            if (!invoices.Any())
                return Ok("No invoices to process");

            foreach (var inv in invoices)
            {
                AddLog(logs, "INFO", "DOCUMENT", $"Processing Return & Debit {inv.doc_number}", 20);
                await using var tx = await db.Database.BeginTransactionAsync();

                try
                {
                    //Check if the customer exists
                    //await EnsureCustomerExistsAsync(db, inv.customer, inv.store);
                    AddLog(logs, "INFO", "LEDGER", $"Loading ledger accounts for store {inv.store}", 30);
                    var ledgerAccounts = await LoadGroupLedgerAccountsAsync(db, inv.store);

                    var countvar = ledgerAccounts.countvar;
                    var purvar = ledgerAccounts.purvar;
                    var cash = ledgerAccounts.cash;
                    var voucher = ledgerAccounts.voucher;
                    var credit_card = ledgerAccounts.credit_card;
                    var debit_card = ledgerAccounts.debit_card;
                    var cheque = ledgerAccounts.cheque;
                    var cashup_variance = ledgerAccounts.cashup_variance;
                    var stock_variance = ledgerAccounts.stock_variance;
                    var cash_drop = ledgerAccounts.cash_drop;
                    var discount_account = ledgerAccounts.discount_account;
                    var snap_scan = ledgerAccounts.snap_scan_account;
                    var zapper = ledgerAccounts.zapper_account;
                    var fnb_qr = ledgerAccounts.fnbqr_account;
                    var TaxControlAcc = ledgerAccounts.tax_control;
                    var CustomerControlAcc = ledgerAccounts.customer_control;

                    // Resolve ledger period
                    var month = LedgerPeriodTransResolver.Resolve(inv.sale_date, periods, req.IsLastYear);
                    string month_per = month.ToString("D2");
                    var glColumn = req.IsLastYear ? "BalanceLast" : "BalanceThis";
                    var cuColumn = req.IsLastYear ? "LastBal" : "Balance";
                    var cuSaleColumn = req.IsLastYear ? "LastSalesBal" : "SalesBal";
                    var suColumn = req.IsLastYear ? "LastBalance" : "Balance";
                    var spPurColumn = req.IsLastYear ? "LastPurchBal" : "PurchBal";
                    var qtySellColumn = "qty_sell_this_";
                    var amtSellColumn = "amnt_sell_this_";
                    var itmBuyColumn = "qty_buy_this_";
                    var itmCosColumn = "cost_this_";

                    AddLog(logs, "INFO", "LINES", $"Loading lines for document {inv.doc_number}", 40);
                    var lines = await db.Database
                        .SqlQueryRaw<InvoicePostingLineDto>(
                            @"SELECT CASE WHEN s.pay_type IS NULL THEN '' END As pay_type, s.sale_time, CASE WHEN s.edit_date IS NULL THEN '2000-01-01' ELSE s.edit_date END AS edit_date, CASE WHEN s.edit_time IS NULL THEN '00:00:00' ELSE s.edit_time END AS edit_time, s.int_line_excl, s.int_line_incl, s.int_line_tax, s.int_line_total, s.exchange_rate_line, s.unit, s.type, s.tax_type, s.total_incl_disc, s.tax_per, s.supplier, s.store, s.status, s.smart, s.sale_date, s.serialNumber, s.qty_left, s.rep_code, s.period, s.net_mass, s.main_item, s.link, s.link_qty, s.lot_item, s.isSpecial, s.incl_price, s.ho_sales, s.excl_price, s.doc_type, s.doc_number, s.discount_perc, s.discount, s.deposit, s.deliver, s.customer, s.cost_price, s.commission_per, s.commission_item, s.com_group, IFNULL(s.category, '') AS category, s.ID, s.DI, IFNULL(s.DocLinked, '') AS DocLinked, TRIM(s.item_code) AS item_code,
                                CASE WHEN m.store_code IS NULL THEN s.store ELSE m.store_code END AS store_code,
                                CASE WHEN m.group_num IS NULL THEN '000' ELSE m.group_num END AS group_num,
                                (((s.incl_line_total - s.tax)
                                  - ((h.discount_per / 100) * (s.incl_line_total - s.tax)))
                                  * h.exchange_rate) AS total_after_disc,
                                (s.incl_line_total * h.exchange_rate) AS incl_line_total,
                                (s.tax * h.exchange_rate) AS Tax,
                                s.quantity,
                                g.sales,
                                g.inventory,
                                g.cos,
                                g.countvar,
                                g.purvar,
                                g.customer_control, g.supplier_control, 
                                g.tax_control, g.grn_control,
                                s.description,
                                i.category_main,
	                            ((opening_qty + qty_buy_this_01 + qty_buy_this_02 + qty_buy_this_03 + qty_buy_this_04 + qty_buy_this_05 + qty_buy_this_06 + qty_buy_this_07 + qty_buy_this_08 + qty_buy_this_09 + qty_buy_this_10 + qty_buy_this_11 + qty_buy_this_12 + qty_buy_this_13 + qty_buy_last + qty_adjust_this_01 + qty_adjust_this_02 + qty_adjust_this_03 + qty_adjust_this_04 + qty_adjust_this_05 + qty_adjust_this_06 + qty_adjust_this_07 + qty_adjust_this_08 + qty_adjust_this_09 + qty_adjust_this_10 + qty_adjust_this_11 + qty_adjust_this_12 + qty_adjust_this_13 + qty_adjust_last)-(qty_sell_this_01 + qty_sell_this_02 + qty_sell_this_03 + qty_sell_this_04 + qty_sell_this_05 + qty_sell_this_06 + qty_sell_this_07 + qty_sell_this_08 + qty_sell_this_09 + qty_sell_this_10 + qty_sell_this_11 + qty_sell_this_12 + qty_sell_this_13 + qty_sell_last)) As QtyOnHand, cost_this_13
                            FROM tblsaleslines s
                            JOIN tblsalesheader h ON s.doc_number = h.doc_number
                            LEFT JOIN tblmultistoretrn m ON s.item_code = m.item_code AND m.store_code = s.store
                            LEFT JOIN tblinventory i ON s.item_code = i.item_code
                            LEFT JOIN tblgroups g ON m.group_num = g.Code AND g.store = s.store
								WHERE s.doc_number=@doc ORDER BY s.ID;",
                            new MySqlParameter("@doc", inv.doc_number)
                        )
                        .ToListAsync();
                    foreach (var line in lines)
                    {
                        AddLog(logs, "INFO", "LEDGER", $"Posting ledger entry for item {line.item_code}", 60);
                        if (line.type == "I")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                            $@"INSERT INTO tblledgertrn (GDC,Acc,Per,Date,Type,Reference,Amount,Tax,Description,Store,LinkAcc,POSReference)
                                                        VALUES ('G',@Acc,@Per,@Date,@Type,@Reference,@Amount,@Tax,@Description,@Store,@LinkAcc,@POSReference)",
                                new MySqlParameter("@Acc", line.inventory),
                                new MySqlParameter("@Per", month_per),
                                new MySqlParameter("@Date", inv.sale_date),
                                new MySqlParameter("@Type", "11"),
                                new MySqlParameter("@Reference", inv.doc_number),
                                new MySqlParameter("@Amount", -(line.incl_line_total - line.tax)),
                                new MySqlParameter("@Tax", "0.00"),
                                new MySqlParameter("@Description", line.description + " = " + line.item_code),
                                new MySqlParameter("@Store", line.store),
                                new MySqlParameter("@LinkAcc", line.supplier_control),
                                new MySqlParameter("@POSReference", inv.reference_1)
                            );

                            if (line.inventory.Substring(line.inventory.Length - 3) != "000")
                            {
                                await db.Database.ExecuteSqlRawAsync(
                                    $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                    new MySqlParameter("@amt", -(line.incl_line_total - line.tax)),
                                    new MySqlParameter("@store", inv.store),
                                    new MySqlParameter("@num", line.inventory.Remove(4) + "000"));

                                await db.Database.ExecuteSqlRawAsync(
                                    $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                    new MySqlParameter("@amt", -(line.incl_line_total - line.tax)),
                                    new MySqlParameter("@store", inv.store),
                                    new MySqlParameter("@num", line.inventory));
                            }
                            else
                            {
                                await db.Database.ExecuteSqlRawAsync(
                                     $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                     new MySqlParameter("@amt", -(line.incl_line_total - line.tax)),
                                     new MySqlParameter("@store", inv.store),
                                     new MySqlParameter("@num", line.inventory));
                            }

                            if (line.supplier_control.Substring(line.supplier_control.Length - 3) != "000")
                            {
                                await db.Database.ExecuteSqlRawAsync(
                                    $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                    new MySqlParameter("@amt", line.incl_line_total),
                                    new MySqlParameter("@store", inv.store),
                                    new MySqlParameter("@num", line.supplier_control.Remove(4) + "000"));

                                await db.Database.ExecuteSqlRawAsync(
                                    $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                    new MySqlParameter("@amt", line.incl_line_total),
                                    new MySqlParameter("@store", inv.store),
                                    new MySqlParameter("@num", line.supplier_control));
                            }
                            else
                            {
                                await db.Database.ExecuteSqlRawAsync(
                                     $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                     new MySqlParameter("@amt", line.incl_line_total),
                                     new MySqlParameter("@store", inv.store),
                                     new MySqlParameter("@num", line.supplier_control));
                            }
                            AddLog(logs, "INFO", "INVENTORY", $"Adjusting inventory for item {line.item_code}", 65);
                            await db.Database.ExecuteSqlRawAsync(
                            $@"UPDATE tblmultistoretrn SET t1=0, t2=0, t3=0, t4=0, t5=0, t6=0, t7=0, t8=0, t9=0, t10=0, t11=0, t12=0, t13=0, t14=0, t15=0, t16=0, t17=0, t18=0, t19=0, t20=0, t21=0, t22=0, t23=0, t24=0, t25=0, t26=0, t27=0, t28=0, t29=0, t30=0, t31=0, t32=0, t33=0, t34=0, t35=0, t36=0, t37=0, t38=0, t39=0, t40=0, t41=0, t42=0, t43=0, t44=0, t45=0, t46=0, t47=0, t48=0, t49=0, t50=0, {itmBuyColumn}{month_per} = {itmBuyColumn}{month_per} + @qty WHERE item_code=@item AND store_code=@store",
                                new MySqlParameter("@qty", -line.quantity),
                                new MySqlParameter("@item", line.item_code),
                                new MySqlParameter("@store", inv.store)
                            );
                        }
                        else if (line.type == "G")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                            $@"INSERT INTO tblledgertrn (GDC,Acc,Per,Date,Type,Reference,Amount,Tax,Description,Store,LinkAcc, POSReference)
                                                        VALUES ('G',@Acc,@Per,@Date,@Type,@Reference,@Amount,@Tax,@Description,@Store,@LinkAcc, @POSReference)",
                                new MySqlParameter("@Acc", line.item_code),
                                new MySqlParameter("@Per", month_per),
                                new MySqlParameter("@Date", inv.sale_date),
                                new MySqlParameter("@Type", "210"),
                                new MySqlParameter("@Reference", inv.doc_number),
                                new MySqlParameter("@Amount", -(line.incl_line_total - line.tax)),
                                new MySqlParameter("@Tax", "0.00"),
                                new MySqlParameter("@Description", line.description),
                                new MySqlParameter("@Store", line.store),
                                new MySqlParameter("@LinkAcc", line.supplier_control),
                                new MySqlParameter("@POSReference", inv.reference_1)
                            );

                            if (line.item_code.Substring(line.item_code.Length - 3) != "000")
                            {
                                await db.Database.ExecuteSqlRawAsync(
                                    $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                    new MySqlParameter("@amt", -(line.incl_line_total - line.tax)),
                                    new MySqlParameter("@store", inv.store),
                                    new MySqlParameter("@num", line.item_code.Remove(4) + "000"));

                                await db.Database.ExecuteSqlRawAsync(
                                    $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                    new MySqlParameter("@amt", -(line.incl_line_total - line.tax)),
                                    new MySqlParameter("@store", inv.store),
                                    new MySqlParameter("@num", line.item_code));
                            }
                            else
                            {
                                await db.Database.ExecuteSqlRawAsync(
                                     $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                     new MySqlParameter("@amt", -(line.incl_line_total - line.tax)),
                                     new MySqlParameter("@store", inv.store),
                                     new MySqlParameter("@num", line.item_code));
                            }

                            if (line.supplier_control.Substring(line.supplier_control.Length - 3) != "000")
                            {
                                await db.Database.ExecuteSqlRawAsync(
                                    $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                    new MySqlParameter("@amt", line.incl_line_total),
                                    new MySqlParameter("@store", inv.store),
                                    new MySqlParameter("@num", line.supplier_control.Remove(4) + "000"));

                                await db.Database.ExecuteSqlRawAsync(
                                    $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                    new MySqlParameter("@amt", line.incl_line_total),
                                    new MySqlParameter("@store", inv.store),
                                    new MySqlParameter("@num", line.supplier_control));
                            }
                            else
                            {
                                await db.Database.ExecuteSqlRawAsync(
                                     $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                     new MySqlParameter("@amt", line.incl_line_total),
                                     new MySqlParameter("@store", inv.store),
                                     new MySqlParameter("@num", line.supplier_control));
                            }
                        }
                    }

                    await db.Database.ExecuteSqlRawAsync(
                        $@"INSERT INTO tblledgertrn (GDC,Acc,Per,Date,Type,Reference,Amount,Tax,Description,Store,LinkAcc,POSReference, TaxReport)
                                            VALUES ('S',@Acc,@Per,@Date,@Type,@Reference,@Amount,@Tax,@Description,@Store,@LinkAcc,@POSReference, @TaxReport)",
                            new MySqlParameter("@Acc", inv.supplier_num),
                            new MySqlParameter("@Per", month_per),
                            new MySqlParameter("@Date", inv.sale_date),
                            new MySqlParameter("@Type", "210"),
                            new MySqlParameter("@Reference", inv.doc_number),
                            new MySqlParameter("@Amount", -(inv.total_incl + inv.discount)),
                            new MySqlParameter("@Tax", -inv.total_tax),
                            new MySqlParameter("@Description", "Return & Debit - " + inv.reference_1),
                            new MySqlParameter("@Store", inv.store),
                            new MySqlParameter("@LinkAcc", ""),
                            new MySqlParameter("@POSReference", inv.reference_1),
                            new MySqlParameter("@TaxReport", 1)
                        );

                    AddLog(logs, "INFO", "SUPPLIER", $"Updating supplier balance for {inv.supplier_num}", 70);
                    await db.Database.ExecuteSqlRawAsync(
                        $@"UPDATE tblsuppliers SET {suColumn}{month_per} = {suColumn}{month_per} + @amt, {spPurColumn}{month_per} = {spPurColumn}{month_per} + @puramt WHERE Code=@num AND Store=@store;",
                        new MySqlParameter("@amt", (inv.total_incl + inv.discount)),
                        new MySqlParameter("@puramt", (inv.total_incl + inv.discount)),
                        new MySqlParameter("@store", inv.store),
                        new MySqlParameter("@num", inv.supplier_num));

                    AddLog(logs, "INFO", "TAX", $"Posting tax transaction for document {inv.doc_number}", 80);
                    await db.Database.ExecuteSqlRawAsync(
                       $@"INSERT INTO tbltaxtrans (tax_date, sale_date, sale_time, tax_type, trans_type, account, reference, description, exclusive_amnt, inclusive_amnt, tax_amnt, store)
                                           VALUES (CURDATE(), @sale_date, @sale_time, @tax_type, @trans_type, @account, @reference, @description, @exclusive_amnt, @inclusive_amnt, @tax_amnt, @store)",
                           new MySqlParameter("@sale_date", inv.sale_date),
                           new MySqlParameter("@sale_time", inv.sale_time),
                           new MySqlParameter("@tax_type", inv.tax_code),
                           new MySqlParameter("@trans_type", inv.doc_type),
                           new MySqlParameter("@account", inv.supplier_num),
                           new MySqlParameter("@reference", inv.doc_number),
                           new MySqlParameter("@description", inv.doc_desc + " - " + inv.doc_number),
                           new MySqlParameter("@exclusive_amnt", inv.total_incl - inv.total_tax),
                           new MySqlParameter("@inclusive_amnt", inv.total_incl),
                           new MySqlParameter("@tax_amnt", inv.total_tax),
                           new MySqlParameter("@store", inv.store)
                       );

                    if (Convert.ToDecimal(inv.total_tax) != Convert.ToDecimal(0))
                    {
                        await db.Database.ExecuteSqlRawAsync(
                     $@"INSERT INTO tblledgertrn (GDC,Acc,Per,Date,Type,Reference,Amount,Tax,Description,Store,LinkAcc,POSReference)
                                          VALUES ('G',@Acc,@Per,@Date,@Type,@Reference,@Amount,@Tax,@Description,@Store,@LinkAcc,@POSReference)",
                         new MySqlParameter("@Acc", inv.tax_control),
                         new MySqlParameter("@Per", month_per),
                         new MySqlParameter("@Date", inv.sale_date),
                         new MySqlParameter("@Type", "210"),
                         new MySqlParameter("@Reference", "ZContras - " + inv.doc_number),
                         new MySqlParameter("@Amount", inv.total_tax),
                         new MySqlParameter("@Tax", "0.00"),
                         new MySqlParameter("@Description", "Tax entry Return & Debit - " + inv.doc_number),
                         new MySqlParameter("@Store", inv.store),
                         new MySqlParameter("@LinkAcc", ""),
                         new MySqlParameter("@POSReference", inv.reference_1)
                     );

                        if (inv.tax_control.Substring(inv.tax_control.Length - 3) != "000")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", inv.total_tax),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", inv.tax_control.Remove(4) + "000"));

                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", inv.total_tax),
                                new MySqlParameter("@store", inv.store),
                                new MySqlParameter("@num", inv.tax_control));
                        }
                        else
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                 $@"UPDATE tblledger SET {glColumn}{month_per} = {glColumn}{month_per} + @amt WHERE Number=@num AND Store=@store;",
                                 new MySqlParameter("@amt", inv.total_tax),
                                 new MySqlParameter("@store", inv.store),
                                 new MySqlParameter("@num", inv.tax_control));
                        }
                    }

                    AddLog(logs, "INFO", "STATUS", $"Marking document {inv.doc_number} as posted", 90);
                    await db.Database.ExecuteSqlRawAsync(
                    @"UPDATE tblsalesheader SET import_status = 2 WHERE doc_number = @num",
                    new MySqlParameter("@num", inv.doc_number));

                    await tx.CommitAsync();

                    AddLog(logs, "SUCCESS", "COMPLETE", $"Return & Debit {inv.doc_number} posted successfully", 100);
                }
                catch (Exception ex)
                {
                    await tx.RollbackAsync();

                    AddLog(logs, "ERROR", "FAILED", $"Document {inv.doc_number} failed: {ex.Message}", 100);
                }
            }

            return Ok(logs);
        }

        [HttpPost("receipt/post")]
        public async Task<IActionResult> PostReceiptBatch([FromBody] PostTransProcessRequestDto req)
        {
            var logs = new List<ProcessLogDto>();

            logs.Add(new ProcessLogDto
            {
                Time = DateTime.Now,
                Level = "INFO",
                Message = "Starting receipt processing",
                Progress = 0
            });

            var company = Request.Headers["X-Company"].ToString();

            await using var db = await _dbFactory.CreateAsync(company, HttpContext.RequestAborted);

            logs.Add(new ProcessLogDto
            {
                Time = DateTime.Now,
                Level = "INFO",
                Message = "Loading ledger periods",
                Progress = 5
            });


            var ledgerPeriodRow = await db.Database
            .SqlQueryRaw<LedgerPeriodDbDto>(
                @"SELECT
                    PeriodStart01This, PeriodEnd01This,
                    PeriodStart02This, PeriodEnd02This,
                    PeriodStart03This, PeriodEnd03This,
                    PeriodStart04This, PeriodEnd04This,
                    PeriodStart05This, PeriodEnd05This,
                    PeriodStart06This, PeriodEnd06This,
                    PeriodStart07This, PeriodEnd07This,
                    PeriodStart08This, PeriodEnd08This,
                    PeriodStart09This, PeriodEnd09This,
                    PeriodStart10This, PeriodEnd10This,
                    PeriodStart11This, PeriodEnd11This,
                    PeriodStart12This, PeriodEnd12This,
                    PeriodStart13This, PeriodEnd13This,

                    PeriodStart01Last, PeriodEnd01Last,
                    PeriodStart02Last, PeriodEnd02Last,
                    PeriodStart03Last, PeriodEnd03Last,
                    PeriodStart04Last, PeriodEnd04Last,
                    PeriodStart05Last, PeriodEnd05Last,
                    PeriodStart06Last, PeriodEnd06Last,
                    PeriodStart07Last, PeriodEnd07Last,
                    PeriodStart08Last, PeriodEnd08Last,
                    PeriodStart09Last, PeriodEnd09Last,
                    PeriodStart10Last, PeriodEnd10Last,
                    PeriodStart11Last, PeriodEnd11Last,
                    PeriodStart12Last, PeriodEnd12Last,
                    PeriodStart13Last, PeriodEnd13Last
                  FROM tblledgerparameters
                  LIMIT 1")
            .SingleAsync();

            var periods = LedgerPeriodDtoMapper.ToApplicationDto(ledgerPeriodRow);

            logs.Add(new ProcessLogDto
            {
                Time = DateTime.Now,
                Level = "INFO",
                Message = "Loading unposted receipts",
                Progress = 10
            });

            var receipts = await db.Database
                .SqlQueryRaw<TransProcessingDto>(
                @"SELECT s.ID, doc_number, till_num, user_id, shift_num, doc_type, doc_desc, sale_date, sale_time, total_incl, disc_percent, discount, total_tax, change_amnt, customer, sales_code, total_tender, (cash-change_amnt) as cash, credit_card, eft, debit_card, cheque, voucher, account, snap_scan, zapper, extra, offline_card, fnb_qr, round_variance, CC_detail, DC_detail, CQ_detail, import_status, cashed_up, store, delivery_1, delivery_2, delivery_3, delivery_4, delivery_5, contact_name, customer_VAT_reg, delivery_status, delivery_date, total_cost, supplier_num, reference_1, reference_2, printed, deliveryTel, disc_per, excl_invoice, tax_code, discount_per, Over_Tendered, Paid, DI, crm, count_num, weight_total, gl_num, on_hold, delivery_notes, invoice_used, approved, ho_sales, currency_code, exchange_rate, Reprinted_By, view_quote, items_total, to_till, to_till1, to_till2, to_till3, to_till4, to_till5, s.status, error_send, int_tax, int_total, int_pay, open_status, isSpecial, date_edit, time_edit, smart_invoice, smart_invoice_number, sdcId, rcptSign, mrcNo, vsdcRcptPbctDate, export_flag, export_country, export_currency, export_rate, mtv_flag, lpo_number, commecial_invoice, zm_tax_code,m.description As store_name, '0000000' As tax_control
                  FROM tblsalesheader s JOIN tblmultistore m ON s.store=m.code
                  WHERE import_status = 0 AND doc_type = 6 AND total_incl > 0
                  ORDER BY s.id")
                .ToListAsync();

            if (!receipts.Any())
                return Ok(logs);

            int total = receipts.Count;
            int processed = 0;

            foreach (var rec in receipts)
            {
                await using var tx = await db.Database.BeginTransactionAsync();

                try
                {
                    processed++;

                    var ledgerAccounts = await LoadGroupLedgerAccountsAsync(db, rec.store);

                    var cashAcc = ledgerAccounts.cash;
                    var creditAcc = ledgerAccounts.credit_card;
                    var debitAcc = ledgerAccounts.debit_card;
                    var chequeAcc = ledgerAccounts.cheque;
                    var voucherAcc = ledgerAccounts.voucher;
                    var snapAcc = ledgerAccounts.snap_scan_account;
                    var zapperAcc = ledgerAccounts.zapper_account;
                    var customerControl = ledgerAccounts.customer_control;

                    var month = LedgerPeriodTransResolver.Resolve(rec.sale_date, periods, req.IsLastYear);
                    string per = month.ToString("D2");
                    string glColumn = "BalanceThis";
                    decimal cash = Convert.ToDecimal(rec.cash);
                    decimal creditcard = Convert.ToDecimal(rec.credit_card);
                    decimal eft = Convert.ToDecimal(rec.eft);
                    decimal cheque = Convert.ToDecimal(rec.cheque);
                    decimal voucher = Convert.ToDecimal(rec.voucher);
                    decimal snapscan = Convert.ToDecimal(rec.snap_scan);
                    decimal zapper = Convert.ToDecimal(rec.zapper);

                    //Cash Transaction
                    if (cash != 0)
                    {
                        await db.Database.ExecuteSqlRawAsync(
                       @"INSERT INTO tblledgertrn(POSReference, GDC,  Acc,  Per,  Date, Type,  Reference,  Amount, Tax,  Description,  Store,  LinkAcc)
                                                VALUES(@POSRef, 'G', @Acc, @Per, @Date, '21', @Reference, @Amount,   0, @Description, @Store, @LinkAcc)",
                           new MySqlParameter("@POSRef", rec.reference_1),
                           new MySqlParameter("@Acc", cashAcc),
                           new MySqlParameter("@Per", per),
                           new MySqlParameter("@Date", rec.sale_date),
                           new MySqlParameter("@Reference", rec.doc_number),
                           new MySqlParameter("@Amount", -cash),
                           new MySqlParameter("@Description", "Receipt Store - " + rec.store + " - " + rec.store_name),
                           new MySqlParameter("@Store", rec.store),
                           new MySqlParameter("@LinkAcc", customerControl));

                        //Customer Control Account
                        await db.Database.ExecuteSqlRawAsync(
                              $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                              new MySqlParameter("@amt", -cash),
                              new MySqlParameter("@store", "000"),
                              new MySqlParameter("@num", customerControl.Remove(4) + "000"));

                        if (customerControl.Substring(customerControl.Length - 3) != "000")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -cash),
                                new MySqlParameter("@store", rec.store),
                                new MySqlParameter("@num", customerControl.Remove(4) + "000"));

                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -cash),
                                new MySqlParameter("@store", rec.store),
                                new MySqlParameter("@num", customerControl));
                        }
                        else
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                 $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                                 new MySqlParameter("@amt", -cash),
                                 new MySqlParameter("@store", rec.store),
                                 new MySqlParameter("@num", customerControl));
                        }

                        //Cash Account
                        await db.Database.ExecuteSqlRawAsync(
                              $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                              new MySqlParameter("@amt", -cash),
                              new MySqlParameter("@store", "000"),
                              new MySqlParameter("@num", cashAcc.Remove(4) + "000"));

                        if (cashAcc.Substring(cashAcc.Length - 3) != "000")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -cash),
                                new MySqlParameter("@store", rec.store),
                                new MySqlParameter("@num", cashAcc.Remove(4) + "000"));

                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -cash),
                                new MySqlParameter("@store", rec.store),
                                new MySqlParameter("@num", cashAcc));
                        }
                        else
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                 $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                                 new MySqlParameter("@amt", -cash),
                                 new MySqlParameter("@store", rec.store),
                                 new MySqlParameter("@num", cashAcc));
                        }

                        //Customer Account
                        await db.Database.ExecuteSqlRawAsync(
                       @"INSERT INTO tblledgertrn(POSReference, GDC,  Acc,  Per,  Date, Type,  Reference,  Amount, Tax,  Description,  Store,  LinkAcc)
                                                VALUES(@POSRef, 'C', @Acc, @Per, @Date, '12', @Reference, @Amount,   0, @Description, @Store, '')",
                           new MySqlParameter("@POSRef", rec.reference_1),
                           new MySqlParameter("@Acc", rec.customer),
                           new MySqlParameter("@Per", per),
                           new MySqlParameter("@Date", rec.sale_date),
                           new MySqlParameter("@Reference", rec.doc_number),
                           new MySqlParameter("@Amount", -cash),
                           new MySqlParameter("@Description", rec.doc_desc + " - " + rec.doc_number),
                           new MySqlParameter("@Store", rec.store));

                        await db.Database.ExecuteSqlRawAsync(
                   @"UPDATE tblcustomers SET Status=0, t1=0, t2=0, t3=0, t4=0, t5=0, t6=0, t7=0, t8=0, t9=0, t10=0, Balance" + per + @" = Balance" + per + @" - @amt WHERE Code=@cust AND Store=@store",
                       new MySqlParameter("@amt", cash),
                       new MySqlParameter("@cust", rec.customer),
                       new MySqlParameter("@store", rec.store));
                    }

                    //Credit card Transaction
                    if (creditcard != 0)
                    {
                        await db.Database.ExecuteSqlRawAsync(
                       @"INSERT INTO tblledgertrn(POSReference, GDC,  Acc,  Per,  Date, Type,  Reference,  Amount, Tax,  Description,  Store,  LinkAcc)
                                                VALUES(@POSRef, 'G', @Acc, @Per, @Date, '21', @Reference, @Amount,   0, @Description, @Store, @LinkAcc)",
                           new MySqlParameter("@POSRef", rec.reference_1),
                           new MySqlParameter("@Acc", creditAcc),
                           new MySqlParameter("@Per", per),
                           new MySqlParameter("@Date", rec.sale_date),
                           new MySqlParameter("@Reference", rec.doc_number),
                           new MySqlParameter("@Amount", -creditcard),
                           new MySqlParameter("@Description", "Receipt Store - " + rec.store + " - " + rec.store_name),
                           new MySqlParameter("@Store", rec.store),
                           new MySqlParameter("@LinkAcc", customerControl));

                        //Customer Control Account
                        await db.Database.ExecuteSqlRawAsync(
                              $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                              new MySqlParameter("@amt", -creditcard),
                              new MySqlParameter("@store", "000"),
                              new MySqlParameter("@num", customerControl.Remove(4) + "000"));

                        if (customerControl.Substring(customerControl.Length - 3) != "000")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -creditcard),
                                new MySqlParameter("@store", rec.store),
                                new MySqlParameter("@num", customerControl.Remove(4) + "000"));

                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -creditcard),
                                new MySqlParameter("@store", rec.store),
                                new MySqlParameter("@num", customerControl));
                        }
                        else
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                 $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                                 new MySqlParameter("@amt", -creditcard),
                                 new MySqlParameter("@store", rec.store),
                                 new MySqlParameter("@num", customerControl));
                        }

                        //Cash Account
                        await db.Database.ExecuteSqlRawAsync(
                              $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                              new MySqlParameter("@amt", -creditcard),
                              new MySqlParameter("@store", "000"),
                              new MySqlParameter("@num", creditAcc.Remove(4) + "000"));

                        if (creditAcc.Substring(creditAcc.Length - 3) != "000")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -creditcard),
                                new MySqlParameter("@store", rec.store),
                                new MySqlParameter("@num", creditAcc.Remove(4) + "000"));

                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -creditcard),
                                new MySqlParameter("@store", rec.store),
                                new MySqlParameter("@num", creditAcc));
                        }
                        else
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                 $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                                 new MySqlParameter("@amt", -creditcard),
                                 new MySqlParameter("@store", rec.store),
                                 new MySqlParameter("@num", creditAcc));
                        }

                        //Customer Account
                        await db.Database.ExecuteSqlRawAsync(
                       @"INSERT INTO tblledgertrn(POSReference, GDC,  Acc,  Per,  Date, Type,  Reference,  Amount, Tax,  Description,  Store,  LinkAcc)
                                                VALUES(@POSRef, 'C', @Acc, @Per, @Date, '12', @Reference, @Amount,   0, @Description, @Store, '')",
                           new MySqlParameter("@POSRef", rec.reference_1),
                           new MySqlParameter("@Acc", rec.customer),
                           new MySqlParameter("@Per", per),
                           new MySqlParameter("@Date", rec.sale_date),
                           new MySqlParameter("@Reference", rec.doc_number),
                           new MySqlParameter("@Amount", -creditcard),
                           new MySqlParameter("@Description", rec.doc_desc + " - " + rec.doc_number),
                           new MySqlParameter("@Store", rec.store));

                        await db.Database.ExecuteSqlRawAsync(
                   @"UPDATE tblcustomers SET Status=0, t1=0, t2=0, t3=0, t4=0, t5=0, t6=0, t7=0, t8=0, t9=0, t10=0, Balance" + per + @" = Balance" + per + @" - @amt WHERE Code=@cust AND Store=@store",
                       new MySqlParameter("@amt", creditcard),
                       new MySqlParameter("@cust", rec.customer),
                       new MySqlParameter("@store", rec.store));
                    }

                    //EFT Transaction
                    if (eft != 0)
                    {
                        await db.Database.ExecuteSqlRawAsync(
                       @"INSERT INTO tblledgertrn(POSReference, GDC,  Acc,  Per,  Date, Type,  Reference,  Amount, Tax,  Description,  Store,  LinkAcc)
                              VALUES(@POSRef, 'G', @Acc, @Per, @Date, '21', @Reference, @Amount,   0, @Description, @Store, @LinkAcc)",
                           new MySqlParameter("@POSRef", rec.reference_1),
                           new MySqlParameter("@Acc", debitAcc),
                           new MySqlParameter("@Per", per),
                           new MySqlParameter("@Date", rec.sale_date),
                           new MySqlParameter("@Reference", rec.doc_number),
                           new MySqlParameter("@Amount", -eft),
                           new MySqlParameter("@Description", "Receipt Store - " + rec.store + " - " + rec.store_name),
                           new MySqlParameter("@Store", rec.store),
                           new MySqlParameter("@LinkAcc", customerControl));

                        //Customer Control Account
                        await db.Database.ExecuteSqlRawAsync(
                              $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                              new MySqlParameter("@amt", -eft),
                              new MySqlParameter("@store", "000"),
                              new MySqlParameter("@num", customerControl.Remove(4) + "000"));

                        if (customerControl.Substring(customerControl.Length - 3) != "000")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -eft),
                                new MySqlParameter("@store", rec.store),
                                new MySqlParameter("@num", customerControl.Remove(4) + "000"));

                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -eft),
                                new MySqlParameter("@store", rec.store),
                                new MySqlParameter("@num", customerControl));
                        }
                        else
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                 $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                                 new MySqlParameter("@amt", -eft),
                                 new MySqlParameter("@store", rec.store),
                                 new MySqlParameter("@num", customerControl));
                        }

                        //Cash Account
                        await db.Database.ExecuteSqlRawAsync(
                              $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                              new MySqlParameter("@amt", -eft),
                              new MySqlParameter("@store", "000"),
                              new MySqlParameter("@num", debitAcc.Remove(4) + "000"));

                        if (debitAcc.Substring(debitAcc.Length - 3) != "000")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -eft),
                                new MySqlParameter("@store", rec.store),
                                new MySqlParameter("@num", debitAcc.Remove(4) + "000"));

                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -eft),
                                new MySqlParameter("@store", rec.store),
                                new MySqlParameter("@num", debitAcc));
                        }
                        else
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                 $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                                 new MySqlParameter("@amt", -eft),
                                 new MySqlParameter("@store", rec.store),
                                 new MySqlParameter("@num", debitAcc));
                        }

                        //Customer Account
                        await db.Database.ExecuteSqlRawAsync(
                       @"INSERT INTO tblledgertrn(POSReference, GDC,  Acc,  Per,  Date, Type,  Reference,  Amount, Tax,  Description,  Store,  LinkAcc)
                              VALUES(@POSRef, 'C', @Acc, @Per, @Date, '12', @Reference, @Amount,   0, @Description, @Store, '')",
                           new MySqlParameter("@POSRef", rec.reference_1),
                           new MySqlParameter("@Acc", rec.customer),
                           new MySqlParameter("@Per", per),
                           new MySqlParameter("@Date", rec.sale_date),
                           new MySqlParameter("@Reference", rec.doc_number),
                           new MySqlParameter("@Amount", -eft),
                           new MySqlParameter("@Description", rec.doc_desc + " - " + rec.doc_number),
                           new MySqlParameter("@Store", rec.store));

                        await db.Database.ExecuteSqlRawAsync(
                   @"UPDATE tblcustomers SET Status=0, t1=0, t2=0, t3=0, t4=0, t5=0, t6=0, t7=0, t8=0, t9=0, t10=0, Balance" + per + @" = Balance" + per + @" - @amt WHERE Code=@cust AND Store=@store",
                       new MySqlParameter("@amt", eft),
                       new MySqlParameter("@cust", rec.customer),
                       new MySqlParameter("@store", rec.store));
                    }

                    //Cheque Transaction
                    if (cheque != 0)
                    {
                        await db.Database.ExecuteSqlRawAsync(
                       @"INSERT INTO tblledgertrn(POSReference, GDC,  Acc,  Per,  Date, Type,  Reference,  Amount, Tax,  Description,  Store,  LinkAcc)
                                                VALUES(@POSRef, 'G', @Acc, @Per, @Date, '21', @Reference, @Amount,   0, @Description, @Store, @LinkAcc)",
                           new MySqlParameter("@POSRef", rec.reference_1),
                           new MySqlParameter("@Acc", chequeAcc),
                           new MySqlParameter("@Per", per),
                           new MySqlParameter("@Date", rec.sale_date),
                           new MySqlParameter("@Reference", rec.doc_number),
                           new MySqlParameter("@Amount", -cheque),
                           new MySqlParameter("@Description", "Receipt Store - " + rec.store + " - " + rec.store_name),
                           new MySqlParameter("@Store", rec.store),
                           new MySqlParameter("@LinkAcc", customerControl));

                        //Customer Control Account
                        await db.Database.ExecuteSqlRawAsync(
                              $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                              new MySqlParameter("@amt", -cheque),
                              new MySqlParameter("@store", "000"),
                              new MySqlParameter("@num", customerControl.Remove(4) + "000"));

                        if (customerControl.Substring(customerControl.Length - 3) != "000")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -cheque),
                                new MySqlParameter("@store", rec.store),
                                new MySqlParameter("@num", customerControl.Remove(4) + "000"));

                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -cheque),
                                new MySqlParameter("@store", rec.store),
                                new MySqlParameter("@num", customerControl));
                        }
                        else
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                 $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                                 new MySqlParameter("@amt", -cheque),
                                 new MySqlParameter("@store", rec.store),
                                 new MySqlParameter("@num", customerControl));
                        }

                        //Cash Account
                        await db.Database.ExecuteSqlRawAsync(
                              $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                              new MySqlParameter("@amt", -cheque),
                              new MySqlParameter("@store", "000"),
                              new MySqlParameter("@num", chequeAcc.Remove(4) + "000"));

                        if (chequeAcc.Substring(chequeAcc.Length - 3) != "000")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -cheque),
                                new MySqlParameter("@store", rec.store),
                                new MySqlParameter("@num", chequeAcc.Remove(4) + "000"));

                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -cheque),
                                new MySqlParameter("@store", rec.store),
                                new MySqlParameter("@num", chequeAcc));
                        }
                        else
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                 $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                                 new MySqlParameter("@amt", -cheque),
                                 new MySqlParameter("@store", rec.store),
                                 new MySqlParameter("@num", chequeAcc));
                        }

                        //Customer Account
                        await db.Database.ExecuteSqlRawAsync(
                       @"INSERT INTO tblledgertrn(POSReference, GDC,  Acc,  Per,  Date, Type,  Reference,  Amount, Tax,  Description,  Store,  LinkAcc)
                                                VALUES(@POSRef, 'C', @Acc, @Per, @Date, '12', @Reference, @Amount,   0, @Description, @Store, '')",
                           new MySqlParameter("@POSRef", rec.reference_1),
                           new MySqlParameter("@Acc", rec.customer),
                           new MySqlParameter("@Per", per),
                           new MySqlParameter("@Date", rec.sale_date),
                           new MySqlParameter("@Reference", rec.doc_number),
                           new MySqlParameter("@Amount", -cheque),
                           new MySqlParameter("@Description", rec.doc_desc + " - " + rec.doc_number),
                           new MySqlParameter("@Store", rec.store));

                        await db.Database.ExecuteSqlRawAsync(
                   @"UPDATE tblcustomers SET Status=0, t1=0, t2=0, t3=0, t4=0, t5=0, t6=0, t7=0, t8=0, t9=0, t10=0, Balance" + per + @" = Balance" + per + @" - @amt WHERE Code=@cust AND Store=@store",
                       new MySqlParameter("@amt", cheque),
                       new MySqlParameter("@cust", rec.customer),
                       new MySqlParameter("@store", rec.store));
                    }

                    //Voucher Transaction
                    if (voucher != 0)
                    {
                        await db.Database.ExecuteSqlRawAsync(
                       @"INSERT INTO tblledgertrn(POSReference, GDC,  Acc,  Per,  Date, Type,  Reference,  Amount, Tax,  Description,  Store,  LinkAcc)
                              VALUES(@POSRef, 'G', @Acc, @Per, @Date, '21', @Reference, @Amount,   0, @Description, @Store, @LinkAcc)",
                           new MySqlParameter("@POSRef", rec.reference_1),
                           new MySqlParameter("@Acc", voucherAcc),
                           new MySqlParameter("@Per", per),
                           new MySqlParameter("@Date", rec.sale_date),
                           new MySqlParameter("@Reference", rec.doc_number),
                           new MySqlParameter("@Amount", -voucher),
                           new MySqlParameter("@Description", "Receipt Store - " + rec.store + " - " + rec.store_name),
                           new MySqlParameter("@Store", rec.store),
                           new MySqlParameter("@LinkAcc", customerControl));

                        //Customer Control Account
                        await db.Database.ExecuteSqlRawAsync(
                              $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                              new MySqlParameter("@amt", -voucher),
                              new MySqlParameter("@store", "000"),
                              new MySqlParameter("@num", customerControl.Remove(4) + "000"));

                        if (customerControl.Substring(customerControl.Length - 3) != "000")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -voucher),
                                new MySqlParameter("@store", rec.store),
                                new MySqlParameter("@num", customerControl.Remove(4) + "000"));

                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -voucher),
                                new MySqlParameter("@store", rec.store),
                                new MySqlParameter("@num", customerControl));
                        }
                        else
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                 $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                                 new MySqlParameter("@amt", -voucher),
                                 new MySqlParameter("@store", rec.store),
                                 new MySqlParameter("@num", customerControl));
                        }

                        //Cash Account
                        await db.Database.ExecuteSqlRawAsync(
                              $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                              new MySqlParameter("@amt", -voucher),
                              new MySqlParameter("@store", "000"),
                              new MySqlParameter("@num", voucherAcc.Remove(4) + "000"));

                        if (voucherAcc.Substring(voucherAcc.Length - 3) != "000")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -voucher),
                                new MySqlParameter("@store", rec.store),
                                new MySqlParameter("@num", voucherAcc.Remove(4) + "000"));

                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -voucher),
                                new MySqlParameter("@store", rec.store),
                                new MySqlParameter("@num", voucherAcc));
                        }
                        else
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                 $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                                 new MySqlParameter("@amt", -voucher),
                                 new MySqlParameter("@store", rec.store),
                                 new MySqlParameter("@num", voucherAcc));
                        }

                        //Customer Account
                        await db.Database.ExecuteSqlRawAsync(
                       @"INSERT INTO tblledgertrn(POSReference, GDC,  Acc,  Per,  Date, Type,  Reference,  Amount, Tax,  Description,  Store,  LinkAcc)
                              VALUES(@POSRef, 'C', @Acc, @Per, @Date, '12', @Reference, @Amount,   0, @Description, @Store, '')",
                           new MySqlParameter("@POSRef", rec.reference_1),
                           new MySqlParameter("@Acc", rec.customer),
                           new MySqlParameter("@Per", per),
                           new MySqlParameter("@Date", rec.sale_date),
                           new MySqlParameter("@Reference", rec.doc_number),
                           new MySqlParameter("@Amount", -voucher),
                           new MySqlParameter("@Description", rec.doc_desc + " - " + rec.doc_number),
                           new MySqlParameter("@Store", rec.store));

                        await db.Database.ExecuteSqlRawAsync(
                   @"UPDATE tblcustomers SET Status=0, t1=0, t2=0, t3=0, t4=0, t5=0, t6=0, t7=0, t8=0, t9=0, t10=0, Balance" + per + @" = Balance" + per + @" - @amt WHERE Code=@cust AND Store=@store",
                       new MySqlParameter("@amt", voucher),
                       new MySqlParameter("@cust", rec.customer),
                       new MySqlParameter("@store", rec.store));
                    }

                    //Snap Scan Transaction
                    if (snapscan != 0)
                    {
                        await db.Database.ExecuteSqlRawAsync(
                       @"INSERT INTO tblledgertrn(POSReference, GDC,  Acc,  Per,  Date, Type,  Reference,  Amount, Tax,  Description,  Store,  LinkAcc)
                              VALUES(@POSRef, 'G', @Acc, @Per, @Date, '21', @Reference, @Amount,   0, @Description, @Store, @LinkAcc)",
                           new MySqlParameter("@POSRef", rec.reference_1),
                           new MySqlParameter("@Acc", snapAcc),
                           new MySqlParameter("@Per", per),
                           new MySqlParameter("@Date", rec.sale_date),
                           new MySqlParameter("@Reference", rec.doc_number),
                           new MySqlParameter("@Amount", -snapscan),
                           new MySqlParameter("@Description", "Receipt Store - " + rec.store + " - " + rec.store_name),
                           new MySqlParameter("@Store", rec.store),
                           new MySqlParameter("@LinkAcc", customerControl));

                        //Customer Control Account
                        await db.Database.ExecuteSqlRawAsync(
                              $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                              new MySqlParameter("@amt", -snapscan),
                              new MySqlParameter("@store", "000"),
                              new MySqlParameter("@num", customerControl.Remove(4) + "000"));

                        if (customerControl.Substring(customerControl.Length - 3) != "000")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -snapscan),
                                new MySqlParameter("@store", rec.store),
                                new MySqlParameter("@num", customerControl.Remove(4) + "000"));

                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -snapscan),
                                new MySqlParameter("@store", rec.store),
                                new MySqlParameter("@num", customerControl));
                        }
                        else
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                 $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                                 new MySqlParameter("@amt", -snapscan),
                                 new MySqlParameter("@store", rec.store),
                                 new MySqlParameter("@num", customerControl));
                        }

                        //Cash Account
                        await db.Database.ExecuteSqlRawAsync(
                              $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                              new MySqlParameter("@amt", -snapscan),
                              new MySqlParameter("@store", "000"),
                              new MySqlParameter("@num", snapAcc.Remove(4) + "000"));

                        if (snapAcc.Substring(snapAcc.Length - 3) != "000")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -snapscan),
                                new MySqlParameter("@store", rec.store),
                                new MySqlParameter("@num", snapAcc.Remove(4) + "000"));

                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -snapscan),
                                new MySqlParameter("@store", rec.store),
                                new MySqlParameter("@num", snapAcc));
                        }
                        else
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                 $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                                 new MySqlParameter("@amt", -snapscan),
                                 new MySqlParameter("@store", rec.store),
                                 new MySqlParameter("@num", snapAcc));
                        }

                        //Customer Account
                        await db.Database.ExecuteSqlRawAsync(
                       @"INSERT INTO tblledgertrn(POSReference, GDC,  Acc,  Per,  Date, Type,  Reference,  Amount, Tax,  Description,  Store,  LinkAcc)
                              VALUES(@POSRef, 'C', @Acc, @Per, @Date, '12', @Reference, @Amount,   0, @Description, @Store, '')",
                           new MySqlParameter("@POSRef", rec.reference_1),
                           new MySqlParameter("@Acc", rec.customer),
                           new MySqlParameter("@Per", per),
                           new MySqlParameter("@Date", rec.sale_date),
                           new MySqlParameter("@Reference", rec.doc_number),
                           new MySqlParameter("@Amount", -snapscan),
                           new MySqlParameter("@Description", rec.doc_desc + " - " + rec.doc_number),
                           new MySqlParameter("@Store", rec.store));

                        await db.Database.ExecuteSqlRawAsync(
                   @"UPDATE tblcustomers SET Status=0, t1=0, t2=0, t3=0, t4=0, t5=0, t6=0, t7=0, t8=0, t9=0, t10=0, Balance" + per + @" = Balance" + per + @" - @amt WHERE Code=@cust AND Store=@store",
                       new MySqlParameter("@amt", snapscan),
                       new MySqlParameter("@cust", rec.customer),
                       new MySqlParameter("@store", rec.store));
                    }

                    //Zapper Transaction
                    if (zapper != 0)
                    {
                        await db.Database.ExecuteSqlRawAsync(
                       @"INSERT INTO tblledgertrn(POSReference, GDC,  Acc,  Per,  Date, Type,  Reference,  Amount, Tax,  Description,  Store,  LinkAcc)
                              VALUES(@POSRef, 'G', @Acc, @Per, @Date, '21', @Reference, @Amount,   0, @Description, @Store, @LinkAcc)",
                           new MySqlParameter("@POSRef", rec.reference_1),
                           new MySqlParameter("@Acc", zapperAcc),
                           new MySqlParameter("@Per", per),
                           new MySqlParameter("@Date", rec.sale_date),
                           new MySqlParameter("@Reference", rec.doc_number),
                           new MySqlParameter("@Amount", -zapper),
                           new MySqlParameter("@Description", "Receipt Store - " + rec.store + " - " + rec.store_name),
                           new MySqlParameter("@Store", rec.store),
                           new MySqlParameter("@LinkAcc", customerControl));

                        //Customer Control Account
                        await db.Database.ExecuteSqlRawAsync(
                              $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                              new MySqlParameter("@amt", -zapper),
                              new MySqlParameter("@store", "000"),
                              new MySqlParameter("@num", customerControl.Remove(4) + "000"));

                        if (customerControl.Substring(customerControl.Length - 3) != "000")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -zapper),
                                new MySqlParameter("@store", rec.store),
                                new MySqlParameter("@num", customerControl.Remove(4) + "000"));

                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -zapper),
                                new MySqlParameter("@store", rec.store),
                                new MySqlParameter("@num", customerControl));
                        }
                        else
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                 $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                                 new MySqlParameter("@amt", -zapper),
                                 new MySqlParameter("@store", rec.store),
                                 new MySqlParameter("@num", customerControl));
                        }

                        //Cash Account
                        await db.Database.ExecuteSqlRawAsync(
                              $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                              new MySqlParameter("@amt", -zapper),
                              new MySqlParameter("@store", "000"),
                              new MySqlParameter("@num", zapperAcc.Remove(4) + "000"));

                        if (zapperAcc.Substring(zapperAcc.Length - 3) != "000")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -zapper),
                                new MySqlParameter("@store", rec.store),
                                new MySqlParameter("@num", zapperAcc.Remove(4) + "000"));

                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -zapper),
                                new MySqlParameter("@store", rec.store),
                                new MySqlParameter("@num", zapperAcc));
                        }
                        else
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                 $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                                 new MySqlParameter("@amt", -zapper),
                                 new MySqlParameter("@store", rec.store),
                                 new MySqlParameter("@num", zapperAcc));
                        }

                        //Customer Account
                        await db.Database.ExecuteSqlRawAsync(
                       @"INSERT INTO tblledgertrn(POSReference, GDC,  Acc,  Per,  Date, Type,  Reference,  Amount, Tax,  Description,  Store,  LinkAcc)
                              VALUES(@POSRef, 'C', @Acc, @Per, @Date, '12', @Reference, @Amount,   0, @Description, @Store, '')",
                           new MySqlParameter("@POSRef", rec.reference_1),
                           new MySqlParameter("@Acc", rec.customer),
                           new MySqlParameter("@Per", per),
                           new MySqlParameter("@Date", rec.sale_date),
                           new MySqlParameter("@Reference", rec.doc_number),
                           new MySqlParameter("@Amount", -zapper),
                           new MySqlParameter("@Description", rec.doc_desc + " - " + rec.doc_number),
                           new MySqlParameter("@Store", rec.store));

                        await db.Database.ExecuteSqlRawAsync(
                   @"UPDATE tblcustomers SET Status=0, t1=0, t2=0, t3=0, t4=0, t5=0, t6=0, t7=0, t8=0, t9=0, t10=0, Balance" + per + @" = Balance" + per + @" - @amt WHERE Code=@cust AND Store=@store",
                       new MySqlParameter("@amt", zapper),
                       new MySqlParameter("@cust", rec.customer),
                       new MySqlParameter("@store", rec.store));
                    }

                    //MARK AS POSTED
                    await db.Database.ExecuteSqlRawAsync(
                    @"UPDATE tblsalesheader SET import_status = 2 WHERE doc_number=@doc",
                        new MySqlParameter("@doc", rec.doc_number));

                    await tx.CommitAsync();

                    logs.Add(new ProcessLogDto
                    {
                        Time = DateTime.Now,
                        Level = "INFO",
                        Message = "Receipt posted | Invoice=" + rec.doc_number,
                        Progress = 10 + ((processed * 90) / total)
                    });
                }
                catch (Exception ex)
                {
                    await tx.RollbackAsync();

                    logs.Add(new ProcessLogDto
                    {
                        Time = DateTime.Now,
                        Level = "ERROR",
                        Message = ex.Message,
                        Progress = 10 + ((processed * 90) / total)
                    });
                }
            }

            logs.Add(new ProcessLogDto
            {
                Time = DateTime.Now,
                Level = "INFO",
                Message = "Receipt processing completed",
                Progress = 100
            });

            return Ok(logs);
        }

        [HttpPost("payout/post")]
        public async Task<IActionResult> PostPayoutBatch([FromBody] PostTransProcessRequestDto req)
        {
            var logs = new List<ProcessLogDto>();

            logs.Add(new ProcessLogDto
            {
                Time = DateTime.Now,
                Level = "INFO",
                Message = "Starting Payout processing",
                Progress = 0
            });

            var company = Request.Headers["X-Company"].ToString();

            await using var db = await _dbFactory.CreateAsync(company, HttpContext.RequestAborted);

            logs.Add(new ProcessLogDto
            {
                Time = DateTime.Now,
                Level = "INFO",
                Message = "Loading ledger periods",
                Progress = 5
            });


            var ledgerPeriodRow = await db.Database
            .SqlQueryRaw<LedgerPeriodDbDto>(
                @"SELECT
                    PeriodStart01This, PeriodEnd01This,
                    PeriodStart02This, PeriodEnd02This,
                    PeriodStart03This, PeriodEnd03This,
                    PeriodStart04This, PeriodEnd04This,
                    PeriodStart05This, PeriodEnd05This,
                    PeriodStart06This, PeriodEnd06This,
                    PeriodStart07This, PeriodEnd07This,
                    PeriodStart08This, PeriodEnd08This,
                    PeriodStart09This, PeriodEnd09This,
                    PeriodStart10This, PeriodEnd10This,
                    PeriodStart11This, PeriodEnd11This,
                    PeriodStart12This, PeriodEnd12This,
                    PeriodStart13This, PeriodEnd13This,

                    PeriodStart01Last, PeriodEnd01Last,
                    PeriodStart02Last, PeriodEnd02Last,
                    PeriodStart03Last, PeriodEnd03Last,
                    PeriodStart04Last, PeriodEnd04Last,
                    PeriodStart05Last, PeriodEnd05Last,
                    PeriodStart06Last, PeriodEnd06Last,
                    PeriodStart07Last, PeriodEnd07Last,
                    PeriodStart08Last, PeriodEnd08Last,
                    PeriodStart09Last, PeriodEnd09Last,
                    PeriodStart10Last, PeriodEnd10Last,
                    PeriodStart11Last, PeriodEnd11Last,
                    PeriodStart12Last, PeriodEnd12Last,
                    PeriodStart13Last, PeriodEnd13Last
                  FROM tblledgerparameters
                  LIMIT 1")
            .SingleAsync();

            var periods = LedgerPeriodDtoMapper.ToApplicationDto(ledgerPeriodRow);

            logs.Add(new ProcessLogDto
            {
                Time = DateTime.Now,
                Level = "INFO",
                Message = "Loading unposted payouts",
                Progress = 10
            });

            var payouts = await db.Database
                .SqlQueryRaw<TransProcessingDto>(
                @"SELECT s.ID, doc_number, till_num, user_id, shift_num, doc_type, doc_desc, sale_date, sale_time, total_incl, disc_percent, discount, total_tax, change_amnt, customer, sales_code, total_tender, (cash-change_amnt) as cash, credit_card, eft, debit_card, cheque, voucher, account, snap_scan, zapper, extra, offline_card, fnb_qr, round_variance, CC_detail, DC_detail, CQ_detail, import_status, cashed_up, store, delivery_1, delivery_2, delivery_3, delivery_4, delivery_5, contact_name, customer_VAT_reg, delivery_status, delivery_date, total_cost, supplier_num, reference_1, reference_2, printed, deliveryTel, disc_per, excl_invoice, tax_code, discount_per, Over_Tendered, Paid, DI, crm, count_num, weight_total, gl_num, on_hold, delivery_notes, invoice_used, approved, ho_sales, currency_code, exchange_rate, Reprinted_By, view_quote, items_total, to_till, to_till1, to_till2, to_till3, to_till4, to_till5, s.status, error_send, int_tax, int_total, int_pay, open_status, isSpecial, IFNULL(date_edit, '2000-01-01') AS date_edit, IFNULL(time_edit, '00:00:00') AS time_edit, smart_invoice, IFNULL(smart_invoice_number, '') AS smart_invoice_number, IFNULL(sdcId, '') AS sdcId, rcptSign, mrcNo, vsdcRcptPbctDate, export_flag, export_country, export_currency, export_rate, mtv_flag, lpo_number, commecial_invoice, zm_tax_code,m.description As store_name, '0000000' As tax_control
                  FROM tblsalesheader s JOIN tblmultistore m ON s.store=m.code
                  WHERE doc_type = 5 AND import_status = 0
                  ORDER BY s.id")
                .ToListAsync();

            if (!payouts.Any())
                return Ok(logs);

            int total = payouts.Count;
            int processed = 0;

            foreach (var pay in payouts)
            {
                await using var tx = await db.Database.BeginTransactionAsync();

                try
                {
                    processed++;

                    var ledgerAccounts = await LoadGroupLedgerAccountsAsync(db, pay.store);

                    var cash = ledgerAccounts.cash;
                    var supplierControl = ledgerAccounts.supplier_control;

                    var month = LedgerPeriodTransResolver.Resolve(pay.sale_date, periods, req.IsLastYear);
                    string per = month.ToString("D2");

                    var glColumn = req.IsLastYear ? "BalanceLast" : "BalanceThis";
                    var spColumn = req.IsLastYear ? "LastBalance" : "Balance";

                    decimal amount = Convert.ToDecimal(pay.total_incl);

                    string gdc = string.IsNullOrEmpty(pay.gl_num) ? "S" : "G";
                    string acc = string.IsNullOrEmpty(pay.gl_num) ? pay.supplier_num : pay.gl_num;

                    // Ledger transaction
                    await db.Database.ExecuteSqlRawAsync(
                    @"INSERT INTO tblledgertrn (POSReference,GDC,Acc,Per,Date,Type,Reference,Amount,Description,Store,LinkAcc)
                                         VALUES(@ref,@gdc,@acc,@per,@date,'17',@doc,@amt,@desc,@store,@link)",
                    new MySqlParameter("@ref", pay.reference_1),
                    new MySqlParameter("@gdc", gdc),
                    new MySqlParameter("@acc", acc),
                    new MySqlParameter("@per", per),
                    new MySqlParameter("@date", pay.sale_date),
                    new MySqlParameter("@doc", pay.doc_number),
                    new MySqlParameter("@amt", -amount),
                    new MySqlParameter("@desc", "Payout Store " + pay.store),
                    new MySqlParameter("@store", pay.store),
                    new MySqlParameter("@link", acc));

                    //LEDGER
                    if (!string.IsNullOrEmpty(pay.gl_num))
                    {
                        await db.Database.ExecuteSqlRawAsync(
                        $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                        new MySqlParameter("@amt", -amount),
                        new MySqlParameter("@store", "000"),
                        new MySqlParameter("@num", pay.gl_num.Remove(4) + "000"));

                        if (pay.gl_num.Substring(pay.gl_num.Length - 3) != "000")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -amount),
                                new MySqlParameter("@store", pay.store),
                                new MySqlParameter("@num", pay.gl_num.Remove(4) + "000"));

                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -amount),
                                new MySqlParameter("@store", pay.store),
                                new MySqlParameter("@num", pay.gl_num));
                        }
                        else
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                 $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                                 new MySqlParameter("@amt", -amount),
                                 new MySqlParameter("@store", pay.store),
                                 new MySqlParameter("@num", pay.gl_num));
                        }
                    }

                    await db.Database.ExecuteSqlRawAsync(
                                 $@"UPDATE tblsuppliers SET Status=0, {spColumn}{per} = {spColumn}{per} + @amt WHERE Code=@num AND Store=@store;",
                                 new MySqlParameter("@amt", -amount),
                                 new MySqlParameter("@store", pay.store),
                                 new MySqlParameter("@num", pay.supplier_num));

                    //SUPPLIER
                    if (!string.IsNullOrEmpty(pay.supplier_num))
                    {
                        await db.Database.ExecuteSqlRawAsync(
                        $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                        new MySqlParameter("@amt", -amount),
                        new MySqlParameter("@store", "000"),
                        new MySqlParameter("@num", supplierControl.Remove(4) + "000"));

                        if (supplierControl.Substring(supplierControl.Length - 3) != "000")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -amount),
                                new MySqlParameter("@store", pay.store),
                                new MySqlParameter("@num", supplierControl.Remove(4) + "000"));

                            await db.Database.ExecuteSqlRawAsync(
                                $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -amount),
                                new MySqlParameter("@store", pay.store),
                                new MySqlParameter("@num", supplierControl));
                        }
                        else
                        {
                            await db.Database.ExecuteSqlRawAsync(
                                 $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                                 new MySqlParameter("@amt", -amount),
                                 new MySqlParameter("@store", pay.store),
                                 new MySqlParameter("@num", supplierControl));
                        }
                    }

                    // Cash ledger
                    await db.Database.ExecuteSqlRawAsync(
                    @"INSERT INTO tblledgertrn
            (POSReference,GDC,Acc,Per,Date,Type,Reference,Amount,Description,Store)
            VALUES(@ref,'G',@acc,@per,@date,'17',@doc,@amt,@desc,@store)",
                    new MySqlParameter("@ref", pay.reference_1),
                    new MySqlParameter("@acc", cash),
                    new MySqlParameter("@per", per),
                    new MySqlParameter("@date", pay.sale_date),
                    new MySqlParameter("@doc", pay.doc_number),
                    new MySqlParameter("@amt", amount),
                    new MySqlParameter("@desc", "Payout Store " + pay.store),
                    new MySqlParameter("@store", pay.store));

                    await db.Database.ExecuteSqlRawAsync(
                        $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                        new MySqlParameter("@amt", amount),
                        new MySqlParameter("@store", "000"),
                        new MySqlParameter("@num", cash.Remove(4) + "000"));

                    if (cash.Substring(cash.Length - 3) != "000")
                    {
                        await db.Database.ExecuteSqlRawAsync(
                            $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                            new MySqlParameter("@amt", amount),
                            new MySqlParameter("@store", pay.store),
                            new MySqlParameter("@num", cash.Remove(4) + "000"));

                        await db.Database.ExecuteSqlRawAsync(
                            $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                            new MySqlParameter("@amt", amount),
                            new MySqlParameter("@store", pay.store),
                            new MySqlParameter("@num", cash));
                    }
                    else
                    {
                        await db.Database.ExecuteSqlRawAsync(
                             $@"UPDATE tblledger SET {glColumn}{per} = {glColumn}{per} + @amt WHERE Number=@num AND Store=@store;",
                             new MySqlParameter("@amt", amount),
                             new MySqlParameter("@store", pay.store),
                             new MySqlParameter("@num", cash));
                    }

                    // Update header
                    await db.Database.ExecuteSqlRawAsync(
                    @"UPDATE tblsalesheader SET import_status = 2 WHERE doc_number = @doc",
                    new MySqlParameter("@doc", pay.doc_number));

                    await tx.CommitAsync();

                    logs.Add(new ProcessLogDto
                    {
                        Time = DateTime.Now,
                        Level = "INFO",
                        Message = "Payout posted | Doc=" + pay.doc_number,
                        Progress = 10 + ((processed * 90) / total)
                    });
                }
                catch (Exception ex)
                {
                    await tx.RollbackAsync();

                    logs.Add(new ProcessLogDto
                    {
                        Time = DateTime.Now,
                        Level = "ERROR",
                        Message = ex.Message,
                        Progress = 10 + ((processed * 90) / total)
                    });
                }
            }

            logs.Add(new ProcessLogDto
            {
                Time = DateTime.Now,
                Level = "INFO",
                Message = "Payout processing completed",
                Progress = 100
            });

            return Ok(logs);
        }

        void AddLog(List<ProcessLogDto> logs, string level, string step, string message, int progress)
        {
            logs.Add(new ProcessLogDto
            {
                Time = DateTime.Now,
                Level = level,
                Step = step,
                Message = message,
                Progress = progress
            });
        }
    }
}
