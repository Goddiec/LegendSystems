using LegendSystems.API.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;
using System.Data;

namespace LegendSystems.API.Controllers
{
    [ApiController]
    [Route("api/items/global-stock-qty")]
    [Authorize]
    public sealed class GlobalStockQtyController : ControllerBase
    {
        private readonly ILogger<GlobalStockQtyController> _logger;

        public GlobalStockQtyController(
            ILogger<GlobalStockQtyController> logger)
        {
            _logger = logger;
        }

        // GET: api/items/global-stock-qty/{itemCode}
        // Returns the stock, purchase, adjustment and sales information
        // for the selected item across all stores.
        [HttpGet("{itemCode}")]
        [CompanyOperation("GET", "ERPEditItem")]
        public async Task<IActionResult> GetGlobalStockQty(
            string itemCode,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(itemCode))
            {
                return BadRequest(new
                {
                    success = false,
                    message = "ItemCode is required."
                });
            }

            var scope = HttpContext.Items[OperationalCompanySessions.ScopeItem] as CompanyScope;
            if (scope is null || !scope.Permissions.TryGetValue("ERPEditItem", out var permission) || permission != 1)
                return StatusCode(403, new { success = false, message = "Access denied." });

            itemCode = itemCode.Trim();

            try
            {
                string sql = @"
                    SELECT
                        CONCAT(m.store_code, ' - ', s.description) AS Store,
                        c.description AS Category,
                        i.description_1 AS ItemDesc,

                        (
                            COALESCE(m.qty_buy_this_01, 0) + COALESCE(m.qty_buy_this_02, 0) +
                            COALESCE(m.qty_buy_this_03, 0) + COALESCE(m.qty_buy_this_04, 0) +
                            COALESCE(m.qty_buy_this_05, 0) + COALESCE(m.qty_buy_this_06, 0) +
                            COALESCE(m.qty_buy_this_07, 0) + COALESCE(m.qty_buy_this_08, 0) +
                            COALESCE(m.qty_buy_this_09, 0) + COALESCE(m.qty_buy_this_10, 0) +
                            COALESCE(m.qty_buy_this_11, 0) + COALESCE(m.qty_buy_this_12, 0) +
                            COALESCE(m.qty_buy_this_13, 0) + COALESCE(m.qty_buy_last, 0)
                        ) AS QtyBuy,

                        (
                            COALESCE(m.qty_adjust_this_01, 0) + COALESCE(m.qty_adjust_this_02, 0) +
                            COALESCE(m.qty_adjust_this_03, 0) + COALESCE(m.qty_adjust_this_04, 0) +
                            COALESCE(m.qty_adjust_this_05, 0) + COALESCE(m.qty_adjust_this_06, 0) +
                            COALESCE(m.qty_adjust_this_07, 0) + COALESCE(m.qty_adjust_this_08, 0) +
                            COALESCE(m.qty_adjust_this_09, 0) + COALESCE(m.qty_adjust_this_10, 0) +
                            COALESCE(m.qty_adjust_this_11, 0) + COALESCE(m.qty_adjust_this_12, 0) +
                            COALESCE(m.qty_adjust_this_13, 0) + COALESCE(m.qty_adjust_last, 0)
                        ) AS QtyAdjust,

                        (
                            COALESCE(m.qty_sell_this_01, 0) + COALESCE(m.qty_sell_this_02, 0) +
                            COALESCE(m.qty_sell_this_03, 0) + COALESCE(m.qty_sell_this_04, 0) +
                            COALESCE(m.qty_sell_this_05, 0) + COALESCE(m.qty_sell_this_06, 0) +
                            COALESCE(m.qty_sell_this_07, 0) + COALESCE(m.qty_sell_this_08, 0) +
                            COALESCE(m.qty_sell_this_09, 0) + COALESCE(m.qty_sell_this_10, 0) +
                            COALESCE(m.qty_sell_this_11, 0) + COALESCE(m.qty_sell_this_12, 0) +
                            COALESCE(m.qty_sell_this_13, 0) + COALESCE(m.qty_sell_last, 0)
                        ) AS QtySell,

                        CASE
                            WHEN COALESCE(i.physical_item, 0) = 0 THEN 0
                            ELSE
                                COALESCE(m.opening_qty, 0)
                                + COALESCE(m.qty_buy_this_01, 0) + COALESCE(m.qty_buy_this_02, 0)
                                + COALESCE(m.qty_buy_this_03, 0) + COALESCE(m.qty_buy_this_04, 0)
                                + COALESCE(m.qty_buy_this_05, 0) + COALESCE(m.qty_buy_this_06, 0)
                                + COALESCE(m.qty_buy_this_07, 0) + COALESCE(m.qty_buy_this_08, 0)
                                + COALESCE(m.qty_buy_this_09, 0) + COALESCE(m.qty_buy_this_10, 0)
                                + COALESCE(m.qty_buy_this_11, 0) + COALESCE(m.qty_buy_this_12, 0)
                                + COALESCE(m.qty_buy_this_13, 0) + COALESCE(m.qty_buy_last, 0)
                                + COALESCE(m.qty_adjust_this_01, 0) + COALESCE(m.qty_adjust_this_02, 0)
                                + COALESCE(m.qty_adjust_this_03, 0) + COALESCE(m.qty_adjust_this_04, 0)
                                + COALESCE(m.qty_adjust_this_05, 0) + COALESCE(m.qty_adjust_this_06, 0)
                                + COALESCE(m.qty_adjust_this_07, 0) + COALESCE(m.qty_adjust_this_08, 0)
                                + COALESCE(m.qty_adjust_this_09, 0) + COALESCE(m.qty_adjust_this_10, 0)
                                + COALESCE(m.qty_adjust_this_11, 0) + COALESCE(m.qty_adjust_this_12, 0)
                                + COALESCE(m.qty_adjust_this_13, 0) + COALESCE(m.qty_adjust_last, 0)
                                - (
                                    COALESCE(m.qty_sell_this_01, 0) + COALESCE(m.qty_sell_this_02, 0)
                                    + COALESCE(m.qty_sell_this_03, 0) + COALESCE(m.qty_sell_this_04, 0)
                                    + COALESCE(m.qty_sell_this_05, 0) + COALESCE(m.qty_sell_this_06, 0)
                                    + COALESCE(m.qty_sell_this_07, 0) + COALESCE(m.qty_sell_this_08, 0)
                                    + COALESCE(m.qty_sell_this_09, 0) + COALESCE(m.qty_sell_this_10, 0)
                                    + COALESCE(m.qty_sell_this_11, 0) + COALESCE(m.qty_sell_this_12, 0)
                                    + COALESCE(m.qty_sell_this_13, 0) + COALESCE(m.qty_sell_last, 0)
                                )
                        END AS OnHand,

                        COALESCE(m.cost_this_13, 0) AS Cost,

                        (
                            COALESCE(m.amnt_sell_this_01, 0) + COALESCE(m.amnt_sell_this_02, 0) +
                            COALESCE(m.amnt_sell_this_03, 0) + COALESCE(m.amnt_sell_this_04, 0) +
                            COALESCE(m.amnt_sell_this_05, 0) + COALESCE(m.amnt_sell_this_06, 0) +
                            COALESCE(m.amnt_sell_this_07, 0) + COALESCE(m.amnt_sell_this_08, 0) +
                            COALESCE(m.amnt_sell_this_09, 0) + COALESCE(m.amnt_sell_this_10, 0) +
                            COALESCE(m.amnt_sell_this_11, 0) + COALESCE(m.amnt_sell_this_12, 0) +
                            COALESCE(m.amnt_sell_this_13, 0) + COALESCE(m.amt_sell_last, 0)
                        ) AS AmountSell,

                        COALESCE(m.last_sale_date, '2000-01-01') AS LastSaleDate,
                        COALESCE(m.last_purchase_date, '2000-01-01') AS LastPurchaseDate,
                        COALESCE(m.last_purchase_amnt, 0) AS LastPurchaseAmount

                    FROM tblmultistoretrn m
                    INNER JOIN tblinventory i
                        ON m.item_code = i.item_code
                    INNER JOIN tblmultistore s
                        ON m.store_code = s.code
                    LEFT JOIN tblinventorycategory c
                        ON i.category_main = c.code
                    WHERE m.item_code = @itemCode
                    ORDER BY m.store_code;";

                var lines = new List<GlobalStockQtyLineDto>();
                string description = string.Empty;
                string category = string.Empty;

                var stores = scope.Stores.ToArray();
                var predicate = stores.Length == 0 ? "1 = 0" :
                    "m.store_code IN (" + string.Join(",", stores.Select((_, index) => "@store" + index)) + ")";
                sql = sql.Replace("ORDER BY m.store_code;", "AND " + predicate + " ORDER BY m.store_code;");

                await using var connection = await CompanyOperationalConnection.OpenAsync(
                    HttpContext, () => throw new InvalidOperationException("A validated company scope is required."), cancellationToken);

                await using var command = new MySqlCommand(sql, connection);
                command.Parameters.Add("@itemCode", MySqlDbType.VarChar).Value = itemCode;

                for (int index = 0; index < stores.Length; index++)
                    command.Parameters.AddWithValue("@store" + index, stores[index]);

                await using var reader = await command.ExecuteReaderAsync(cancellationToken);

                while (await reader.ReadAsync(cancellationToken))
                {
                    if (string.IsNullOrWhiteSpace(description))
                        description = ReadString(reader, "ItemDesc");

                    if (string.IsNullOrWhiteSpace(category))
                        category = ReadString(reader, "Category");

                    lines.Add(new GlobalStockQtyLineDto
                    {
                        Store = ReadString(reader, "Store"),
                        QtyBuy = ReadDecimal(reader, "QtyBuy"),
                        QtyAdjust = ReadDecimal(reader, "QtyAdjust"),
                        QtySell = ReadDecimal(reader, "QtySell"),
                        OnHand = ReadDecimal(reader, "OnHand"),
                        Cost = ReadDecimal(reader, "Cost"),
                        AmountSell = ReadDecimal(reader, "AmountSell"),
                        LastSaleDate = ReadNullableDate(reader, "LastSaleDate"),
                        LastPurchaseDate = ReadNullableDate(reader, "LastPurchaseDate"),
                        LastPurchaseAmount = ReadDecimal(reader, "LastPurchaseAmount")
                    });
                }

                var result = new GlobalStockQtyResponseDto
                {
                    ItemCode = itemCode,
                    Description = description,
                    Category = category,
                    Lines = lines,
                    TotalQtyBuy = lines.Sum(x => x.QtyBuy),
                    TotalQtyAdjust = lines.Sum(x => x.QtyAdjust),
                    TotalQtySell = lines.Sum(x => x.QtySell),
                    TotalOnHand = lines.Sum(x => x.OnHand),
                    TotalAmountSell = lines.Sum(x => x.AmountSell)
                };

                return Ok(new
                {
                    success = true,
                    data = result
                });
            }
            catch (OperationCanceledException)
            {
                return StatusCode(499, new
                {
                    success = false,
                    message = "The request was cancelled."
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "Error loading global stock quantities for item {ItemCode}.",
                    itemCode);

                return StatusCode(500, new
                {
                    success = false,
                    message = "An error occurred while loading global stock quantities."
                });
            }
        }

