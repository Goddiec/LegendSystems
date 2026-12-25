using LegendSystems.API.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Linq;

namespace LegendSystems.API.Controllers.POS
{
    [ApiController]
    [Route("api/pos/items")]
    [Authorize]
    public class POSItemsController : ControllerBase
    {
        private readonly ILogger<POSItemsController> _logger;

        public POSItemsController(
            ILogger<POSItemsController> logger)
        {
            _logger = logger;
        }

        private CompanyScope? Scope => HttpContext.Items[OperationalCompanySessions.ScopeItem] as CompanyScope;

        private bool Allowed(string permission) => Scope is { } scope &&
            scope.Permissions.TryGetValue(permission, out var value) && value == 1;

        private bool CanAccess(string store, string permission) => Scope is { } scope &&
            scope.Stores.Contains(store.Trim(), StringComparer.Ordinal) &&
            (permission == "item-lookup" || permission == "ERPEditItem" ? POSRequestScope.CanTrade(scope) : Allowed(permission));

        private Task<MySqlConnection> OpenCompanyAsync(CancellationToken ct) =>
            CompanyOperationalConnection.OpenAsync(HttpContext,
                () => throw new InvalidOperationException("A central company session is required."), ct);

        // GET: api/items/pricing?itemCode=ABC001&storeCode=001&priceRegime=001
        // Returns the selling price for the customer's price regime and the current period cost.
        [HttpGet("pricing")]
        [CompanyOperation("GET", "ERPEditItem", "itemCode", "storeCode", "priceRegime", StoreQuery = "storeCode")]
        public async Task<IActionResult> GetItemPricing(
            [FromQuery] string itemCode,
            [FromQuery] string storeCode,
            [FromQuery] string priceRegime,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(itemCode) ||
                string.IsNullOrWhiteSpace(storeCode) ||
                string.IsNullOrWhiteSpace(priceRegime))
            {
                return BadRequest(new
                {
                    success = false,
                    message = "Item code, store code and customer price regime are required."
                });
            }

            if (!CanAccess(storeCode, "ERPEditItem")) return Forbid();

            priceRegime = priceRegime.Trim();
            if (!int.TryParse(priceRegime, out var regimeNumber) || regimeNumber < 1 || regimeNumber > 10)
            {
                return BadRequest(new
                {
                    success = false,
                    message = "Price regime must be between 001 and 010."
                });
            }

            // The column is selected only from this fixed whitelist; user input is never concatenated into SQL.
            var sellingColumn = $"selling_excl_{regimeNumber}";
            var sql = $@"
                SELECT
                    m.item_code AS ItemCode,
                    m.store_code AS StoreCode,
                    COALESCE(m.{sellingColumn}, 0) AS SellingPrice,
                    COALESCE(m.cost_this_13, 0) AS CostPrice,
                    COALESCE(m.vat_sales_tax_type, '') AS TaxCode
                FROM tblmultistoretrn m
                WHERE m.item_code = @itemCode
                  AND m.store_code = @storeCode
                LIMIT 1;";

            try
            {
                await using var connection = await OpenCompanyAsync(cancellationToken);

                await using var command = new MySqlCommand(sql, connection);
                command.Parameters.AddWithValue("@itemCode", itemCode.Trim());
                command.Parameters.AddWithValue("@storeCode", storeCode.Trim());

                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                if (!await reader.ReadAsync(cancellationToken))
                {
                    return NotFound(new
                    {
                        success = false,
                        message = "Pricing information was not found for this item and store."
                    });
                }

                return Ok(new
                {
                    success = true,
                    message = "Item pricing loaded successfully.",
                    data = new
                    {
                        itemCode = reader["ItemCode"]?.ToString() ?? "",
                        storeCode = reader["StoreCode"]?.ToString() ?? "",
                        priceRegime = regimeNumber.ToString("D3"),
                        sellingPrice = Convert.ToDecimal(reader["SellingPrice"]),
                        costPrice = Allowed("ERPHideCostPrice") || !Allowed("ERPEditItem") ? 0m : Convert.ToDecimal(reader["CostPrice"]),
                        taxCode = reader["TaxCode"]?.ToString()?.Trim() ?? ""
                    }
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return StatusCode(499);
            }

            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading pricing for item {ItemCode}, store {StoreCode}", itemCode, storeCode);
                return StatusCode(500, new
                {
                    success = false,
                    message = "An error occurred while loading item pricing."
                });
            }
        }

