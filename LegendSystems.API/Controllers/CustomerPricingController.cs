using LegendSystems.API.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;

namespace LegendSystems.API.Controllers
{
    [ApiController]
    [Route("api/customerpricing")]
    [Authorize]
    public sealed class CustomerPricingController : ControllerBase
    {
        private readonly ILogger<CustomerPricingController> _logger;

        public CustomerPricingController(
            ILogger<CustomerPricingController> logger)
        {
            _logger = logger;
        }

        private CompanyScope? CurrentScope =>
            HttpContext.Items[OperationalCompanySessions.ScopeItem] as CompanyScope;

        private bool AllowsStore(string? store) => CurrentScope is { } scope &&
            !string.IsNullOrWhiteSpace(store) && scope.Stores.Contains(store.Trim(), StringComparer.Ordinal);

        private Task<MySqlConnection> OpenCompanyAsync(CancellationToken ct) =>
            CompanyOperationalConnection.OpenAsync(HttpContext,
                () => throw new InvalidOperationException("A validated company scope is required."), ct);

        private IActionResult HandleError(Exception ex, string operation)
        {
            if (ex is OperationCanceledException && HttpContext.RequestAborted.IsCancellationRequested)
                return StatusCode(499);
            _logger.LogError(ex, "Customer pricing API failed while attempting to {Operation}.", operation);
            return StatusCode(500, new { success = false, message = $"Unable to {operation}. Check the API log for details." });
        }

        // GET api/customerpricing/items?customer=MAS003&store=001
        [HttpGet("items")]
        [CompanyOperation("GET", "ERPCustomerDicount", "customer", "store", StoreQuery = "store")]
        public async Task<IActionResult> GetCustomerPriceItems(
            [FromQuery] string customer,
            [FromQuery] string store,
            CancellationToken ct)
        {
            if (CurrentScope is null) return Forbid();
            if (string.IsNullOrWhiteSpace(customer) || string.IsNullOrWhiteSpace(store))
                return BadRequest(new { success = false, message = "Customer and store are required." });

            if (!AllowsStore(store)) return Forbid();

            const string sql = @"
SELECT
    c.item_code AS ItemCode,
    i.description_1 AS Description,
    c.expiry_date AS ExpiryDate,
    c.qty1 AS Qty1,
    c.price1 AS Price1,
    c.qty2 AS Qty2,
    c.price2 AS Price2,
    c.qty3 AS Qty3,
    c.price3 AS Price3
FROM tblcustomerprices c
JOIN tblinventory i ON c.item_code = i.item_code
WHERE c.customer = @customer
  AND c.Store = @store
ORDER BY c.ID;";

            try
            {
                await using var connection = await OpenCompanyAsync(ct);
                await using var command = new MySqlCommand(sql, connection);
                command.Parameters.AddWithValue("@customer", customer.Trim());
                command.Parameters.AddWithValue("@store", store.Trim());

                var items = new List<CustomerPriceItemDto>();
                await using var reader = await command.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                {
                    items.Add(new CustomerPriceItemDto
                    {
                        ItemCode = ReadString(reader, "ItemCode"),
                        Description = ReadString(reader, "Description"),
                        ExpiryDate = ReadDate(reader, "ExpiryDate"),
                        Qty1 = ReadDecimal(reader, "Qty1"),
                        Price1 = ReadDecimal(reader, "Price1"),
                        Qty2 = ReadDecimal(reader, "Qty2"),
                        Price2 = ReadDecimal(reader, "Price2"),
                        Qty3 = ReadDecimal(reader, "Qty3"),
                        Price3 = ReadDecimal(reader, "Price3")
                    });
                }

                return Ok(new { success = true, data = items });
            }
            catch (Exception ex) { return HandleError(ex, "load customer price items"); }
        }

