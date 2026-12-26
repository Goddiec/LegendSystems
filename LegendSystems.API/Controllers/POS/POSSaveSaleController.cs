using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;
using System.Data;
using LegendSystems.API.Authentication;

namespace LegendSystems.API.Controllers.POS
{
    public sealed class SaveSaleRequestDto
    {
        public long? ID { get; set; }

        public string SaveName { get; set; } = string.Empty;
        public string Store { get; set; } = string.Empty;
        public string UserID { get; set; } = string.Empty;

        public string CustomerCode { get; set; } = string.Empty;
        public string CustomerName { get; set; } = string.Empty;

        public string SalesRepCode { get; set; } = string.Empty;
        public string SalesRepName { get; set; } = string.Empty;

        public string PriceRegime { get; set; } = string.Empty;

        public string TaxCode { get; set; } = string.Empty;
        public decimal VATPercent { get; set; }

        public decimal SubTotal { get; set; }
        public decimal DiscountAmount { get; set; }
        public decimal VATAmount { get; set; }
        public decimal TotalAmount { get; set; }

        public List<SaveSaleLineDto> Lines { get; set; } = new();
    }

    public sealed class SaveSaleLineDto
    {
        public string ItemCode { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;

        public decimal Quantity { get; set; }
        public decimal UnitPrice { get; set; }

        public decimal DiscountPercent { get; set; }
        public decimal DiscountAmount { get; set; }

        public string TaxCode { get; set; } = string.Empty;
        public decimal VATPercent { get; set; }
        public decimal VATAmount { get; set; }

        public decimal LineSubTotal { get; set; }
        public decimal LineTotal { get; set; }
    }

    public class SavedSaleListDto
    {
        public long ID { get; set; }
        public string SaveReference { get; set; } = string.Empty;
        public string SaveName { get; set; } = string.Empty;

        public string Store { get; set; } = string.Empty;
        public string Username { get; set; } = string.Empty;

        public string CustomerCode { get; set; } = string.Empty;
        public string CustomerName { get; set; } = string.Empty;

        public string SalesRepCode { get; set; } = string.Empty;
        public string SalesRepName { get; set; } = string.Empty;

        public decimal TotalAmount { get; set; }

        public string Status { get; set; } = string.Empty;

        public DateTime CreatedAt { get; set; }
        public DateTime? UpdatedAt { get; set; }
    }

    public sealed class SavedSaleDetailsDto : SavedSaleListDto
    {
        public string PriceRegime { get; set; } = string.Empty;
        public string TaxCode { get; set; } = string.Empty;
        public decimal VATPercent { get; set; }

        public decimal SubTotal { get; set; }
        public decimal DiscountAmount { get; set; }
        public decimal VATAmount { get; set; }

        public List<SaveSaleLineDto> Lines { get; set; } = new();
    }

    [ApiController]
    [Route("api/pos/savesale")]
    [Authorize]
    public sealed class POSSaveSaleController : ControllerBase
    {
        private readonly ILogger<POSSaveSaleController> _logger;

        public POSSaveSaleController(
            ILogger<POSSaveSaleController> logger)
        {
            _logger = logger;
        }