        private static string ReadString(MySqlDataReader reader, string column)
        {
            int ordinal = reader.GetOrdinal(column);
            return reader.IsDBNull(ordinal)
                ? string.Empty
                : Convert.ToString(reader.GetValue(ordinal)) ?? string.Empty;
        }

        private static decimal ReadDecimal(MySqlDataReader reader, string column)
        {
            int ordinal = reader.GetOrdinal(column);
            return reader.IsDBNull(ordinal)
                ? 0m
                : Convert.ToDecimal(reader.GetValue(ordinal));
        }

        private static DateTime? ReadNullableDate(MySqlDataReader reader, string column)
        {
            int ordinal = reader.GetOrdinal(column);
            if (reader.IsDBNull(ordinal))
                return null;

            var value = reader.GetValue(ordinal);
            if (value is DateTime date)
                return date;

            return DateTime.TryParse(Convert.ToString(value), out var parsed)
                ? parsed
                : null;
        }
    }

    public sealed class GlobalStockQtyResponseDto
    {
        public string ItemCode { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string Category { get; set; } = string.Empty;
        public List<GlobalStockQtyLineDto> Lines { get; set; } = new();
        public decimal TotalQtyBuy { get; set; }
        public decimal TotalQtyAdjust { get; set; }
        public decimal TotalQtySell { get; set; }
        public decimal TotalOnHand { get; set; }
        public decimal TotalAmountSell { get; set; }
    }

    public sealed class GlobalStockQtyLineDto
    {
        public string Store { get; set; } = string.Empty;
        public decimal QtyBuy { get; set; }
        public decimal QtyAdjust { get; set; }
        public decimal QtySell { get; set; }
        public decimal OnHand { get; set; }
        public decimal Cost { get; set; }
        public decimal AmountSell { get; set; }
        public DateTime? LastSaleDate { get; set; }
        public DateTime? LastPurchaseDate { get; set; }
        public decimal LastPurchaseAmount { get; set; }
    }
}