        // GET api/customerpricing/item-details/{itemCode}
        [HttpGet("item-details/{itemCode}")]
        [CompanyOperation("GET", "ERPCustomerDicount", "store", StoreQuery = "store")]
        public async Task<IActionResult> GetItemDetails(string itemCode, [FromQuery] string store, CancellationToken ct)
        {
            if (CurrentScope is null) return Forbid();
            if (!AllowsStore(store)) return Forbid();

            const string sql = @"
SELECT
    m.item_code AS ItemCode,
    i.description_1 AS Description,
    m.last_purchase_amnt AS LastCost,
    m.cost_this_13 AS AvgCost,
    m.selling_excl_1 AS Price1,
    m.selling_excl_2 AS Price2,
    m.selling_excl_3 AS Price3,
    m.selling_excl_4 AS Price4,
    m.selling_excl_5 AS Price5,
    m.selling_excl_6 AS Price6,
    m.selling_excl_7 AS Price7,
    m.selling_excl_8 AS Price8,
    m.selling_excl_9 AS Price9,
    m.selling_excl_10 AS Price10
FROM tblmultistoretrn m
JOIN tblinventory i ON m.item_code = i.item_code
WHERE m.item_code = @itemCode AND m.store_code = @store
LIMIT 1;";

            try
            {
                await using var connection = await OpenCompanyAsync(ct);
                await using var command = new MySqlCommand(sql, connection);
                command.Parameters.AddWithValue("@itemCode", itemCode);
                command.Parameters.AddWithValue("@store", store.Trim());
                await using var reader = await command.ExecuteReaderAsync(ct);

                if (!await reader.ReadAsync(ct))
                    return NotFound(new { success = false, message = "Item not found." });

                var item = new CustomerPriceItemDetailsDto
                {
                    ItemCode = ReadString(reader, "ItemCode"),
                    Description = ReadString(reader, "Description"),
                    LastCost = ReadDecimal(reader, "LastCost"),
                    AvgCost = ReadDecimal(reader, "AvgCost"),
                    Price1 = ReadDecimal(reader, "Price1"),
                    Price2 = ReadDecimal(reader, "Price2"),
                    Price3 = ReadDecimal(reader, "Price3"),
                    Price4 = ReadDecimal(reader, "Price4"),
                    Price5 = ReadDecimal(reader, "Price5"),
                    Price6 = ReadDecimal(reader, "Price6"),
                    Price7 = ReadDecimal(reader, "Price7"),
                    Price8 = ReadDecimal(reader, "Price8"),
                    Price9 = ReadDecimal(reader, "Price9"),
                    Price10 = ReadDecimal(reader, "Price10")
                };

                return Ok(new { success = true, data = item });
            }
            catch (Exception ex) { return HandleError(ex, "load item pricing details"); }
        }

        // POST api/customerpricing/add-line
        [HttpPost("add-line")]
        [CompanyOperation("POST", "ERPCustomerDicount", MaxBodyBytes = 65536)]
        public async Task<IActionResult> AddLine(
            [FromBody] AddCustomerPriceLineDto request,
            CancellationToken ct)
        {
            if (CurrentScope is null) return Forbid();
            if (request == null || string.IsNullOrWhiteSpace(request.Customer) ||
                string.IsNullOrWhiteSpace(request.ItemCode) || string.IsNullOrWhiteSpace(request.Store))
                return BadRequest(new { success = false, message = "Customer, item code and store are required." });

            if (!AllowsStore(request.Store)) return Forbid();

            const string sql = @"
INSERT INTO tblcustomerprices (customer, item_code, expiry_date, Store)
VALUES (@customer, @itemCode, @expiryDate, @store);";

            try
            {
                await using var connection = await OpenCompanyAsync(ct);
                await using var command = new MySqlCommand(sql, connection);
                command.Parameters.AddWithValue("@customer", request.Customer);
                command.Parameters.AddWithValue("@itemCode", request.ItemCode);
                command.Parameters.AddWithValue("@expiryDate", (object?)request.ExpiryDate ?? DBNull.Value);
                command.Parameters.AddWithValue("@store", request.Store.Trim());
                await command.ExecuteNonQueryAsync(ct);
                return Ok(new { success = true, data = true, message = "Line added successfully." });
            }
            catch (Exception ex) { return HandleError(ex, "add a customer price line"); }
        }