        // PUT: api/items/vat
        // Updates only the sales VAT tax type for the specified item and store.
        [HttpPut("vat")]
        [CompanyOperation("PUT", "ERPEditItem", MaxBodyBytes = 65536)]
        public async Task<IActionResult> UpdateItemVat(
            [FromBody] UpdateItemVatRequest request,
            CancellationToken cancellationToken = default)
        {
            if (request == null ||
                string.IsNullOrWhiteSpace(request.ItemCode) ||
                string.IsNullOrWhiteSpace(request.StoreCode) ||
                string.IsNullOrWhiteSpace(request.TaxCode))
            {
                return BadRequest(new { success = false, message = "Item code, store code and tax code are required." });
            }

            if (!CanAccess(request.StoreCode, "ERPEditItem")) return Forbid();

            const string sql = @"UPDATE tblmultistoretrn
                                 SET vat_sales_tax_type = @taxCode
                                 WHERE item_code = @itemCode AND store_code = @storeCode;";
            try
            {
                await using var connection = await OpenCompanyAsync(cancellationToken);
                await using var command = new MySqlCommand(sql, connection);
                command.Parameters.AddWithValue("@taxCode", request.TaxCode.Trim());
                command.Parameters.AddWithValue("@itemCode", request.ItemCode.Trim());
                command.Parameters.AddWithValue("@storeCode", request.StoreCode.Trim());
                var affected = await command.ExecuteNonQueryAsync(cancellationToken);
                if (affected == 0)
                {
                    // MySQL reports zero changed rows when the selected VAT code is already stored.
                    await using var existsCommand = new MySqlCommand(
                        "SELECT COUNT(*) FROM tblmultistoretrn WHERE item_code = @itemCode AND store_code = @storeCode;",
                        connection);
                    existsCommand.Parameters.AddWithValue("@itemCode", request.ItemCode.Trim());
                    existsCommand.Parameters.AddWithValue("@storeCode", request.StoreCode.Trim());
                    var exists = Convert.ToInt32(await existsCommand.ExecuteScalarAsync(cancellationToken));
                    if (exists == 0)
                        return NotFound(new { success = false, message = "The item/store record was not found." });
                }

                return Ok(new { success = true, message = "VAT tax code updated successfully. Selling prices were not changed." });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return StatusCode(499);
            }

            catch (Exception ex)
            {
                _logger.LogError(ex, "Error updating VAT for item {ItemCode}, store {StoreCode}", request.ItemCode, request.StoreCode);
                return StatusCode(500, new { success = false, message = "An error occurred while updating the item's VAT tax code." });
            }
        }

        // GET: api/items/price-lists?itemCode=ABC001&storeCode=001
        // Returns all ten selling prices plus last purchase amount and average cost.
        [HttpGet("price-lists")]
        [CompanyOperation("GET", "ERPEditItem", "itemCode", "storeCode", StoreQuery = "storeCode")]
        public async Task<IActionResult> GetItemPriceLists(
            [FromQuery] string itemCode,
            [FromQuery] string storeCode,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(itemCode) || string.IsNullOrWhiteSpace(storeCode))
                return BadRequest(new { success = false, message = "Item code and store code are required." });

            if (!CanAccess(storeCode, "ERPEditItem")) return Forbid();

