using System.Threading.Tasks;
using LegendSystems.API.Database;
using MySqlConnector;

namespace LegendSystems.API.Database.Migrations
{
    public sealed class V064_AddStockAgingView : IDatabaseMigration, IDatabaseMigrationChecksum
    {
        public string Version => "064";
        public string Description => "Create stock aging inventory view";

        public async Task UpAsync(MySqlConnection connection)
        {
            await DatabaseMigrationService.ExecuteSqlAsync(connection, @"
DROP VIEW IF EXISTS vw_stock_aging;");

            await DatabaseMigrationService.ExecuteSqlAsync(connection, @"
CREATE VIEW vw_stock_aging AS
SELECT
    m.store_code AS StoreCode,
    m.item_code AS ItemCode,
    COALESCE(m.cost_this_13, 0) AS CostPrice,
    m.last_sale_date AS LastSaleDate,
    m.last_purchase_date AS LastPurchDate,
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
        + COALESCE(m.qty_buy_last, 0)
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
    ) AS QtyOnHand,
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
            + COALESCE(m.qty_buy_last, 0)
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
        ) * COALESCE(m.cost_this_13, 0)
    ) AS InventoryValue,
    CASE
        WHEN m.last_sale_date IS NULL THEN 9999
        ELSE DATEDIFF(CURDATE(), DATE(m.last_sale_date))
    END AS DaysSinceLastSale,
    CASE
        WHEN m.last_purchase_date IS NULL THEN 9999
        ELSE DATEDIFF(CURDATE(), DATE(m.last_purchase_date))
    END AS DaysSinceLastPurch,
    CASE
        WHEN m.last_purchase_date IS NULL THEN '180+'
        WHEN DATEDIFF(CURDATE(), DATE(m.last_purchase_date)) <= 30 THEN '0-30'
        WHEN DATEDIFF(CURDATE(), DATE(m.last_purchase_date)) <= 60 THEN '31-60'
        WHEN DATEDIFF(CURDATE(), DATE(m.last_purchase_date)) <= 90 THEN '61-90'
        WHEN DATEDIFF(CURDATE(), DATE(m.last_purchase_date)) <= 180 THEN '91-180'
        ELSE '180+'
    END AS AgeBucket,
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
            + COALESCE(m.qty_buy_last, 0)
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
        ) * COALESCE(m.cost_this_13, 0)
    ) AS AgeValue
FROM tblmultistoretrn m
ORDER BY
    CASE
        WHEN m.last_purchase_date IS NULL THEN 5
        WHEN DATEDIFF(CURDATE(), DATE(m.last_purchase_date)) <= 30 THEN 1
        WHEN DATEDIFF(CURDATE(), DATE(m.last_purchase_date)) <= 60 THEN 2
        WHEN DATEDIFF(CURDATE(), DATE(m.last_purchase_date)) <= 90 THEN 3
        WHEN DATEDIFF(CURDATE(), DATE(m.last_purchase_date)) <= 180 THEN 4
        ELSE 5
    END,
    m.item_code;");
        }

        public string ChecksumContent => @"
VERSION: 064
DESCRIPTION: Create stock aging inventory view.

- Drops and recreates vw_stock_aging in the selected company database.
- Calculates quantity on hand from opening, purchases, adjustments and sales.
- Calculates inventory value using cost_this_13.
- Assigns stock age buckets using last_purchase_date.
- Exposes store, item, dates, age metrics, inventory value and age value.
";
    }
}