        // PUT api/customerpricing/update-line
        [HttpPut("update-line")]
        [CompanyOperation("PUT", "ERPCustomerDicount", MaxBodyBytes = 65536)]
        public async Task<IActionResult> UpdateLine(
            [FromBody] UpdateCustomerPriceDto request,
            CancellationToken ct)
        {
            if (CurrentScope is null) return Forbid();
            if (request == null)
                return BadRequest(new { success = false, message = "A price line is required." });

            if (string.IsNullOrWhiteSpace(request.Customer) || string.IsNullOrWhiteSpace(request.ItemCode) || string.IsNullOrWhiteSpace(request.Store))
                return BadRequest(new { success = false, message = "Customer, item code and store are required." });
            if (!AllowsStore(request.Store)) return Forbid();

            const string sql = @"
UPDATE tblcustomerprices
SET expiry_date = @expiryDate,
    qty1 = @qty1, price1 = @price1, incl_price_1 = @incl1,
    qty2 = @qty2, price2 = @price2, incl_price_2 = @incl2,
    qty3 = @qty3, price3 = @price3, incl_price_3 = @incl3
WHERE item_code = @itemCode
  AND customer = @customer
  AND store = @store;";

            try
            {
                await using var connection = await OpenCompanyAsync(ct);
                await using var command = new MySqlCommand(sql, connection);
                command.Parameters.AddWithValue("@expiryDate", (object?)request.ExpiryDate ?? DBNull.Value);
                command.Parameters.AddWithValue("@qty1", request.Qty1);
                command.Parameters.AddWithValue("@price1", request.Price1);
                command.Parameters.AddWithValue("@incl1", request.InclPrice1);
                command.Parameters.AddWithValue("@qty2", request.Qty2);
                command.Parameters.AddWithValue("@price2", request.Price2);
                command.Parameters.AddWithValue("@incl2", request.InclPrice2);
                command.Parameters.AddWithValue("@qty3", request.Qty3);
                command.Parameters.AddWithValue("@price3", request.Price3);
                command.Parameters.AddWithValue("@incl3", request.InclPrice3);
                command.Parameters.AddWithValue("@itemCode", request.ItemCode);
                command.Parameters.AddWithValue("@customer", request.Customer);
                command.Parameters.AddWithValue("@store", request.Store.Trim());
                int affected = await command.ExecuteNonQueryAsync(ct);
                return Ok(new { success = true, data = true, message = affected == 0 ? "No matching price line was changed." : "Customer price updated." });
            }
            catch (Exception ex) { return HandleError(ex, "update a customer price line"); }
        }

        // DELETE api/customerpricing/delete-line?customer=MAS003&itemCode=ITEM001&store=001
        [HttpDelete("delete-line")]
        [CompanyOperation("DELETE", "ERPCustomerDicount", "customer", "itemCode", "store", StoreQuery = "store")]
        public async Task<IActionResult> DeleteLine(
            [FromQuery] string customer,
            [FromQuery] string itemCode,
            [FromQuery] string store,
            CancellationToken ct)
        {
            if (CurrentScope is null) return Forbid();
            if (string.IsNullOrWhiteSpace(customer) || string.IsNullOrWhiteSpace(itemCode) || string.IsNullOrWhiteSpace(store))
                return BadRequest(new { success = false, message = "Customer, item code and store are required." });
            if (!AllowsStore(store)) return Forbid();

            const string sql = @"DELETE FROM tblcustomerprices
WHERE customer = @customer AND item_code = @itemCode AND store = @store;";

            try
            {
                await using var connection = await OpenCompanyAsync(ct);
                await using var command = new MySqlCommand(sql, connection);
                command.Parameters.AddWithValue("@customer", customer);
                command.Parameters.AddWithValue("@itemCode", itemCode);
                command.Parameters.AddWithValue("@store", store.Trim());
                await command.ExecuteNonQueryAsync(ct);
                return Ok(new { success = true, data = true, message = "Line deleted." });
            }
            catch (Exception ex) { return HandleError(ex, "delete a customer price line"); }
        }