            const string sql = @"
                SELECT item_code AS ItemCode, store_code AS StoreCode,
                    selling_excl_1 AS Price1, selling_excl_2 AS Price2,
                    selling_excl_3 AS Price3, selling_excl_4 AS Price4,
                    selling_excl_5 AS Price5, selling_excl_6 AS Price6,
                    selling_excl_7 AS Price7, selling_excl_8 AS Price8,
                    selling_excl_9 AS Price9, selling_excl_10 AS Price10,
                    last_purchase_amnt AS LastPurchaseAmount,
                    cost_this_13 AS AverageCost
                FROM tblmultistoretrn
                WHERE item_code = @itemCode AND store_code = @storeCode
                LIMIT 1;";
            try
            {
                await using var connection = await OpenCompanyAsync(cancellationToken);
                await using var command = new MySqlCommand(sql, connection);
                command.Parameters.AddWithValue("@itemCode", itemCode.Trim());
                command.Parameters.AddWithValue("@storeCode", storeCode.Trim());
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                if (!await reader.ReadAsync(cancellationToken))
                    return NotFound(new { success = false, message = "No price information exists for this item and store." });

                var prices = new List<object>();
                for (var i = 1; i <= 10; i++)
                    prices.Add(new { code = i.ToString("D3"), description = i == 1 ? "Retail Price" : $"Price List {i}", price = Convert.ToDecimal(reader[$"Price{i}"]) });

                return Ok(new
                {
                    success = true,
                    message = "Item price lists loaded.",
                    data = new
                    {
                        itemCode = reader["ItemCode"]?.ToString() ?? "",
                        storeCode = reader["StoreCode"]?.ToString() ?? "",
                        prices,
                        lastPurchaseAmount = Convert.ToDecimal(reader["LastPurchaseAmount"]),
                        averageCost = Convert.ToDecimal(reader["AverageCost"])
                    }
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return StatusCode(499);
            }

            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading price lists for {ItemCode}/{StoreCode}", itemCode, storeCode);
                return StatusCode(500, new { success = false, message = "An error occurred while loading item price lists." });
            }
        }

        public sealed class UpdateItemPriceRequest
        {
            public string ItemCode { get; set; } = "";
            public string StoreCode { get; set; } = "";
            public string PriceCode { get; set; } = "";
            public decimal Price { get; set; }
        }

        // PUT: api/items/price-lists
        // Only selling_excl_1..selling_excl_10 may be edited from this screen.
        [HttpPut("price-lists")]
        [CompanyOperation("PUT", "ERPEditSellingPrice", MaxBodyBytes = 65536)]
        public async Task<IActionResult> UpdateItemPriceList(
            [FromBody] UpdateItemPriceRequest request,
            CancellationToken cancellationToken = default)
        {
            if (request == null || string.IsNullOrWhiteSpace(request.ItemCode) || string.IsNullOrWhiteSpace(request.StoreCode))
                return BadRequest(new { success = false, message = "Item code and store code are required." });
            if (!CanAccess(request.StoreCode, "ERPEditSellingPrice")) return Forbid();

            if (!int.TryParse(request.PriceCode, out var priceNumber) || priceNumber < 1 || priceNumber > 10)
                return BadRequest(new { success = false, message = "Price code must be between 001 and 010." });
            if (request.Price < 0)
                return BadRequest(new { success = false, message = "Price cannot be negative." });

            var column = $"selling_excl_{priceNumber}"; // Strictly bounded whitelist from 1 to 10.
            var sql = $"UPDATE tblmultistoretrn SET {column} = @price WHERE item_code = @itemCode AND store_code = @storeCode LIMIT 1;";
            try
            {
                await using var connection = await OpenCompanyAsync(cancellationToken);
                await using var command = new MySqlCommand(sql, connection);
                command.Parameters.AddWithValue("@price", request.Price);
                command.Parameters.AddWithValue("@itemCode", request.ItemCode.Trim());
                command.Parameters.AddWithValue("@storeCode", request.StoreCode.Trim());
                var affected = await command.ExecuteNonQueryAsync(cancellationToken);
                if (affected == 0)
                    return NotFound(new { success = false, message = "Item/store record was not found or the price was unchanged." });
                return Ok(new { success = true, message = $"Price list {priceNumber:D3} updated successfully." });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return StatusCode(499);
            }

            catch (Exception ex)
            {
                _logger.LogError(ex, "Error updating price list {PriceCode} for {ItemCode}/{StoreCode}", request.PriceCode, request.ItemCode, request.StoreCode);
                return StatusCode(500, new { success = false, message = "An error occurred while updating the item price." });
            }
        }


