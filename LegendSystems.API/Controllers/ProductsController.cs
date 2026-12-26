using LegendSystems.API.Authentication;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using MySqlConnector;
using System.Data;


namespace LegendSystems.API.Controllers
{
    [ApiController]
    [Route("api/products")]
    [Authorize]
    public class ProductsController : ControllerBase, IAsyncActionFilter
    {
        private readonly ILogger<ProductsController> _logger;

        public ProductsController(
            ILogger<ProductsController> logger)
        {
            _logger = logger;
        }

        private CompanyScope Scope =>
            (CompanyScope)HttpContext.Items[OperationalCompanySessions.ScopeItem]!;

        [NonAction]
        public async Task OnActionExecutionAsync(
            ActionExecutingContext context, ActionExecutionDelegate next)
        {
            if (context.HttpContext.Items[OperationalCompanySessions.ScopeItem] is not CompanyScope scope ||
                !scope.Permissions.TryGetValue("ERPEditItem", out var permission) || permission != 1)
            {
                context.Result = new StatusCodeResult(403);
                return;
            }
            await next();
        }

        private Task<MySqlConnection> OpenConnectionAsync(CancellationToken ct) =>
            CompanyOperationalConnection.OpenAsync(HttpContext,
                () => throw new InvalidOperationException("A central company session is required."), ct);

        // =====================================================
        // GET: api/products?store=001&search=thermal&limit=50
        // Product search / navigation
        // =====================================================

