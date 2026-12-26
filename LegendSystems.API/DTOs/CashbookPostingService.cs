using System;
using LegendSystems.API.Data;
using LegendSystems.API.DTOs;
using LegendSystems.API.Helpers;
using MySqlConnector;

namespace LegendSystems.API.Services
{
    /// <summary>
    /// The cashbook posting engine, shared by the Cashbook screen and the bank
    /// statement screen so both write tblledgertrn, tblledger and the
    /// customer/supplier balances through one implementation.
    ///
    /// The batch is selected by (CashbookAccount, Store, UserID, Status = 0) and
    /// journal Type, exactly as before: callers stage into tbljournals first and
    /// this posts whatever is open for that account and user. Each call owns its
    /// transaction, so a caller that also stages rows should call this only after
    /// its own staging has committed.
    /// </summary>
    public class CashbookPostingService
    {
        private readonly ILogger<CashbookPostingService> _logger;

        public CashbookPostingService(ILogger<CashbookPostingService> logger)
        {
            _logger = logger;
        }

        /// <summary>
        /// Posts the open payment batch (tbljournals.Type = 1). Returns the number
        /// of journals posted and throws, after rolling back, on any failure.
        /// Pass onlyJournalIds to post a specific set of staged journals; leave it
        /// null to post every open journal for the account, store and user.
        /// </summary>
        public async Task<int> PostPaymentsAsync(
            CashbookDbContext db,
            PostPaymentBatchRequestDto req,
            IReadOnlyList<int>? onlyJournalIds = null)
        {
            CashbookPostingValidation.ValidateRequest(req);
            _logger.LogInformation(
                "Posting payment batch | Acc={Acc} Store={Store} User={User}",
                req.CashbookAccount, req.Store, req.UserId);

            await using var tx = await db.Database.BeginTransactionAsync();

            try
            {
                // Load ledger periods
                var periods = await db.Database
                    .SqlQueryRaw<LedgerPeriodDto>(
                        @"SELECT * FROM tblledgerparameters LIMIT 1")
                    .SingleAsync();
                _logger.LogInformation("Posting payment batch 1");

                var idParams = BuildIdParameters(onlyJournalIds, out var idFilter);

                var batchParams = new List<object>
                {
                    new MySqlParameter("@acc", req.CashbookAccount),
                    new MySqlParameter("@store", req.Store),
                    new MySqlParameter("@user", req.UserId)
                };

                batchParams.AddRange(idParams);

                var journals = await db.Database
                   .SqlQueryRaw<PaymentJournalDto>(
                                               @"SELECT j.ID, j.DocNumber, j.Period, j.Date, j.Account, j.Reference,
                               j.Description, j.Debit, j.Credit, j.Contra, j.Store, j.Type,
                               j.GCS, j.QtyIn, j.QtyOut, j.PeriodQty, j.Average, j.UnitCost,
                               j.NewQty, j.Value, j.StoreTo, j.Tax, j.DC, j.UserID,
                               j.MainAccoutnNumber, j.MainAccountNumber, j.Matched,
                               j.Matched_Amount, j.number_per, j.TaxType,
                               j.CashbookAccount, j.StoreCashbok, j.Status,
                               j.DateCaptured, j.Discount, j.smart_invoice,
                               g.adjustments, g.inventory, g.supplier_control,
                               g.tax_control, g.customer_control,
                               g.cus_cashbook, g.sup_cashbook
                        FROM tbljournals j
                        INNER JOIN (
                            SELECT store,
                                   MAX(adjustments)        AS adjustments,
                                   MAX(inventory)          AS inventory,
                                   MAX(supplier_control)   AS supplier_control,
                                   MAX(tax_control)        AS tax_control,
                                   MAX(customer_control)   AS customer_control,
                                   MAX(cus_cashbook)       AS cus_cashbook,
                                   MAX(sup_cashbook)       AS sup_cashbook
                            FROM tblgroups
                            WHERE description IS NOT NULL
                              AND description != ''
                            GROUP BY store
                        ) g ON g.store = j.Store
                        WHERE j.Type = 1
                          AND j.Status = 0
                          AND j.CashbookAccount = @acc
                          AND j.Store = @store
                          AND j.UserID = @user" + idFilter + ";",
                       batchParams.ToArray()
                   )


                   .ToListAsync();


                _logger.LogInformation("Posting payment batch 2");
                //req.CashbookAccount, req.Store, req.UserId
                if (!journals.Any())
                    throw new CashbookBatchEmptyException(
                        "No open payment batch found");
                _logger.LogInformation("Posting payment batch 3");

                foreach (var j in journals)
                {
                    var monthNum = LedgerPeriodResolver.Resolve(j.Date, periods, req.IsLastYear);
                    var month = Convert.ToInt16(monthNum).ToString("D2");

                    //GL CONTRA (cashbook)
                    await db.Database.ExecuteSqlRawAsync(
                        @"INSERT INTO tblledgertrn (GDC, Acc, Per, Date, Type, Reference, Amount, Store, Tax, Description)
                                            VALUES ('G', @acc, @per, @date, 300, 'ZContras', @amt, @store, 0, 'CB Payment')",
                        new MySqlParameter("@acc", req.CashbookAccount),
                        new MySqlParameter("@per", month),
                        new MySqlParameter("@date", j.Date),
                        new MySqlParameter("@amt", -j.Credit),
                        new MySqlParameter("@store", req.Store)
                    );

                    //Update Ledger Accounts
                    await db.Database.ExecuteSqlRawAsync(
                        @"UPDATE tblledger SET " + req.gl_column_name + month + "=" + req.gl_column_name + month + "+'" + -j.Credit + "' WHERE Number=@num AND Store=@store;",
                        new MySqlParameter("@num", req.CashbookAccount.Remove(4) + "000"),
                        new MySqlParameter("@store", "000")
                    );

                    if (req.CashbookAccount.Substring(req.CashbookAccount.Length - 3) != "000")
                    {
                        await db.Database.ExecuteSqlRawAsync(
                        @"UPDATE tblledger SET " + req.gl_column_name + month + "=" + req.gl_column_name + month + "+'" + -j.Credit + "' WHERE Number=@num AND Store=@store;",
                        new MySqlParameter("@num", req.CashbookAccount.Remove(4) + "000"),
                        new MySqlParameter("@store", req.Store));

                        await db.Database.ExecuteSqlRawAsync(
                       @"UPDATE tblledger SET " + req.gl_column_name + month + "=" + req.gl_column_name + month + "+'" + -j.Credit + "' WHERE Number=@num AND Store=@store;",
                       new MySqlParameter("@num", req.CashbookAccount),
                       new MySqlParameter("@store", req.Store));
                    }
                    else
                    {
                        await db.Database.ExecuteSqlRawAsync(
                      @"UPDATE tblledger SET " + req.gl_column_name + month + "=" + req.gl_column_name + month + "+'" + -j.Credit + "' WHERE Number=@num AND Store=@store;",
                      new MySqlParameter("@num", req.CashbookAccount),
                      new MySqlParameter("@store", req.Store));
                    }

                    //Update the Contra Accounts
                    if (j.GCS == "G")
                    {
                        await db.Database.ExecuteSqlRawAsync(
                            @"INSERT INTO tblledgertrn (GDC,  Acc,  Per,  Date, Type, Reference, Amount,  Store,  Tax, Description, LinkAcc, TaxReportType)
                                                VALUES ('G', @acc, @per, @date,  300,      @ref,   @amt, @store, @tax, @des, @linkacc, @vattype)",
                            new MySqlParameter("@acc", j.Account),
                            new MySqlParameter("@per", month),
                            new MySqlParameter("@date", j.Date),
                            new MySqlParameter("@ref", j.Reference),
                            new MySqlParameter("@amt", j.Credit - j.Tax),
                            new MySqlParameter("@tax", j.Tax),
                            new MySqlParameter("@store", req.Store),
                            new MySqlParameter("@des", j.Description),
                            new MySqlParameter("@linkacc", req.CashbookAccount),
                            new MySqlParameter("@vattype", j.TaxType.Remove(3))
                        );

                        //Update Ledger Accounts (Contra)
                        await db.Database.ExecuteSqlRawAsync(
                            @"UPDATE tblledger SET " + req.gl_column_name + month + "=" + req.gl_column_name + month + "+'" + (j.Credit - j.Tax) + "' WHERE Number=@num AND Store=@store;",
                            new MySqlParameter("@num", j.Account.Remove(4) + "000"),
                            new MySqlParameter("@store", "000")
                        );

                        if (j.Account.Substring(j.Account.Length - 3) != "000")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                            @"UPDATE tblledger SET " + req.gl_column_name + month + "=" + req.gl_column_name + month + "+'" + (j.Credit - j.Tax) + "' WHERE Number=@num AND Store=@store;",
                            new MySqlParameter("@num", j.Account.Remove(4) + "000"),
                            new MySqlParameter("@store", req.Store));

                            await db.Database.ExecuteSqlRawAsync(
                           @"UPDATE tblledger SET " + req.gl_column_name + month + "=" + req.gl_column_name + month + "+'" + (j.Credit - j.Tax) + "' WHERE Number=@num AND Store=@store;",
                           new MySqlParameter("@num", j.Account),
                           new MySqlParameter("@store", req.Store));
                        }
                        else
                        {
                            await db.Database.ExecuteSqlRawAsync(
                          @"UPDATE tblledger SET " + req.gl_column_name + month + "=" + req.gl_column_name + month + "+'" + (j.Credit - j.Tax) + "' WHERE Number=@num AND Store=@store;",
                          new MySqlParameter("@num", j.Account),
                          new MySqlParameter("@store", req.Store));
                        }

                        //Posting Tax Ledger transaction
                        if (Convert.ToDecimal(j.Tax) != Convert.ToDecimal(0))
                        {
                            await db.Database.ExecuteSqlRawAsync(
                            @"INSERT INTO tblledgertrn (GDC,  Acc,  Per,  Date, Type, Reference, Amount,  Store,  Tax, Description, LinkAcc, TaxReportType, POSReference)
                                                    VALUES ('G', @acc, @per, @date,  100,      @ref,   @amt, @store, @tax, @des, @linkacc, @vattype, @posref)",
                            new MySqlParameter("@acc", j.tax_control),
                            new MySqlParameter("@per", month),
                            new MySqlParameter("@date", j.Date),
                            new MySqlParameter("@ref", j.Reference),
                            new MySqlParameter("@amt", j.Tax),
                            new MySqlParameter("@tax", -j.Tax),
                            new MySqlParameter("@store", req.Store),
                            new MySqlParameter("@des", "CASHBOOK TAX - " + j.Description),
                            new MySqlParameter("@linkacc", req.CashbookAccount),
                            new MySqlParameter("@vattype", j.TaxType.Remove(3)),
                            new MySqlParameter("@posref", j.Reference)
                        );

                            //Update Ledger Accounts (Tax Control)
                            await db.Database.ExecuteSqlRawAsync(
                                @"UPDATE tblledger SET " + req.gl_column_name + month + "=" + req.gl_column_name + month + "+'" + j.Tax + "' WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@num", j.tax_control.Remove(4) + "000"),
                                new MySqlParameter("@store", "000")
                            );

                            if (j.tax_control.Substring(j.tax_control.Length - 3) != "000")
                            {
                                await db.Database.ExecuteSqlRawAsync(
                                @"UPDATE tblledger SET " + req.gl_column_name + month + "=" + req.gl_column_name + month + "+'" + j.Tax + "' WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@num", j.tax_control.Remove(4) + "000"),
                                new MySqlParameter("@store", req.Store));

                                await db.Database.ExecuteSqlRawAsync(
                               @"UPDATE tblledger SET " + req.gl_column_name + month + "=" + req.gl_column_name + month + "+'" + j.Tax + "' WHERE Number=@num AND Store=@store;",
                               new MySqlParameter("@num", j.tax_control),
                               new MySqlParameter("@store", req.Store));
                            }
                            else
                            {
                                await db.Database.ExecuteSqlRawAsync(
                              @"UPDATE tblledger SET " + req.gl_column_name + month + "=" + req.gl_column_name + month + "+'" + j.Tax + "' WHERE Number=@num AND Store=@store;",
                              new MySqlParameter("@num", j.tax_control),
                              new MySqlParameter("@store", req.Store));
                            }

                            await db.Database.ExecuteSqlRawAsync(
                            @"INSERT INTO tbltaxtrans ( tax_date, sale_date,  sale_time, tax_type, trans_type, account, reference, description, exclusive_amnt, inclusive_amnt, tax_amnt, store)
                                                   VALUES (CURDATE(), @sale_date, CURTIME(), @tax_type, @trans_type, @account, @reference, @description, @exclusive_amnt, @inclusive_amnt, @tax_amnt, @store)",
                            new MySqlParameter("@sale_date", j.Date),
                            new MySqlParameter("@tax_type", j.TaxType.Remove(3)),
                            new MySqlParameter("@trans_type", "4"),
                            new MySqlParameter("@account", j.Account),
                            new MySqlParameter("@reference", j.Reference),
                            new MySqlParameter("@description", j.Description),
                            new MySqlParameter("@exclusive_amnt", j.Credit - j.Tax),
                            new MySqlParameter("@inclusive_amnt", j.Credit),
                            new MySqlParameter("@tax_amnt", j.Tax),
                            new MySqlParameter("@store", req.Store)
                        );
                        }
                    }
                    else if (j.GCS == "S")
                    {
                        if (Convert.ToDecimal(j.Discount) != Convert.ToDecimal(0))
                        {
                            await db.Database.ExecuteSqlRawAsync(
                             @"INSERT INTO tblledgertrn (GDC, Acc, Per, Date, Type, Reference, Amount, Store, Tax, Description)
                                                     VALUES ('G', @Acc, @Per, @Date, @Type, @Reference, @Amount, @Store, @Tax, @Description)",
                              new MySqlParameter("@Acc", j.supplier_control),
                              new MySqlParameter("@Per", month),
                              new MySqlParameter("@Date", j.Date),
                              new MySqlParameter("@Type", "1"),
                              new MySqlParameter("@Reference", j.Reference),
                              new MySqlParameter("@Amount", -j.Discount),
                              new MySqlParameter("@Store", j.Store),
                              new MySqlParameter("@Tax", 0),
                              new MySqlParameter("@Description", "Generated Discount - ZContras")
                         );

                            //Update Ledger Accounts (Supplier Cashbook Discount Control)
                            await db.Database.ExecuteSqlRawAsync(
                                @"UPDATE tblledger SET " + req.gl_column_name + month + "=" + req.gl_column_name + month + "+'" + -j.Discount + "' WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@num", j.sup_cashbook.Remove(4) + "000"),
                                new MySqlParameter("@store", "000")
                            );

                            if (j.sup_cashbook.Substring(j.sup_cashbook.Length - 3) != "000")
                            {
                                await db.Database.ExecuteSqlRawAsync(
                                @"UPDATE tblledger SET " + req.gl_column_name + month + "=" + req.gl_column_name + month + "+'" + -j.Discount + "' WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@num", j.sup_cashbook.Remove(4) + "000"),
                                new MySqlParameter("@store", req.Store));

                                await db.Database.ExecuteSqlRawAsync(
                               @"UPDATE tblledger SET " + req.gl_column_name + month + "=" + req.gl_column_name + month + "+'" + -j.Discount + "' WHERE Number=@num AND Store=@store;",
                               new MySqlParameter("@num", j.sup_cashbook),
                               new MySqlParameter("@store", req.Store));
                            }
                            else
                            {
                                await db.Database.ExecuteSqlRawAsync(
                              @"UPDATE tblledger SET " + req.gl_column_name + month + "=" + req.gl_column_name + month + "+'" + -j.Discount + "' WHERE Number=@num AND Store=@store;",
                              new MySqlParameter("@num", j.sup_cashbook),
                              new MySqlParameter("@store", req.Store));
                            }

