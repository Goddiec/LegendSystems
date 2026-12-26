using System.Text.RegularExpressions;
using MySqlConnector;

namespace LegendSystems.API.Database;

internal sealed class CompanyDefaultDataException(string message) : InvalidOperationException(message);

internal static class CompanyDefaultDataSeeder
{
    internal const string Store = "001";
    // Reviewed opening chart shared by the consolidation ledger and the default trading store.
    private static readonly (string Number, string Description, string Category)[] Accounts =
    [
        ("1000000", "SALES", "I10"),
        ("2000000", "COST OF SALES / PURCAHSES", "I15"),
        ("2100000", "INVENTORY ADJUSTMENT", "I15"),
        ("2150000", "INVENTORY COUNT VARIANCES", "I15"),
        ("2200000", "PURCHASE ORDER VARIANCES - PPV", "I15"),
        ("2300000", "FREIGHT ON GOODS PURCHASED", "I15"),
        ("2350000", "PACKAGING COSTS", "I15"),
        ("2400000", "COMMISSIONS", "I15"),
        ("2500000", "REBATES - SUPPLIERS", "I15"),
        ("2600000", "CASUALS - CONTAINERS", "I15"),
        ("2650000", "HANDLING FEE", "I20"),
        ("2700000", "SETTLEMENT DISCOUNT - CREDITORS", "I20"),
        ("2750000", "INTEREST RECEIVED", "I20"),
        ("2800000", "PFT/LOSS ON SALE OF NON CURRENT ASSETS", "I20"),
        ("2850000", "BAD DEBTS RECOVERED", "I20"),
        ("2900000", "SUNDRY INCOME", "I20"),
        ("2950000", "RENTAL INCOME", "I20"),
        ("2955000", "DELIVERY OF MATERIAL TO END CLIENT", "I15"),
        ("3000000", "SALARIES & WAGES", "I25"),
        ("3005000", "BENEFITS", "I25"),
        ("3010000", "PROVISIONS", "I25"),
        ("3015000", "RENTAL / HIRING", "I25"),
        ("3020000", "TRAVELLING", "I25"),
        ("3025000", "DEPRECIATION", "I25"),
        ("3030000", "IT EXPENSES", "I25"),
        ("3035000", "TRAINING", "I25"),
        ("3040000", "GOVERMENT FEES", "I25"),
        ("3045000", "CONSULATING FEES", "I25"),
        ("3050000", "STATIONERY", "I25"),
        ("3055000", "FUEL & OIL", "I25"),
        ("3060000", "REPAIR & MAINTENACES", "I25"),
        ("3065000", "BANK FEES", "I25"),
        ("3070000", "WATER & ELECTRCITY", "I25"),
        ("3075000", "ADVERTISING & PROMOTIONS", "I25"),
        ("3080000", "CLEANING", "I25"),
        ("3085000", "ENTERTAINMENT", "I25"),
        ("3090000", "SECURITY", "I25"),
        ("3095000", "NON CAPITAL GOODS", "I25"),
        ("3100000", "INSURANCES", "I25"),
        ("3105000", "SUNDRY", "I25"),
        ("3150000", "BAD DEBTS", "I25"),
        ("3550000", "SETTLEMENT DISCOUNT - DEBTORS", "I15"),
        ("4800000", "NORMAL TAXATION", "I30"),
        ("4820000", "DEFERRED TAXATION", "I30"),
        ("4850000", "DIVIDEND DECLARED / PAID", "I35"),
        ("5100000", "SHARE CAPITAL / MEMBER CONTRIBUTION", "B10"),
        ("5200000", "RETAINED INCOME / (ACCUMULATED LOSS)", "B15"),
        ("5500000", "LONG TERM BORROWINGS", "B25"),
        ("5505000", "LOAN", "B25"),
        ("5600000", "INSTALMENT SALES - CREDITORS", "B30"),
        ("5700000", "DEFFERED TAXATION PROVISION", "B30"),
        ("6100000", "LAND & BUILDINGS - NET VALUE", "B35"),
        ("6150000", "PLANT & MACHINERY - NET VALUE", "B35"),
        ("6200000", "MOTOR VEHICLES - NET VALUE", "B35"),
        ("6250000", "COMPUTER EQUIPMENT - NET VALUE", "B35"),
        ("6300000", "OFFICE EQUIPMENT - NET VALUE", "B35"),
        ("6350000", "FURNITURE & FITTINGS - NET VALUE", "B35"),
        ("6600000", "OTHER FIXED ASSESTS - NET VALUE", "B35"),
        ("7000000", "GOODWILL/INTANGIBLE ASSETS", "B45"),
        ("7100000", "INVESTMENTS", "B40"),
        ("7200000", "SHARES IN SUBSIDIARY COMPANIES", "B40"),
        ("7400000", "LOANS TO/ (FROM) SUBSIDIARY COS", "B40"),
        ("7700000", "INVENTORY CONTROL ACCOUNT", "B50"),
        ("7800000", "INVENTORTY ADJUSTMENTS", "B50"),
        ("8000000", "CUSTOMER CONTROL ACCOUNT", "B55"),
        ("8050000", "LESS: PROVISION FOR DOUBTFUL DEBTS", "B55"),
        ("8100000", "DEBTORS - ADJUSTMENTS", "B55"),
        ("8200000", "SUNDRY CUSTOMERS", "B65"),
        ("8400000", "BANK OF ACCOUNT", "B60"),
        ("8490000", "PETTY CASH - SALES", "B60"),
        ("8495000", "PETTY CASH - HAND OVER", "B60"),
        ("8500000", "LOYALTY FUND", "B65"),
        ("9000000", "SUPPLIER CONTROL ACCOUNT", "B70"),
        ("9100000", "GRN ACCRUAL ACCOUNT", "B70"),
        ("9200000", "SUNDRY SUPPLIERS", "B80"),
        ("9250000", "SALARY & WAGES CONTROL ACCOUNT", "B80"),
        ("9265000", "DEPOSIT RENTAL PREMISES", "B65"),
        ("9300000", "TAXATION PAYABLE", "B75"),
        ("9350000", "DIVIDENDS PAYABLE", "B80"),
        ("9400000", "PROVISION FOR FUTURE EXPENSES", "B80"),
        ("9500000", "VAT/TAX CONTROL ACCOUNT", "B80"),
        ("9510000", "VAT/TAX PROVISION ACCOUNT", "B80"),
        ("9990000", "OPENING BALANCE/ SUSPENSE ACCOUNT", "B80"),
        ("9601000", "CASHUP VARIANCE", "I25"),
        ("9700000", "STOCKTAKE VARIANCE", "I25"),
        ("9750000", "DISCOUNT ALLOWED FOR CASH", "I25"),
        ("9800000", "PETTY CASH ACCOUNT", "B80"),
    ];
    private static readonly (string Code, string Description)[] LedgerCategories =
    [
        ("I40", "Variable Cost"),
        ("I35", "Tax"),
        ("I30", "Tax"),
        ("I25", "Expenses"),
        ("I20", "Other Income"),
        ("I15", "Cost of Sales"),
        ("I10", "Sales"),
        ("I05", "Unallocated Income Statement"),
        ("B80", "Other Current Liabilities"),
        ("B75", "Taxation"),
        ("B70", "Accounts Payable"),
        ("B65", "Other Current Assets"),
        ("B60", "Bank"),
        ("B55", "Accounts Receivable"),
        ("B50", "Inventory"),
        ("B45", "Other Fixed Assets"),
        ("B40", "Investments"),
        ("B35", "Fixed Assets"),
        ("B30", "Other Long Term Liabilities"),
        ("B25", "Long Term Borrowings"),
        ("B20", "Shareholders Loan"),
        ("B15", "Retained Income"),
        ("B10", "Share Capital"),
        ("B05", "Unallocated Balance Sheet"),
    ];