        [HttpGet]
        [CompanyOperation("GET", "ERPEditItem", "store", "search", "limit", "offset", "anchor", StoreQuery = "store")]
        public async Task<IActionResult> GetProducts(
            [FromQuery] string store,
            [FromQuery] string? search = null,
            [FromQuery] int limit = 50,
            [FromQuery] int? offset = null,
            [FromQuery] string? anchor = null)
        {
            if (string.IsNullOrWhiteSpace(store))
            {
                return BadRequest(new
                {
                    success = false,
                    message = "Store code is required."
                });
            }

            store = store.Trim();

            if (store.Length != 3)
                return BadRequest(new { success = false, message = "Invalid store code." });
            if (!Scope.Stores.Contains(store, StringComparer.Ordinal))
                return StatusCode(403);
            if (!await CompanyLicensingPolicy.CheckAsync(HttpContext, Scope))
                return new EmptyResult();

            limit = Math.Clamp(limit, 1, 200);

            try
            {
                await using var connection = await OpenConnectionAsync(HttpContext.RequestAborted);

                const string filter = @" FROM tblinventory i
                    INNER JOIN tblmultistoretrn m ON i.item_code = m.item_code
                    WHERE m.store_code = @store AND (
                        @search = '' OR i.item_code LIKE @searchPattern
                        OR i.description_1 LIKE @searchPattern
                        OR i.description_2 LIKE @searchPattern OR i.barcode LIKE @searchPattern)";
                string searchValue = search?.Trim() ?? "";
                bool paged = offset.HasValue || !string.IsNullOrWhiteSpace(anchor);
                int start = Math.Max(0, offset ?? 0);
                long total = 0;
                long? anchorIndex = null;
                void BindFilter(MySqlCommand cmd)
                {
                    cmd.Parameters.AddWithValue("@store", store);
                    cmd.Parameters.AddWithValue("@search", searchValue);
                    cmd.Parameters.AddWithValue("@searchPattern", $"%{searchValue}%");
                }
                if (paged)
                {
                    using var count = new MySqlCommand("SELECT COUNT(*)" + filter, connection);
                    BindFilter(count);
                    total = Convert.ToInt64(await count.ExecuteScalarAsync(HttpContext.RequestAborted));
                    if (!string.IsNullOrWhiteSpace(anchor))
                    {
                        using var locate = new MySqlCommand("SELECT COUNT(*)" + filter + " AND i.item_code < @anchor", connection);
                        BindFilter(locate);
                        locate.Parameters.AddWithValue("@anchor", anchor.Trim());
                        anchorIndex = Convert.ToInt64(await locate.ExecuteScalarAsync(HttpContext.RequestAborted));
                        start = (int)Math.Min(int.MaxValue, anchorIndex.Value / limit * limit);
                    }
                    if (total == 0) start = 0;
                    else if (start >= total) start = (int)((total - 1) / limit * limit);
                }
                using var command = new MySqlCommand(@"SELECT i.item_code, i.description_1,
                    i.description_2, i.barcode, m.store_code" + filter +
                    " ORDER BY i.item_code LIMIT @limit OFFSET @offset", connection);
                BindFilter(command);
                command.Parameters.AddWithValue("@limit", limit);
                command.Parameters.AddWithValue("@offset", start);

                var products = new List<object>();

                using var reader = await command.ExecuteReaderAsync(HttpContext.RequestAborted);

                while (await reader.ReadAsync(HttpContext.RequestAborted))
                {
                    products.Add(new
                    {
                        item_code = GetValue(reader, "item_code"),
                        description_1 = GetValue(reader, "description_1"),
                        description_2 = GetValue(reader, "description_2"),
                        barcode = GetValue(reader, "barcode"),
                        store_code = GetValue(reader, "store_code")
                    });
                }

                return Ok(new
                {
                    success = true,
                    data = products,
                    total = paged ? total : (long?)null,
                    offset = start,
                    anchorIndex
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading products.");

                return StatusCode(500, new
                {
                    success = false,
                    message = "An error occurred while loading products."
                });
            }
        }

        // =====================================================
        // GET: api/products/price-list
        // Load the configured price-list descriptions
        // =====================================================

        [HttpGet("price-list")]
        [CompanyOperation("GET", "ERPEditItem")]
        public async Task<IActionResult> GetPriceLists()
        {
            try
            {
                await using var connection = await OpenConnectionAsync(HttpContext.RequestAborted);

                const string sql = @"
                    SELECT
                        id,
                        code,
                        description
                    FROM tblpricelist
                    ORDER BY id;";

                using var command = new MySqlCommand(sql, connection);
                using var reader = await command.ExecuteReaderAsync(HttpContext.RequestAborted);

                var priceLists = new List<object>();

                while (await reader.ReadAsync(HttpContext.RequestAborted))
                {
                    priceLists.Add(new
                    {
                        id = reader.IsDBNull(reader.GetOrdinal("id"))
                            ? 0
                            : reader.GetInt32(reader.GetOrdinal("id")),
                        code = reader.IsDBNull(reader.GetOrdinal("code"))
                            ? ""
                            : reader.GetString(reader.GetOrdinal("code")),
                        description = reader.IsDBNull(reader.GetOrdinal("description"))
                            ? ""
                            : reader.GetString(reader.GetOrdinal("description"))
                    });
                }

                return Ok(new
                {
                    success = true,
                    data = priceLists
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading product price lists.");

                return StatusCode(500, new
                {
                    success = false,
                    message = "An error occurred while loading price lists."
                });
            }
        }

        // =====================================================
        // GET: api/products/{itemCode}?store=001
        // Load complete product details
        // =====================================================

        [HttpGet("{itemCode}")]
        [CompanyOperation("GET", "ERPEditItem", "store", StoreQuery = "store")]
        public async Task<IActionResult> GetProduct(
            string itemCode,
            [FromQuery] string store)
        {
            if (string.IsNullOrWhiteSpace(itemCode))
            {
                return BadRequest(new
                {
                    success = false,
                    message = "Item code is required."
                });
            }

            if (string.IsNullOrWhiteSpace(store))
            {
                return BadRequest(new
                {
                    success = false,
                    message = "Store code is required."
                });
            }

            store = store.Trim();

            if (store.Length != 3)
                return BadRequest(new { success = false, message = "Invalid store code." });
            if (!Scope.Stores.Contains(store, StringComparer.Ordinal))
                return StatusCode(403);

            try
            {
                await using var connection = await OpenConnectionAsync(HttpContext.RequestAborted);

                bool hideCosts = Scope.Permissions.TryGetValue("ERPHideCostPrice", out var hideCost) && hideCost == 1;

                string sql = @"
                    SELECT
                        i.*,
                        m.*
                    FROM tblinventory i
                    INNER JOIN tblmultistoretrn m
                        ON i.item_code = m.item_code
                    WHERE i.item_code = @itemCode
                      AND m.store_code = @store
                    LIMIT 1;";

                using var command = new MySqlCommand(sql, connection);

                command.Parameters.Add("@itemCode", MySqlDbType.VarChar)
                    .Value = itemCode.Trim();

                command.Parameters.Add("@store", MySqlDbType.VarChar)
                    .Value = store;

                using var reader = await command.ExecuteReaderAsync(HttpContext.RequestAborted);

                if (!await reader.ReadAsync(HttpContext.RequestAborted))
                {
                    return NotFound(new
                    {
                        success = false,
                        message = "Product not found for the selected store."
                    });
                }

                // Find the second item_code column.
                // The first belongs to tblinventory.
                // The second belongs to tblmultistoretrn.
                int storeStartIndex = -1;
                int itemCodeOccurrences = 0;

                for (int i = 0; i < reader.FieldCount; i++)
                {
                    if (string.Equals(
                        reader.GetName(i),
                        "item_code",
                        StringComparison.OrdinalIgnoreCase))
                    {
                        itemCodeOccurrences++;

                        if (itemCodeOccurrences == 2)
                        {
                            storeStartIndex = i;
                            break;
                        }
                    }
                }

                if (storeStartIndex < 0)
                {
                    throw new InvalidOperationException(
                        "Unable to identify the store-specific product columns.");
                }

                var inventory = new Dictionary<string, object?>();
                var storeData = new Dictionary<string, object?>();

                for (int i = 0; i < reader.FieldCount; i++)
                {
                    string columnName = reader.GetName(i);

                    object? value = reader.IsDBNull(i)
                        ? null
                        : reader.GetValue(i);

                    if (hideCosts && IsCostField(columnName))
                        continue;

                    if (i < storeStartIndex)
                    {
                        inventory[columnName] = value;
                    }
                    else
                    {
                        storeData[columnName] = value;
                    }
                }

                // Load the recipe lines for this product and selected store.
                // Close the product reader first because MySQL does not allow
                // another active reader on the same connection by default.
                await reader.CloseAsync();

                var recipes = new List<object>();

                const string recipeSql = @"
                    SELECT
                        r.ID,
                        r.MainItem,
                        r.ItemCode,
                        r.Quantity,
                        r.Cost,
                        r.Store,
                        COALESCE(i.description_1, '') AS Description
                    FROM tblrecipelines r
                    LEFT JOIN tblinventory i
                        ON i.item_code = r.ItemCode
                    WHERE r.MainItem = @mainItem
                      AND r.Store = @store
                    ORDER BY r.ID;";

                await using (var recipeCommand = new MySqlCommand(recipeSql, connection))
                {
                    recipeCommand.Parameters.Add("@mainItem", MySqlDbType.VarChar, 20)
                        .Value = itemCode.Trim();

                    recipeCommand.Parameters.Add("@store", MySqlDbType.VarChar, 3)
                        .Value = store;

                    await using var recipeReader =
                        await recipeCommand.ExecuteReaderAsync(HttpContext.RequestAborted);

                    while (await recipeReader.ReadAsync(HttpContext.RequestAborted))
                    {
                        recipes.Add(new
                        {
                            id = GetValue(recipeReader, "ID"),
                            mainItem = GetValue(recipeReader, "MainItem"),
                            itemCode = GetValue(recipeReader, "ItemCode"),
                            description = GetValue(recipeReader, "Description"),
                            quantity = GetValue(recipeReader, "Quantity"),
                            cost = hideCosts ? null : GetValue(recipeReader, "Cost"),
                            store = GetValue(recipeReader, "Store")
                        });
                    }
                }

                return Ok(new
                {
                    success = true,
                    data = new
                    {
                        inventory,
                        hideCostPrice = hideCosts,
                        store = storeData,
                        recipes
                    }
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Error loading product {ItemCode} for store {Store}.",
                    itemCode,
                    store);

                return StatusCode(500, new
                {
                    success = false,
                    message = "An error occurred while loading product details."
                });
            }
        }

        // =====================================================
        // DATABASE VALUE HELPER
        // =====================================================

        private static bool IsCostField(string name)
        {
            var key = name.ToLowerInvariant().Replace("_", "");
            return key.Contains("cost") || key.Contains("profit") ||
                   key.Contains("margin") || key.Contains("markup") ||
                   key.StartsWith("gp") || key.Contains("grossprofit") ||
                   key.Contains("purchaseamnt") || key.Contains("purchaseamount") ||
                   key.Contains("amntbuy") || key.Contains("buyamnt") ||
                   key.Contains("purchaseprice") || key.Contains("stockvalue") ||
                   key.Contains("buyvalue") || key.Contains("purchasevalue");
        }

        private static object? GetValue(
            MySqlDataReader reader,
            string columnName)
        {
            int ordinal = reader.GetOrdinal(columnName);

            return reader.IsDBNull(ordinal)
                ? null
                : reader.GetValue(ordinal);
        }

        // POST: api/products/save
        // Checks tblinventory first, then inserts or updates the master and store record.
        [HttpPost("save")]
        [CompanyOperation("POST", "ERPEditItem", MaxBodyBytes = 1048576)]
        public async Task<IActionResult> SaveProduct(
            [FromBody] SaveProductRequest request,
            CancellationToken cancellationToken)
        {
            if (request == null ||
                string.IsNullOrWhiteSpace(request.ItemCode) ||
                string.IsNullOrWhiteSpace(request.Description1) ||
                string.IsNullOrWhiteSpace(request.StoreCode) ||
                string.IsNullOrWhiteSpace(request.GroupNum))
                return BadRequest(new { success = false, message = "Item code, description, store and product group are required." });

            var itemCode = request.ItemCode.Trim();
            var storeCode = request.StoreCode.Trim();
            if (itemCode.Length > 20 || request.Description1.Trim().Length > 100)
                return BadRequest(new { success = false, message = "Item code or description exceeds the allowed length." });

            if (storeCode.Length != 3)
                return BadRequest(new { success = false, message = "Invalid store code." });
            if (!Scope.Stores.Contains(storeCode, StringComparer.Ordinal) ||
                !Scope.ErpAdministrator ||
                !Scope.Permissions.TryGetValue("ERPEditSellingPrice", out var pricePermission) ||
                pricePermission != 1 ||
                (Scope.Permissions.TryGetValue("ERPHideCostPrice", out var hideCost) && hideCost == 1))
                return StatusCode(403);

            if (request.Recipes != null)
            {
                foreach (var recipe in request.Recipes)
                {
                    if (recipe == null || string.IsNullOrWhiteSpace(recipe.ItemCode))
                        return BadRequest(new { success = false, message = "Every recipe line must have an item code." });

                    if (recipe.ItemCode.Trim().Length > 20)
                        return BadRequest(new { success = false, message = "A recipe item code exceeds the allowed length of 20 characters." });

                    if (recipe.Quantity < 0 || recipe.Cost < 0)
                        return BadRequest(new { success = false, message = "Recipe quantity and cost cannot be negative." });

                    if (string.Equals(recipe.ItemCode.Trim(), itemCode, StringComparison.OrdinalIgnoreCase))
                        return BadRequest(new { success = false, message = "A product cannot be added as its own recipe item." });
                }
            }

            await using var connection = await OpenConnectionAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

            try
            {
                await using (var check = new MySqlCommand(
                    @"SELECT COUNT(*) FROM tblgroups g
                      INNER JOIN tblmultistore st ON st.code = g.store
                      WHERE g.store = @store AND g.code = @group AND COALESCE(g.status,0)=0",
                    connection, transaction))
                {
                    check.Parameters.AddWithValue("@store", storeCode);
                    check.Parameters.AddWithValue("@group", request.GroupNum.Trim());
                    if (Convert.ToInt32(await check.ExecuteScalarAsync(cancellationToken)) != 1)
                        return Conflict(new { success = false, message = "Invalid or duplicate store/group configuration." });
                }

                await using (var check = new MySqlCommand(
                    "SELECT store_code FROM tblmultistoretrn WHERE item_code=@itemCode FOR UPDATE",
                    connection, transaction))
                {
                    check.Parameters.AddWithValue("@itemCode", itemCode);
                    await using var reader = await check.ExecuteReaderAsync(cancellationToken);
                    while (await reader.ReadAsync(cancellationToken))
                    {
                        if (reader.IsDBNull(0) ||
                            !Scope.Stores.Contains(reader.GetString(0).Trim(), StringComparer.Ordinal))
                            return StatusCode(403, new { success = false, message = "Master product changes require access to every linked store." });
                    }
                }

                int inventoryCount;
                const string checkInventorySql = "SELECT COUNT(*) FROM tblinventory WHERE item_code = @itemCode";
                await using (var check = new MySqlCommand(checkInventorySql, connection, transaction))
                {
                    check.Parameters.AddWithValue("@itemCode", itemCode);
                    inventoryCount = Convert.ToInt32(await check.ExecuteScalarAsync(cancellationToken));
                }

                if (inventoryCount > 1)
                {
                    await transaction.RollbackAsync(cancellationToken);
                    return Conflict(new { success = false, message = "Duplicate item codes exist in tblinventory. Save cancelled." });
                }

                // An omitted value leaves the saved assignment untouched. Validate only
                // explicit nonblank changes, so unavailable lookups cannot block other edits.
                foreach (var (code, table, level) in new[]
                {
                    (request.CategoryMain, "tblinventorycategory", "main"),
                    (request.CategorySub, "tblinventorycategorysub", "second"),
                    (request.CategoryLast, "tblinventorycatsublast", "third"),
                    (request.CategoryFour, "tblinventorycatsub4th", "fourth")
                })
                {
                    if (string.IsNullOrEmpty(code)) continue;
                    await using var lookup = new MySqlCommand(
                        $"SELECT 1 FROM {table} WHERE code=@code LIMIT 1", connection, transaction);
                    lookup.Parameters.AddWithValue("@code", code);
                    if (await lookup.ExecuteScalarAsync(cancellationToken) is null)
                        return BadRequest(new { success = false, message = $"Select an available {level} category." });
                }

                var previousAuditProduct = await LegendSystems.API.Services.AuditTrailService.ReadProductAsync(
                    connection, transaction, itemCode, storeCode, cancellationToken);
                var inventoryExists = inventoryCount == 1;
                string inventorySql = inventoryExists
                    ? @"UPDATE tblinventory SET
                    description_1 = @Description1,
                    description_2 = @Description2,
                    barcode = @Barcode,
                    unit_size = @UnitSize,
                    commodity_code = @CommodityCode,
                    item_classification = @ItemClassification,
                    category_main = COALESCE(@CategoryMain, category_main),
                    category_sub = COALESCE(@CategorySub, category_sub),
                    category_last = COALESCE(@CategoryLast, category_last),
                    cate_Four = COALESCE(@CategoryFour, cate_Four),
                    sales_tax_type = @SalesTaxType,
                    purchase_tax_type = @PurchaseTaxType,
                    bin_number = @BinNumber,
                    supplier = @Supplier,
                    blocked = @Blocked,
                    physical_item = @PhysicalItem,
                    allow_tax = @AllowTax,
                    return_only = @ReturnOnly,
                    recipe_item = @RecipeItem,
                    lot_item = @LotItem,
                    serial_item = @SerialItem,
                    commission_item = @CommissionItem,
                    allow_fraction = @AllowFraction,
                    referral = @Referral,
                    net_mass = @NetMass,
                    unit_weight = @UnitWeight,
                    unit_length = @UnitLength,
                    unit_width = @UnitWidth,
                    unit_height = @UnitHeight,
                    cbm_per_unit = @CbmPerUnit,
                    min_order_qty = @MinOrderQty,
                    full_container_qty = @FullContainerQty
                    WHERE item_code = @itemCode"
                    : @"INSERT INTO tblinventory
                    (item_code, description_1,
                    description_2,
                    barcode,
                    unit_size,
                    commodity_code,
                    item_classification,
                    category_main,
                    category_sub,
                    category_last,
                    cate_Four,
                    sales_tax_type,
                    purchase_tax_type,
                    bin_number,
                    supplier,
                    blocked,
                    physical_item,
                    allow_tax,
                    return_only,
                    recipe_item,
                    lot_item,
                    serial_item,
                    commission_item,
                    allow_fraction,
                    referral,
                    net_mass,
                    unit_weight,
                    unit_length,
                    unit_width,
                    unit_height,
                    cbm_per_unit,
                    min_order_qty,
                    full_container_qty)
                    VALUES (@itemCode, @Description1, @Description2, @Barcode, @UnitSize, @CommodityCode, @ItemClassification, COALESCE(@CategoryMain, ''), COALESCE(@CategorySub, ''), COALESCE(@CategoryLast, ''), COALESCE(@CategoryFour, '001'), @SalesTaxType, @PurchaseTaxType, @BinNumber, @Supplier, @Blocked, @PhysicalItem, @AllowTax, @ReturnOnly, @RecipeItem, @LotItem, @SerialItem, @CommissionItem, @AllowFraction, @Referral, @NetMass, @UnitWeight, @UnitLength, @UnitWidth, @UnitHeight, @CbmPerUnit, @MinOrderQty, @FullContainerQty)";

                await using (var command = new MySqlCommand(inventorySql, connection, transaction))
                {
                    command.Parameters.AddWithValue("@itemCode", itemCode);
                    command.Parameters.AddWithValue("@Description1", (object?)request.Description1 ?? DBNull.Value);
                    command.Parameters.AddWithValue("@Description2", (object?)request.Description2 ?? DBNull.Value);
                    command.Parameters.AddWithValue("@Barcode", (object?)request.Barcode ?? DBNull.Value);
                    command.Parameters.AddWithValue("@UnitSize", (object?)request.UnitSize ?? DBNull.Value);
                    command.Parameters.AddWithValue("@CommodityCode", (object?)request.CommodityCode ?? DBNull.Value);
                    command.Parameters.AddWithValue("@ItemClassification", (object?)request.ItemClassification ?? DBNull.Value);
                    command.Parameters.AddWithValue("@CategoryMain", (object?)request.CategoryMain ?? DBNull.Value);
                    command.Parameters.AddWithValue("@CategorySub", (object?)request.CategorySub ?? DBNull.Value);
                    command.Parameters.AddWithValue("@CategoryLast", (object?)request.CategoryLast ?? DBNull.Value);
                    command.Parameters.AddWithValue("@CategoryFour", (object?)request.CategoryFour ?? DBNull.Value);
                    command.Parameters.AddWithValue("@SalesTaxType", (object?)request.SalesTaxType ?? DBNull.Value);
                    command.Parameters.AddWithValue("@PurchaseTaxType", (object?)request.PurchaseTaxType ?? DBNull.Value);
                    command.Parameters.AddWithValue("@BinNumber", (object?)request.BinNumber ?? DBNull.Value);
                    command.Parameters.AddWithValue("@Supplier", (object?)request.Supplier ?? DBNull.Value);
                    command.Parameters.AddWithValue("@Blocked", (object?)request.Blocked ?? DBNull.Value);
                    command.Parameters.AddWithValue("@PhysicalItem", (object?)request.PhysicalItem ?? DBNull.Value);
                    command.Parameters.AddWithValue("@AllowTax", (object?)request.AllowTax ?? DBNull.Value);
                    command.Parameters.AddWithValue("@ReturnOnly", (object?)request.ReturnOnly ?? DBNull.Value);
                    command.Parameters.AddWithValue("@RecipeItem", (object?)request.RecipeItem ?? DBNull.Value);
                    command.Parameters.AddWithValue("@LotItem", (object?)request.LotItem ?? DBNull.Value);
                    command.Parameters.AddWithValue("@SerialItem", (object?)request.SerialItem ?? DBNull.Value);
                    command.Parameters.AddWithValue("@CommissionItem", (object?)request.CommissionItem ?? DBNull.Value);
                    command.Parameters.AddWithValue("@AllowFraction", request.AllowFraction);
                    command.Parameters.AddWithValue("@Referral", request.Referral);
                    command.Parameters.AddWithValue("@NetMass", (object?)request.NetMass ?? DBNull.Value);
                    command.Parameters.AddWithValue("@UnitWeight", (object?)request.UnitWeight ?? DBNull.Value);
                    command.Parameters.AddWithValue("@UnitLength", (object?)request.UnitLength ?? DBNull.Value);
                    command.Parameters.AddWithValue("@UnitWidth", (object?)request.UnitWidth ?? DBNull.Value);
                    command.Parameters.AddWithValue("@UnitHeight", (object?)request.UnitHeight ?? DBNull.Value);
                    command.Parameters.AddWithValue("@CbmPerUnit", (object?)request.CbmPerUnit ?? DBNull.Value);
                    command.Parameters.AddWithValue("@MinOrderQty", (object?)request.MinOrderQty ?? DBNull.Value);
                    command.Parameters.AddWithValue("@FullContainerQty", (object?)request.FullContainerQty ?? DBNull.Value);
                    command.Parameters.AddWithValue("@GroupNum", request.GroupNum.Trim());
                    command.Parameters.AddWithValue("@Price1", (object?)request.Price1 ?? DBNull.Value);
                    command.Parameters.AddWithValue("@Price2", (object?)request.Price2 ?? DBNull.Value);
                    command.Parameters.AddWithValue("@Price3", (object?)request.Price3 ?? DBNull.Value);
                    command.Parameters.AddWithValue("@Price4", (object?)request.Price4 ?? DBNull.Value);
                    command.Parameters.AddWithValue("@Price5", (object?)request.Price5 ?? DBNull.Value);
                    command.Parameters.AddWithValue("@Price6", (object?)request.Price6 ?? DBNull.Value);
                    command.Parameters.AddWithValue("@Price7", (object?)request.Price7 ?? DBNull.Value);
                    command.Parameters.AddWithValue("@Price8", (object?)request.Price8 ?? DBNull.Value);
                    command.Parameters.AddWithValue("@Price9", (object?)request.Price9 ?? DBNull.Value);
                    command.Parameters.AddWithValue("@Price10", (object?)request.Price10 ?? DBNull.Value);
                    command.Parameters.AddWithValue("@PriceIncl1", (object?)request.PriceIncl1 ?? DBNull.Value);
                    command.Parameters.AddWithValue("@PriceIncl2", (object?)request.PriceIncl2 ?? DBNull.Value);
                    command.Parameters.AddWithValue("@PriceIncl3", (object?)request.PriceIncl3 ?? DBNull.Value);
                    command.Parameters.AddWithValue("@PriceIncl4", (object?)request.PriceIncl4 ?? DBNull.Value);
                    command.Parameters.AddWithValue("@PriceIncl5", (object?)request.PriceIncl5 ?? DBNull.Value);
                    command.Parameters.AddWithValue("@PriceIncl6", (object?)request.PriceIncl6 ?? DBNull.Value);
                    command.Parameters.AddWithValue("@PriceIncl7", (object?)request.PriceIncl7 ?? DBNull.Value);
                    command.Parameters.AddWithValue("@PriceIncl8", (object?)request.PriceIncl8 ?? DBNull.Value);
                    command.Parameters.AddWithValue("@PriceIncl9", (object?)request.PriceIncl9 ?? DBNull.Value);
                    command.Parameters.AddWithValue("@PriceIncl10", (object?)request.PriceIncl10 ?? DBNull.Value);
                    command.Parameters.AddWithValue("@SpecialPriceExcl", (object?)request.SpecialPriceExcl ?? DBNull.Value);
                    command.Parameters.AddWithValue("@SpecialPriceIncl", (object?)request.SpecialPriceIncl ?? DBNull.Value);
                    command.Parameters.AddWithValue("@LastPurchaseAmount", (object?)request.LastPurchaseAmount ?? DBNull.Value);
                    await command.ExecuteNonQueryAsync(cancellationToken);
                }

                int storeCount;
                const string checkStoreSql = @"SELECT COUNT(*) FROM tblmultistoretrn
                    WHERE item_code = @itemCode AND store_code = @storeCode";
                await using (var check = new MySqlCommand(checkStoreSql, connection, transaction))
                {
                    check.Parameters.AddWithValue("@itemCode", itemCode);
                    check.Parameters.AddWithValue("@storeCode", storeCode);
                    storeCount = Convert.ToInt32(await check.ExecuteScalarAsync(cancellationToken));
                }

                if (storeCount > 1)
                {
                    await transaction.RollbackAsync(cancellationToken);
                    return Conflict(new { success = false, message = "Duplicate item/store records exist. Save cancelled." });
                }

                string storeSql = storeCount == 1
                    ? @"UPDATE tblmultistoretrn SET
                    group_num = @GroupNum,
                    selling_excl_1 = @Price1,
                    selling_excl_2 = @Price2,
                    selling_excl_3 = @Price3,
                    selling_excl_4 = @Price4,
                    selling_excl_5 = @Price5,
                    selling_excl_6 = @Price6,
                    selling_excl_7 = @Price7,
                    selling_excl_8 = @Price8,
                    selling_excl_9 = @Price9,
                    selling_excl_10 = @Price10,
                    selling_incl_1 = @PriceIncl1,
                    selling_incl_2 = @PriceIncl2,
                    selling_incl_3 = @PriceIncl3,
                    selling_incl_4 = @PriceIncl4,
                    selling_incl_5 = @PriceIncl5,
                    selling_incl_6 = @PriceIncl6,
                    selling_incl_7 = @PriceIncl7,
                    selling_incl_8 = @PriceIncl8,
                    selling_incl_9 = @PriceIncl9,
                    selling_incl_10 = @PriceIncl10,
                    special_price_excl = @SpecialPriceExcl,
                    special_price_incl = @SpecialPriceIncl,
                    last_purchase_amnt = @LastPurchaseAmount
                    WHERE item_code = @itemCode AND store_code = @storeCode"
                    : @"INSERT INTO tblmultistoretrn
                    (item_code, store_code, group_num,
                    selling_excl_1,
                    selling_excl_2,
                    selling_excl_3,
                    selling_excl_4,
                    selling_excl_5,
                    selling_excl_6,
                    selling_excl_7,
                    selling_excl_8,
                    selling_excl_9,
                    selling_excl_10,
                    selling_incl_1,
                    selling_incl_2,
                    selling_incl_3,
                    selling_incl_4,
                    selling_incl_5,
                    selling_incl_6,
                    selling_incl_7,
                    selling_incl_8,
                    selling_incl_9,
                    selling_incl_10,
                    special_price_excl,
                    special_price_incl,
                    last_purchase_amnt)
                    VALUES (@itemCode, @storeCode, @GroupNum,
                    @Price1, @Price2, @Price3, @Price4, @Price5,
                    @Price6, @Price7, @Price8, @Price9, @Price10,
                    @PriceIncl1, @PriceIncl2, @PriceIncl3, @PriceIncl4, @PriceIncl5,
                    @PriceIncl6, @PriceIncl7, @PriceIncl8, @PriceIncl9, @PriceIncl10,
                    @SpecialPriceExcl, @SpecialPriceIncl, @LastPurchaseAmount)";

                await using (var command = new MySqlCommand(storeSql, connection, transaction))
                {
                    command.Parameters.AddWithValue("@itemCode", itemCode);
                    command.Parameters.AddWithValue("@storeCode", storeCode);
                    command.Parameters.AddWithValue("@Description1", (object?)request.Description1 ?? DBNull.Value);
                    command.Parameters.AddWithValue("@Description2", (object?)request.Description2 ?? DBNull.Value);
                    command.Parameters.AddWithValue("@Barcode", (object?)request.Barcode ?? DBNull.Value);
                    command.Parameters.AddWithValue("@UnitSize", (object?)request.UnitSize ?? DBNull.Value);
                    command.Parameters.AddWithValue("@CommodityCode", (object?)request.CommodityCode ?? DBNull.Value);
                    command.Parameters.AddWithValue("@ItemClassification", (object?)request.ItemClassification ?? DBNull.Value);
                    command.Parameters.AddWithValue("@CategoryMain", (object?)request.CategoryMain ?? DBNull.Value);
                    command.Parameters.AddWithValue("@CategorySub", (object?)request.CategorySub ?? DBNull.Value);
                    command.Parameters.AddWithValue("@CategoryLast", (object?)request.CategoryLast ?? DBNull.Value);
                    command.Parameters.AddWithValue("@SalesTaxType", (object?)request.SalesTaxType ?? DBNull.Value);
                    command.Parameters.AddWithValue("@PurchaseTaxType", (object?)request.PurchaseTaxType ?? DBNull.Value);
                    command.Parameters.AddWithValue("@BinNumber", (object?)request.BinNumber ?? DBNull.Value);
                    command.Parameters.AddWithValue("@Supplier", (object?)request.Supplier ?? DBNull.Value);
                    command.Parameters.AddWithValue("@Blocked", (object?)request.Blocked ?? DBNull.Value);
                    command.Parameters.AddWithValue("@PhysicalItem", (object?)request.PhysicalItem ?? DBNull.Value);
                    command.Parameters.AddWithValue("@AllowTax", (object?)request.AllowTax ?? DBNull.Value);
                    command.Parameters.AddWithValue("@ReturnOnly", (object?)request.ReturnOnly ?? DBNull.Value);
                    command.Parameters.AddWithValue("@RecipeItem", (object?)request.RecipeItem ?? DBNull.Value);
                    command.Parameters.AddWithValue("@LotItem", (object?)request.LotItem ?? DBNull.Value);
                    command.Parameters.AddWithValue("@SerialItem", (object?)request.SerialItem ?? DBNull.Value);
                    command.Parameters.AddWithValue("@CommissionItem", (object?)request.CommissionItem ?? DBNull.Value);
                    command.Parameters.AddWithValue("@AllowFraction", request.AllowFraction);
                    command.Parameters.AddWithValue("@NetMass", (object?)request.NetMass ?? DBNull.Value);
                    command.Parameters.AddWithValue("@UnitWeight", (object?)request.UnitWeight ?? DBNull.Value);
                    command.Parameters.AddWithValue("@UnitLength", (object?)request.UnitLength ?? DBNull.Value);
                    command.Parameters.AddWithValue("@UnitWidth", (object?)request.UnitWidth ?? DBNull.Value);
                    command.Parameters.AddWithValue("@UnitHeight", (object?)request.UnitHeight ?? DBNull.Value);
                    command.Parameters.AddWithValue("@CbmPerUnit", (object?)request.CbmPerUnit ?? DBNull.Value);
                    command.Parameters.AddWithValue("@MinOrderQty", (object?)request.MinOrderQty ?? DBNull.Value);
                    command.Parameters.AddWithValue("@FullContainerQty", (object?)request.FullContainerQty ?? DBNull.Value);
                    command.Parameters.AddWithValue("@GroupNum", request.GroupNum.Trim());
                    command.Parameters.AddWithValue("@Price1", (object?)request.Price1 ?? DBNull.Value);
                    command.Parameters.AddWithValue("@Price2", (object?)request.Price2 ?? DBNull.Value);
                    command.Parameters.AddWithValue("@Price3", (object?)request.Price3 ?? DBNull.Value);
                    command.Parameters.AddWithValue("@Price4", (object?)request.Price4 ?? DBNull.Value);
                    command.Parameters.AddWithValue("@Price5", (object?)request.Price5 ?? DBNull.Value);
                    command.Parameters.AddWithValue("@Price6", (object?)request.Price6 ?? DBNull.Value);
                    command.Parameters.AddWithValue("@Price7", (object?)request.Price7 ?? DBNull.Value);
                    command.Parameters.AddWithValue("@Price8", (object?)request.Price8 ?? DBNull.Value);
                    command.Parameters.AddWithValue("@Price9", (object?)request.Price9 ?? DBNull.Value);
                    command.Parameters.AddWithValue("@Price10", (object?)request.Price10 ?? DBNull.Value);

                    // Inclusive selling prices belong to tblmultistoretrn.
                    command.Parameters.AddWithValue("@PriceIncl1", request.PriceIncl1);
                    command.Parameters.AddWithValue("@PriceIncl2", request.PriceIncl2);
                    command.Parameters.AddWithValue("@PriceIncl3", request.PriceIncl3);
                    command.Parameters.AddWithValue("@PriceIncl4", request.PriceIncl4);
                    command.Parameters.AddWithValue("@PriceIncl5", request.PriceIncl5);
                    command.Parameters.AddWithValue("@PriceIncl6", request.PriceIncl6);
                    command.Parameters.AddWithValue("@PriceIncl7", request.PriceIncl7);
                    command.Parameters.AddWithValue("@PriceIncl8", request.PriceIncl8);
                    command.Parameters.AddWithValue("@PriceIncl9", request.PriceIncl9);
                    command.Parameters.AddWithValue("@PriceIncl10", request.PriceIncl10);
                    command.Parameters.AddWithValue("@SpecialPriceExcl", request.SpecialPriceExcl);
                    command.Parameters.AddWithValue("@SpecialPriceIncl", request.SpecialPriceIncl);

                    command.Parameters.AddWithValue("@LastPurchaseAmount", (object?)request.LastPurchaseAmount ?? DBNull.Value);
                    await command.ExecuteNonQueryAsync(cancellationToken);
                }

                // Save recipe lines only when the caller supplied the Recipes
                // property. This prevents older clients that do not send recipes
                // from accidentally deleting existing recipe lines.
                if (request.Recipes != null)
                {
                    const string deleteRecipesSql = @"
                        DELETE FROM tblrecipelines
                        WHERE MainItem = @mainItem
                          AND Store = @store;";

                    await using (var deleteRecipesCommand =
                        new MySqlCommand(deleteRecipesSql, connection, transaction))
                    {
                        deleteRecipesCommand.Parameters.Add("@mainItem", MySqlDbType.VarChar, 20)
                            .Value = itemCode;

                        deleteRecipesCommand.Parameters.Add("@store", MySqlDbType.VarChar, 3)
                            .Value = storeCode;

                        await deleteRecipesCommand.ExecuteNonQueryAsync(cancellationToken);
                    }

                    const string insertRecipeSql = @"
                        INSERT INTO tblrecipelines
                            (MainItem, ItemCode, Quantity, Cost, Store)
                        VALUES
                            (@mainItem, @itemCode, @quantity, @cost, @store);";

                    foreach (var recipe in request.Recipes)
                    {
                        await using var recipeCommand =
                            new MySqlCommand(insertRecipeSql, connection, transaction);

                        recipeCommand.Parameters.Add("@mainItem", MySqlDbType.VarChar, 20)
                            .Value = itemCode;

                        recipeCommand.Parameters.Add("@itemCode", MySqlDbType.VarChar, 20)
                            .Value = recipe.ItemCode.Trim();

                        recipeCommand.Parameters.Add("@quantity", MySqlDbType.Decimal)
                            .Value = recipe.Quantity;

                        recipeCommand.Parameters.Add("@cost", MySqlDbType.Decimal)
                            .Value = recipe.Cost;

                        recipeCommand.Parameters.Add("@store", MySqlDbType.VarChar, 3)
                            .Value = storeCode;

                        await recipeCommand.ExecuteNonQueryAsync(cancellationToken);
                    }
                }

                var auditedProduct = await LegendSystems.API.Services.AuditTrailService.ReadProductAsync(
                    connection, transaction, itemCode, storeCode, cancellationToken)
                    ?? throw new InvalidOperationException("The saved product could not be audited.");
                await LegendSystems.API.Services.AuditTrailService.RecordProductAsync(connection, transaction, Scope,
                    storeCode, itemCode, HttpContext.TraceIdentifier, previousAuditProduct, auditedProduct, cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return Ok(new
                {
                    success = true,
                    action = inventoryExists ? "updated" : "created",
                    message = inventoryExists ? "Product updated successfully." : "Product created successfully.",
                    itemCode,
                    storeCode,
                    recipesSaved = request.Recipes?.Count
                });
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync(cancellationToken);
                _logger.LogError(ex, "Error saving product {ItemCode} for store {StoreCode}.", itemCode, storeCode);
                return StatusCode(500, new { success = false, message = "An error occurred while saving the product." });
            }
        }

    }

    public class SaveProductRequest
    {
        public string ItemCode { get; set; } = "";
        public string Description1 { get; set; } = "";
        public string Description2 { get; set; } = "";
        public string Barcode { get; set; } = "";
        public string UnitSize { get; set; } = "";
        public string CommodityCode { get; set; } = "";
        public string ItemClassification { get; set; } = "";
        public string? CategoryMain { get; set; }
        public string? CategorySub { get; set; }
        public string? CategoryLast { get; set; }
        public string? CategoryFour { get; set; }
        public string SalesTaxType { get; set; } = "";
        public string PurchaseTaxType { get; set; } = "";
        public string BinNumber { get; set; } = "";
        public string Supplier { get; set; } = "";
        public int Blocked { get; set; }
        public int PhysicalItem { get; set; }
        public int AllowTax { get; set; }
        public int ReturnOnly { get; set; }
        public int RecipeItem { get; set; }
        public int LotItem { get; set; }
        public int SerialItem { get; set; }
        public int CommissionItem { get; set; }
        public int AllowFraction { get; set; }
        public int Referral { get; set; }
        public decimal NetMass { get; set; }
        public decimal UnitWeight { get; set; }
        public decimal UnitLength { get; set; }
        public decimal UnitWidth { get; set; }
        public decimal UnitHeight { get; set; }
        public decimal CbmPerUnit { get; set; }
        public decimal MinOrderQty { get; set; }
        public decimal FullContainerQty { get; set; }
        public decimal Price1 { get; set; }
        public decimal Price2 { get; set; }
        public decimal Price3 { get; set; }
        public decimal Price4 { get; set; }
        public decimal Price5 { get; set; }
        public decimal Price6 { get; set; }
        public decimal Price7 { get; set; }
        public decimal Price8 { get; set; }
        public decimal Price9 { get; set; }
        public decimal Price10 { get; set; }
        public decimal PriceIncl1 { get; set; }
        public decimal PriceIncl2 { get; set; }
        public decimal PriceIncl3 { get; set; }
        public decimal PriceIncl4 { get; set; }
        public decimal PriceIncl5 { get; set; }
        public decimal PriceIncl6 { get; set; }
        public decimal PriceIncl7 { get; set; }
        public decimal PriceIncl8 { get; set; }
        public decimal PriceIncl9 { get; set; }
        public decimal PriceIncl10 { get; set; }
        public decimal SpecialPriceExcl { get; set; }
        public decimal SpecialPriceIncl { get; set; }
        public decimal LastPurchaseAmount { get; set; }
        public string StoreCode { get; set; } = "";
        public string GroupNum { get; set; } = "";

        // Null means recipe lines were not supplied (leave existing recipes unchanged).
        // An empty list means remove all recipe lines for this item and store.
        public List<SaveRecipeLineRequest>? Recipes { get; set; }
    }

    public class SaveRecipeLineRequest
    {
        public string ItemCode { get; set; } = "";
        public decimal Quantity { get; set; }
        public decimal Cost { get; set; }
    }
}