        [HttpGet("lookup")]
        [CompanyOperation("GET", "item-lookup", "storeCode", "search", "page", "pageSize", "priceRegime", StoreQuery = "storeCode")]
        public async Task<IActionResult> GetItems(
            [FromQuery] string storeCode,
            [FromQuery] string search = "",
            [FromQuery] int page = 1,
            [FromQuery] int pageSize = 50,
            [FromQuery] string priceRegime = "001",
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(storeCode))
            {
                return BadRequest(new
                {
                    success = false,
                    message = "Store code is required."
                });
            }

            if (!CanAccess(storeCode, "item-lookup")) return Forbid();

            if (!int.TryParse(priceRegime, out var regime) || regime < 1 || regime > 10)
                return BadRequest(new { success = false, message = "Price regime must be between 001 and 010." });

            page = Math.Max(1, page);
            pageSize = Math.Clamp(pageSize, 1, 100);
            search = search?.Trim() ?? "";

            long offset = ((long)page - 1) * pageSize;

            const string countSql = @"
                SELECT COUNT(DISTINCT m.item_code)
                FROM tblmultistoretrn m
                INNER JOIN tblinventory i
                    ON i.item_code = m.item_code
                WHERE
                    i.blocked = 0
                    AND m.hide_loop_pos = 0
                    AND m.store_code = @storeCode
                    AND
                    (
                        @search = ''
                        OR i.item_code LIKE @searchPattern
                        OR i.description_1 LIKE @searchPattern
                    );";

            const string sql = @"
                SELECT
                    m.item_code AS ItemCode,
                    COALESCE(i.description_1, '') AS Description,
                    COALESCE(i.unit_size, '') AS UnitSize,
                    COALESCE(m.selling_incl_1, 0) AS SellingIncl1,
                    COALESCE(m.selling_excl_1, 0) AS SellingExcl1,
                    COALESCE(m.selling_excl_2, 0) AS SellingExcl2,
                    COALESCE(m.selling_excl_3, 0) AS SellingExcl3,
                    COALESCE(m.selling_excl_4, 0) AS SellingExcl4,
                    COALESCE(m.selling_excl_5, 0) AS SellingExcl5,
                    COALESCE(m.selling_excl_6, 0) AS SellingExcl6,
                    COALESCE(m.selling_excl_7, 0) AS SellingExcl7,
                    COALESCE(m.selling_excl_8, 0) AS SellingExcl8,
                    COALESCE(m.selling_excl_9, 0) AS SellingExcl9,
                    COALESCE(m.selling_excl_10, 0) AS SellingExcl10,


