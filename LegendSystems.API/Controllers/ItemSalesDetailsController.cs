using Microsoft.AspNetCore.Mvc;
using LegendSystems.API.Authentication;
using Microsoft.AspNetCore.Authorization;
using MySqlConnector;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace LegendSystems.API.Controllers
{
    [ApiController]
    [Authorize]
    [Route("api/items/sales-details")]
    public sealed class ItemSalesDetailsController : ControllerBase
    {
        private readonly ILogger<ItemSalesDetailsController> _logger;

        public ItemSalesDetailsController(
            ILogger<ItemSalesDetailsController> logger)
        {
            _logger = logger;
        }

        private CompanyScope? Scope => HttpContext.Items[OperationalCompanySessions.ScopeItem] as CompanyScope;

        private bool Allowed(string permission) => Scope is { } scope &&
            scope.Permissions.TryGetValue(permission, out var value) && value == 1;

        [HttpPost]
        [CompanyOperation("POST", "item-sales-details-lookup", MaxBodyBytes = 65536)]
        public async Task<IActionResult> GetItemSalesDetails(
            [FromBody] ItemSalesDetailsRequestDto request,
            CancellationToken ct)
        {
            if (Scope is null) return Forbid();

            if (request == null ||
                string.IsNullOrWhiteSpace(request.ItemCode) ||
                string.IsNullOrWhiteSpace(request.StoreCode))
            {
                return BadRequest(new
                {
                    success = false,
                    message = "Item code and store code are required."
                });
            }

            if (request.PriceSet < 1 || request.PriceSet > 10)
            {
                return BadRequest(new
                {
                    success = false,
                    message = "PriceSet must be between 1 and 10."
                });
            }

            var typeTran = (request.TypeTran ?? "customer").Trim().ToLowerInvariant();
            if (typeTran != "customer" && typeTran != "supplier")
            {
                return BadRequest(new
                {
                    success = false,
                    message = "TypeTran must be 'customer' or 'supplier'."
                });
            }

            if (string.IsNullOrWhiteSpace(request.CustomerCode))
            {
                return BadRequest(new
                {
                    success = false,
                    message = typeTran == "supplier"
                        ? "SupplierCode is required."
                        : "CustomerCode is required."
                });
            }

            var itemCode = request.ItemCode.Trim();
            var storeCode = request.StoreCode.Trim();
            if (!Scope!.Stores.Contains(storeCode, StringComparer.Ordinal)) return Forbid();
            if (typeTran == "customer" ? !(Allowed("ERPTaxinvoice") || Allowed("ERPQuotation") || Allowed("ERPSalesOrder") || Allowed("ERPCreditNote") || Allowed("POSCashSales") || Allowed("POSCardSales") || Allowed("POSAccountSales") || Allowed("POSCreditNote")) : !(Allowed("ERPPurchaseOrder") || Allowed("ERPSupplierInvoice") || Allowed("ERPGRN") || Allowed("ERPReturnDebit"))) return Forbid();
            var partyCode = request.CustomerCode.Trim();
            var quantity = request.Quantity > 0m ? request.Quantity : 1m;
            var transactionDate = request.TransactionDate?.Date ?? DateTime.Today;

            // PriceSet is validated above, so this suffix is restricted to 1..10.
            var inclColumn = $"m.selling_incl_{request.PriceSet}";
            var exclColumn = $"m.selling_excl_{request.PriceSet}";

            try
            {
                await using var cn = await CompanyOperationalConnection.OpenAsync(HttpContext,
                    () => throw new InvalidOperationException("A central company session is required."), ct);

                // Load the item and the selected store's pricing.
                // Customer-specific quantity prices override special price, which
                // overrides the selected standard selling price.
                var pricingSql = $@"
                    SELECT
                        i.item_code AS ItemCode,
                        COALESCE(i.description_1, '') AS Description,
                        COALESCE(i.unit_size, '') AS UnitSize,
                        COALESCE(i.net_mass, 0) AS NetMass,
                        COALESCE(i.allow_tax, 0) AS AllowTax,
                        COALESCE(i.referral, 0) AS HasReferral,
                        COALESCE(i.sales_tax_type, '001') AS SalesTaxType,
                        COALESCE(i.purchase_tax_type, '001') AS PurchaseTaxType,
                        COALESCE(m.last_purchase_amnt, 0) AS LastPurchase,
                        COALESCE(m.cost_this_13, 0) AS Cost,

                        CASE
                            WHEN @typeTran = 'customer'
                             AND c.ID IS NOT NULL
                             AND c.qty1 > 0 AND c.qty1 <= @quantity
                             AND c.qty1 >= IF(c.qty2 > 0 AND c.qty2 <= @quantity, c.qty2, 0)
                             AND c.qty1 >= IF(c.qty3 > 0 AND c.qty3 <= @quantity, c.qty3, 0)
                                THEN COALESCE(c.incl_price_1, 0)
                            WHEN @typeTran = 'customer'
                             AND c.ID IS NOT NULL
                             AND c.qty2 > 0 AND c.qty2 <= @quantity
                             AND c.qty2 >= IF(c.qty1 > 0 AND c.qty1 <= @quantity, c.qty1, 0)
                             AND c.qty2 >= IF(c.qty3 > 0 AND c.qty3 <= @quantity, c.qty3, 0)
                                THEN COALESCE(c.incl_price_2, 0)
                            WHEN @typeTran = 'customer'
                             AND c.ID IS NOT NULL
                             AND c.qty3 > 0 AND c.qty3 <= @quantity
                             AND c.qty3 >= IF(c.qty1 > 0 AND c.qty1 <= @quantity, c.qty1, 0)
                             AND c.qty3 >= IF(c.qty2 > 0 AND c.qty2 <= @quantity, c.qty2, 0)
                                THEN COALESCE(c.incl_price_3, 0)
                            WHEN @transactionDate BETWEEN m.special_date_from AND m.special_date_to
                                THEN COALESCE(m.special_price_incl, 0)
                            ELSE COALESCE({inclColumn}, 0)
                        END AS SellingIncl,

                        CASE
                            WHEN @typeTran = 'customer'
                             AND c.ID IS NOT NULL
                             AND c.qty1 > 0 AND c.qty1 <= @quantity
                             AND c.qty1 >= IF(c.qty2 > 0 AND c.qty2 <= @quantity, c.qty2, 0)
                             AND c.qty1 >= IF(c.qty3 > 0 AND c.qty3 <= @quantity, c.qty3, 0)
                                THEN COALESCE(c.price1, 0)
                            WHEN @typeTran = 'customer'
                             AND c.ID IS NOT NULL
                             AND c.qty2 > 0 AND c.qty2 <= @quantity
                             AND c.qty2 >= IF(c.qty1 > 0 AND c.qty1 <= @quantity, c.qty1, 0)
                             AND c.qty2 >= IF(c.qty3 > 0 AND c.qty3 <= @quantity, c.qty3, 0)
                                THEN COALESCE(c.price2, 0)
                            WHEN @typeTran = 'customer'
                             AND c.ID IS NOT NULL
                             AND c.qty3 > 0 AND c.qty3 <= @quantity
                             AND c.qty3 >= IF(c.qty1 > 0 AND c.qty1 <= @quantity, c.qty1, 0)
                             AND c.qty3 >= IF(c.qty2 > 0 AND c.qty2 <= @quantity, c.qty2, 0)
                                THEN COALESCE(c.price3, 0)
                            WHEN @transactionDate BETWEEN m.special_date_from AND m.special_date_to
                                THEN COALESCE(m.special_price_excl, 0)
                            ELSE COALESCE({exclColumn}, 0)
                        END AS SellingExcl

                    FROM tblinventory i
                    INNER JOIN tblmultistoretrn m
                        ON m.item_code = i.item_code
                       AND m.store_code = @store
                    LEFT JOIN tblcustomerprices c
                        ON @typeTran = 'customer'
                       AND c.item_code = i.item_code
                       AND c.customer = @party
                       AND c.store = @store
                       AND (c.expiry_date IS NULL OR c.expiry_date >= @transactionDate)
                    WHERE i.item_code = @item
                    ORDER BY c.ID DESC
                    LIMIT 1;";

                string itemCodeResult = string.Empty;
                string description = string.Empty;
                string unitSize = string.Empty;
                decimal netMass = 0m;
                decimal lastPurchase = 0m;
                decimal cost = 0m;
                decimal sellingIncl = 0m;
                decimal sellingExcl = 0m;
                int allowTax = 0;
                int hasReferral = 0;
                string salesTaxType = "001";
                string purchaseTaxType = "001";

                await using (var cmd = new MySqlCommand(pricingSql, cn))
                {
                    cmd.Parameters.AddWithValue("@item", itemCode);
                    cmd.Parameters.AddWithValue("@store", storeCode);
                    cmd.Parameters.AddWithValue("@party", partyCode);
                    cmd.Parameters.AddWithValue("@quantity", quantity);
                    cmd.Parameters.AddWithValue("@transactionDate", transactionDate);
                    cmd.Parameters.AddWithValue("@typeTran", typeTran);

                    await using var rd = await cmd.ExecuteReaderAsync(ct);
                    if (!await rd.ReadAsync(ct))
                    {
                        return NotFound(new
                        {
                            success = false,
                            message = $"Item '{itemCode}' is not set up in store '{storeCode}'."
                        });
                    }

                    itemCodeResult = Convert.ToString(rd["ItemCode"]) ?? string.Empty;
                    description = Convert.ToString(rd["Description"]) ?? string.Empty;
                    unitSize = Convert.ToString(rd["UnitSize"]) ?? string.Empty;
                    netMass = Convert.ToDecimal(rd["NetMass"]);
                    allowTax = Convert.ToInt32(rd["AllowTax"]);
                    hasReferral = Convert.ToInt32(rd["HasReferral"]);
                    salesTaxType = Convert.ToString(rd["SalesTaxType"]) ?? "001";
                    purchaseTaxType = Convert.ToString(rd["PurchaseTaxType"]) ?? "001";
                    lastPurchase = Convert.ToDecimal(rd["LastPurchase"]);
                    cost = Convert.ToDecimal(rd["Cost"]);
                    sellingIncl = Convert.ToDecimal(rd["SellingIncl"]);
                    sellingExcl = Convert.ToDecimal(rd["SellingExcl"]);
                }

                // Match the legacy ERP tax-selection rule:
                // - Supplier transaction: use the item's purchase tax type.
                // - Customer transaction with customer TaxCode = '001': use the item's sales tax type.
                // - Otherwise: use the customer's own TaxCode.
                var taxCode = typeTran == "supplier" ? purchaseTaxType : salesTaxType;

                if (typeTran == "customer")
                {
                    const string customerTaxSql = @"
                        SELECT COALESCE(NULLIF(TRIM(TaxCode), ''), '001')
                        FROM tblcustomers
                        WHERE Code = @customerCode
                          AND Store = @store
                        LIMIT 1;";

                    await using (var customerTaxCmd = new MySqlCommand(customerTaxSql, cn))
                    {
                        customerTaxCmd.Parameters.AddWithValue("@customerCode", partyCode);
                        customerTaxCmd.Parameters.AddWithValue("@store", storeCode);

                        var customerTaxValue = await customerTaxCmd.ExecuteScalarAsync(ct);
                        var customerTaxCode = customerTaxValue == null || customerTaxValue == DBNull.Value
                            ? "001"
                            : Convert.ToString(customerTaxValue)?.Trim() ?? "001";

                        if (!string.Equals(customerTaxCode, "001", StringComparison.OrdinalIgnoreCase))
                            taxCode = customerTaxCode;
                    }
                }

                decimal taxRate = 0m;

                const string taxSql = @"
                    SELECT COALESCE(tax_value, 0)
                    FROM tbltaxtypes
                    WHERE TRIM(tax_code) = @taxCode
                    LIMIT 1;";

                await using (var taxCmd = new MySqlCommand(taxSql, cn))
                {
                    taxCmd.Parameters.AddWithValue("@taxCode", taxCode);
                    var taxValue = await taxCmd.ExecuteScalarAsync(ct);
                    if (taxValue != null && taxValue != DBNull.Value)
                        taxRate = Convert.ToDecimal(taxValue);
                }

                var vatValue = sellingExcl * taxRate / 100m;
                var vatValuePurchase = lastPurchase * taxRate / 100m;
                var grossProfit = sellingExcl == 0m
                    ? 0m
                    : ((sellingExcl - cost) / sellingExcl) * 100m;

                return Ok(new
                {
                    success = true,
                    data = new
                    {
                        itemCode = itemCodeResult,
                        description,
                        unitSize,
                        sellingExcl,
                        sellingIncl,
                        cost,
                        vatValue,
                        vatValuePur = vatValuePurchase,
                        netMass,
                        grossProfitPercent = grossProfit,
                        taxCode,
                        taxRate,
                        // tblinventory.allow_tax is bound to the UI checkbox labelled "VAT Exempt".
                        // Therefore 1 means exempt, while 0 means VAT must be charged.
                        allowTax = allowTax != 1,
                        hasReferral = hasReferral == 1,
                        lastPurchase
                    }
                });
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return StatusCode(499);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "Unable to load item sales details for item {ItemCode} in store {StoreCode}.",
                    itemCode, storeCode);

                return StatusCode(500, new
                {
                    success = false,
                    message = "Unable to load item sales details."
                });
            }
        }
    }

    public sealed class ItemSalesDetailsRequestDto
    {
        public string ItemCode { get; set; } = string.Empty;
        public string StoreCode { get; set; } = string.Empty;
        public string TypeTran { get; set; } = "customer";
        public string CustomerCode { get; set; } = string.Empty;
        public int PriceSet { get; set; } = 1;
        public DateTime? TransactionDate { get; set; }
        public decimal Quantity { get; set; } = 1m;
    }
}
