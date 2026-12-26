using LegendSystems.API.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using MySqlConnector;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;


namespace LegendSystems.API.Controllers
{
    [ApiController]
    [Route("api/productlinking")]
    [Authorize]
    public class ProductLinkingController : ControllerBase, IAsyncActionFilter
    {
        private readonly ILogger<ProductLinkingController> _logger;

        public ProductLinkingController(
            ILogger<ProductLinkingController> logger)
        {
            _logger = logger;
        }

        private CompanyScope Scope =>
            HttpContext.Items[OperationalCompanySessions.ScopeItem] as CompanyScope
            ?? throw new InvalidOperationException("A central company session is required.");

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

        public sealed class StoreItemSaveRequestDto
        {
            public string ItemCode { get; set; } = string.Empty;
            public List<string> StoreCodes { get; set; } = new();
        }

        public sealed class StoreItemRequestDto
        {
            public string ItemCode { get; set; } = string.Empty;
        }

        public sealed class StoreItemStatusDto
        {
            public string StoreCode { get; set; } = string.Empty;
            public string StoreDescription { get; set; } = string.Empty;
            public bool HasItem { get; set; }
        }

        // GET/POST: api/productlinking/linkstore-list
        // Returns every store and indicates whether the item is already linked.
        [HttpGet("linkstore-list")]
        [CompanyOperation("GET", "ERPEditItem", "itemCode")]
        public Task<IActionResult> GetStoreLinks([FromQuery] string itemCode, CancellationToken cancellationToken) =>
            ReadStoreLinks(itemCode, cancellationToken);

        [HttpPost("linkstore-list")]
        [CompanyOperation("POST", "ERPEditItem", MaxBodyBytes = 65536)]
        public Task<IActionResult> CashierList(
            [FromBody] StoreItemRequestDto request,
            CancellationToken cancellationToken) => ReadStoreLinks(request?.ItemCode, cancellationToken);

        private async Task<IActionResult> ReadStoreLinks(string? requestedItemCode, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(requestedItemCode))
            {
                return BadRequest(new
                {
                    success = false,
                    message = "ItemCode is required."
                });
            }

            var itemCode = requestedItemCode.Trim();
            try
            {
                const string sql = @"
                    SELECT
                        s.code AS StoreCode,
                        CASE
                            WHEN s.alias IS NULL OR TRIM(s.alias) = ''
                                THEN s.description
                            ELSE s.alias
                        END AS StoreDescription,
                        CASE
                            WHEN t.item_code IS NULL THEN 0
                            ELSE 1
                        END AS HasItem
                    FROM tblmultistore s
                    LEFT JOIN tblmultistoretrn t
                        ON t.store_code = s.code
                       AND t.item_code = @itemCode
                    WHERE s.description <> ''
                      AND s.code IN (SELECT code FROM JSON_TABLE(@AssignedStores, '$[*]' COLUMNS(code VARCHAR(64) PATH '$')) AS assigned)
                    ORDER BY s.code;";

                var stores = new List<StoreItemStatusDto>();

                var scope = Scope;
                await using var connection = await OpenConnectionAsync(cancellationToken);

                await using var command = new MySqlCommand(sql, connection);
                command.Parameters.AddWithValue("@itemCode", itemCode);
                command.Parameters.AddWithValue("@AssignedStores", System.Text.Json.JsonSerializer.Serialize(scope.Stores));

                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    var storeCode = reader["StoreCode"]?.ToString() ?? string.Empty;
                    if (!scope.Stores.Contains(storeCode.Trim(), StringComparer.Ordinal)) continue;
                    stores.Add(new StoreItemStatusDto
                    {
                        StoreCode = storeCode,
                        StoreDescription = reader["StoreDescription"]?.ToString() ?? string.Empty,
                        HasItem = Convert.ToInt32(reader["HasItem"]) == 1
                    });
                }

                return Ok(new
                {
                    success = true,
                    data = stores
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading store-link status for item {ItemCode}.", itemCode);
                return StatusCode(500, new
                {
                    success = false,
                    message = "An error occurred while loading the store list."
                });
            }
        }