    private sealed record Seed(string Table, string[] Columns, object[] Values, int KeyLength);

    private static IEnumerable<Seed> Defaults(string country, string currency)
    {
        var taxCode = string.Equals(country, "ZA", StringComparison.OrdinalIgnoreCase) ? "001" : "002";
        yield return new("tblmultistore", ["code", "description", "country", "BaseCurrency", "CurrencySymbol", "systemCulture"],
            [Store, "Default Store", country, currency, currency == "ZAR" ? "R" : currency, country == "ZA" ? "en-ZA" : ""], 1);
        // Store API keys are enrolled separately.
        yield return new("tblstores", ["store_code", "store_name", "is_active"], [Store, "Default Store", 1], 1);
        yield return new("tblcustomercategories", ["cust_cat_code", "cust_cat_description"], [Store, "NONE"], 1);
        yield return new("tblsuppliercategories", ["sup_cat_code", "sup_cat_description"], [Store, "NONE"], 1);
        yield return new("tblinventorycategory", ["code", "description"], [Store, "MAIN"], 1);
        if (taxCode == "001")
            yield return new("tbltaxtypes", ["tax_code", "tax_description", "tax_value"], ["001", "Standard VAT (15%)", 15m], 1);
        yield return new("tbltaxtypes", ["tax_code", "tax_description", "tax_value"], ["002", "Zero-rated tax (0%)", 0m], 1);
        for (var price = 1; price <= 10; price++)
            yield return new("tblpricelist", ["code", "description"],
                [price.ToString("D3", System.Globalization.CultureInfo.InvariantCulture), price == 1 ? "Retail Price" : $"Price List {price}"], 1);
        yield return new("tblparameters2", ["ID"], [1], 0);
        yield return new("tbltillsettings", ["till_id", "price_used", "GloCellURL"], [1, 1, ""], 1);
        foreach (var (code, description) in LedgerCategories)
            yield return new("tblentrytype", ["Code", "Description"], [code, description], 1);
        foreach (var scope in new[] { "000", Store })
            foreach (var (number, description, category) in Accounts)
                yield return new("tblledger", ["Number", "Store", "Description", "Category"], [number, scope, description, category], 2);
        foreach (var (code, description) in new[] { ("001", "INVENTORY"), ("002", "SERVICE") })
            yield return new("tblgroups", ["code", "store", "description", "sales", "adjustments", "cos", "inventory",
                "countvar", "purvar", "cash", "voucher", "credit_card", "debit_ard", "cheque", "cashup_variance",
                "stock_variance", "cash_drop", "discount_account", "snap_scan_account", "zapper_account", "fnbqr_account",
                "uber_eats_account", "delivery_pay_account", "grn_control"],
                [code, Store, description, "1000000", "2100000", "2000000", "7700000", "2150000", "2200000", "9800000",
                 "9800000", "9800000", "9800000", "9800000", "9601000", "9700000", "CASH", "9750000", "9800000",
                 "9800000", "9800000", "9800000", "9800000", "9100000"], 2);
        yield return new("tblcustomers", ["Code", "Store", "Description", "Category", "TaxCode", "PriceRegime", "CashAccount"],
            ["CASH", Store, "CASH CUSTOMER", Store, taxCode, Store, 1], 2);
    }