        // POST api/savesale/save
        // Saves a new held sale or updates an existing held sale.
        [HttpPost("save")]
        [CompanyOperation("POST", "POSAllowSaveSale", MaxBodyBytes = 1048576)]
        public async Task<IActionResult> SaveSale(
            [FromBody] SaveSaleRequestDto request,
            CancellationToken cancellationToken)
        {
            if (request == null)
                return BadRequest(new { success = false, message = "Sale details are required." });

            if (string.IsNullOrWhiteSpace(request.SaveName))
                return BadRequest(new { success = false, message = "A name for the saved sale is required." });

            if (string.IsNullOrWhiteSpace(request.Store))
                return BadRequest(new { success = false, message = "Store is required." });

            if (request.ID.HasValue && request.ID.Value <= 0)
                return BadRequest(new { success = false, message = "Invalid saved sale ID." });

            if (request.Lines == null || request.Lines.Count == 0)
                return BadRequest(new { success = false, message = "At least one sale line is required." });

            foreach (var line in request.Lines)
            {
                if (string.IsNullOrWhiteSpace(line.ItemCode))
                    return BadRequest(new { success = false, message = "Every sale line must have an item code." });

                if (line.Quantity <= 0)
                    return BadRequest(new { success = false, message = "Sale quantities must be greater than zero." });
            }

            var scope = AuthorizedScope();
            if (scope == null || !CompanyAssignedStores.Allows(scope, request.Store.Trim()))
                return StatusCode(403, new { success = false, message = "Access denied." });

            request.UserID = scope.Username;


            var saveReference = request.ID.HasValue
                ? null
                : "HS" + DateTime.Now.ToString("yyyyMMddHHmmssfff");

            const string insertSql = @"
                INSERT INTO tblsavesale
                (
                    SaveReference,
                    SaveName,
                    Store,
                    Username,
                    CustomerCode,
                    CustomerName,
                    SalesRepCode,
                    SalesRepName,
                    PriceRegime,
                    TaxCode,
                    VATPercent,
                    SubTotal,
                    DiscountAmount,
                    VATAmount,
                    TotalAmount,
                    Status,
                    CreatedBy,
                    CreatedAt
                )
                VALUES
                (
                    @SaveReference,
                    @SaveName,
                    @Store,
                    @Username,
                    @CustomerCode,
                    @CustomerName,
                    @SalesRepCode,
                    @SalesRepName,
                    @PriceRegime,
                    @TaxCode,
                    @VATPercent,
                    @SubTotal,
                    @DiscountAmount,
                    @VATAmount,
                    @TotalAmount,
                    'HELD',
                    @CreatedBy,
                    NOW()
                );";

            const string updateSql = @"
                UPDATE tblsavesale
                SET
                    SaveName = @SaveName,
                    CustomerCode = @CustomerCode,
                    CustomerName = @CustomerName,
                    SalesRepCode = @SalesRepCode,
                    SalesRepName = @SalesRepName,
                    PriceRegime = @PriceRegime,
                    TaxCode = @TaxCode,
                    VATPercent = @VATPercent,
                    SubTotal = @SubTotal,
                    DiscountAmount = @DiscountAmount,
                    VATAmount = @VATAmount,
                    TotalAmount = @TotalAmount,
                    UpdatedBy = @UpdatedBy,
                    UpdatedAt = NOW()
                WHERE ID = @ID
                  AND Store = @Store
                  AND Status = 'HELD';";

            const string deleteLinesSql = @"
                DELETE FROM tblsavesaleline
                WHERE SaveSaleID = @SaveSaleID;";

            const string insertLineSql = @"
                INSERT INTO tblsavesaleline
                (
                    SaveSaleID,
                    LineNumber,
                    ItemCode,
                    Description,
                    Quantity,
                    UnitPrice,
                    DiscountPercent,
                    DiscountAmount,
                    TaxCode,
                    VATPercent,
                    VATAmount,
                    LineSubTotal,
                    LineTotal
                )
                VALUES
                (
                    @SaveSaleID,
                    @LineNumber,
                    @ItemCode,
                    @Description,
                    @Quantity,
                    @UnitPrice,
                    @DiscountPercent,
                    @DiscountAmount,
                    @TaxCode,
                    @VATPercent,
                    @VATAmount,
                    @LineSubTotal,
                    @LineTotal
                );";

            try
            {
                await using var connection = await CompanyOperationalConnection.OpenAsync(
                    HttpContext, () => throw new InvalidOperationException("A central company session is required."),
                    cancellationToken);

                await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

                long saveSaleID;

                try
                {
                    if (request.ID.HasValue)
                    {
                        saveSaleID = request.ID.Value;

                        await using var command = new MySqlCommand(
                            updateSql,
                            connection,
                            (MySqlTransaction)transaction);

                        AddHeaderParameters(command, request, isUpdate: true, saveReference: null);

                        var updated = await command.ExecuteNonQueryAsync(cancellationToken);

                        if (updated == 0)
                        {
                            await transaction.RollbackAsync(cancellationToken);

                            return NotFound(new
                            {
                                success = false,
                                message = "The saved sale was not found or is no longer available."
                            });
                        }

                        // Replace all existing lines with the updated invoice lines.
                        await using var deleteCommand = new MySqlCommand(
                            deleteLinesSql,
                            connection,
                            (MySqlTransaction)transaction);

                        deleteCommand.Parameters.Add("@SaveSaleID", MySqlDbType.Int64).Value = saveSaleID;

                        await deleteCommand.ExecuteNonQueryAsync(cancellationToken);
                    }
                    else
                    {
                        await using var command = new MySqlCommand(
                            insertSql,
                            connection,
                            (MySqlTransaction)transaction);

                        AddHeaderParameters(command, request, isUpdate: false, saveReference: saveReference);

                        await command.ExecuteNonQueryAsync(cancellationToken);

                        saveSaleID = command.LastInsertedId;
                    }

                    for (int i = 0; i < request.Lines.Count; i++)
                    {
                        var line = request.Lines[i];

                        await using var command = new MySqlCommand(
                            insertLineSql,
                            connection,
                            (MySqlTransaction)transaction);

                        command.Parameters.Add("@SaveSaleID", MySqlDbType.Int64).Value = saveSaleID;
                        command.Parameters.Add("@LineNumber", MySqlDbType.Int32).Value = i + 1;

                        command.Parameters.Add("@ItemCode", MySqlDbType.VarChar).Value = line.ItemCode.Trim();
                        command.Parameters.Add("@Description", MySqlDbType.VarChar).Value = line.Description?.Trim() ?? string.Empty;

                        command.Parameters.Add("@Quantity", MySqlDbType.Decimal).Value = line.Quantity;
                        command.Parameters.Add("@UnitPrice", MySqlDbType.Decimal).Value = line.UnitPrice;

                        command.Parameters.Add("@DiscountPercent", MySqlDbType.Decimal).Value = line.DiscountPercent;
                        command.Parameters.Add("@DiscountAmount", MySqlDbType.Decimal).Value = line.DiscountAmount;

                        command.Parameters.Add("@TaxCode", MySqlDbType.VarChar).Value = line.TaxCode?.Trim() ?? string.Empty;
                        command.Parameters.Add("@VATPercent", MySqlDbType.Decimal).Value = line.VATPercent;
                        command.Parameters.Add("@VATAmount", MySqlDbType.Decimal).Value = line.VATAmount;

                        command.Parameters.Add("@LineSubTotal", MySqlDbType.Decimal).Value = line.LineSubTotal;
                        command.Parameters.Add("@LineTotal", MySqlDbType.Decimal).Value = line.LineTotal;

                        await command.ExecuteNonQueryAsync(cancellationToken);
                    }

                    await transaction.CommitAsync(cancellationToken);
                }
                catch
                {
                    await transaction.RollbackAsync(cancellationToken);
                    throw;
                }

                return Ok(new
                {
                    success = true,
                    ID = saveSaleID,
                    SaveReference = saveReference,
                    message = request.ID.HasValue
                        ? "Saved sale updated successfully."
                        : "Sale saved successfully."
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Unable to save held sale for user {UserID}, store {Store}.",
                    request.UserID,
                    request.Store);

                return StatusCode(
                    StatusCodes.Status500InternalServerError,
                    new
                    {
                        success = false,
                        message = "Unable to save the sale. Check the API log for details."
                    });
            }
        }

        // GET api/savesale/list?store=000
        // Returns all held sales for the selected store.
        [HttpGet("list")]
        [CompanyOperation("GET", "POSAllowSaveSale", "store", StoreQuery = "store")]
        public async Task<IActionResult> GetSavedSales(
            [FromQuery] string store,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(store))
                return BadRequest(new { success = false, message = "Store is required." });

            var scope = AuthorizedScope();
            if (scope == null || !CompanyAssignedStores.Allows(scope, store.Trim()))
                return StatusCode(403, new { success = false, message = "Access denied." });


            const string sql = @"
                SELECT
                    ID,
                    SaveReference,
                    SaveName,
                    Store,
                    Username,
                    CustomerCode,
                    CustomerName,
                    SalesRepCode,
                    SalesRepName,
                    TotalAmount,
                    Status,
                    CreatedAt,
                    UpdatedAt
                FROM tblsavesale
                WHERE Store = @Store
                  AND Status = 'HELD'
                ORDER BY CreatedAt DESC;";

            try
            {
                var sales = new List<SavedSaleListDto>();

                await using var connection = await CompanyOperationalConnection.OpenAsync(
                    HttpContext, () => throw new InvalidOperationException("A central company session is required."),
                    cancellationToken);

                await using var command = new MySqlCommand(sql, connection);

                command.Parameters.Add("@Store", MySqlDbType.VarChar).Value = store.Trim();

                await using var reader = await command.ExecuteReaderAsync(cancellationToken);

                while (await reader.ReadAsync(cancellationToken))
                {
                    sales.Add(new SavedSaleListDto
                    {
                        ID = ReadLong(reader, "ID"),
                        SaveReference = ReadString(reader, "SaveReference"),
                        SaveName = ReadString(reader, "SaveName"),

                        Store = ReadString(reader, "Store"),
                        Username = ReadString(reader, "Username"),

                        CustomerCode = ReadString(reader, "CustomerCode"),
                        CustomerName = ReadString(reader, "CustomerName"),

                        SalesRepCode = ReadString(reader, "SalesRepCode"),
                        SalesRepName = ReadString(reader, "SalesRepName"),

                        TotalAmount = ReadDecimal(reader, "TotalAmount"),

                        Status = ReadString(reader, "Status"),

                        CreatedAt = ReadDateTime(reader, "CreatedAt"),
                        UpdatedAt = ReadNullableDateTime(reader, "UpdatedAt")
                    });
                }

                return Ok(new
                {
                    success = true,
                    data = sales
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Unable to load held sales for store {Store}.",
                    store);

                return StatusCode(
                    StatusCodes.Status500InternalServerError,
                    new
                    {
                        success = false,
                        message = "Unable to load saved sales. Check the API log for details."
                    });
            }
        }

        // GET api/savesale/123
        // Loads a held sale and all its invoice lines.
        [HttpGet("{id:long}")]
        [CompanyOperation("GET", "POSAllowSaveSale", "store", StoreQuery = "store")]
        public async Task<IActionResult> GetSavedSale(
            long id,
            [FromQuery] string store,
            CancellationToken cancellationToken)
        {
            if (id <= 0)
                return BadRequest(new { success = false, message = "Invalid saved sale ID." });

            if (string.IsNullOrWhiteSpace(store))
                return BadRequest(new { success = false, message = "Store is required." });

            var scope = AuthorizedScope();
            if (scope == null || !CompanyAssignedStores.Allows(scope, store.Trim()))
                return StatusCode(403, new { success = false, message = "Access denied." });


            const string headerSql = @"
                SELECT
                    ID,
                    SaveReference,
                    SaveName,
                    Store,
                    Username,
                    CustomerCode,
                    CustomerName,
                    SalesRepCode,
                    SalesRepName,
                    PriceRegime,
                    TaxCode,
                    VATPercent,
                    SubTotal,
                    DiscountAmount,
                    VATAmount,
                    TotalAmount,
                    Status,
                    CreatedAt,
                    UpdatedAt
                FROM tblsavesale
                WHERE ID = @ID
                  AND Store = @Store
                  AND Status = 'HELD'
                LIMIT 1;";

            const string linesSql = @"
                SELECT
                    ItemCode,
                    Description,
                    Quantity,
                    UnitPrice,
                    DiscountPercent,
                    DiscountAmount,
                    TaxCode,
                    VATPercent,
                    VATAmount,
                    LineSubTotal,
                    LineTotal
                FROM tblsavesaleline
                WHERE SaveSaleID = @SaveSaleID
                ORDER BY LineNumber;";

            try
            {
                SavedSaleDetailsDto? sale = null;

                await using var connection = await CompanyOperationalConnection.OpenAsync(
                    HttpContext, () => throw new InvalidOperationException("A central company session is required."),
                    cancellationToken);

                await using (var command = new MySqlCommand(headerSql, connection))
                {
                    command.Parameters.Add("@ID", MySqlDbType.Int64).Value = id;
                    command.Parameters.Add("@Store", MySqlDbType.VarChar).Value = store.Trim();

                    await using var reader = await command.ExecuteReaderAsync(CommandBehavior.SingleRow, cancellationToken);

                    if (await reader.ReadAsync(cancellationToken))
                    {
                        sale = new SavedSaleDetailsDto
                        {
                            ID = ReadLong(reader, "ID"),
                            SaveReference = ReadString(reader, "SaveReference"),
                            SaveName = ReadString(reader, "SaveName"),

                            Store = ReadString(reader, "Store"),
                            Username = ReadString(reader, "Username"),

                            CustomerCode = ReadString(reader, "CustomerCode"),
                            CustomerName = ReadString(reader, "CustomerName"),

                            SalesRepCode = ReadString(reader, "SalesRepCode"),
                            SalesRepName = ReadString(reader, "SalesRepName"),

                            PriceRegime = ReadString(reader, "PriceRegime"),
                            TaxCode = ReadString(reader, "TaxCode"),
                            VATPercent = ReadDecimal(reader, "VATPercent"),

                            SubTotal = ReadDecimal(reader, "SubTotal"),
                            DiscountAmount = ReadDecimal(reader, "DiscountAmount"),
                            VATAmount = ReadDecimal(reader, "VATAmount"),
                            TotalAmount = ReadDecimal(reader, "TotalAmount"),

                            Status = ReadString(reader, "Status"),

                            CreatedAt = ReadDateTime(reader, "CreatedAt"),
                            UpdatedAt = ReadNullableDateTime(reader, "UpdatedAt")
                        };
                    }
                }

                if (sale == null)
                {
                    return NotFound(new
                    {
                        success = false,
                        message = "Saved sale was not found."
                    });
                }

                await using (var command = new MySqlCommand(linesSql, connection))
                {
                    command.Parameters.Add("@SaveSaleID", MySqlDbType.Int64).Value = id;

                    await using var reader = await command.ExecuteReaderAsync(cancellationToken);

                    while (await reader.ReadAsync(cancellationToken))
                    {
                        sale.Lines.Add(new SaveSaleLineDto
                        {
                            ItemCode = ReadString(reader, "ItemCode"),
                            Description = ReadString(reader, "Description"),

                            Quantity = ReadDecimal(reader, "Quantity"),
                            UnitPrice = ReadDecimal(reader, "UnitPrice"),

                            DiscountPercent = ReadDecimal(reader, "DiscountPercent"),
                            DiscountAmount = ReadDecimal(reader, "DiscountAmount"),

                            TaxCode = ReadString(reader, "TaxCode"),
                            VATPercent = ReadDecimal(reader, "VATPercent"),
                            VATAmount = ReadDecimal(reader, "VATAmount"),

                            LineSubTotal = ReadDecimal(reader, "LineSubTotal"),
                            LineTotal = ReadDecimal(reader, "LineTotal")
                        });
                    }
                }

                return Ok(new
                {
                    success = true,
                    data = sale
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Unable to load saved sale {ID} for store {Store}.",
                    id,
                    store);

                return StatusCode(
                    StatusCodes.Status500InternalServerError,
                    new
                    {
                        success = false,
                        message = "Unable to load the saved sale. Check the API log for details."
                    });
            }
        }

        // DELETE api/savesale/123?store=000
        [HttpDelete("{id:long}")]
        [CompanyOperation("DELETE", "POSAllowSaveSale", "store", StoreQuery = "store")]
        public async Task<IActionResult> DeleteSavedSale(
            long id,
            [FromQuery] string store,
            CancellationToken cancellationToken)
        {
            if (id <= 0)
                return BadRequest(new { success = false, message = "Invalid saved sale ID." });

            if (string.IsNullOrWhiteSpace(store))
                return BadRequest(new { success = false, message = "Store is required." });

            var scope = AuthorizedScope();
            if (scope == null || !CompanyAssignedStores.Allows(scope, store.Trim()))
                return StatusCode(403, new { success = false, message = "Access denied." });


            const string sql = @"
                DELETE FROM tblsavesale
                WHERE ID = @ID
                  AND Store = @Store
                  AND Status = 'HELD';";

            try
            {
                await using var connection = await CompanyOperationalConnection.OpenAsync(
                    HttpContext, () => throw new InvalidOperationException("A central company session is required."),
                    cancellationToken);

                await using var command = new MySqlCommand(sql, connection);

                command.Parameters.Add("@ID", MySqlDbType.Int64).Value = id;
                command.Parameters.Add("@Store", MySqlDbType.VarChar).Value = store.Trim();

                var deleted = await command.ExecuteNonQueryAsync(cancellationToken);

                if (deleted == 0)
                {
                    return NotFound(new
                    {
                        success = false,
                        message = "Saved sale was not found or has already been completed."
                    });
                }

                return Ok(new
                {
                    success = true,
                    message = "Saved sale deleted successfully."
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Unable to delete saved sale {ID} for store {Store}.",
                    id,
                    store);

                return StatusCode(
                    StatusCodes.Status500InternalServerError,
                    new
                    {
                        success = false,
                        message = "Unable to delete the saved sale. Check the API log for details."
                    });
            }
        }

        // POST api/savesale/123/complete
        // Marks a held sale as completed after it has been invoiced.
        [HttpPost("{id:long}/complete")]
        public IActionResult CompleteSavedSale(long id, [FromQuery] string store)
        {
            return StatusCode(403, new { success = false, message = "Held sale completion requires verified invoice posting." });
        }

        private async Task<IActionResult> CompleteSavedSaleCore(
            long id,
            [FromQuery] string store,
            CancellationToken cancellationToken)
        {
            if (id <= 0)
                return BadRequest(new { success = false, message = "Invalid saved sale ID." });

            if (string.IsNullOrWhiteSpace(store))
                return BadRequest(new { success = false, message = "Store is required." });

            var scope = AuthorizedScope();
            if (scope == null || !CompanyAssignedStores.Allows(scope, store.Trim()))
                return StatusCode(403, new { success = false, message = "Access denied." });


            const string sql = @"
                UPDATE tblsavesale
                SET
                    Status = 'COMPLETED',
                    UpdatedBy = @UpdatedBy,
                    UpdatedAt = NOW()
                WHERE ID = @ID
                  AND Store = @Store
                  AND Status = 'HELD';";

            try
            {
                await using var connection = await CompanyOperationalConnection.OpenAsync(
                    HttpContext, () => throw new InvalidOperationException("A central company session is required."),
                    cancellationToken);

                await using var command = new MySqlCommand(sql, connection);

                command.Parameters.Add("@ID", MySqlDbType.Int64).Value = id;
                command.Parameters.Add("@Store", MySqlDbType.VarChar).Value = store.Trim();

                command.Parameters.AddWithValue("@UpdatedBy", scope.Username);
                var updated = await command.ExecuteNonQueryAsync(cancellationToken);

                if (updated == 0)
                {
                    return NotFound(new
                    {
                        success = false,
                        message = "Saved sale was not found or has already been completed."
                    });
                }

                return Ok(new
                {
                    success = true,
                    message = "Saved sale completed successfully."
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Unable to complete saved sale {ID} for store {Store}.",
                    id,
                    store);

                return StatusCode(
                    StatusCodes.Status500InternalServerError,
                    new
                    {
                        success = false,
                        message = "Unable to complete the saved sale. Check the API log for details."
                    });
            }
        }


        private CompanyScope? AuthorizedScope()
        {
            var scope = CompanyAssignedStores.Resolve(HttpContext);
            return scope != null &&
                scope.Permissions.TryGetValue("POSAllowSaveSale", out var allowed) &&
                allowed == 1 ? scope : null;
        }

        private static void AddHeaderParameters(
            MySqlCommand command,
            SaveSaleRequestDto request,
            bool isUpdate,
            string? saveReference)
        {
            if (!isUpdate)
            {
                command.Parameters.Add("@SaveReference", MySqlDbType.VarChar).Value =
                    saveReference ?? ("HS" + DateTime.Now.ToString("yyyyMMddHHmmssfff"));
            }

            command.Parameters.Add("@SaveName", MySqlDbType.VarChar).Value = request.SaveName.Trim();
            command.Parameters.Add("@Store", MySqlDbType.VarChar).Value = request.Store.Trim();
            command.Parameters.Add("@Username", MySqlDbType.VarChar).Value = request.UserID.Trim();

            command.Parameters.Add("@CustomerCode", MySqlDbType.VarChar).Value =
                request.CustomerCode?.Trim() ?? string.Empty;

            command.Parameters.Add("@CustomerName", MySqlDbType.VarChar).Value =
                request.CustomerName?.Trim() ?? string.Empty;

            command.Parameters.Add("@SalesRepCode", MySqlDbType.VarChar).Value =
                request.SalesRepCode?.Trim() ?? string.Empty;

            command.Parameters.Add("@SalesRepName", MySqlDbType.VarChar).Value =
                request.SalesRepName?.Trim() ?? string.Empty;

            command.Parameters.Add("@PriceRegime", MySqlDbType.VarChar).Value =
                request.PriceRegime?.Trim() ?? string.Empty;

            command.Parameters.Add("@TaxCode", MySqlDbType.VarChar).Value =
                request.TaxCode?.Trim() ?? string.Empty;

            command.Parameters.Add("@VATPercent", MySqlDbType.Decimal).Value = request.VATPercent;

            command.Parameters.Add("@SubTotal", MySqlDbType.Decimal).Value = request.SubTotal;
            command.Parameters.Add("@DiscountAmount", MySqlDbType.Decimal).Value = request.DiscountAmount;
            command.Parameters.Add("@VATAmount", MySqlDbType.Decimal).Value = request.VATAmount;
            command.Parameters.Add("@TotalAmount", MySqlDbType.Decimal).Value = request.TotalAmount;

            if (isUpdate)
            {
                command.Parameters.Add("@UpdatedBy", MySqlDbType.VarChar).Value = request.UserID.Trim();
                command.Parameters.Add("@ID", MySqlDbType.Int64).Value = request.ID!.Value;
            }
            else
            {
                command.Parameters.Add("@CreatedBy", MySqlDbType.VarChar).Value = request.UserID.Trim();
            }
        }

        private static string ReadString(MySqlDataReader reader, string column)
        {
            var value = reader[column];
            return value == DBNull.Value ? string.Empty : Convert.ToString(value) ?? string.Empty;
        }

        private static long ReadLong(MySqlDataReader reader, string column)
        {
            var value = reader[column];
            return value == DBNull.Value ? 0L : Convert.ToInt64(value);
        }

        private static decimal ReadDecimal(MySqlDataReader reader, string column)
        {
            var value = reader[column];
            return value == DBNull.Value ? 0m : Convert.ToDecimal(value);
        }

        private static DateTime ReadDateTime(MySqlDataReader reader, string column)
        {
            var value = reader[column];
            return value == DBNull.Value ? DateTime.MinValue : Convert.ToDateTime(value);
        }

        private static DateTime? ReadNullableDateTime(MySqlDataReader reader, string column)
        {
            var value = reader[column];
            return value == DBNull.Value ? null : Convert.ToDateTime(value);
        }
    }
}