                    CASE
                        WHEN COALESCE(i.physical_item, 0) = 0 THEN 0.00
                        ELSE
                            (
                                (
                                    COALESCE(m.opening_qty, 0)
                                    + COALESCE(m.qty_buy_this_01, 0)
                                    + COALESCE(m.qty_buy_this_02, 0)
                                    + COALESCE(m.qty_buy_this_03, 0)
                                    + COALESCE(m.qty_buy_this_04, 0)
                                    + COALESCE(m.qty_buy_this_05, 0)
                                    + COALESCE(m.qty_buy_this_06, 0)
                                    + COALESCE(m.qty_buy_this_07, 0)
                                    + COALESCE(m.qty_buy_this_08, 0)
                                    + COALESCE(m.qty_buy_this_09, 0)
                                    + COALESCE(m.qty_buy_this_10, 0)
                                    + COALESCE(m.qty_buy_this_11, 0)
                                    + COALESCE(m.qty_buy_this_12, 0)
                                    + COALESCE(m.qty_buy_this_13, 0)
                                    + COALESCE(m.qty_buy_last, 0)

                                    + COALESCE(m.qty_adjust_this_01, 0)
                                    + COALESCE(m.qty_adjust_this_02, 0)
                                    + COALESCE(m.qty_adjust_this_03, 0)
                                    + COALESCE(m.qty_adjust_this_04, 0)
                                    + COALESCE(m.qty_adjust_this_05, 0)
                                    + COALESCE(m.qty_adjust_this_06, 0)
                                    + COALESCE(m.qty_adjust_this_07, 0)
                                    + COALESCE(m.qty_adjust_this_08, 0)
                                    + COALESCE(m.qty_adjust_this_09, 0)
                                    + COALESCE(m.qty_adjust_this_10, 0)
                                    + COALESCE(m.qty_adjust_this_11, 0)
                                    + COALESCE(m.qty_adjust_this_12, 0)
                                    + COALESCE(m.qty_adjust_this_13, 0)
                                    + COALESCE(m.qty_adjust_last, 0)

                                    - COALESCE(m.qty_sell_this_01, 0)
                                    - COALESCE(m.qty_sell_this_02, 0)
                                    - COALESCE(m.qty_sell_this_03, 0)
                                    - COALESCE(m.qty_sell_this_04, 0)
                                    - COALESCE(m.qty_sell_this_05, 0)
                                    - COALESCE(m.qty_sell_this_06, 0)
                                    - COALESCE(m.qty_sell_this_07, 0)
                                    - COALESCE(m.qty_sell_this_08, 0)
                                    - COALESCE(m.qty_sell_this_09, 0)
                                    - COALESCE(m.qty_sell_this_10, 0)
                                    - COALESCE(m.qty_sell_this_11, 0)
                                    - COALESCE(m.qty_sell_this_12, 0)
                                    - COALESCE(m.qty_sell_this_13, 0)
                                    - COALESCE(m.qty_sell_last, 0)
                                )
                                + COALESCE(u.BatchQty, 0)
                            )
                    END AS QuantityOnHand,

                    CASE
                        WHEN COALESCE(i.physical_item, 0) = 0 THEN 0.00
                        ELSE
                            (
                                (
                                    COALESCE(m.opening_qty, 0)
                                    + COALESCE(m.qty_buy_this_01, 0)
                                    + COALESCE(m.qty_buy_this_02, 0)
                                    + COALESCE(m.qty_buy_this_03, 0)
                                    + COALESCE(m.qty_buy_this_04, 0)
                                    + COALESCE(m.qty_buy_this_05, 0)
                                    + COALESCE(m.qty_buy_this_06, 0)
                                    + COALESCE(m.qty_buy_this_07, 0)
                                    + COALESCE(m.qty_buy_this_08, 0)
                                    + COALESCE(m.qty_buy_this_09, 0)
                                    + COALESCE(m.qty_buy_this_10, 0)
                                    + COALESCE(m.qty_buy_this_11, 0)
                                    + COALESCE(m.qty_buy_this_12, 0)
                                    + COALESCE(m.qty_buy_this_13, 0)
                                    + COALESCE(m.qty_buy_last, 0)

                                    + COALESCE(m.qty_adjust_this_01, 0)
                                    + COALESCE(m.qty_adjust_this_02, 0)
                                    + COALESCE(m.qty_adjust_this_03, 0)
                                    + COALESCE(m.qty_adjust_this_04, 0)
                                    + COALESCE(m.qty_adjust_this_05, 0)
                                    + COALESCE(m.qty_adjust_this_06, 0)
                                    + COALESCE(m.qty_adjust_this_07, 0)
                                    + COALESCE(m.qty_adjust_this_08, 0)
                                    + COALESCE(m.qty_adjust_this_09, 0)
                                    + COALESCE(m.qty_adjust_this_10, 0)
                                    + COALESCE(m.qty_adjust_this_11, 0)
                                    + COALESCE(m.qty_adjust_this_12, 0)
                                    + COALESCE(m.qty_adjust_this_13, 0)
                                    + COALESCE(m.qty_adjust_last, 0)

                                    - COALESCE(m.qty_sell_this_01, 0)
                                    - COALESCE(m.qty_sell_this_02, 0)
                                    - COALESCE(m.qty_sell_this_03, 0)
                                    - COALESCE(m.qty_sell_this_04, 0)
                                    - COALESCE(m.qty_sell_this_05, 0)
                                    - COALESCE(m.qty_sell_this_06, 0)
                                    - COALESCE(m.qty_sell_this_07, 0)
                                    - COALESCE(m.qty_sell_this_08, 0)
                                    - COALESCE(m.qty_sell_this_09, 0)
                                    - COALESCE(m.qty_sell_this_10, 0)
                                    - COALESCE(m.qty_sell_this_11, 0)
                                    - COALESCE(m.qty_sell_this_12, 0)
                                    - COALESCE(m.qty_sell_this_13, 0)
                                    - COALESCE(m.qty_sell_last, 0)
                                )
                                + COALESCE(u.BatchQty, 0)
                                - COALESCE(u.SalesOrderQty, 0)
                            )
                    END AS QuantityAvailable,

