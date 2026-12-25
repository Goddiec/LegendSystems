using LegendSystems.API.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;
using System.Data;
using System.Globalization;
using System.Text;

namespace LegendSystems.API.Controllers
{
    [ApiController]
    [Route("api/data-transfer")]
    [Authorize]
    public class DataTransferController : ControllerBase
    {
        private readonly ILogger<DataTransferController> _logger;

        public DataTransferController(ILogger<DataTransferController> logger)
        {
            _logger = logger;
        }

        private CompanyScope? Scope => CompanyAssignedStores.Resolve(HttpContext);
        private bool CanTransfer => Scope is { ErpAdministrator: true } scope &&
            scope.Permissions.TryGetValue("ERPParameters", out var permission) && permission == 1;

        private Task<MySqlConnection> OpenCompanyAsync(CancellationToken ct) =>
            CompanyOperationalConnection.OpenAsync(HttpContext,
                () => throw new InvalidOperationException("A central company session is required."), ct);

        // GET api/data-transfer/stores
        [HttpGet("stores")]
        [CompanyOperation("GET", "ERPParameters")]
        public async Task<IActionResult> GetStores(CancellationToken cancellationToken)
        {
            if (!CanTransfer) return Forbid();
            try
            {
                await using var connection = await OpenCompanyAsync(cancellationToken);
                var sql = $"SELECT code AS Code, COALESCE(NULLIF(TRIM(alias), ''), description) AS Name FROM tblmultistore WHERE 1=1 {CompanyAssignedStores.Filter(Scope, "TRIM(code)")} ORDER BY code";
                await using var command = new MySqlCommand(sql, connection);
                CompanyAssignedStores.Bind(command, Scope);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                var stores = new List<object>();
                while (await reader.ReadAsync(cancellationToken))
                    stores.Add(new { code = Convert.ToString(reader["Code"]), name = Convert.ToString(reader["Name"]) });
                return Ok(new { success = true, data = stores });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return StatusCode(499);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unable to load stores for data transfer");
                return StatusCode(500, new { success = false, message = "Unable to load stores." });
            }
        }

        // GET api/data-transfer/export/inventory?storeFrom=001&storeTo=003

        [HttpGet("export/{type}")]
        [CompanyOperation("GET", "ERPParameters", "storeFrom", "storeTo", "itemFrom", "itemTo", "codeFrom", "codeTo")]
        public async Task<IActionResult> Export(string type, [FromQuery] string? storeFrom = null,
            [FromQuery] string? storeTo = null, [FromQuery] string? itemFrom = null, [FromQuery] string? itemTo = null,
            [FromQuery] string? codeFrom = null, [FromQuery] string? codeTo = null,
            CancellationToken cancellationToken = default)
        {
            if (!CanTransfer) return Forbid();
            try
            {
                var (sql, parameters, fileName) = BuildExport(type, storeFrom, storeTo, itemFrom, itemTo, codeFrom, codeTo);
                if (sql == null) return BadRequest(new { success = false, message = "Unsupported export type." });
                // Only audited store-scoped exports are enabled. Global master data needs a separate review.
                var storeColumn = fileName switch
                {
                    "inventory-items" or "selling-prices" => "TRIM(m.store_code)",
                    "ledger-accounts" => "TRIM(Store)",
                    _ => null
                };
                if (storeColumn == null) return Forbid();
                if ((!string.IsNullOrWhiteSpace(storeFrom) && !Scope!.Stores.Contains(storeFrom.Trim(), StringComparer.Ordinal)) ||
                    (!string.IsNullOrWhiteSpace(storeTo) && !Scope!.Stores.Contains(storeTo.Trim(), StringComparer.Ordinal))) return Forbid();
                var orderIndex = sql.LastIndexOf(" ORDER BY ", StringComparison.OrdinalIgnoreCase);
                sql = sql.Insert(orderIndex, " " + CompanyAssignedStores.Filter(Scope, storeColumn));

                await using var connection = await OpenCompanyAsync(cancellationToken);
                await using var command = new MySqlCommand(sql, connection);
                CompanyAssignedStores.Bind(command, Scope);
                foreach (var p in parameters) command.Parameters.AddWithValue(p.Key, p.Value ?? DBNull.Value);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                var csv = new StringBuilder();
                var headers = Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToArray();
                csv.AppendLine(string.Join(",", headers.Select(CsvEscape)));
                while (await reader.ReadAsync(cancellationToken))
                {
                    var values = new string[reader.FieldCount];
                    for (var i = 0; i < reader.FieldCount; i++) values[i] = reader.IsDBNull(i) ? "" : Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture) ?? "";
                    csv.AppendLine(string.Join(",", values.Select(CsvEscape)));
                }
                return File(new UTF8Encoding(true).GetBytes(csv.ToString()), "text/csv; charset=utf-8", fileName + ".csv");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return StatusCode(499);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Data export failed for {Type}", type);
                return StatusCode(500, new { success = false, message = "Export failed." });
            }
        }