                            await db.Database.ExecuteSqlRawAsync(
                                @"INSERT INTO tblledgertrn (GDC, Acc, Per, Date,  Type, Reference, Amount, Store, Tax, Description, LinkAcc, TaxReportType)
                                                    VALUES ('S', @Acc, @Per, @Date, @Type, @Reference, @Amount, @Store, @Tax, @Description, @LinkAcc, @TaxReportType)",
                                 new MySqlParameter("@Acc", j.Account),
                                 new MySqlParameter("@Per", month),
                                 new MySqlParameter("@Date", j.Date),
                                 new MySqlParameter("@Type", "300"),
                                 new MySqlParameter("@Reference", j.Reference),
                                 new MySqlParameter("@Amount", j.Discount),
                                 new MySqlParameter("@Store", j.Store),
                                 new MySqlParameter("@Tax", j.Discount),
                                 new MySqlParameter("@Description", j.Description),
                                 new MySqlParameter("@LinkAcc", j.CashbookAccount),
                                 new MySqlParameter("@TaxReportType", j.TaxType.Remove(3))
                            );

                            await db.Database.ExecuteSqlRawAsync(
                              @"UPDATE tblsuppliers SET  Status=0, " + req.sup_column_name + month + "=" + req.sup_column_name + month + "+'" + j.Discount + "' WHERE Code=@num AND Store=@store;",
                              new MySqlParameter("@num", j.Account),
                              new MySqlParameter("@store", req.Store));
                        }

                        await db.Database.ExecuteSqlRawAsync(
                               @"INSERT INTO tblledgertrn (GDC, Acc, Per, Date, Type, Reference, Amount, Store, Tax, Description, LinkAcc, TaxReportType)
                                                   VALUES ('s', @Acc, @Per, @Date, @Type, @Reference, @Amount, @Store, @Tax, @Description, @LinkAcc, @TaxReportType)",
                                new MySqlParameter("@Acc", j.Account),
                                new MySqlParameter("@Per", month),
                                new MySqlParameter("@Date", j.Date),
                                new MySqlParameter("@Type", "300"),
                                new MySqlParameter("@Reference", j.Reference),
                                new MySqlParameter("@Amount", j.Credit),
                                new MySqlParameter("@Store", j.Store),
                                new MySqlParameter("@Tax", j.Tax),
                                new MySqlParameter("@Description", j.Description),
                                new MySqlParameter("@LinkAcc", j.CashbookAccount),
                                new MySqlParameter("@TaxReportType", j.TaxType.Remove(3))
                           );

                        await db.Database.ExecuteSqlRawAsync(
                          @"UPDATE tblsuppliers SET  Status=0, " + req.sup_column_name + month + "=" + req.sup_column_name + month + "+'" + j.Credit + "' WHERE Code=@num AND Store=@store;",
                          new MySqlParameter("@num", j.Account),
                          new MySqlParameter("@store", req.Store));

                        //Update Ledger Accounts (Supplier Control)
                        await db.Database.ExecuteSqlRawAsync(
                            @"UPDATE tblledger SET " + req.gl_column_name + month + "=" + req.gl_column_name + month + "+'" + j.Credit + "' WHERE Number=@num AND Store=@store;",
                            new MySqlParameter("@num", j.supplier_control.Remove(4) + "000"),
                            new MySqlParameter("@store", "000")
                        );

                        if (j.supplier_control.Substring(j.supplier_control.Length - 3) != "000")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                            @"UPDATE tblledger SET " + req.gl_column_name + month + "=" + req.gl_column_name + month + "+'" + j.Credit + "' WHERE Number=@num AND Store=@store;",
                            new MySqlParameter("@num", j.supplier_control.Remove(4) + "000"),
                            new MySqlParameter("@store", req.Store));

                            await db.Database.ExecuteSqlRawAsync(
                           @"UPDATE tblledger SET " + req.gl_column_name + month + "=" + req.gl_column_name + month + "+'" + j.Credit + "' WHERE Number=@num AND Store=@store;",
                           new MySqlParameter("@num", j.supplier_control),
                           new MySqlParameter("@store", req.Store));
                        }
                        else
                        {
                            await db.Database.ExecuteSqlRawAsync(
                          @"UPDATE tblledger SET " + req.gl_column_name + month + "=" + req.gl_column_name + month + "+'" + j.Credit + "' WHERE Number=@num AND Store=@store;",
                          new MySqlParameter("@num", j.supplier_control),
                          new MySqlParameter("@store", req.Store));
                        }
                    }
                    else if (j.GCS == "C")
                    {
                        //DISCOUNT START
                        if (Convert.ToDecimal(j.Discount) != Convert.ToDecimal(0))
                        {
                            await db.Database.ExecuteSqlRawAsync(
                               @"INSERT INTO tblledgertrn (GDC, Acc, Per, Date, Type, Reference, Amount, Store, Tax, Description)
                                                   VALUES ('G', @Acc, @Per, @Date, @Type, @Reference, @Amount, @Store, @Tax, @Description)",
                                new MySqlParameter("@Acc", j.cus_cashbook),
                                new MySqlParameter("@Per", month),
                                new MySqlParameter("@Date", j.Date),
                                new MySqlParameter("@Type", "1"),
                                new MySqlParameter("@Reference", "ZContras"),
                                new MySqlParameter("@Amount", -j.Discount),
                                new MySqlParameter("@Store", j.Store),
                                new MySqlParameter("@Tax", 0),
                                new MySqlParameter("@Description", "Generated Discount - ZContras")
                           );

                            //Update Ledger Accounts (Supplier Control)
                            await db.Database.ExecuteSqlRawAsync(
                                @"UPDATE tblledger SET Status=0, " + req.gl_column_name + month + "=" + req.gl_column_name + month + "+'" + -j.Discount + "' WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@num", j.cus_cashbook.Remove(4) + "000"),
                                new MySqlParameter("@store", "000")
                            );

                            if (j.cus_cashbook.Substring(j.cus_cashbook.Length - 3) != "000")
                            {
                                await db.Database.ExecuteSqlRawAsync(
                                @"UPDATE tblledger SET Status=0, " + req.gl_column_name + month + "=" + req.gl_column_name + month + "+'" + -j.Discount + "' WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@num", j.cus_cashbook.Remove(4) + "000"),
                                new MySqlParameter("@store", req.Store));

                                await db.Database.ExecuteSqlRawAsync(
                               @"UPDATE tblledger SET Status=0, " + req.gl_column_name + month + "=" + req.gl_column_name + month + "+'" + -j.Discount + "' WHERE Number=@num AND Store=@store;",
                               new MySqlParameter("@num", j.cus_cashbook),
                               new MySqlParameter("@store", req.Store));
                            }
                            else
                            {
                                await db.Database.ExecuteSqlRawAsync(
                              @"UPDATE tblledger SET Status=0, " + req.gl_column_name + month + "=" + req.gl_column_name + month + "+'" + -j.Discount + "' WHERE Number=@num AND Store=@store;",
                              new MySqlParameter("@num", j.cus_cashbook),
                              new MySqlParameter("@store", req.Store));
                            }

                            await db.Database.ExecuteSqlRawAsync(
                               @"INSERT INTO tblledgertrn (GDC, Acc, Per, Date, Type, Reference, Amount, Store, Tax, Description, LinkAcc, TaxReportType)
                                                   VALUES ('C', @Acc, @Per, @Date, @Type, @Reference, @Amount, @Store, @Tax, @Description, @LinkAcc, @TaxReportType)",
                                new MySqlParameter("@Acc", j.Account),
                                new MySqlParameter("@Per", month),
                                new MySqlParameter("@Date", j.Date),
                                new MySqlParameter("@Type", "300"),
                                new MySqlParameter("@Reference", j.Reference),
                                new MySqlParameter("@Amount", j.Discount),
                                new MySqlParameter("@Store", j.Store),
                                new MySqlParameter("@Tax", j.Tax),
                                new MySqlParameter("@Description", j.Description),
                                new MySqlParameter("@LinkAcc", j.CashbookAccount),
                                new MySqlParameter("@TaxReportType", j.TaxType.Remove(3))
                           );

                            await db.Database.ExecuteSqlRawAsync(
                              @"UPDATE tblcustomers SET Status=0, " + req.cus_column_name + month + "=" + req.cus_column_name + month + "+'" + j.Discount + "' WHERE Code=@num AND Store=@store;",
                              new MySqlParameter("@num", j.Account),
                              new MySqlParameter("@store", req.Store));
                        }
                        //DISCOUNT END

                        await db.Database.ExecuteSqlRawAsync(
                              @"INSERT INTO tblledgertrn (GDC, Acc, Per, Date, Type, Reference, Amount, Store, Tax, Description, LinkAcc, TaxReportType)
                                                  VALUES ('C', @Acc, @Per, @Date, @Type, @Reference, @Amount, @Store, @Tax, @Description, @LinkAcc, @TaxReportType)",
                               new MySqlParameter("@Acc", j.Account),
                               new MySqlParameter("@Per", month),
                               new MySqlParameter("@Date", j.Date),
                               new MySqlParameter("@Type", "300"),
                               new MySqlParameter("@Reference", j.Reference),
                               new MySqlParameter("@Amount", j.Credit),
                               new MySqlParameter("@Store", j.Store),
                               new MySqlParameter("@Tax", j.Tax),
                               new MySqlParameter("@Description", j.Description),
                               new MySqlParameter("@LinkAcc", j.CashbookAccount),
                               new MySqlParameter("@TaxReportType", j.TaxType.Remove(3))
                          );

                        await db.Database.ExecuteSqlRawAsync(
                              @"UPDATE tblcustomers SET Status=0, " + req.cus_column_name + month + "=" + req.cus_column_name + month + "+'" + j.Credit + "' WHERE Code=@num AND Store=@store;",
                              new MySqlParameter("@num", j.Account),
                              new MySqlParameter("@store", req.Store));


                        //Update Ledger Accounts (Supplier Control)
                        await db.Database.ExecuteSqlRawAsync(
                            @"UPDATE tblledger SET Status=0, " + req.gl_column_name + month + "=" + req.gl_column_name + month + "+'" + j.Credit + "' WHERE Number=@num AND Store=@store;",
                            new MySqlParameter("@num", j.customer_control.Remove(4) + "000"),
                            new MySqlParameter("@store", "000")
                        );

                        if (j.customer_control.Substring(j.customer_control.Length - 3) != "000")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                            @"UPDATE tblledger SET Status=0, " + req.gl_column_name + month + "=" + req.gl_column_name + month + "+'" + j.Credit + "' WHERE Number=@num AND Store=@store;",
                            new MySqlParameter("@num", j.customer_control.Remove(4) + "000"),
                            new MySqlParameter("@store", req.Store));

                            await db.Database.ExecuteSqlRawAsync(
                           @"UPDATE tblledger SET Status=0, " + req.gl_column_name + month + "=" + req.gl_column_name + month + "+'" + j.Credit + "' WHERE Number=@num AND Store=@store;",
                           new MySqlParameter("@num", j.customer_control),
                           new MySqlParameter("@store", req.Store));
                        }
                        else
                        {
                            await db.Database.ExecuteSqlRawAsync(
                          @"UPDATE tblledger SET Status=0, " + req.gl_column_name + month + "=" + req.gl_column_name + month + "+'" + j.Credit + "' WHERE Number=@num AND Store=@store;",
                          new MySqlParameter("@num", j.customer_control),
                          new MySqlParameter("@store", req.Store));
                        }
                    }

                    //Mark journal posted
                    await db.Database.ExecuteSqlRawAsync(
                        @"UPDATE tbljournals SET Status = 1 WHERE ID = @id",
                        new MySqlParameter("@id", j.ID)
                    );
                }

                await tx.CommitAsync();

                _logger.LogInformation(
                    "Payment batch posted | Lines={Count}",
                    journals.Count);

                return journals.Count;
            }
            catch (Exception ex)
            {
                await tx.RollbackAsync();

                _logger.LogError(ex, "Cashbook posting failed");

                throw;
            }
        }

        /// <summary>
        /// Posts the open receipts batch (tbljournals.Type = 2). Returns the number
        /// of journals posted and throws, after rolling back, on any failure.
        /// Pass onlyJournalIds to post a specific set of staged journals; leave it
        /// null to post every open journal for the account, store and user.
        /// </summary>
        public async Task<int> PostReceiptsAsync(
            CashbookDbContext db,
            PostPaymentBatchRequestDto req,
            IReadOnlyList<int>? onlyJournalIds = null)
        {
            CashbookPostingValidation.ValidateRequest(req);
            _logger.LogInformation(
                "Posting receipts batch | Acc={Acc} Store={Store} User={User}",
                req.CashbookAccount, req.Store, req.UserId);

            await using var tx = await db.Database.BeginTransactionAsync();

            try
            {
                // Load ledger periods
                var periods = await db.Database
                    .SqlQueryRaw<LedgerPeriodDto>(
                        @"SELECT * FROM tblledgerparameters LIMIT 1")
                    .SingleAsync();

                // Load payment journals
                var idParams = BuildIdParameters(onlyJournalIds, out var idFilter);

                var batchParams = new List<object>
                {
                    new MySqlParameter("@acc", req.CashbookAccount),
                    new MySqlParameter("@store", req.Store),
                    new MySqlParameter("@user", req.UserId)
                };

                batchParams.AddRange(idParams);

                var journals = await db.Database
                   .SqlQueryRaw<PaymentJournalDto>(
                                               @"SELECT j.ID, j.DocNumber, j.Period, j.Date, j.Account, j.Reference,
                               j.Description, j.Debit, j.Credit, j.Contra, j.Store, j.Type,
                               j.GCS, j.QtyIn, j.QtyOut, j.PeriodQty, j.Average, j.UnitCost,
                               j.NewQty, j.Value, j.StoreTo, j.Tax, j.DC, j.UserID,
                               j.MainAccoutnNumber, j.MainAccountNumber, j.Matched,
                               j.Matched_Amount, j.number_per, j.TaxType,
                               j.CashbookAccount, j.StoreCashbok, j.Status,
                               j.DateCaptured, j.Discount, j.smart_invoice,
                               g.adjustments, g.inventory, g.supplier_control,
                               g.tax_control, g.customer_control,
                               g.cus_cashbook, g.sup_cashbook
                        FROM tbljournals j
                        INNER JOIN (
                            SELECT store,
                                   MAX(adjustments)        AS adjustments,
                                   MAX(inventory)          AS inventory,
                                   MAX(supplier_control)   AS supplier_control,
                                   MAX(tax_control)        AS tax_control,
                                   MAX(customer_control)   AS customer_control,
                                   MAX(cus_cashbook)       AS cus_cashbook,
                                   MAX(sup_cashbook)       AS sup_cashbook
                            FROM tblgroups
                            WHERE description IS NOT NULL
                              AND description != ''
                            GROUP BY store
                        ) g ON g.store = j.Store
                        WHERE j.Type = 2
                          AND j.Status = 0
                          AND j.CashbookAccount = @acc
                          AND j.Store = @store
                          AND j.UserID = @user" + idFilter + ";",
                       batchParams.ToArray()
                   )
                   .ToListAsync();
                if (!journals.Any())
                    throw new CashbookBatchEmptyException(
                        "No open receipt batch found");

                foreach (var j in journals)
                {
                    var monthNum = LedgerPeriodResolver.Resolve(j.Date, periods, req.IsLastYear);
                    var month = Convert.ToInt16(monthNum).ToString("D2");

                    //GL CONTRA (cashbook)
                    await db.Database.ExecuteSqlRawAsync(
                        @"INSERT INTO tblledgertrn (GDC, Acc, Per, Date, Type, Reference, Amount, Store, Tax, Description)
                                            VALUES ('G', @acc, @per, @date, 300, 'ZContras', @amt, @store, 0, 'Generated CB 2 Receipts')",
                        new MySqlParameter("@acc", req.CashbookAccount),
                        new MySqlParameter("@per", month),
                        new MySqlParameter("@date", j.Date),
                        new MySqlParameter("@amt", j.Credit),
                        new MySqlParameter("@store", req.Store)
                    );

                    //Update Ledger Accounts
                    await db.Database.ExecuteSqlRawAsync(
                        @"UPDATE tblledger SET " + req.gl_column_name + month + "=" + req.gl_column_name + month + "+'" + j.Credit + "' WHERE Number=@num AND Store=@store;",
                        new MySqlParameter("@num", req.CashbookAccount.Remove(4) + "000"),
                        new MySqlParameter("@store", "000")
                    );

                    if (req.CashbookAccount.Substring(req.CashbookAccount.Length - 3) != "000")
                    {
                        await db.Database.ExecuteSqlRawAsync(
                        @"UPDATE tblledger SET " + req.gl_column_name + month + "=" + req.gl_column_name + month + "+'" + j.Credit + "' WHERE Number=@num AND Store=@store;",
                        new MySqlParameter("@num", req.CashbookAccount.Remove(4) + "000"),
                        new MySqlParameter("@store", req.Store));

                        await db.Database.ExecuteSqlRawAsync(
                       @"UPDATE tblledger SET " + req.gl_column_name + month + "=" + req.gl_column_name + month + "+'" + j.Credit + "' WHERE Number=@num AND Store=@store;",
                       new MySqlParameter("@num", req.CashbookAccount),
                       new MySqlParameter("@store", req.Store));
                    }
                    else
                    {
                        await db.Database.ExecuteSqlRawAsync(
                      @"UPDATE tblledger SET " + req.gl_column_name + month + "=" + req.gl_column_name + month + "+'" + j.Credit + "' WHERE Number=@num AND Store=@store;",
                      new MySqlParameter("@num", req.CashbookAccount),
                      new MySqlParameter("@store", req.Store));
                    }

                    //Update the Contra Accounts
                    if (j.GCS == "G")
                    {
                        await db.Database.ExecuteSqlRawAsync(
                            @"INSERT INTO tblledgertrn (GDC,  Acc,  Per,  Date, Type, Reference, Amount,  Store,  Tax, Description, LinkAcc, TaxReportType)
                                                VALUES ('G', @acc, @per, @date,  300,      @ref,   @amt, @store, @tax, @des, @linkacc, @vattype)",
                            new MySqlParameter("@acc", j.Account),
                            new MySqlParameter("@per", month),
                            new MySqlParameter("@date", j.Date),
                            new MySqlParameter("@ref", j.Reference),
                            new MySqlParameter("@amt", -(j.Credit - j.Tax)),
                            new MySqlParameter("@tax", j.Tax),
                            new MySqlParameter("@store", req.Store),
                            new MySqlParameter("@des", j.Description),
                            new MySqlParameter("@linkacc", req.CashbookAccount),
                            new MySqlParameter("@vattype", j.TaxType.Remove(3))
                        );

                        //Update Ledger Accounts (Contra)
                        await db.Database.ExecuteSqlRawAsync(
                            @"UPDATE tblledger SET " + req.gl_column_name + month + "=" + req.gl_column_name + month + "+'" + -(j.Credit - j.Tax) + "' WHERE Number=@num AND Store=@store;",
                            new MySqlParameter("@num", j.Account.Remove(4) + "000"),
                            new MySqlParameter("@store", "000")
                        );

                        if (j.Account.Substring(j.Account.Length - 3) != "000")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                            @"UPDATE tblledger SET " + req.gl_column_name + month + "=" + req.gl_column_name + month + "+'" + -(j.Credit - j.Tax) + "' WHERE Number=@num AND Store=@store;",
                            new MySqlParameter("@num", j.Account.Remove(4) + "000"),
                            new MySqlParameter("@store", req.Store));

                            await db.Database.ExecuteSqlRawAsync(
                           @"UPDATE tblledger SET " + req.gl_column_name + month + "=" + req.gl_column_name + month + "+'" + -(j.Credit - j.Tax) + "' WHERE Number=@num AND Store=@store;",
                           new MySqlParameter("@num", j.Account),
                           new MySqlParameter("@store", req.Store));
                        }
                        else
                        {
                            await db.Database.ExecuteSqlRawAsync(
                          @"UPDATE tblledger SET " + req.gl_column_name + month + "=" + req.gl_column_name + month + "+'" + -(j.Credit - j.Tax) + "' WHERE Number=@num AND Store=@store;",
                          new MySqlParameter("@num", j.Account),
                          new MySqlParameter("@store", req.Store));
                        }

                        //Posting Tax Ledger transaction
                        if (Convert.ToDecimal(j.Tax) != Convert.ToDecimal(0))
                        {
                            await db.Database.ExecuteSqlRawAsync(
                            @"INSERT INTO tblledgertrn (GDC,  Acc,  Per,  Date, Type, Reference, Amount,  Store,  Tax, Description, LinkAcc, TaxReportType, POSReference)
                                                    VALUES ('G', @acc, @per, @date,  100,      @ref,   @amt, @store, @tax, @des, @linkacc, @vattype, @posref)",
                            new MySqlParameter("@acc", j.tax_control),
                            new MySqlParameter("@per", month),
                            new MySqlParameter("@date", j.Date),
                            new MySqlParameter("@ref", j.Reference),
                            new MySqlParameter("@amt", -j.Tax),
                            new MySqlParameter("@tax", j.Tax),
                            new MySqlParameter("@store", req.Store),
                            new MySqlParameter("@des", "CASHBOOK TAX - " + j.Description),
                            new MySqlParameter("@linkacc", req.CashbookAccount),
                            new MySqlParameter("@vattype", j.TaxType.Remove(3)),
                            new MySqlParameter("@posref", j.Reference)
                        );

                            //Update Ledger Accounts (Tax Control)
                            await db.Database.ExecuteSqlRawAsync(
                                @"UPDATE tblledger SET " + req.gl_column_name + month + "=" + req.gl_column_name + month + "+'" + -j.Tax + "' WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@num", j.tax_control.Remove(4) + "000"),
                                new MySqlParameter("@store", "000")
                            );

                            if (j.tax_control.Substring(j.tax_control.Length - 3) != "000")
                            {
                                await db.Database.ExecuteSqlRawAsync(
                                @"UPDATE tblledger SET " + req.gl_column_name + month + "=" + req.gl_column_name + month + "+'" + -j.Tax + "' WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@num", j.tax_control.Remove(4) + "000"),
                                new MySqlParameter("@store", req.Store));

                                await db.Database.ExecuteSqlRawAsync(
                               @"UPDATE tblledger SET " + req.gl_column_name + month + "=" + req.gl_column_name + month + "+'" + -j.Tax + "' WHERE Number=@num AND Store=@store;",
                               new MySqlParameter("@num", j.tax_control),
                               new MySqlParameter("@store", req.Store));
                            }
                            else
                            {
                                await db.Database.ExecuteSqlRawAsync(
                              @"UPDATE tblledger SET " + req.gl_column_name + month + "=" + req.gl_column_name + month + "+'" + -j.Tax + "' WHERE Number=@num AND Store=@store;",
                              new MySqlParameter("@num", j.tax_control),
                              new MySqlParameter("@store", req.Store));
                            }

                            await db.Database.ExecuteSqlRawAsync(
                            @"INSERT INTO tbltaxtrans ( tax_date, sale_date,  sale_time, tax_type, trans_type, account, reference, description, exclusive_amnt, inclusive_amnt, tax_amnt, store)
                                                   VALUES (CURDATE(), @sale_date, CURTIME(), @tax_type, @trans_type, @account, @reference, @description, @exclusive_amnt, @inclusive_amnt, @tax_amnt, @store)",
                            new MySqlParameter("@sale_date", j.Date),
                            new MySqlParameter("@tax_type", j.TaxType.Remove(3)),
                            new MySqlParameter("@trans_type", "4"),
                            new MySqlParameter("@account", j.Account),
                            new MySqlParameter("@reference", j.Reference),
                            new MySqlParameter("@description", j.Description),
                            new MySqlParameter("@exclusive_amnt", (j.Credit - j.Tax)),
                            new MySqlParameter("@inclusive_amnt", j.Credit),
                            new MySqlParameter("@tax_amnt", j.Tax),
                            new MySqlParameter("@store", req.Store)
                        );
                        }
                    }
                    else if (j.GCS == "S")
                    {
                        if (Convert.ToDecimal(j.Discount) != Convert.ToDecimal(0))
                        {
                            await db.Database.ExecuteSqlRawAsync(
                             @"INSERT INTO tblledgertrn (GDC, Acc, Per, Date, Type, Reference, Amount, Store, Tax, Description)
                                                     VALUES ('G', @Acc, @Per, @Date, @Type, @Reference, @Amount, @Store, @Tax, @Description)",
                              new MySqlParameter("@Acc", j.supplier_control),
                              new MySqlParameter("@Per", month),
                              new MySqlParameter("@Date", j.Date),
                              new MySqlParameter("@Type", "1"),
                              new MySqlParameter("@Reference", j.Reference),
                              new MySqlParameter("@Amount", j.Discount),
                              new MySqlParameter("@Store", j.Store),
                              new MySqlParameter("@Tax", 0),
                              new MySqlParameter("@Description", "Generated Discount - ZContras")
                         );

                            //Update Ledger Accounts (Supplier Cashbook Discount Control)
                            await db.Database.ExecuteSqlRawAsync(
                                @"UPDATE tblledger SET " + req.gl_column_name + month + "=" + req.gl_column_name + month + "+'" + j.Discount + "' WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@num", j.sup_cashbook.Remove(4) + "000"),
                                new MySqlParameter("@store", "000")
                            );

                            if (j.sup_cashbook.Substring(j.sup_cashbook.Length - 3) != "000")
                            {
                                await db.Database.ExecuteSqlRawAsync(
                                @"UPDATE tblledger SET " + req.gl_column_name + month + "=" + req.gl_column_name + month + "+'" + j.Discount + "' WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@num", j.sup_cashbook.Remove(4) + "000"),
                                new MySqlParameter("@store", req.Store));

                                await db.Database.ExecuteSqlRawAsync(
                               @"UPDATE tblledger SET " + req.gl_column_name + month + "=" + req.gl_column_name + month + "+'" + j.Discount + "' WHERE Number=@num AND Store=@store;",
                               new MySqlParameter("@num", j.sup_cashbook),
                               new MySqlParameter("@store", req.Store));
                            }
                            else
                            {
                                await db.Database.ExecuteSqlRawAsync(
                              @"UPDATE tblledger SET " + req.gl_column_name + month + "=" + req.gl_column_name + month + "+'" + j.Discount + "' WHERE Number=@num AND Store=@store;",
                              new MySqlParameter("@num", j.sup_cashbook),
                              new MySqlParameter("@store", req.Store));
                            }

                            await db.Database.ExecuteSqlRawAsync(
                                @"INSERT INTO tblledgertrn (GDC, Acc, Per, Date,  Type, Reference, Amount, Store, Tax, Description, LinkAcc, TaxReportType)
                                                    VALUES ('S', @Acc, @Per, @Date, @Type, @Reference, @Amount, @Store, @Tax, @Description, @LinkAcc, @TaxReportType)",
                                 new MySqlParameter("@Acc", j.Account),
                                 new MySqlParameter("@Per", month),
                                 new MySqlParameter("@Date", j.Date),
                                 new MySqlParameter("@Type", "300"),
                                 new MySqlParameter("@Reference", j.Reference),
                                 new MySqlParameter("@Amount", -j.Discount),
                                 new MySqlParameter("@Store", j.Store),
                                 new MySqlParameter("@Tax", -j.Discount),
                                 new MySqlParameter("@Description", j.Description),
                                 new MySqlParameter("@LinkAcc", j.CashbookAccount),
                                 new MySqlParameter("@TaxReportType", j.TaxType.Remove(3))
                            );

                            await db.Database.ExecuteSqlRawAsync(
                              @"UPDATE tblsuppliers SET  Status=0, " + req.sup_column_name + month + "=" + req.sup_column_name + month + "+'" + -j.Discount + "' WHERE Code=@num AND Store=@store;",
                              new MySqlParameter("@num", j.Account),
                              new MySqlParameter("@store", req.Store));
                        }

                        await db.Database.ExecuteSqlRawAsync(
                               @"INSERT INTO tblledgertrn (GDC, Acc, Per, Date, Type, Reference, Amount, Store, Tax, Description, LinkAcc, TaxReportType)
                                                   VALUES ('s', @Acc, @Per, @Date, @Type, @Reference, @Amount, @Store, @Tax, @Description, @LinkAcc, @TaxReportType)",
                                new MySqlParameter("@Acc", j.Account),
                                new MySqlParameter("@Per", month),
                                new MySqlParameter("@Date", j.Date),
                                new MySqlParameter("@Type", "300"),
                                new MySqlParameter("@Reference", j.Reference),
                                new MySqlParameter("@Amount", -j.Credit),
                                new MySqlParameter("@Store", j.Store),
                                new MySqlParameter("@Tax", j.Tax),
                                new MySqlParameter("@Description", j.Description),
                                new MySqlParameter("@LinkAcc", j.CashbookAccount),
                                new MySqlParameter("@TaxReportType", j.TaxType.Remove(3))
                           );

                        await db.Database.ExecuteSqlRawAsync(
                          @"UPDATE tblsuppliers SET  Status=0, " + req.sup_column_name + month + "=" + req.sup_column_name + month + "+'" + -j.Credit + "' WHERE Code=@num AND Store=@store;",
                          new MySqlParameter("@num", j.Account),
                          new MySqlParameter("@store", req.Store));

                        //Update Ledger Accounts (Supplier Control)
                        await db.Database.ExecuteSqlRawAsync(
                            @"UPDATE tblledger SET " + req.gl_column_name + month + "=" + req.gl_column_name + month + "+'" + -j.Credit + "' WHERE Number=@num AND Store=@store;",
                            new MySqlParameter("@num", j.supplier_control.Remove(4) + "000"),
                            new MySqlParameter("@store", "000")
                        );

                        if (j.supplier_control.Substring(j.supplier_control.Length - 3) != "000")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                            @"UPDATE tblledger SET " + req.gl_column_name + month + "=" + req.gl_column_name + month + "+'" + -j.Credit + "' WHERE Number=@num AND Store=@store;",
                            new MySqlParameter("@num", j.supplier_control.Remove(4) + "000"),
                            new MySqlParameter("@store", req.Store));

                            await db.Database.ExecuteSqlRawAsync(
                           @"UPDATE tblledger SET " + req.gl_column_name + month + "=" + req.gl_column_name + month + "+'" + -j.Credit + "' WHERE Number=@num AND Store=@store;",
                           new MySqlParameter("@num", j.supplier_control),
                           new MySqlParameter("@store", req.Store));
                        }
                        else
                        {
                            await db.Database.ExecuteSqlRawAsync(
                          @"UPDATE tblledger SET " + req.gl_column_name + month + "=" + req.gl_column_name + month + "+'" + -j.Credit + "' WHERE Number=@num AND Store=@store;",
                          new MySqlParameter("@num", j.supplier_control),
                          new MySqlParameter("@store", req.Store));
                        }
                    }
                    else if (j.GCS == "C")
                    {


                        //DISCOUNT START
                        if (Convert.ToDecimal(j.Discount) != Convert.ToDecimal(0))
                        {
                            await db.Database.ExecuteSqlRawAsync(
                               @"INSERT INTO tblledgertrn (GDC, Acc, Per, Date, Type, Reference, Amount, Store, Tax, Description)
                                                   VALUES ('G', @Acc, @Per, @Date, @Type, @Reference, @Amount, @Store, @Tax, @Description)",
                                new MySqlParameter("@Acc", j.cus_cashbook),
                                new MySqlParameter("@Per", month),
                                new MySqlParameter("@Date", j.Date),
                                new MySqlParameter("@Type", "1"),
                                new MySqlParameter("@Reference", "ZContras"),
                                new MySqlParameter("@Amount", j.Discount),
                                new MySqlParameter("@Store", j.Store),
                                new MySqlParameter("@Tax", 0),
                                new MySqlParameter("@Description", "Generated Discount - ZContras")
                           );

                            //Update Ledger Accounts (Supplier Control)
                            await db.Database.ExecuteSqlRawAsync(
                                @"UPDATE tblledger SET Status=0, " + req.gl_column_name + month + "=" + req.gl_column_name + month + "+'" + j.Discount + "' WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@num", j.cus_cashbook.Remove(4) + "000"),
                                new MySqlParameter("@store", "000")
                            );

                            if (j.cus_cashbook.Substring(j.cus_cashbook.Length - 3) != "000")
                            {
                                await db.Database.ExecuteSqlRawAsync(
                                @"UPDATE tblledger SET Status=0, " + req.gl_column_name + month + "=" + req.gl_column_name + month + "+'" + j.Discount + "' WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@num", j.cus_cashbook.Remove(4) + "000"),
                                new MySqlParameter("@store", req.Store));

                                await db.Database.ExecuteSqlRawAsync(
                               @"UPDATE tblledger SET Status=0, " + req.gl_column_name + month + "=" + req.gl_column_name + month + "+'" + j.Discount + "' WHERE Number=@num AND Store=@store;",
                               new MySqlParameter("@num", j.cus_cashbook),
                               new MySqlParameter("@store", req.Store));
                            }
                            else
                            {
                                await db.Database.ExecuteSqlRawAsync(
                              @"UPDATE tblledger SET Status=0, " + req.gl_column_name + month + "=" + req.gl_column_name + month + "+'" + j.Discount + "' WHERE Number=@num AND Store=@store;",
                              new MySqlParameter("@num", j.cus_cashbook),
                              new MySqlParameter("@store", req.Store));
                            }

                            await db.Database.ExecuteSqlRawAsync(
                               @"INSERT INTO tblledgertrn (GDC, Acc, Per, Date, Type, Reference, Amount, Store, Tax, Description, LinkAcc, TaxReportType)
                                                   VALUES ('C', @Acc, @Per, @Date, @Type, @Reference, @Amount, @Store, @Tax, @Description, @LinkAcc, @TaxReportType)",
                                new MySqlParameter("@Acc", j.Account),
                                new MySqlParameter("@Per", month),
                                new MySqlParameter("@Date", j.Date),
                                new MySqlParameter("@Type", "300"),
                                new MySqlParameter("@Reference", j.Reference),
                                new MySqlParameter("@Amount", -j.Discount),
                                new MySqlParameter("@Store", j.Store),
                                new MySqlParameter("@Tax", -j.Tax),
                                new MySqlParameter("@Description", j.Description),
                                new MySqlParameter("@LinkAcc", j.CashbookAccount),
                                new MySqlParameter("@TaxReportType", j.TaxType.Remove(3))
                           );

                            await db.Database.ExecuteSqlRawAsync(
                              @"UPDATE tblcustomers SET Status=0, " + req.cus_column_name + month + "=" + req.cus_column_name + month + "+'" + -j.Discount + "' WHERE Code=@num AND Store=@store;",
                              new MySqlParameter("@num", j.Account),
                              new MySqlParameter("@store", req.Store));
                        }
                        //DISCOUNT END
                        await db.Database.ExecuteSqlRawAsync(
                              @"INSERT INTO tblledgertrn (GDC, Acc, Per, Date, Type, Reference, Amount, Store, Tax, Description, LinkAcc, TaxReportType)
                                                  VALUES ('C', @Acc, @Per, @Date, @Type, @Reference, @Amount, @Store, @Tax, @Description, @LinkAcc, @TaxReportType)",
                               new MySqlParameter("@Acc", j.Account),
                               new MySqlParameter("@Per", month),
                               new MySqlParameter("@Date", j.Date),
                               new MySqlParameter("@Type", "300"),
                               new MySqlParameter("@Reference", j.Reference),
                               new MySqlParameter("@Amount", -j.Credit),
                               new MySqlParameter("@Store", j.Store),
                               new MySqlParameter("@Tax", -j.Tax),
                               new MySqlParameter("@Description", j.Description),
                               new MySqlParameter("@LinkAcc", j.CashbookAccount),
                               new MySqlParameter("@TaxReportType", j.TaxType.Remove(3))
                          );
                        await db.Database.ExecuteSqlRawAsync(
                              @"UPDATE tblcustomers SET Status=0, " + req.cus_column_name + month + "=" + req.cus_column_name + month + "+'" + -j.Credit + "' WHERE Code=@num AND Store=@store;",
                              new MySqlParameter("@num", j.Account),
                              new MySqlParameter("@store", req.Store));


                        //Update Ledger Accounts (Supplier Control)
                        await db.Database.ExecuteSqlRawAsync(
                            @"UPDATE tblledger SET Status=0, " + req.gl_column_name + month + "=" + req.gl_column_name + month + "+'" + -j.Credit + "' WHERE Number=@num AND Store=@store;",
                            new MySqlParameter("@num", j.customer_control.Remove(4) + "000"),
                            new MySqlParameter("@store", "000")
                        );

                        if (j.customer_control.Substring(j.customer_control.Length - 3) != "000")
                        {
                            await db.Database.ExecuteSqlRawAsync(
                            @"UPDATE tblledger SET Status=0, " + req.gl_column_name + month + "=" + req.gl_column_name + month + "+'" + -j.Credit + "' WHERE Number=@num AND Store=@store;",
                            new MySqlParameter("@num", j.customer_control.Remove(4) + "000"),
                            new MySqlParameter("@store", req.Store));

                            await db.Database.ExecuteSqlRawAsync(
                           @"UPDATE tblledger SET Status=0, " + req.gl_column_name + month + "=" + req.gl_column_name + month + "+'" + -j.Credit + "' WHERE Number=@num AND Store=@store;",
                           new MySqlParameter("@num", j.customer_control),
                           new MySqlParameter("@store", req.Store));
                        }
                        else
                        {
                            await db.Database.ExecuteSqlRawAsync(
                          @"UPDATE tblledger SET Status=0, " + req.gl_column_name + month + "=" + req.gl_column_name + month + "+'" + -j.Credit + "' WHERE Number=@num AND Store=@store;",
                          new MySqlParameter("@num", j.customer_control),
                          new MySqlParameter("@store", req.Store));
                        }
                    }

                    //Mark journal posted
                    await db.Database.ExecuteSqlRawAsync(
                        @"UPDATE tbljournals SET Status = 1 WHERE ID = @id",
                        new MySqlParameter("@id", j.ID)
                    );
                }
                await tx.CommitAsync();

                _logger.LogInformation(
                    "Receipt batch posted | Lines={Count}",
                    journals.Count);

                return journals.Count;
            }
            catch (Exception ex)
            {
                await tx.RollbackAsync();

                _logger.LogError(ex, "Cashbook posting failed");

                throw;
            }
        }

        /// <summary>
        /// Builds the parameters for an optional "post only these journal ids"
        /// restriction. Returns an empty list and an empty filter when no
        /// restriction is asked for, so the callers keep posting the whole open
        /// batch exactly as before.
        ///
        /// The ids are bound as real parameters and the placeholder list is
        /// generated, never interpolated from caller data: pasting
        /// string.Join into the query text would either fail to interpolate or
        /// turn user input into SQL.
        /// </summary>
        private static List<object> BuildIdParameters(
            IReadOnlyList<int>? onlyJournalIds,
            out string idFilter)
        {
            if (onlyJournalIds == null || onlyJournalIds.Count == 0)
            {
                idFilter = string.Empty;
                return new List<object>();
            }

            var parameters = new List<object>(onlyJournalIds.Count);
            var placeholders = new List<string>(onlyJournalIds.Count);

            for (int i = 0; i < onlyJournalIds.Count; i++)
            {
                string name = $"@jid{i}";

                parameters.Add(new MySqlParameter(name, onlyJournalIds[i]));
                placeholders.Add(name);
            }

            idFilter = " AND j.ID IN (" + string.Join(",", placeholders) + ")";

            return parameters;
        }
    }

    /// <summary>
    /// Raised when a post is asked for a cashbook batch with nothing open on it.
    /// </summary>
    public class CashbookBatchEmptyException : Exception
    {
        public CashbookBatchEmptyException(string message) : base(message) { }
    }
}