                    COALESCE(u.SalesOrderQty, 0) AS QuantitySalesOrder,
                    COALESCE(m.last_purchase_amnt, 0) AS LastPurchaseAmount,
                    COALESCE(m.cost_this_13, 0) AS CostThis13,
                    COALESCE(g.adjustments, '') AS ContraAccount

                FROM tblmultistoretrn m

                INNER JOIN tblinventory i
                    ON i.item_code = m.item_code

                LEFT JOIN tblgroups g
                    ON m.group_num = g.code
                    AND m.store_code = g.store

                LEFT JOIN
                (
                    SELECT
                        item_code,
                        store_code,
                        SUM(COALESCE(batch_qty, 0)) AS BatchQty,
                        SUM(COALESCE(sales_order, 0)) AS SalesOrderQty
                    FROM tblunposted
                    GROUP BY item_code, store_code
                ) u
                    ON u.item_code = m.item_code
                    AND u.store_code = m.store_code

                WHERE
                    i.blocked = 0
                    AND m.hide_loop_pos = 0
                    AND m.store_code = @storeCode
                    AND
                    (
                        @search = ''
                        OR i.item_code LIKE @searchPattern
                        OR i.description_1 LIKE @searchPattern
                    )

                ORDER BY i.item_code
                LIMIT @pageSize OFFSET @offset";

            var items = new List<ItemLookupDto>();

