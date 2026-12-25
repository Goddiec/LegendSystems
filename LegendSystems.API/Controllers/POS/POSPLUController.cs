using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using MySqlConnector;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using LegendSystems.API.Authentication;
using System.Linq;

namespace LegendSystems.API.Controllers.POS
{
    [ApiController]
    [Route("api/pos/plu")]
    [Authorize]
    public class POSPLUController : ControllerBase, IAsyncActionFilter
    {
        private readonly ILogger<POSPLUController> _logger;

        public POSPLUController(ILogger<POSPLUController> logger)
        {
            _logger = logger;
        }

        [NonAction]
        public async Task OnActionExecutionAsync(
            ActionExecutingContext context, ActionExecutionDelegate next)
        {
            var scope = CompanyAssignedStores.Resolve(context.HttpContext);
            if (scope == null ||
                !(HasPermission(scope, "POSCashSales") || HasPermission(scope, "POSCardSales") ||
                  HasPermission(scope, "POSAccountSales") || HasPermission(scope, "POSCreditNote")))
            {
                context.Result = new StatusCodeResult(403);
                return;
            }

            await next();
        }

        private static bool HasPermission(CompanyScope scope, string permission)
        {
            return scope.Permissions.TryGetValue(permission, out var value) && value == 1;
        }

        private bool AllowsStore(string storeCode)
        {
            var scope = CompanyAssignedStores.Resolve(HttpContext);
            return scope != null && CompanyAssignedStores.Allows(scope, storeCode);
        }

        // GET: api/plu/categories?storeCode=001
        [HttpGet("categories")]
        [CompanyOperation("GET", "pos-plu-lookup", "storeCode", StoreQuery = "storeCode")]
        public async Task<IActionResult> GetCategories(
            [FromQuery] string storeCode,
            CancellationToken cancellationToken = default)
        {
            storeCode = (storeCode ?? "").Trim();
            if (storeCode.Length != 3)
                return BadRequest(new { success = false, message = "A valid 3-character store code is required." });
            if (!AllowsStore(storeCode))
                return StatusCode(403, new { success = false, message = "Store access denied." });

            const string sql = @"
                SELECT ID, COALESCE(code, '') AS Code, COALESCE(description, '') AS Description
                FROM tblinventorycategory
                ORDER BY description, code;";

            try
            {
                await using var connection = await CompanyOperationalConnection.OpenAsync(
                    HttpContext, () => throw new InvalidOperationException("A central company session is required."), cancellationToken);
                await using var command = new MySqlCommand(sql, connection);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);

                var categories = new List<object>();
                while (await reader.ReadAsync(cancellationToken))
                {
                    categories.Add(new
                    {
                        id = Convert.ToInt32(reader["ID"]),
                        code = reader["Code"]?.ToString() ?? "",
                        description = reader["Description"]?.ToString() ?? ""
                    });
                }

                return Ok(new { success = true, message = "PLU categories loaded successfully.", data = categories });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading PLU categories for store {StoreCode}", storeCode);
                return StatusCode(500, new { success = false, message = "An error occurred while loading PLU categories." });
            }
        }

        // GET: api/plu/lookup?itemCode=ITEM001&storeCode=001
        // Exact item-code lookup used by the POS Enter key.
        [HttpGet("lookup")]
        [CompanyOperation("GET", "pos-plu-lookup", "itemCode", "storeCode", StoreQuery = "storeCode")]
        public async Task<IActionResult> LookupItem(
            [FromQuery] string itemCode,
            [FromQuery] string storeCode,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(itemCode))
                return BadRequest(new { success = false, message = "Item code is required." });

            storeCode = (storeCode ?? "").Trim();
            if (storeCode.Length != 3)
                return BadRequest(new { success = false, message = "A valid 3-character store code is required." });
            if (!AllowsStore(storeCode))
                return StatusCode(403, new { success = false, message = "Store access denied." });

            const string sql = @"
                SELECT
                    i.item_code AS ItemCode,
                    COALESCE(i.description_1, '') AS Description,
                    COALESCE(i.category_main, '') AS CategoryCode,
                    COALESCE(c.description, '') AS CategoryDescription,
                    COALESCE(m.selling_incl_1, 0) AS SellingPrice,
                    COALESCE(m.store_code, '') AS StoreCode
                FROM tblinventory i
                INNER JOIN tblmultistoretrn m ON m.item_code = i.item_code
                LEFT JOIN tblinventorycategory c ON c.code = i.category_main
                WHERE (i.item_code = @itemCode OR i.barcode = @itemCode)
                  AND i.blocked = 0
                  AND m.hide_loop_pos = 0
                  AND m.store_code = @storeCode
                ORDER BY CASE WHEN i.item_code = @itemCode THEN 0 ELSE 1 END, i.item_code
                LIMIT 1;";