        // POST api/data-transfer/import/customers (multipart/form-data, field name: file)
        [HttpPost("import/{type}")]
        [Consumes("multipart/form-data")]
        [RequestSizeLimit(50_000_000)]
        public IActionResult Import(string type, CancellationToken cancellationToken)
        {
            // Intentionally disabled until multipart authorization and bulk write validation are audited.
            return StatusCode(403, new { success = false, message = "CSV imports are not enabled under central authentication." });
        }

        private static (string? sql, Dictionary<string, object?> parameters, string fileName) BuildExport(
            string type, string? storeFrom, string? storeTo, string? itemFrom, string? itemTo, string? codeFrom, string? codeTo)
        {
            var p = new Dictionary<string, object?>();
            string StoreFilter(string col) { p["@storeFrom"] = storeFrom ?? "000"; p["@storeTo"] = storeTo ?? "ZZZ"; return $" AND {col} BETWEEN @storeFrom AND @storeTo"; }
            string ItemFilter(string col) { p["@itemFrom"] = itemFrom ?? ""; p["@itemTo"] = itemTo ?? "ZZZZZZZZZZ"; return $" AND {col} BETWEEN @itemFrom AND @itemTo"; }
            string CodeFilter(string col) { p["@codeFrom"] = codeFrom ?? ""; p["@codeTo"] = codeTo ?? "ZZZZZZZZZZ"; return $" WHERE {col} BETWEEN @codeFrom AND @codeTo"; }

            switch (type.Trim().ToLowerInvariant().Replace(" ", "-").Replace("_", "-"))
            {
                case "inventory":
                case "inventory-items":
                    return ("SELECT m.item_code AS `Item Code`, i.description_1 AS `Description 1`, i.description_2 AS `Description 2`, i.barcode AS Barcode, m.selling_incl_1 AS `Selling Incl 1`, m.selling_incl_2 AS `Selling Incl 2`, m.selling_incl_3 AS `Selling Incl 3`, m.selling_incl_4 AS `Selling Incl 4`, m.selling_incl_5 AS `Selling Incl 5`, m.selling_incl_6 AS `Selling Incl 6`, m.selling_incl_7 AS `Selling Incl 7`, m.selling_incl_8 AS `Selling Incl 8`, m.special_price_incl AS `Special Price`, i.unit_size AS `Unit Size`, i.physical_item AS `Physical Item`, i.blocked AS Blocked, m.store_code AS `Store Code`, m.group_num AS `Group Number`, i.category_main AS Category, i.category_sub AS `Sub Category`, i.category_last AS `Sub Sub-Category`, i.sales_tax_type AS `Sales Tax`, i.purchase_tax_type AS `Purchase Tax`, i.allow_tax AS `Allow Tax`, i.user_define_1 AS `User Define 1`, i.user_define_2 AS `User Define 2`, i.user_define_3 AS `User Define 3`, i.user_define_4 AS `User Define 4`, i.user_define_5 AS `User Define 5`, i.kitchen_item AS `Kitchen Item`, i.bin_number AS `Bin Number`, i.recipe_item AS `Recipe Item`, i.commodity_code AS `Commodity Code`, i.net_mass AS `Net Mass`, i.row_num AS `Row Number`, i.shelf_num AS `Shelf Number` FROM tblmultistoretrn m JOIN tblinventory i ON m.item_code=i.item_code WHERE m.store_code BETWEEN @storeFrom AND @storeTo ORDER BY m.store_code, m.item_code", AddStoreParams(p, storeFrom, storeTo), "inventory-items");
                case "selling-prices":
                    p["@storeFrom"] = storeFrom ?? "000"; p["@storeTo"] = storeTo ?? "ZZZ";
                    return ("SELECT m.item_code AS `Item Code`, i.description_1 AS `Description 1`, i.barcode AS Barcode, m.selling_incl_1 AS `Selling Incl 1`, m.selling_incl_2 AS `Selling Incl 2`, m.selling_incl_3 AS `Selling Incl 3`, m.selling_incl_4 AS `Selling Incl 4`, m.selling_incl_5 AS `Selling Incl 5`, m.selling_incl_6 AS `Selling Incl 6`, m.selling_incl_7 AS `Selling Incl 7`, m.selling_incl_8 AS `Selling Incl 8`, m.selling_incl_9 AS `Selling Incl 9`, m.selling_incl_10 AS `Selling Incl 10`, m.special_price_incl AS `Special Price`, m.store_code AS `Store Code`, i.sales_tax_type AS `Sales Tax` FROM tblmultistoretrn m JOIN tblinventory i ON m.item_code=i.item_code WHERE m.store_code BETWEEN @storeFrom AND @storeTo ORDER BY m.store_code, m.item_code", p, "selling-prices");
                case "customers":
                    p["@codeFrom"] = codeFrom ?? ""; p["@codeTo"] = codeTo ?? "ZZZZZZZZZZ";
                    return ("SELECT Code AS Number, Description, Category, Address01 AS `Delivery Address 1`, Address02 AS `Delivery Address 2`, Address03 AS `Delivery Address 3`, Address04 AS `Delivery Address 4`, Address05 AS `Delivery Address 5`, Address06 AS `Delivery Address 6`, Address07 AS `Delivery Address 7`, Address08 AS `Delivery Address 8`, PhysicalAddress1 AS `Physical Address 1`, PhysicalAddress2 AS `Physical Address 2`, PhysicalAddress3 AS `Physical Address 3`, PhysicalAddress4 AS `Physical Address 4`, PhysicalAddress5 AS `Physical Address 5`, PhysicalAddress6 AS `Physical Address 6`, PhysicalAddress7 AS `Physical Address 7`, PhysicalAddress8 AS `Physical Address 8`, TaxCode AS `Tax Code`, Blocked, Creditlimit AS `Credit Limit`, PriceRegime AS `Price List`, Cellphone, Tel AS Telephone, Fax AS `Fax number`, Email AS `Email Address`, UserDefined1 AS `User Defined 1`, UserDefined2 AS `User Defined 2`, UserDefined3 AS `User Defined 3`, UserDefined4 AS `User Defined 4`, UserDefined5 AS `User Defined 5`, UserDefined6 AS `User Defined 6`, CashAccount AS `Cash Customer`, SalesRep AS `Sales Rep`, VatNumber AS `VAT Number` FROM tblcustomers WHERE Code BETWEEN @codeFrom AND @codeTo ORDER BY Code", p, "customers");
                case "suppliers":
                    p["@codeFrom"] = codeFrom ?? ""; p["@codeTo"] = codeTo ?? "ZZZZZZZZZZ";
                    return ("SELECT Code AS Number, Description, TaxCode AS `Tax Code`, Category, Address1 AS `Delivery Address 1`, Address2 AS `Delivery Address 2`, Address3 AS `Delivery Address 3`, Address4 AS `Delivery Address 4`, Address5 AS `Delivery Address 5`, Address6 AS `Delivery Address 6`, Address7 AS `Delivery Address 7`, Address8 AS `Delivery Address 8`, Postal1 AS `Physical Address 1`, Postal2 AS `Physical Address 2`, Postal3 AS `Physical Address 3`, Postal4 AS `Physical Address 4`, Postal5 AS `Physical Address 5`, Postal6 AS `Physical Address 6`, Postal7 AS `Physical Address 7`, Postal8 AS `Physical Address 8`, Contact AS `Contact Person`, Email AS `Email Address`, Telephone, Cellphone, Fax AS `Fax Number`, TaxNumber AS `Tax Reference`, UserDefine1 AS `User Define 1`, UserDefine2 AS `User Define 2`, UserDefine3 AS `User Define 3`, UserDefine4 AS `User Define 4`, UserDefine5 AS `User Define 5`, Blocked, CreditLimit AS `Credit Limit` FROM tblsuppliers WHERE Code BETWEEN @codeFrom AND @codeTo ORDER BY Code", p, "suppliers");
                case "customer-categories": case "customer-category": return ("SELECT cust_cat_code AS Number, cust_cat_description AS Description FROM tblcustomercategories WHERE cust_cat_description<>'' ORDER BY cust_cat_code", p, "customer-categories");
                case "supplier-categories": case "supplier-category": return ("SELECT sup_cat_code AS Number, sup_cat_description AS Description FROM tblsuppliercategories WHERE sup_cat_description<>'' ORDER BY sup_cat_code", p, "supplier-categories");
                case "inventory-categories": case "inventory-category": return ("SELECT code AS Number, description AS Description FROM tblinventorycategory WHERE description<>'' ORDER BY code", p, "inventory-categories");
                case "ledger-accounts":
                case "ledgers":
                    p["@storeFrom"] = storeFrom ?? "000"; p["@storeTo"] = storeTo ?? "ZZZ";
                    return ("SELECT Number, Description, Category, Blocked, TaxType, DefaultTax AS `Default Tax`, Store, MainAccountNumber AS `Main Account Number`, BalanceThis01, BalanceThis02, BalanceThis03, BalanceThis04, BalanceThis05, BalanceThis06, BalanceThis07, BalanceThis08, BalanceThis09, BalanceThis10, BalanceThis11, BalanceThis12, BalanceThis13, BalanceLast01, BalanceLast02, BalanceLast03, BalanceLast04, BalanceLast05, BalanceLast06, BalanceLast07, BalanceLast08, BalanceLast09, BalanceLast10, BalanceLast11, BalanceLast12, BalanceLast13 FROM tblledger WHERE Store BETWEEN @storeFrom AND @storeTo ORDER BY Number", p, "ledger-accounts");
                case "otima-selling-prices":
                case "otima-prices":
                    p["@itemFrom"] = itemFrom ?? ""; p["@itemTo"] = itemTo ?? "ZZZZZZZZZZ";
                    return ("SELECT p.item_code AS Number, i.description_1 AS Description, p.price_code AS Code, p.price AS Price FROM tblpricelists p JOIN tblinventory i ON p.item_code=i.item_code WHERE p.item_code BETWEEN @itemFrom AND @itemTo ORDER BY p.item_code, p.price_code", p, "otima-selling-prices");
                default: return (null, p, "export");
            }
        }