        // POST: api/productlinking/store-item-save
        // Copies the store-specific pricing/cost template from store 001
        // into each selected store that does not already contain the item.
        [HttpPost("store-item-save")]
        [CompanyOperation("POST", "ERPEditItem", MaxBodyBytes = 65536)]
        public async Task<IActionResult> SaveStores(
            [FromBody] StoreItemSaveRequestDto request,
            CancellationToken cancellationToken)
        {
            if (request == null)
                return BadRequest(new { success = false, message = "Request is required." });

            var itemCode = (request.ItemCode ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(itemCode))
                return BadRequest(new { success = false, message = "Item code is required." });

            var storeCodes = (request.StoreCodes ?? new List<string>())
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Select(x => x.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (storeCodes.Count == 0)
                return BadRequest(new { success = false, message = "Select at least one store." });

            if (storeCodes.Any(x => x.Length != 3))
                return BadRequest(new { success = false, message = "One or more store codes are invalid." });

            if (!Scope.Permissions.TryGetValue("ERPEditSellingPrice", out var pricePermission) || pricePermission != 1 ||
                !Scope.Stores.Contains("001", StringComparer.Ordinal) ||
                storeCodes.Any(code => !Scope.Stores.Contains(code, StringComparer.Ordinal)))
                return StatusCode(403, new { success = false, message = "Pricing permission and access to the source and destination stores are required." });

            await using var connection = await OpenConnectionAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

            try
            {
                const string sourceSql = @"
                    SELECT store_code
                    FROM tblmultistoretrn
                    WHERE item_code = @itemCode
                      AND store_code = '001' FOR UPDATE;";

                await using (var sourceCommand = new MySqlCommand(sourceSql, connection, transaction))
                {
                    sourceCommand.Parameters.AddWithValue("@itemCode", itemCode);
                    int sourceCount = 0;
                    await using (var reader = await sourceCommand.ExecuteReaderAsync(cancellationToken))
                        while (await reader.ReadAsync(cancellationToken)) sourceCount++;
                    if (sourceCount > 1)
                        return Conflict(new { success = false, message = "Duplicate source store records." });

                    if (sourceCount == 0)
                    {
                        await transaction.RollbackAsync(cancellationToken);
                        return NotFound(new
                        {
                            success = false,
                            message = "The item does not have a store 001 record. Store 001 is required as the pricing and cost template."
                        });
                    }
                }

                const string existsSql = @"
                    SELECT COUNT(*)
                    FROM tblmultistoretrn
                    WHERE item_code = @itemCode
                      AND store_code = @storeCode;";

                const string insertSql = @"
                    INSERT INTO tblmultistoretrn
                    (
                        item_code, store_code, group_num,
                        selling_incl_1, selling_incl_2, selling_incl_3,
                        selling_incl_4, selling_incl_5, selling_incl_6,
                        selling_incl_7, selling_incl_8, selling_incl_9,
                        selling_incl_10,
                        selling_excl_1, selling_excl_2, selling_excl_3,
                        selling_excl_4, selling_excl_5, selling_excl_6,
                        selling_excl_7, selling_excl_8, selling_excl_9,
                        selling_excl_10,
                        special_price_incl, special_price_excl,
                        cost_this_01, cost_this_02, cost_this_03,
                        cost_this_04, cost_this_05, cost_this_06,
                        cost_this_07, cost_this_08, cost_this_09,
                        cost_this_10, cost_this_11, cost_this_12,
                        cost_this_13
                    )
                    SELECT
                        @itemCode, @storeCode, group_num,
                        selling_incl_1, selling_incl_2, selling_incl_3,
                        selling_incl_4, selling_incl_5, selling_incl_6,
                        selling_incl_7, selling_incl_8, selling_incl_9,
                        selling_incl_10,
                        selling_excl_1, selling_excl_2, selling_excl_3,
                        selling_excl_4, selling_excl_5, selling_excl_6,
                        selling_excl_7, selling_excl_8, selling_excl_9,
                        selling_excl_10,
                        special_price_incl, special_price_excl,
                        cost_this_01, cost_this_02, cost_this_03,
                        cost_this_04, cost_this_05, cost_this_06,
                        cost_this_07, cost_this_08, cost_this_09,
                        cost_this_10, cost_this_11, cost_this_12,
                        cost_this_13
                    FROM tblmultistoretrn
                    WHERE item_code = @itemCode
                      AND store_code = '001'
                    LIMIT 1;";

                int inserted = 0;
                int skipped = 0;

                foreach (var storeCode in storeCodes)
                {
                    await using (var storeCommand = new MySqlCommand(
                        "SELECT COUNT(*) FROM tblmultistore WHERE code=@storeCode", connection, transaction))
                    {
                        storeCommand.Parameters.AddWithValue("@storeCode", storeCode);
                        if (Convert.ToInt32(await storeCommand.ExecuteScalarAsync(cancellationToken)) != 1)
                            return Conflict(new { success = false, message = "Destination store is missing or duplicated." });
                    }
                    await using (var existsCommand =
                        new MySqlCommand(existsSql, connection, transaction))
                    {
                        existsCommand.Parameters.AddWithValue("@itemCode", itemCode);
                        existsCommand.Parameters.AddWithValue("@storeCode", storeCode);

                        var exists = Convert.ToInt32(
                            await existsCommand.ExecuteScalarAsync(cancellationToken));

                        if (exists > 0)
                        {
                            skipped++;
                            continue;
                        }
                    }

                    await using (var insertCommand =
                        new MySqlCommand(insertSql, connection, transaction))
                    {
                        insertCommand.Parameters.AddWithValue("@itemCode", itemCode);
                        insertCommand.Parameters.AddWithValue("@storeCode", storeCode);

                        inserted += await insertCommand.ExecuteNonQueryAsync(cancellationToken);
                    }
                }

                await transaction.CommitAsync(cancellationToken);

                return Ok(new
                {
                    success = true,
                    message = "Store item processing completed.",
                    itemCode,
                    inserted,
                    skipped
                });
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync(cancellationToken);
                _logger.LogError(ex, "Error linking item {ItemCode} to stores.", itemCode);

                return StatusCode(500, new
                {
                    success = false,
                    message = "An error occurred while linking the item to stores."
                });
            }
        }
    }
}