    internal static async Task<IReadOnlyDictionary<string, int>> SeedAsync(MySqlConnection db, MySqlTransaction tx,
        string schema, string country, string currency, string? administrator, bool apply, CancellationToken ct)
    {
        if (!Regex.IsMatch(schema, @"\A[A-Za-z0-9_]{1,64}\z"))
            throw new CompanyDefaultDataException("Invalid company schema.");
        var prefix = $"`{schema}`.";
        var seeds = Defaults(country, currency).ToList();
        if (!string.IsNullOrWhiteSpace(administrator))
            seeds.Add(new("tbluserstores", ["username", "store"], [administrator, Store], 2));
        var missing = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var seed in seeds)
        {
            var table = $"{prefix}`{seed.Table}`";
            var key = seed.KeyLength == 0 ? "1=1" : string.Join(" AND ",
                seed.Columns.Take(seed.KeyLength).Select((column, i) => $"`{column}`=@p{i}"));
            await using var check = Command(db, tx, $"SELECT COUNT(*) FROM {table} WHERE {key}", seed, seed.KeyLength);
            var count = Convert.ToInt64(await check.ExecuteScalarAsync(ct));
            if (count > 1)
                throw new CompanyDefaultDataException($"Duplicate default key in {seed.Table}. Review existing records.");
            if (count == 1) continue;
            missing[seed.Table] = missing.GetValueOrDefault(seed.Table) + 1;
            if (!apply) continue;
            var columns = string.Join(",", seed.Columns.Select(column => $"`{column}`"));
            var parameters = string.Join(",", seed.Columns.Select((_, i) => $"@p{i}"));
            await using var insert = Command(db, tx,
                $"INSERT INTO {table} ({columns}) SELECT {parameters} WHERE NOT EXISTS (SELECT 1 FROM {table} WHERE {key})",
                seed, seed.Values.Length);
            if (await insert.ExecuteNonQueryAsync(ct) != 1)
                throw new CompanyDefaultDataException($"The default in {seed.Table} changed concurrently. Retry after reviewing it.");
        }
        if (apply)
        {
            var accountNumbers = string.Join(",", Accounts.Select(account => $"'{account.Number}'"));
            await using var verify = new MySqlCommand($"""
                SELECT EXISTS(SELECT 1 FROM {prefix}tblstores WHERE store_code='001' AND is_active=1)
                   AND EXISTS(SELECT 1 FROM {prefix}tblcustomers c
                       JOIN {prefix}tblcustomercategories cc ON cc.cust_cat_code=c.Category
                       JOIN {prefix}tbltaxtypes t ON t.tax_code=c.TaxCode
                       JOIN {prefix}tblpricelist p ON p.code=c.PriceRegime
                       WHERE c.Code='CASH' AND c.Store='001' AND c.CashAccount=1 AND COALESCE(c.Blocked,0)=0)
                   AND NOT EXISTS(SELECT 1 FROM {prefix}tblledger l
                       WHERE l.Store IN ('000','001') AND l.Number IN ({accountNumbers}) AND NOT EXISTS(
                           SELECT 1 FROM {prefix}tblentrytype e WHERE e.Code=l.Category))
                """, db, tx);
            if (Convert.ToInt32(await verify.ExecuteScalarAsync(ct)) != 1)
                throw new CompanyDefaultDataException("Existing default records have conflicting store, cash customer or ledger configuration. Review them before retrying.");
        }
        return missing;
    }

    internal static async Task AssignAdministratorStoreAsync(MySqlConnection db, MySqlTransaction tx,
        string schema, string username, CancellationToken ct)
    {
        if (!Regex.IsMatch(schema, @"\A[A-Za-z0-9_]{1,64}\z"))
            throw new CompanyDefaultDataException("Invalid company schema.");
        await using var command = new MySqlCommand($"""
            INSERT INTO `{schema}`.tbluserstores(username,store)
            SELECT @user,'001' FROM `{schema}`.tblmultistore
            WHERE code='001' AND NOT EXISTS (
                SELECT 1 FROM `{schema}`.tbluserstores WHERE username=@user AND store='001')
            """, db, tx);
        command.Parameters.AddWithValue("@user", username);
        await command.ExecuteNonQueryAsync(ct);
        command.CommandText = $"SELECT COUNT(*) FROM `{schema}`.tbluserstores WHERE username=@user AND store='001'";
        if (Convert.ToInt32(await command.ExecuteScalarAsync(ct)) != 1)
            throw new CompanyDefaultDataException("The initial administrator's default store assignment could not be verified.");
    }

    private static MySqlCommand Command(MySqlConnection db, MySqlTransaction tx, string sql, Seed seed, int parameterCount)
    {
        var command = new MySqlCommand(sql, db, tx);
        for (var i = 0; i < parameterCount; i++) command.Parameters.AddWithValue($"@p{i}", seed.Values[i]);
        return command;
    }
}