        private static Dictionary<string, object?> AddStoreParams(Dictionary<string, object?> p, string? sf, string? st)
        { p["@storeFrom"] = sf ?? "000"; p["@storeTo"] = st ?? "ZZZ"; return p; }

        private static async Task ImportRow(string type, Dictionary<string, string> r, MySqlConnection c, MySqlTransaction t, CancellationToken ct)
        {
            string key = type.Trim().ToLowerInvariant().Replace(" ", "-").Replace("_", "-");
            switch (key)
            {
                case "customer-categories": case "customer-category": await Execute(c, t, ct, "INSERT INTO tblcustomercategories(cust_cat_code,cust_cat_description) VALUES(@code,@description) ON DUPLICATE KEY UPDATE cust_cat_description=VALUES(cust_cat_description)", ("@description", V(r, "Description")), ("@code", Pad(V(r, "Number")))); break;
                case "supplier-categories": case "supplier-category": await Execute(c, t, ct, "INSERT INTO tblsuppliercategories(sup_cat_code,sup_cat_description) VALUES(@code,@description) ON DUPLICATE KEY UPDATE sup_cat_description=VALUES(sup_cat_description)", ("@description", V(r, "Description")), ("@code", Pad(V(r, "Number")))); break;
                case "inventory-categories": case "inventory-category": await Execute(c, t, ct, "INSERT INTO tblinventorycategory(code,description) VALUES(@code,@description) ON DUPLICATE KEY UPDATE description=VALUES(description)", ("@description", V(r, "Description")), ("@code", Pad(V(r, "Number")))); break;
                case "otima-selling-prices":
                case "otima-prices":
                    await Execute(c, t, ct, "INSERT INTO tblpricelists(item_code,price_code,price) VALUES(@item,@code,@price) ON DUPLICATE KEY UPDATE price=VALUES(price)", ("@item", V(r, "Number")), ("@code", Pad(V(r, "Code"))), ("@price", Decimal(V(r, "Price")))); break;
                case "selling-prices":
                    var item = V(r, "Item Code"); var store = Pad(V(r, "Store Code"));
                    var tax = await ScalarDecimal(c, t, ct, "SELECT tax_value FROM tbltaxtypes WHERE tax_code=@tax LIMIT 1", ("@tax", Pad(V(r, "Sales Tax"))));
                    var factor = 1m + tax / 100m;
                    var incl = Enumerable.Range(1, 8).Select(i => Decimal(V(r, $"Selling Incl {i}"))).ToArray();
                    var set = string.Join(",", Enumerable.Range(1, 8).Select(i => $"selling_incl_{i}=@i{i}, selling_excl_{i}=@e{i}"));
                    var sql = $"UPDATE tblmultistoretrn SET {set}, special_price_incl=@sp, special_price_excl=@spe WHERE item_code=@item AND store_code=@store";
                    var pars = new List<(string, object?)> { ("@sp", Decimal(V(r, "Special Price"))), ("@spe", Decimal(V(r, "Special Price")) / factor), ("@item", item), ("@store", store) };
                    for (int i = 1; i <= 8; i++) { pars.Add(($"@i{i}", incl[i - 1])); pars.Add(($"@e{i}", incl[i - 1] / factor)); }
                    var affected = await ExecuteCount(c, t, ct, sql, pars.ToArray());
                    if (affected == 0)
                    {
                        var insertCols = string.Join(",", Enumerable.Range(1, 8).Select(i => $"selling_incl_{i}"));
                        var insertVals = string.Join(",", Enumerable.Range(1, 8).Select(i => $"@i{i}"));
                        var insertSql = $"INSERT INTO tblmultistoretrn(item_code,store_code,{insertCols},special_price_incl,{string.Join(",", Enumerable.Range(1, 8).Select(i => $"selling_excl_{i}"))},special_price_excl) VALUES(@item,@store,{insertVals},@sp,{string.Join(",", Enumerable.Range(1, 8).Select(i => $"@e{i}"))},@spe)";
                        await Execute(c, t, ct, insertSql, pars.ToArray());
                    }
                    break;
                case "customers": await ImportCustomer(r, c, t, ct); break;
                case "suppliers": await ImportSupplier(r, c, t, ct); break;
                case "ledger-accounts": case "ledgers": await ImportLedger(r, c, t, ct); break;
                case "inventory": case "inventory-items": await ImportInventory(r, c, t, ct); break;
                default: throw new InvalidOperationException("Unsupported import type: " + type);
            }
        }