        // POST api/customerpricing/bulk-update
        [HttpPost("bulk-update")]
        [CompanyOperation("POST", "ERPCustomerDicount", MaxBodyBytes = 1048576)]
        public async Task<IActionResult> BulkUpdate(
            [FromBody] CustomerPriceBulkUpdateRequestDto request,
            CancellationToken ct)
        {
            if (CurrentScope is null) return Forbid();
            if (request == null || string.IsNullOrWhiteSpace(request.Customer) ||
                string.IsNullOrWhiteSpace(request.Store) || request.Lines == null)
                return BadRequest(new { success = false, message = "Customer, store and price lines are required." });

            if (!AllowsStore(request.Store)) return Forbid();

            if (request.Lines.Any(line => line is null || string.IsNullOrWhiteSpace(line.ItemCode)))
                return BadRequest(new { success = false, message = "Every price line must have an item code." });

            const string taxSql = @"
SELECT t.tax_value
FROM tblinventory i
JOIN tbltaxtypes t ON i.sales_tax_type = t.tax_code
WHERE i.item_code = @itemCode
LIMIT 1;";

            const string insertSql = @"
INSERT INTO tblcustomerprices
(customer, item_code, expiry_date,
 qty1, price1, incl_price_1,
 qty2, price2, incl_price_2,
 qty3, price3, incl_price_3,
 store, status)
VALUES
(@customer, @itemCode, @expiryDate,
 @qty1, @price1, @incl1,
 @qty2, @price2, @incl2,
 @qty3, @price3, @incl3,
 @store, 0);";

            try
            {
                await using var connection = await OpenCompanyAsync(ct);
                await using var transaction = await connection.BeginTransactionAsync(ct);

                try
                {
                    await using (var delete = new MySqlCommand(
                        "DELETE FROM tblcustomerprices WHERE customer=@customer AND store=@store;",
                        connection, transaction))
                    {
                        delete.Parameters.AddWithValue("@customer", request.Customer);
                        delete.Parameters.AddWithValue("@store", request.Store.Trim());
                        await delete.ExecuteNonQueryAsync(ct);
                    }

                    foreach (var line in request.Lines)
                    {
                        decimal taxValue;
                        await using (var tax = new MySqlCommand(taxSql, connection, transaction))
                        {
                            tax.Parameters.AddWithValue("@itemCode", line.ItemCode);
                            var rawTax = await tax.ExecuteScalarAsync(ct);
                            taxValue = rawTax == null || rawTax == DBNull.Value
                                ? 0m : Convert.ToDecimal(rawTax);
                        }

                        decimal multiplier = (taxValue + 100m) / 100m;
                        await using var insert = new MySqlCommand(insertSql, connection, transaction);
                        insert.Parameters.AddWithValue("@customer", request.Customer);
                        insert.Parameters.AddWithValue("@itemCode", line.ItemCode);
                        insert.Parameters.AddWithValue("@expiryDate", (object?)line.ExpiryDate ?? DBNull.Value);
                        insert.Parameters.AddWithValue("@qty1", line.Qty1);
                        insert.Parameters.AddWithValue("@price1", line.Price1);
                        insert.Parameters.AddWithValue("@incl1", line.Price1 * multiplier);
                        insert.Parameters.AddWithValue("@qty2", line.Qty2);
                        insert.Parameters.AddWithValue("@price2", line.Price2);
                        insert.Parameters.AddWithValue("@incl2", line.Price2 * multiplier);
                        insert.Parameters.AddWithValue("@qty3", line.Qty3);
                        insert.Parameters.AddWithValue("@price3", line.Price3);
                        insert.Parameters.AddWithValue("@incl3", line.Price3 * multiplier);
                        insert.Parameters.AddWithValue("@store", request.Store.Trim());
                        await insert.ExecuteNonQueryAsync(ct);
                    }

                    await transaction.CommitAsync(ct);
                }
                catch
                {
                    await transaction.RollbackAsync(ct);
                    throw;
                }

                return Ok(new { success = true, data = true, message = "Customer prices updated successfully." });
            }
            catch (Exception ex) { return HandleError(ex, "save customer price lines"); }
        }