            try
            {

                await using var connection = await OpenCompanyAsync(cancellationToken);

                // First get the total number of matching items.
                long totalRecords;

                await using (var countCommand =
                    new MySqlCommand(countSql, connection))
                {
                    countCommand.Parameters.AddWithValue(
                        "@storeCode", storeCode.Trim());

                    countCommand.Parameters.AddWithValue(
                        "@search", search);

                    countCommand.Parameters.AddWithValue(
                        "@searchPattern", $"%{search}%");

                    object countResult =
                        await countCommand.ExecuteScalarAsync(cancellationToken);

                    totalRecords = countResult == null || countResult == DBNull.Value
                        ? 0
                        : Convert.ToInt64(countResult);
                }

                // Then retrieve only the requested page.
                await using (var command = new MySqlCommand(sql, connection))
                {
                    command.Parameters.AddWithValue(
                        "@storeCode", storeCode.Trim());

                    command.Parameters.AddWithValue(
                        "@search", search);

                    command.Parameters.AddWithValue(
                        "@searchPattern", $"%{search}%");

                    command.Parameters.AddWithValue("@pageSize", pageSize);
                    command.Parameters.AddWithValue("@offset", offset);

                    await using var reader =
                        await command.ExecuteReaderAsync(cancellationToken);

                    while (await reader.ReadAsync(cancellationToken))
                    {
                        items.Add(new ItemLookupDto
                        {
                            ItemCode = reader["ItemCode"]?.ToString() ?? "",
                            Description = reader["Description"]?.ToString() ?? "",
                            UnitSize = reader["UnitSize"]?.ToString() ?? "",
                            SellingIncl1 = Convert.ToDecimal(reader["SellingIncl1"]),
                            SellingExcl1 = Convert.ToDecimal(reader["SellingExcl1"]),
                            SellingExcl2 = Convert.ToDecimal(reader["SellingExcl2"]),
                            SellingExcl3 = Convert.ToDecimal(reader["SellingExcl3"]),
                            SellingExcl4 = Convert.ToDecimal(reader["SellingExcl4"]),
                            SellingExcl5 = Convert.ToDecimal(reader["SellingExcl5"]),
                            SellingExcl6 = Convert.ToDecimal(reader["SellingExcl6"]),
                            SellingExcl7 = Convert.ToDecimal(reader["SellingExcl7"]),
                            SellingExcl8 = Convert.ToDecimal(reader["SellingExcl8"]),
                            SellingExcl9 = Convert.ToDecimal(reader["SellingExcl9"]),
                            SellingExcl10 = Convert.ToDecimal(reader["SellingExcl10"]),

                            QtyOnHand = Convert.ToDecimal(reader["QuantityOnHand"]),
                            AvailableQty = Convert.ToDecimal(reader["QuantityAvailable"]),
                            SalesOrderQty = Convert.ToDecimal(reader["QuantitySalesOrder"]),
                            LastPurchaseAmnt = Convert.ToDecimal(reader["LastPurchaseAmount"]),
                            CostThis13 = Allowed("ERPHideCostPrice") || !Allowed("ERPEditItem") ? 0m : Convert.ToDecimal(reader["CostThis13"]),
                            ContraAccount = reader["ContraAccount"]?.ToString() ?? ""
                        });
                    }
                }

                long totalPages = (long)Math.Ceiling(
                    totalRecords / (double)pageSize);

                return Ok(new
                {
                    success = true,
                    message = "Items loaded successfully.",
                    data = items,
                    pagination = new
                    {
                        page,
                        pageSize,
                        totalRecords,
                        totalPages,
                        hasPreviousPage = page > 1 && totalPages > 0,
                        hasNextPage = page < totalPages
                    }
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return StatusCode(499);
            }

            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Error loading item lookup for store {StoreCode}",
                    storeCode);

                return StatusCode(500, new
                {
                    success = false,
                    message = "An error occurred while loading inventory items."
                });
            }
        }
    }

    public class UpdateItemVatRequest
    {
        public string ItemCode { get; set; } = "";
        public string StoreCode { get; set; } = "";
        public string TaxCode { get; set; } = "";
    }

    public class ItemLookupDto
    {
        public string ItemCode { get; set; } = "";
        public string Description { get; set; } = "";
        public string UnitSize { get; set; } = "";
        public decimal SellingIncl1 { get; set; }
        public decimal SellingExcl1 { get; set; }
        public decimal SellingExcl2 { get; set; }
        public decimal SellingExcl3 { get; set; }
        public decimal SellingExcl4 { get; set; }
        public decimal SellingExcl5 { get; set; }
        public decimal SellingExcl6 { get; set; }
        public decimal SellingExcl7 { get; set; }
        public decimal SellingExcl8 { get; set; }
        public decimal SellingExcl9 { get; set; }
        public decimal SellingExcl10 { get; set; }

        public decimal QtyOnHand { get; set; }
        public decimal AvailableQty { get; set; }
        public decimal SalesOrderQty { get; set; }
        public decimal LastPurchaseAmnt { get; set; }
        public decimal CostThis13 { get; set; }
        public string ContraAccount { get; set; } = "";
    }
}