        private static async Task ImportCustomer(Dictionary<string, string> r, MySqlConnection c, MySqlTransaction t, CancellationToken ct)
        {
            var cols = new Dictionary<string, string> { ["Description"] = "Description", ["Category"] = "Category", ["Delivery Address 1"] = "Address01", ["Delivery Address 2"] = "Address02", ["Delivery Address 3"] = "Address03", ["Delivery Address 4"] = "Address04", ["Delivery Address 5"] = "Address05", ["Delivery Address 6"] = "Address06", ["Delivery Address 7"] = "Address07", ["Delivery Address 8"] = "Address08", ["Physical Address 1"] = "PhysicalAddress1", ["Physical Address 2"] = "PhysicalAddress2", ["Physical Address 3"] = "PhysicalAddress3", ["Physical Address 4"] = "PhysicalAddress4", ["Physical Address 5"] = "PhysicalAddress5", ["Physical Address 6"] = "PhysicalAddress6", ["Physical Address 7"] = "PhysicalAddress7", ["Physical Address 8"] = "PhysicalAddress8", ["Tax Code"] = "TaxCode", ["Blocked"] = "Blocked", ["Credit Limit"] = "Creditlimit", ["Price List"] = "PriceRegime", ["Cellphone"] = "Cellphone", ["Telephone"] = "Tel", ["Fax number"] = "Fax", ["Email Address"] = "Email", ["User Defined 1"] = "UserDefined1", ["User Defined 2"] = "UserDefined2", ["User Defined 3"] = "UserDefined3", ["User Defined 4"] = "UserDefined4", ["User Defined 5"] = "UserDefined5", ["User Defined 6"] = "UserDefined6", ["Cash Customer"] = "CashAccount", ["Sales Rep"] = "SalesRep", ["VAT Number"] = "VatNumber" };
            await GenericUpsert("tblcustomers", "Code", V(r, "Number"), cols, r, c, t, ct);
        }
        private static async Task ImportSupplier(Dictionary<string, string> r, MySqlConnection c, MySqlTransaction t, CancellationToken ct)
        {
            var cols = new Dictionary<string, string> { ["Description"] = "Description", ["Tax Code"] = "TaxCode", ["Category"] = "Category", ["Contact Person"] = "Contact", ["Email Address"] = "Email", ["Telephone"] = "Telephone", ["Cellphone"] = "Cellphone", ["Fax Number"] = "Fax", ["Tax Reference"] = "TaxNumber", ["User Define 1"] = "UserDefine1", ["User Define 2"] = "UserDefine2", ["User Define 3"] = "UserDefine3", ["User Define 4"] = "UserDefine4", ["User Define 5"] = "UserDefine5", ["Delivery Address 1"] = "Address1", ["Delivery Address 2"] = "Address2", ["Delivery Address 3"] = "Address3", ["Delivery Address 4"] = "Address4", ["Delivery Address 5"] = "Address5", ["Delivery Address 6"] = "Address6", ["Delivery Address 7"] = "Address7", ["Delivery Address 8"] = "Address8", ["Physical Address 1"] = "Postal1", ["Physical Address 2"] = "Postal2", ["Physical Address 3"] = "Postal3", ["Physical Address 4"] = "Postal4", ["Physical Address 5"] = "Postal5", ["Physical Address 6"] = "Postal6", ["Physical Address 7"] = "Postal7", ["Physical Address 8"] = "Postal8", ["Blocked"] = "Blocked", ["Credit Limit"] = "CreditLimit" };
            await GenericUpsert("tblsuppliers", "Code", V(r, "Number"), cols, r, c, t, ct);
        }
        private static async Task GenericUpsert(string table, string key, string keyValue, Dictionary<string, string> map, Dictionary<string, string> row, MySqlConnection c, MySqlTransaction t, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(keyValue)) throw new InvalidOperationException($"Missing {key} value.");
            var exists = Convert.ToInt32(await Scalar(c, t, ct, $"SELECT COUNT(*) FROM {table} WHERE {key}=@key", ("@key", keyValue))) > 0;
            var fields = map.Where(x => row.ContainsKey(x.Key)).ToList();
            if (exists) { var set = string.Join(",", fields.Select(x => $"{x.Value}=@{x.Value}")); var args = fields.Select(x => ($"@{x.Value}", (object?)Normalise(x.Value, row[x.Key]))).Append(("@key", (object?)keyValue)).ToArray(); await Execute(c, t, ct, $"UPDATE {table} SET {set} WHERE {key}=@key", args); }
            else { var names = new List<string> { key }; var vals = new List<string> { "@key" }; var args = new List<(string, object?)> { ("@key", keyValue) }; foreach (var f in fields) { names.Add(f.Value); vals.Add("@" + f.Value); args.Add(("@" + f.Value, Normalise(f.Value, row[f.Key]))); } await Execute(c, t, ct, $"INSERT INTO {table} ({string.Join(",", names)}) VALUES ({string.Join(",", vals)})", args.ToArray()); }
        }
        private static object? Normalise(string col, string value) { if (value == null) return DBNull.Value; if (new[] { "Category", "TaxCode", "PriceRegime", "TaxType", "DefaultTax", "Store" }.Contains(col) && int.TryParse(value, out var n)) return n.ToString("D3"); return value; }

        private static async Task ImportLedger(Dictionary<string, string> r, MySqlConnection c, MySqlTransaction t, CancellationToken ct)
        {
            var map = new Dictionary<string, string> { { "Description", "Description" }, { "Category", "Category" }, { "Blocked", "Blocked" }, { "TaxType", "TaxType" }, { "Default Tax", "DefaultTax" }, { "Store", "Store" }, { "Main Account Number", "MainAccountNumber" } };
            for (int i = 1; i <= 13; i++) { map[$"BalanceThis{i:00}"] = $"BalanceThis{i:00}"; map[$"BalanceLast{i:00}"] = $"BalanceLast{i:00}"; }
            await GenericUpsert("tblledger", "Number", V(r, "Number"), map, r, c, t, ct);
        }
        private static async Task ImportInventory(Dictionary<string, string> r, MySqlConnection c, MySqlTransaction t, CancellationToken ct)
        {
            var code = V(r, "Item Code"); if (string.IsNullOrWhiteSpace(code)) throw new InvalidOperationException("Missing Item Code.");
            var map = new Dictionary<string, string> { { "Description 1", "description_1" }, { "Description 2", "description_2" }, { "Barcode", "barcode" }, { "Unit Size", "unit_size" }, { "Physical Item", "physical_item" }, { "Blocked", "blocked" }, { "Category", "category_main" }, { "Sub Category", "category_sub" }, { "Sub Sub-Category", "category_last" }, { "Sales Tax", "sales_tax_type" }, { "Purchase Tax", "purchase_tax_type" }, { "Allow Tax", "allow_tax" }, { "User Define 1", "user_define_1" }, { "User Define 2", "user_define_2" }, { "User Define 3", "user_define_3" }, { "User Define 4", "user_define_4" }, { "User Define 5", "user_define_5" }, { "Kitchen Item", "kitchen_item" }, { "Bin Number", "bin_number" }, { "Recipe Item", "recipe_item" }, { "Commodity Code", "commodity_code" }, { "Net Mass", "net_mass" }, { "Row Number", "row_num" }, { "Shelf Number", "shelf_num" } };
            var exists = Convert.ToInt32(await Scalar(c, t, ct, "SELECT COUNT(*) FROM tblinventory WHERE item_code=@code", ("@code", code))) > 0;
            var fields = map.Where(x => r.ContainsKey(x.Key)).ToList();
            if (exists) { var set = string.Join(",", fields.Select(x => $"{x.Value}=@{x.Value}")); var args = fields.Select(x => ("@" + x.Value, (object?)Normalise(x.Value, r[x.Key]))).Append(("@code", (object?)code)).ToArray(); await Execute(c, t, ct, $"UPDATE tblinventory SET {set} WHERE item_code=@code", args); }
            else { var names = new List<string> { "item_code" }; var vals = new List<string> { "@code" }; var args = new List<(string, object?)> { ("@code", code) }; foreach (var f in fields) { names.Add(f.Value); vals.Add("@" + f.Value); args.Add(("@" + f.Value, Normalise(f.Value, r[f.Key]))); } await Execute(c, t, ct, $"INSERT INTO tblinventory ({string.Join(",", names)}) VALUES ({string.Join(",", vals)})", args.ToArray()); }
            var store = Pad(V(r, "Store Code")); var group = Pad(V(r, "Group Number"));
            if (!string.IsNullOrWhiteSpace(store))
            {
                var tax = await ScalarDecimal(c, t, ct, "SELECT tax_value FROM tbltaxtypes WHERE tax_code=@tax LIMIT 1", ("@tax", Pad(V(r, "Sales Tax")))); var factor = 1m + tax / 100m;
                var prices = Enumerable.Range(1, 8).Select(i => Decimal(V(r, $"Selling Incl {i}"))).ToArray();
                var existsStore = Convert.ToInt32(await Scalar(c, t, ct, "SELECT COUNT(*) FROM tblmultistoretrn WHERE item_code=@item AND store_code=@store", ("@item", code), ("@store", store))) > 0;
                var columns = "group_num,selling_incl_1,selling_incl_2,selling_incl_3,selling_incl_4,selling_incl_5,selling_incl_6,selling_incl_7,selling_incl_8,special_price_incl,selling_excl_1,selling_excl_2,selling_excl_3,selling_excl_4,selling_excl_5,selling_excl_6,selling_excl_7,selling_excl_8,special_price_excl";
                var vals = new object?[] { group, prices[0], prices[1], prices[2], prices[3], prices[4], prices[5], prices[6], prices[7], Decimal(V(r, "Special Price")), prices[0] / factor, prices[1] / factor, prices[2] / factor, prices[3] / factor, prices[4] / factor, prices[5] / factor, prices[6] / factor, prices[7] / factor, Decimal(V(r, "Special Price")) / factor };
                var names = columns.Split(','); var pars = names.Select((n, i) => ("@" + n, vals[i])).ToList(); pars.Add(("@item", code)); pars.Add(("@store", store));
                if (existsStore) await Execute(c, t, ct, "UPDATE tblmultistoretrn SET " + string.Join(",", names.Select(n => $"{n}=@{n}")) + " WHERE item_code=@item AND store_code=@store", pars.ToArray());
                else { var allNames = "item_code,store_code," + columns; var allVals = "@item,@store," + string.Join(",", names.Select(n => "@" + n)); await Execute(c, t, ct, $"INSERT INTO tblmultistoretrn ({allNames}) VALUES ({allVals})", pars.ToArray()); }
            }
        }

        private static async Task<int> ExecuteCount(MySqlConnection c, MySqlTransaction t, CancellationToken ct, string sql, params (string name, object? value)[] args) { await using var cmd = new MySqlCommand(sql, c, t); foreach (var a in args) cmd.Parameters.AddWithValue(a.name, a.value ?? DBNull.Value); return await cmd.ExecuteNonQueryAsync(ct); }
        private static async Task Execute(MySqlConnection c, MySqlTransaction t, CancellationToken ct, string sql, params (string name, object? value)[] args) { await using var cmd = new MySqlCommand(sql, c, t); foreach (var a in args) cmd.Parameters.AddWithValue(a.name, a.value ?? DBNull.Value); await cmd.ExecuteNonQueryAsync(ct); }
        private static async Task<object?> Scalar(MySqlConnection c, MySqlTransaction t, CancellationToken ct, string sql, params (string name, object? value)[] args) { await using var cmd = new MySqlCommand(sql, c, t); foreach (var a in args) cmd.Parameters.AddWithValue(a.name, a.value ?? DBNull.Value); return await cmd.ExecuteScalarAsync(ct); }
        private static async Task<decimal> ScalarDecimal(MySqlConnection c, MySqlTransaction t, CancellationToken ct, string sql, params (string name, object? value)[] args) { var v = await Scalar(c, t, ct, sql, args); return v == null || v == DBNull.Value ? 0 : Convert.ToDecimal(v, CultureInfo.InvariantCulture); }
        private static string V(Dictionary<string, string> row, string key) => row.TryGetValue(key, out var v) ? v?.Trim() ?? "" : "";
        private static string Pad(string value) => int.TryParse(value, out var n) ? n.ToString("D3") : value;
        private static decimal Decimal(string value) => string.IsNullOrWhiteSpace(value) ? 0 : decimal.Parse(value, CultureInfo.InvariantCulture);
        private static string CsvEscape(string value) => "\"" + (value ?? "").Replace("\"", "\"\"") + "\"";

        private static List<Dictionary<string, string>> ParseCsv(TextReader reader)
        {
            var records = new List<List<string>>(); var row = new List<string>(); var field = new StringBuilder(); bool quoted = false; int ch;
            while ((ch = reader.Read()) != -1) { char c = (char)ch; if (quoted) { if (c == '"') { if (reader.Peek() == '"') { reader.Read(); field.Append('"'); } else quoted = false; } else field.Append(c); } else if (c == '"') quoted = true; else if (c == ',') { row.Add(field.ToString()); field.Clear(); } else if (c == '\n') { row.Add(field.ToString().TrimEnd('\r')); field.Clear(); records.Add(row); row = new List<string>(); } else field.Append(c); }
            if (field.Length > 0 || row.Count > 0) { row.Add(field.ToString().TrimEnd('\r')); records.Add(row); }
            if (records.Count < 2) return new();
            var headers = records[0].Select(x => x.Trim().TrimStart('\uFEFF')).ToArray(); var output = new List<Dictionary<string, string>>();
            foreach (var values in records.Skip(1)) { if (values.All(string.IsNullOrWhiteSpace)) continue; var item = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); for (int i = 0; i < headers.Length; i++) item[headers[i]] = i < values.Count ? values[i] : ""; output.Add(item); }
            return output;
        }
    }
}