        [HttpPost("save-changes")]
        [CompanyOperation("POST", "ERPCustomerDicount", MaxBodyBytes = 1048576)]
        [RequestSizeLimit(1048576)]
        public async Task<IActionResult> SaveChanges([FromBody] CustomerPriceChangesDto request, CancellationToken ct)
        {
            if (CurrentScope is null) return Forbid();
            if (request == null || string.IsNullOrWhiteSpace(request.Customer) || !AllowsStore(request.Store)) return Forbid();
            if (request.Changes == null || request.Changes.Count > 1000 || request.Changes.Any(x => x == null || string.IsNullOrWhiteSpace(x.ItemCode) || (x.Before == null && x.After == null)))
                return BadRequest(new { success = false, message = "Invalid price changes." });
            if (request.Changes.Select(x => x.ItemCode).Distinct(StringComparer.OrdinalIgnoreCase).Count() != request.Changes.Count)
                return BadRequest(new { success = false, message = "Duplicate item codes." });
            try
            {
                await using var cn = await OpenCompanyAsync(ct);
                await using var tx = await cn.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
                foreach (var change in request.Changes.OrderBy(x => x.ItemCode, StringComparer.OrdinalIgnoreCase))
                {
                    var next = change.After;
                    if (next != null && (next.Qty1 < 0 || next.Qty2 < 0 || next.Qty3 < 0 || next.Price1 < 0 || next.Price2 < 0 || next.Price3 < 0))
                        return BadRequest(new { success = false, message = "Negative prices or quantities are not allowed." });
                    void BindKey(MySqlCommand cmd) {
                        cmd.Parameters.AddWithValue("@customer", request.Customer.Trim());
                        cmd.Parameters.AddWithValue("@store", request.Store.Trim());
                        cmd.Parameters.AddWithValue("@item", change.ItemCode.Trim());
                    }
                    CustomerPriceBulkLineDto? old = null;
                    await using (var read = new MySqlCommand(@"SELECT expiry_date,qty1,price1,qty2,price2,qty3,price3 FROM tblcustomerprices WHERE customer=@customer AND store=@store AND item_code=@item FOR UPDATE", cn, tx))
                    {
                        BindKey(read);
                        await using var r = await read.ExecuteReaderAsync(ct);
                        if (await r.ReadAsync(ct)) old = new CustomerPriceBulkLineDto { ExpiryDate=ReadDate(r,"expiry_date"), Qty1=ReadDecimal(r,"qty1"), Price1=ReadDecimal(r,"price1"), Qty2=ReadDecimal(r,"qty2"), Price2=ReadDecimal(r,"price2"), Qty3=ReadDecimal(r,"qty3"), Price3=ReadDecimal(r,"price3") };
                        if (await r.ReadAsync(ct)) return Conflict(new { success=false, message="Duplicate existing price records. Resolve duplicates before editing." });
                    }
                    bool Same(CustomerPriceBulkLineDto? a, CustomerPriceBulkLineDto? b) => a == null || b == null ? a == b : a.ExpiryDate?.Date == b.ExpiryDate?.Date && a.Qty1 == b.Qty1 && a.Qty2 == b.Qty2 && a.Qty3 == b.Qty3 && a.Price1 == b.Price1 && a.Price2 == b.Price2 && a.Price3 == b.Price3;
                    if (!Same(old, change.Before)) return Conflict(new { success=false, message="Prices changed since loading. Reload before editing again." });
                    if (Same(old,next)) continue;
                    if (next == null)
                    {
                        await using var del = new MySqlCommand("DELETE FROM tblcustomerprices WHERE customer=@customer AND store=@store AND item_code=@item",cn,tx);
                        BindKey(del); await del.ExecuteNonQueryAsync(ct);
                    }
                    else
                    {
                        await using var tax = new MySqlCommand("SELECT t.tax_value FROM tblinventory i JOIN tbltaxtypes t ON i.sales_tax_type=t.tax_code WHERE i.item_code=@item LIMIT 1",cn,tx);
                        tax.Parameters.AddWithValue("@item",change.ItemCode.Trim());
                        var raw = await tax.ExecuteScalarAsync(ct);
                        if (raw == null || raw == DBNull.Value) return BadRequest(new { success=false,message="Item or tax configuration is missing." });
                        var multiplier = 1m + Convert.ToDecimal(raw)/100m;
                        var sql = old == null ? @"INSERT INTO tblcustomerprices(customer,store,item_code,expiry_date,qty1,price1,incl_price_1,qty2,price2,incl_price_2,qty3,price3,incl_price_3,status) VALUES(@customer,@store,@item,@expiry,@q1,@p1,@i1,@q2,@p2,@i2,@q3,@p3,@i3,0)" : @"UPDATE tblcustomerprices SET expiry_date=@expiry,qty1=@q1,price1=@p1,incl_price_1=@i1,qty2=@q2,price2=@p2,incl_price_2=@i2,qty3=@q3,price3=@p3,incl_price_3=@i3 WHERE customer=@customer AND store=@store AND item_code=@item";
                        await using var cmd = new MySqlCommand(sql,cn,tx); BindKey(cmd);
                        cmd.Parameters.AddWithValue("@expiry",(object?)next.ExpiryDate?.Date ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@q1",next.Qty1); cmd.Parameters.AddWithValue("@p1",next.Price1); cmd.Parameters.AddWithValue("@i1",next.Price1*multiplier);
                        cmd.Parameters.AddWithValue("@q2",next.Qty2); cmd.Parameters.AddWithValue("@p2",next.Price2); cmd.Parameters.AddWithValue("@i2",next.Price2*multiplier);
                        cmd.Parameters.AddWithValue("@q3",next.Qty3); cmd.Parameters.AddWithValue("@p3",next.Price3); cmd.Parameters.AddWithValue("@i3",next.Price3*multiplier);
                        await cmd.ExecuteNonQueryAsync(ct);
                    }
                    await LegendSystems.API.Services.AuditTrailService.RecordOperationAsync(cn,tx,HttpContext,request.Store.Trim(),request.Customer.Trim()+"/"+change.ItemCode,"Sales",next == null ? "Deleted" : old == null ? "Created" : "Updated","Customer price","Customer price line changed",ct);
                }
                await tx.CommitAsync(ct);
                return Ok(new { success=true, message="Customer prices saved." });
            }
            catch(Exception ex) { return HandleError(ex,"save customer price changes"); }
        }

        private static string ReadString(MySqlDataReader reader, string name)
        {
            int i = reader.GetOrdinal(name);
            return reader.IsDBNull(i) ? string.Empty : Convert.ToString(reader.GetValue(i)) ?? string.Empty;
        }

        private static decimal ReadDecimal(MySqlDataReader reader, string name)
        {
            int i = reader.GetOrdinal(name);
            return reader.IsDBNull(i) ? 0m : Convert.ToDecimal(reader.GetValue(i));
        }

        private static DateTime? ReadDate(MySqlDataReader reader, string name)
        {
            int i = reader.GetOrdinal(name);
            return reader.IsDBNull(i) ? null : Convert.ToDateTime(reader.GetValue(i));
        }
    }