            try
            {
                await using var connection = await CompanyOperationalConnection.OpenAsync(
                    HttpContext, () => throw new InvalidOperationException("A central company session is required."), cancellationToken);

                await using var command = new MySqlCommand(sql, connection);
                command.Parameters.AddWithValue("@itemCode", itemCode.Trim());
                command.Parameters.AddWithValue("@storeCode", storeCode.Trim());

                await using var reader = await command.ExecuteReaderAsync(cancellationToken);

                if (!await reader.ReadAsync(cancellationToken))
                    return NotFound(new
                    {
                        success = false,
                        message = "Item not found or unavailable at this store."
                    });

                var item = new PLUItemDto
                {
                    ItemCode = reader["ItemCode"]?.ToString() ?? "",
                    Description = reader["Description"]?.ToString() ?? "",
                    CategoryCode = reader["CategoryCode"]?.ToString() ?? "",
                    CategoryDescription = reader["CategoryDescription"]?.ToString() ?? "",
                    SellingPrice = Convert.ToDecimal(reader["SellingPrice"]),
                    StoreCode = reader["StoreCode"]?.ToString() ?? ""
                };

                return Ok(new
                {
                    success = true,
                    message = "Item found successfully.",
                    data = item
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error looking up PLU item {ItemCode} for store {StoreCode}", itemCode, storeCode);
                return StatusCode(500, new
                {
                    success = false,
                    message = "An error occurred while looking up the PLU item."
                });
            }
        }

        // GET: api/plu/items?category=MAIN&storeCode=001&page=1&pageSize=100
        [HttpGet("items")]
        [CompanyOperation("GET", "pos-plu-lookup", "category", "storeCode", "page", "pageSize", StoreQuery = "storeCode")]
        public async Task<IActionResult> GetItemsByCategory(
            [FromQuery] string category,
            [FromQuery] string storeCode,
            [FromQuery] int page = 1,
            [FromQuery] int pageSize = 100,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(category))
                return BadRequest(new { success = false, message = "Category code is required." });
            storeCode = (storeCode ?? "").Trim();
            if (storeCode.Length != 3)
                return BadRequest(new { success = false, message = "A valid 3-character store code is required." });
            if (!AllowsStore(storeCode))
                return StatusCode(403, new { success = false, message = "Store access denied." });

            page = Math.Max(1, page);
            pageSize = Math.Clamp(pageSize, 1, 200);
            long offset = (long)(page - 1) * pageSize;

            const string countSql = @"
                SELECT COUNT(DISTINCT i.item_code)
                FROM tblinventory i
                INNER JOIN tblmultistoretrn m ON m.item_code = i.item_code
                WHERE i.category_main = @category
                  AND i.blocked = 0
                  AND m.hide_loop_pos = 0
                  AND m.store_code = @storeCode;";

            const string sql = @"
                SELECT
                    i.item_code AS ItemCode,
                    COALESCE(i.description_1, '') AS Description,
                    COALESCE(i.category_main, '') AS CategoryCode,
                    COALESCE(c.description, '') AS CategoryDescription,
                    COALESCE(m.selling_incl_1, 0) AS SellingPrice,
                    COALESCE(m.store_code, '') AS StoreCode
                FROM tblinventory i
                INNER JOIN tblmultistoretrn m ON m.item_code = i.item_code
                LEFT JOIN tblinventorycategory c ON c.code = i.category_main
                WHERE i.category_main = @category
                  AND i.blocked = 0
                  AND m.hide_loop_pos = 0
                  AND m.store_code = @storeCode
                ORDER BY i.description_1, i.item_code
                LIMIT @pageSize OFFSET @offset;";

            try
            {
                await using var connection = await CompanyOperationalConnection.OpenAsync(
                    HttpContext, () => throw new InvalidOperationException("A central company session is required."), cancellationToken);

                long totalRecords;
                await using (var countCommand = new MySqlCommand(countSql, connection))
                {
                    countCommand.Parameters.AddWithValue("@category", category.Trim());
                    countCommand.Parameters.AddWithValue("@storeCode", storeCode.Trim());
                    var countResult = await countCommand.ExecuteScalarAsync(cancellationToken);
                    totalRecords = countResult == null || countResult == DBNull.Value ? 0 : Convert.ToInt64(countResult);
                }

                var items = new List<PLUItemDto>();
                await using (var command = new MySqlCommand(sql, connection))
                {
                    command.Parameters.AddWithValue("@category", category.Trim());
                    command.Parameters.AddWithValue("@storeCode", storeCode.Trim());
                    command.Parameters.AddWithValue("@pageSize", pageSize);
                    command.Parameters.AddWithValue("@offset", offset);
                    await using var reader = await command.ExecuteReaderAsync(cancellationToken);

                    while (await reader.ReadAsync(cancellationToken))
                    {
                        items.Add(new PLUItemDto
                        {
                            ItemCode = reader["ItemCode"]?.ToString() ?? "",
                            Description = reader["Description"]?.ToString() ?? "",
                            CategoryCode = reader["CategoryCode"]?.ToString() ?? "",
                            CategoryDescription = reader["CategoryDescription"]?.ToString() ?? "",
                            SellingPrice = Convert.ToDecimal(reader["SellingPrice"]),
                            StoreCode = reader["StoreCode"]?.ToString() ?? ""
                        });
                    }
                }

                long totalPages = (long)Math.Ceiling(totalRecords / (double)pageSize);
                return Ok(new
                {
                    success = true,
                    message = "PLU items loaded successfully.",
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
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading PLU items for category {Category}, store {StoreCode}", category, storeCode);
                return StatusCode(500, new { success = false, message = "An error occurred while loading PLU items." });
            }
        }
    }

    public class PLUItemDto
    {
        public string ItemCode { get; set; } = "";
        public string Description { get; set; } = "";
        public string CategoryCode { get; set; } = "";
        public string CategoryDescription { get; set; } = "";
        public decimal SellingPrice { get; set; }
        public string StoreCode { get; set; } = "";
    }
}