    public sealed class CustomerPriceChangesDto
    {
        public string Customer { get; set; } = "";
        public string Store { get; set; } = "";
        public List<CustomerPriceChangeDto> Changes { get; set; } = new();
    }
    public sealed class CustomerPriceChangeDto
    {
        public string ItemCode { get; set; } = "";
        public CustomerPriceBulkLineDto? Before { get; set; }
        public CustomerPriceBulkLineDto? After { get; set; }
    }
    public sealed class CustomerPriceItemDto
    {
        public string ItemCode { get; set; } = "";
        public string Description { get; set; } = "";
        public DateTime? ExpiryDate { get; set; }
        public decimal Qty1 { get; set; }
        public decimal Price1 { get; set; }
        public decimal Qty2 { get; set; }
        public decimal Price2 { get; set; }
        public decimal Qty3 { get; set; }
        public decimal Price3 { get; set; }
    }

    public sealed class CustomerPriceItemDetailsDto
    {
        public string ItemCode { get; set; } = "";
        public string Description { get; set; } = "";
        public decimal LastCost { get; set; }
        public decimal AvgCost { get; set; }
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
    }

    public sealed class AddCustomerPriceLineDto
    {
        public string Customer { get; set; } = "";
        public string ItemCode { get; set; } = "";
        public DateTime? ExpiryDate { get; set; }
        public string Store { get; set; } = "";
    }

    public sealed class UpdateCustomerPriceDto
    {
        public string Customer { get; set; } = "";
        public string ItemCode { get; set; } = "";
        public string Store { get; set; } = "";
        public DateTime? ExpiryDate { get; set; }
        public decimal Qty1 { get; set; }
        public decimal Price1 { get; set; }
        public decimal InclPrice1 { get; set; }
        public decimal Qty2 { get; set; }
        public decimal Price2 { get; set; }
        public decimal InclPrice2 { get; set; }
        public decimal Qty3 { get; set; }
        public decimal Price3 { get; set; }
        public decimal InclPrice3 { get; set; }
    }

    public sealed class CustomerPriceBulkUpdateRequestDto
    {
        public string Customer { get; set; } = "";
        public string Store { get; set; } = "";
        public List<CustomerPriceBulkLineDto> Lines { get; set; } = new();
    }

    public sealed class CustomerPriceBulkLineDto
    {
        public string ItemCode { get; set; } = "";
        public DateTime? ExpiryDate { get; set; }
        public decimal Qty1 { get; set; }
        public decimal Price1 { get; set; }
        public decimal Qty2 { get; set; }
        public decimal Price2 { get; set; }
        public decimal Qty3 { get; set; }
        public decimal Price3 { get; set; }
    }
}
