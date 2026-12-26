using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;
using System.Data;
using LegendSystems.API.Authentication;
using Microsoft.AspNetCore.Mvc.Filters;
using System.Text.Json;


namespace LegendSystems.API.Controllers;

public sealed class ProductionOrderCreateRequest
{
    public string Store { get; set; } = string.Empty;
    public string OrderType { get; set; } = "Make to Stock";
    public string? SourceReference { get; set; }
    public decimal PlannedQuantity { get; set; }
    public DateTimeOffset PlannedStart { get; set; }
    public DateTimeOffset ExpectedCompletion { get; set; }
    public string Priority { get; set; } = "Normal";
    public string SchedulingMethod { get; set; } = "Forward";
    public string? AssignedTo { get; set; }
    public string? Notes { get; set; }
}

public sealed class ProductionOrderUpdateRequest
{
    public string Store { get; set; } = string.Empty;
    public DateTimeOffset PlannedStart { get; set; }
    public DateTimeOffset ExpectedCompletion { get; set; }
    public string Priority { get; set; } = "Normal";
    public string SchedulingMethod { get; set; } = "Forward";
    public string? AssignedTo { get; set; }
    public string? Notes { get; set; }
}

public sealed class ProductionOrderBomRequest
{
    public string BomCode { get; set; } = string.Empty;
    public string FinishedItem { get; set; } = string.Empty;
    public decimal BatchQuantity { get; set; }
}

[ApiController]
[Route("api/production")]
[Authorize]
public sealed class ProductionController : ControllerBase, IAsyncActionFilter
{
    private readonly ILogger<ProductionController> _logger;

    private static readonly string[] AllowedPriorities =
        ["Low", "Normal", "High", "Urgent"];

    public ProductionController(
        ILogger<ProductionController> logger)
    {
        _logger = logger;
    }

    private CompanyScope Scope => (CompanyScope)HttpContext.Items[OperationalCompanySessions.ScopeItem]!;
    [NonAction]
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        if (HttpContext.Items[OperationalCompanySessions.ScopeItem] is not CompanyScope scope || !scope.ErpAdministrator)
        {
            context.Result = new StatusCodeResult(403);
            return;
        }
        await next();
    }

    private Task<MySqlConnection> OpenConnectionAsync(CancellationToken ct) =>
        CompanyOperationalConnection.OpenAsync(HttpContext,
            () => throw new InvalidOperationException("A central company session is required."), ct);

    private void BindStores(MySqlCommand cmd) =>
        cmd.Parameters.AddWithValue("@assignedStores", JsonSerializer.Serialize(Scope.Stores));

    private bool AllowsStore(string store) =>
        Scope.Stores.Contains(store.Trim(), StringComparer.OrdinalIgnoreCase);

    private IActionResult ServerError(Exception ex, string operation)
    {
        _logger.LogError(ex, "Production {Operation} failed.", operation);
        return StatusCode(500, new
        {
            success = false,
            message = $"Unable to {operation}. Check the API log for details."
        });
    }

    private string CurrentUser => Scope.Username;

    private static bool ValidPriority(string? priority) =>
        AllowedPriorities.Contains(priority ?? string.Empty,
            StringComparer.OrdinalIgnoreCase);

    private static bool ValidSchedulingMethod(string? method) =>
        method is not null && (method.Equals("Forward", StringComparison.OrdinalIgnoreCase) ||
                               method.Equals("Backward", StringComparison.OrdinalIgnoreCase));

    private static DateTime Utc(DateTimeOffset value) =>
        value.UtcDateTime;

    private static string ReadString(MySqlDataReader reader, string name)
    {
        var value = reader[name];
        return value == DBNull.Value ? string.Empty : Convert.ToString(value) ?? string.Empty;
    }

    private static decimal ReadDecimal(MySqlDataReader reader, string name) =>
        reader[name] == DBNull.Value ? 0m : Convert.ToDecimal(reader[name]);

    private static long ReadLong(MySqlDataReader reader, string name) =>
        reader[name] == DBNull.Value ? 0L : Convert.ToInt64(reader[name]);

    private static DateTime? ReadDateTime(MySqlDataReader reader, string name)
    {
        if (reader[name] == DBNull.Value) return null;
        return DateTime.SpecifyKind(Convert.ToDateTime(reader[name]), DateTimeKind.Utc);
    }

    private static object DbValue(string? value) =>
        string.IsNullOrWhiteSpace(value) ? DBNull.Value : value.Trim();

    private static IActionResult InvalidSchedule(DateTimeOffset start, DateTimeOffset finish)
    {
        if (finish <= start)
            return new BadRequestObjectResult(new
            {
                success = false,
                message = "Expected completion must be later than the planned start date and time."
            });

        return new BadRequestObjectResult(new { success = false, message = "Invalid production schedule." });
    }

    // GET api/production/initialize
    [HttpGet("initialize")]
    [CompanyOperation("GET", "production-management")]
    public async Task<IActionResult> Initialize(CancellationToken ct)
    {

        try
        {
            var stores = new List<object>();
            await using var cn = await OpenConnectionAsync(ct);

            const string sql = @"
                SELECT code, description
                FROM tblmultistore
                WHERE code IN (SELECT code FROM JSON_TABLE(@assignedStores, '$[*]' COLUMNS(code VARCHAR(64) PATH '$')) AS assigned_stores)
                ORDER BY code;";

            await using var cmd = new MySqlCommand(sql, cn);
            BindStores(cmd);
            await using var rd = await cmd.ExecuteReaderAsync(ct);

            while (await rd.ReadAsync(ct))
                stores.Add(new
                {
                    code = ReadString(rd, "code"),
                    description = ReadString(rd, "description")
                });

            return Ok(new { success = true, data = new { stores } });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { return ServerError(ex, "initialize production data"); }
    }

    // GET api/production/products?search=
    // Returns inventory items that have at least one unblocked BOM assigned as their finished item.
    [HttpGet("products")]
    [CompanyOperation("GET", "production-management", "search")]
    public async Task<IActionResult> GetFinishedProducts(
        [FromQuery] string? search = null,
        CancellationToken ct = default)
    {

        try
        {
            var products = new List<object>();
            await using var cn = await OpenConnectionAsync(ct);

            const string sql = @"
                SELECT i.item_code, i.description_1, i.description_2,
                       i.unit_size, i.physical_item
                FROM tblinventory i
                WHERE COALESCE(i.blocked,0)=0
                  AND COALESCE(i.item_code,'')<>''
                  AND EXISTS (
                      SELECT 1
                      FROM tblbomheader b
                      WHERE b.item_code=i.item_code
                        AND COALESCE(b.blocked,0)=0
                        AND COALESCE(b.code,'')<>''
                  )
                  AND (@search IS NULL
                       OR i.item_code LIKE @like
                       OR i.description_1 LIKE @like
                       OR i.description_2 LIKE @like)
                ORDER BY i.description_1, i.item_code;";

            await using var cmd = new MySqlCommand(sql, cn);
            var term = string.IsNullOrWhiteSpace(search) ? null : search.Trim();
            cmd.Parameters.AddWithValue("@search", term == null ? DBNull.Value : term);
            cmd.Parameters.AddWithValue("@like", term == null ? DBNull.Value : $"%{term}%");

            await using var rd = await cmd.ExecuteReaderAsync(ct);
            while (await rd.ReadAsync(ct))
            {
                products.Add(new
                {
                    itemCode = ReadString(rd, "item_code"),
                    description = ReadString(rd, "description_1"),
                    description2 = ReadString(rd, "description_2"),
                    unitSize = ReadString(rd, "unit_size"),
                    physicalItem = ReadLong(rd, "physical_item")
                });
            }

            return Ok(new { success = true, data = products });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { return ServerError(ex, "load finished products"); }
    }

    // GET api/production/boms?finishedItem=ITEMCODE&search=
    // Only returns active BOMs whose header item_code matches the selected finished product.
    [HttpGet("boms")]
    [CompanyOperation("GET", "production-management", "finishedItem", "search")]
    public async Task<IActionResult> GetFinishedProductBoms(
        [FromQuery] string finishedItem,
        [FromQuery] string? search = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(finishedItem))
            return BadRequest(new { success = false, message = "Select a finished product first." });


        try
        {
            var rows = new List<object>();
            await using var cn = await OpenConnectionAsync(ct);

            const string sql = @"
                SELECT b.code, b.description, b.item_code,
                       i.description_1 AS finished_description,
                       i.unit_size, COALESCE(b.blocked,0) AS blocked
                FROM tblbomheader b
                LEFT JOIN tblinventory i ON i.item_code=b.item_code
                WHERE b.item_code=@finishedItem
                  AND COALESCE(b.blocked,0)=0
                  AND COALESCE(b.code,'')<>''
                  AND (@search IS NULL OR b.code LIKE @like OR b.description LIKE @like)
                ORDER BY b.code;";

            await using var cmd = new MySqlCommand(sql, cn);
            cmd.Parameters.AddWithValue("@finishedItem", finishedItem.Trim());
            var term = string.IsNullOrWhiteSpace(search) ? null : search.Trim();
            cmd.Parameters.AddWithValue("@search", term == null ? DBNull.Value : term);
            cmd.Parameters.AddWithValue("@like", term == null ? DBNull.Value : $"%{term}%");

            await using var rd = await cmd.ExecuteReaderAsync(ct);
            while (await rd.ReadAsync(ct))
            {
                rows.Add(new
                {
                    code = ReadString(rd, "code"),
                    description = ReadString(rd, "description"),
                    finishedItem = ReadString(rd, "item_code"),
                    product = ReadString(rd, "finished_description"),
                    unitSize = ReadString(rd, "unit_size"),
                    status = "Active"
                });
            }

            return Ok(new { success = true, data = rows });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { return ServerError(ex, "load bills of materials for finished product"); }
    }

    // GET api/production?page=1&pageSize=50&search=&status=
    [HttpGet]
    [CompanyOperation("GET", "production-management", "page", "pageSize", "search", "status")]
    public async Task<IActionResult> List(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50,
        [FromQuery] string? search = null,
        [FromQuery] string? status = null,
        CancellationToken ct = default)
    {

        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 200);
        var offset = (long)(page - 1) * pageSize;
        var term = string.IsNullOrWhiteSpace(search) ? null : search.Trim();
        var statusFilter = string.IsNullOrWhiteSpace(status) ||
                           status.Equals("All", StringComparison.OrdinalIgnoreCase)
            ? null : status.Trim();

        const string where = @"
            WHERE h.store IN (SELECT code FROM JSON_TABLE(@assignedStores, '$[*]' COLUMNS(code VARCHAR(64) PATH '$')) AS assigned_stores)
              AND (@term IS NULL OR h.production_no LIKE @like
                   OR h.notes LIKE @like OR h.assigned_to LIKE @like
                   OR EXISTS (
                       SELECT 1 FROM tblproductionboms pb
                       WHERE pb.production_id=h.ID
                         AND (pb.bom_code LIKE @like OR pb.finished_item LIKE @like
                              OR pb.finished_description LIKE @like)))
              AND (
                   @status IS NULL
                   OR (@status='Overdue' AND h.status IN ('Scheduled','In Progress')
                       AND h.expected_completion_utc < UTC_TIMESTAMP())
                   OR (@status<>'Overdue' AND h.status=@status)
              )";

        const string countSql = "SELECT COUNT(*) FROM tblproductionheader h " + where;
        const string dataSql = @"
            SELECT h.ID, h.production_no, h.store, h.order_type,
                   h.source_reference, h.planned_quantity,
                   (SELECT pb.finished_description FROM tblproductionboms pb WHERE pb.production_id=h.ID ORDER BY pb.ID LIMIT 1) AS product_description,
                   h.planned_start_utc, h.expected_completion_utc,
                   h.actual_start_utc, h.actual_completion_utc,
                   CASE WHEN h.status IN ('Scheduled','In Progress')
                              AND h.expected_completion_utc < UTC_TIMESTAMP()
                        THEN 'Overdue' ELSE h.status END AS display_status,
                   h.priority, h.scheduling_method, h.assigned_to, h.created_by,
                   (SELECT COUNT(*) FROM tblproductionboms pb
                    WHERE pb.production_id=h.ID) AS bom_count,
                   (SELECT COUNT(*) FROM tblproductionlines pl
                    INNER JOIN tblproductionboms pb ON pb.ID=pl.production_bom_id
                    WHERE pb.production_id=h.ID) AS component_count
            FROM tblproductionheader h
            " + where + @"
            ORDER BY h.planned_start_utc, h.ID
            LIMIT @limit OFFSET @offset;";

        try
        {
            await using var cn = await OpenConnectionAsync(ct);

            int total;
            await using (var cmd = new MySqlCommand(countSql, cn))
            {
                AddListFilters(cmd, term, statusFilter);
                total = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
            }

            var rows = new List<object>();
            await using (var cmd = new MySqlCommand(dataSql, cn))
            {
                AddListFilters(cmd, term, statusFilter);
                cmd.Parameters.AddWithValue("@limit", pageSize);
                cmd.Parameters.AddWithValue("@offset", offset);

                await using var rd = await cmd.ExecuteReaderAsync(ct);
                while (await rd.ReadAsync(ct))
                {
                    rows.Add(new
                    {
                        id = ReadLong(rd, "ID"),
                        productionNo = ReadString(rd, "production_no"),
                        store = ReadString(rd, "store"),
                        orderType = ReadString(rd, "order_type"),
                        sourceReference = ReadString(rd, "source_reference"),
                        plannedQuantity = ReadDecimal(rd, "planned_quantity"),
                        product = ReadString(rd, "product_description"),
                        plannedStart = ReadDateTime(rd, "planned_start_utc"),
                        expectedCompletion = ReadDateTime(rd, "expected_completion_utc"),
                        actualStart = ReadDateTime(rd, "actual_start_utc"),
                        actualCompletion = ReadDateTime(rd, "actual_completion_utc"),
                        status = ReadString(rd, "display_status"),
                        priority = ReadString(rd, "priority"),
                        schedulingMethod = ReadString(rd, "scheduling_method"),
                        assignedTo = ReadString(rd, "assigned_to"),
                        createdBy = ReadString(rd, "created_by"),
                        bomCount = ReadLong(rd, "bom_count"),
                        componentCount = ReadLong(rd, "component_count")
                    });
                }
            }

            return Ok(new
            {
                success = true,
                data = rows,
                pagination = new
                {
                    page,
                    pageSize,
                    totalRecords = total,
                    totalPages = (int)Math.Ceiling(total / (double)pageSize)
                }
            });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { return ServerError(ex, "load production orders"); }
    }

    private void AddListFilters(MySqlCommand cmd, string? term, string? status)
    {
        BindStores(cmd);
        cmd.Parameters.AddWithValue("@term", term == null ? DBNull.Value : term);
        cmd.Parameters.AddWithValue("@like", term == null ? DBNull.Value : $"%{term}%");
        cmd.Parameters.AddWithValue("@status", status == null ? DBNull.Value : status);
    }

    // GET api/production/123
    [HttpGet("{id:long}")]
    [CompanyOperation("GET", "production-management")]
    public async Task<IActionResult> Get(long id, CancellationToken ct)
    {

        try
        {
            await using var cn = await OpenConnectionAsync(ct);

            object header;
            const string headerSql = @"
                SELECT ID, production_no, store, order_type, source_reference, planned_quantity, planned_start_utc,
                       expected_completion_utc, actual_start_utc, actual_completion_utc,
                       CASE WHEN status IN ('Scheduled','In Progress')
                                  AND expected_completion_utc < UTC_TIMESTAMP()
                            THEN 'Overdue' ELSE status END AS display_status,
                       priority, scheduling_method, assigned_to, notes, created_by, created_at_utc
                FROM tblproductionheader
                WHERE ID=@id AND store IN (SELECT code FROM JSON_TABLE(@assignedStores, '$[*]' COLUMNS(code VARCHAR(64) PATH '$')) AS assigned_stores) LIMIT 1;";

            await using (var cmd = new MySqlCommand(headerSql, cn))
            {
                BindStores(cmd);
                cmd.Parameters.AddWithValue("@id", id);
                await using var rd = await cmd.ExecuteReaderAsync(CommandBehavior.SingleRow, ct);
                if (!await rd.ReadAsync(ct))
                    return NotFound(new { success = false, message = "Production order not found." });

                header = new
                {
                    id = ReadLong(rd, "ID"),
                    productionNo = ReadString(rd, "production_no"),
                    store = ReadString(rd, "store"),
                    orderType = ReadString(rd, "order_type"),
                    sourceReference = ReadString(rd, "source_reference"),
                    plannedQuantity = ReadDecimal(rd, "planned_quantity"),
                    plannedStart = ReadDateTime(rd, "planned_start_utc"),
                    expectedCompletion = ReadDateTime(rd, "expected_completion_utc"),
                    actualStart = ReadDateTime(rd, "actual_start_utc"),
                    actualCompletion = ReadDateTime(rd, "actual_completion_utc"),
                    status = ReadString(rd, "display_status"),
                    priority = ReadString(rd, "priority"),
                    schedulingMethod = ReadString(rd, "scheduling_method"),
                    assignedTo = ReadString(rd, "assigned_to"),
                    notes = ReadString(rd, "notes"),
                    createdBy = ReadString(rd, "created_by"),
                    createdAt = ReadDateTime(rd, "created_at_utc")
                };
            }

            var boms = new List<object>();
            const string bomSql = @"
                SELECT ID, bom_code, finished_item, finished_description,
                       output_unit, batch_quantity, bom_description
                FROM tblproductionboms
                WHERE production_id=@id
                ORDER BY ID;";

            await using (var cmd = new MySqlCommand(bomSql, cn))
            {
                cmd.Parameters.AddWithValue("@id", id);
                await using var rd = await cmd.ExecuteReaderAsync(ct);
                while (await rd.ReadAsync(ct))
                {
                    boms.Add(new
                    {
                        id = ReadLong(rd, "ID"),
                        bomCode = ReadString(rd, "bom_code"),
                        finishedItem = ReadString(rd, "finished_item"),
                        finishedDescription = ReadString(rd, "finished_description"),
                        outputUnit = ReadString(rd, "output_unit"),
                        batchQuantity = ReadDecimal(rd, "batch_quantity"),
                        description = ReadString(rd, "bom_description")
                    });
                }
            }

            var lines = new List<object>();
            const string lineSql = @"
                SELECT pl.ID, pl.production_bom_id, pb.bom_code,
                       pl.line_num, pl.item_code, pl.description, pl.unit,
                       pl.bom_quantity, pl.required_quantity, pl.issued_quantity,
                       pl.actual_quantity, pl.average_cost, pl.last_cost
                FROM tblproductionlines pl
                INNER JOIN tblproductionboms pb ON pb.ID=pl.production_bom_id
                WHERE pb.production_id=@id
                ORDER BY pb.ID, pl.line_num, pl.ID;";

            await using (var cmd = new MySqlCommand(lineSql, cn))
            {
                cmd.Parameters.AddWithValue("@id", id);
                await using var rd = await cmd.ExecuteReaderAsync(ct);
                while (await rd.ReadAsync(ct))
                {
                    lines.Add(new
                    {
                        id = ReadLong(rd, "ID"),
                        productionBomId = ReadLong(rd, "production_bom_id"),
                        bomCode = ReadString(rd, "bom_code"),
                        lineNumber = ReadLong(rd, "line_num"),
                        itemCode = ReadString(rd, "item_code"),
                        description = ReadString(rd, "description"),
                        unit = ReadString(rd, "unit"),
                        bomQuantity = ReadDecimal(rd, "bom_quantity"),
                        requiredQuantity = ReadDecimal(rd, "required_quantity"),
                        issuedQuantity = ReadDecimal(rd, "issued_quantity"),
                        actualQuantity = ReadDecimal(rd, "actual_quantity"),
                        averageCost = ReadDecimal(rd, "average_cost"),
                        lastCost = ReadDecimal(rd, "last_cost")
                    });
                }
            }

            return Ok(new { success = true, data = new { header, boms, components = lines } });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { return ServerError(ex, "load production order"); }
    }

    // POST api/production
    [HttpPost]
    [CompanyOperation("POST", "production-management", MaxBodyBytes = 65536)]
    public async Task<IActionResult> Create(
        [FromBody] ProductionOrderCreateRequest request,
        CancellationToken ct)
    {
        if (request == null || string.IsNullOrWhiteSpace(request.Store))
            return BadRequest(new { success = false, message = "Production store is required." });

        if (request.Store.Trim().Length > 3)
            return BadRequest(new { success = false, message = "Store code cannot exceed 3 characters." });

        if (!AllowsStore(request.Store)) return StatusCode(403);

        if (request.ExpectedCompletion <= request.PlannedStart)
            return BadRequest(new { success = false, message = "Expected completion must be later than planned start." });

        if (request.PlannedQuantity <= 0)
            return BadRequest(new { success = false, message = "Planned quantity must be greater than zero." });

        if (!new[] { "Make to Stock", "Make to Order", "Rework" }.Contains(request.OrderType, StringComparer.OrdinalIgnoreCase))
            return BadRequest(new { success = false, message = "Invalid production order type." });

        if (!ValidPriority(request.Priority))
            return BadRequest(new { success = false, message = "Priority must be Low, Normal, High or Urgent." });

        if (!ValidSchedulingMethod(request.SchedulingMethod))
            return BadRequest(new { success = false, message = "Scheduling method must be Forward or Backward." });


        try
        {
            await using var cn = await OpenConnectionAsync(ct);
            await using var tx = await cn.BeginTransactionAsync(ct);

            try
            {
                var temporaryNo = "TMP-" + Guid.NewGuid().ToString("N")[..20];
                const string insertSql = @"
                    INSERT INTO tblproductionheader
                        (production_no, store, order_type, source_reference, planned_quantity, planned_start_utc,
                         expected_completion_utc, status, priority, scheduling_method,
                         assigned_to, notes, created_by)
                    VALUES
                        (@number, @store, @orderType, @sourceReference, @plannedQuantity, @planned, @expected,
                         'Draft', @priority, @schedulingMethod, @assigned, @notes, @createdBy);";

                long id;
                await using (var cmd = new MySqlCommand(insertSql, cn, (MySqlTransaction)tx))
                {
                    cmd.Parameters.AddWithValue("@number", temporaryNo);
                    cmd.Parameters.AddWithValue("@store", request.Store.Trim());
                    cmd.Parameters.AddWithValue("@orderType", request.OrderType.Trim());
                    cmd.Parameters.AddWithValue("@sourceReference", DbValue(request.SourceReference));
                    cmd.Parameters.AddWithValue("@plannedQuantity", request.PlannedQuantity);
                    cmd.Parameters.AddWithValue("@planned", Utc(request.PlannedStart));
                    cmd.Parameters.AddWithValue("@expected", Utc(request.ExpectedCompletion));
                    cmd.Parameters.AddWithValue("@priority", request.Priority.Trim());
                    cmd.Parameters.AddWithValue("@schedulingMethod", request.SchedulingMethod.Trim());
                    cmd.Parameters.AddWithValue("@assigned", DbValue(request.AssignedTo));
                    cmd.Parameters.AddWithValue("@notes", DbValue(request.Notes));
                    cmd.Parameters.AddWithValue("@createdBy", CurrentUser);
                    await cmd.ExecuteNonQueryAsync(ct);
                    id = cmd.LastInsertedId;
                }

                var productionNo = $"PRD{DateTime.UtcNow:yyyyMM}{id:000000}";
                await using (var cmd = new MySqlCommand(
                    "UPDATE tblproductionheader SET production_no=@number WHERE ID=@id",
                    cn, (MySqlTransaction)tx))
                {
                    cmd.Parameters.AddWithValue("@number", productionNo);
                    cmd.Parameters.AddWithValue("@id", id);
                    await cmd.ExecuteNonQueryAsync(ct);
                }

                await tx.CommitAsync(ct);
                return Ok(new
                {
                    success = true,
                    message = "Production order created as Draft. No inventory has been changed.",
                    id,
                    productionNo,
                    status = "Draft"
                });
            }
            catch
            {
                await tx.RollbackAsync(ct);
                throw;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { return ServerError(ex, "create production order"); }
    }

    // PUT api/production/123
    [HttpPut("{id:long}")]
    [CompanyOperation("PUT", "production-management", MaxBodyBytes = 65536)]
    public async Task<IActionResult> Update(
        long id,
        [FromBody] ProductionOrderUpdateRequest request,
        CancellationToken ct)
    {
        if (request == null || string.IsNullOrWhiteSpace(request.Store))
            return BadRequest(new { success = false, message = "Production store is required." });

        if (!AllowsStore(request.Store)) return StatusCode(403);

        if (request.ExpectedCompletion <= request.PlannedStart)
            return BadRequest(new { success = false, message = "Expected completion must be later than planned start." });

        if (!ValidPriority(request.Priority))
            return BadRequest(new { success = false, message = "Priority must be Low, Normal, High or Urgent." });

        if (!ValidSchedulingMethod(request.SchedulingMethod))
            return BadRequest(new { success = false, message = "Scheduling method must be Forward or Backward." });


        try
        {
            await using var cn = await OpenConnectionAsync(ct);

            const string sql = @"
                UPDATE tblproductionheader
                SET store=@store, planned_start_utc=@planned,
                    expected_completion_utc=@expected, priority=@priority,
                    scheduling_method=@schedulingMethod, assigned_to=@assigned, notes=@notes,
                    updated_at_utc=UTC_TIMESTAMP()
                WHERE ID=@id AND status='Draft' AND store=@store AND store IN (SELECT code FROM JSON_TABLE(@assignedStores, '$[*]' COLUMNS(code VARCHAR(64) PATH '$')) AS assigned_stores);";

            await using var cmd = new MySqlCommand(sql, cn);
            cmd.Parameters.AddWithValue("@store", request.Store.Trim());
            cmd.Parameters.AddWithValue("@planned", Utc(request.PlannedStart));
            cmd.Parameters.AddWithValue("@expected", Utc(request.ExpectedCompletion));
            cmd.Parameters.AddWithValue("@priority", request.Priority.Trim());
            cmd.Parameters.AddWithValue("@schedulingMethod", request.SchedulingMethod.Trim());
            cmd.Parameters.AddWithValue("@assigned", DbValue(request.AssignedTo));
            cmd.Parameters.AddWithValue("@notes", DbValue(request.Notes));
            BindStores(cmd);
            cmd.Parameters.AddWithValue("@id", id);

            var affected = await cmd.ExecuteNonQueryAsync(ct);
            if (affected == 0)
                return Conflict(new { success = false, message = "Production order was not found or is no longer in Draft status. Only Draft orders can be edited." });

            return Ok(new { success = true, message = "Production order updated." });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { return ServerError(ex, "update production order"); }
    }

    // POST api/production/123/boms
    // Attaches one BOM and snapshots its component requirements at the selected production store.
    [HttpPost("{id:long}/boms")]
    [CompanyOperation("POST", "production-management", MaxBodyBytes = 65536)]
    public async Task<IActionResult> AddBom(
        long id,
        [FromBody] ProductionOrderBomRequest request,
        CancellationToken ct)
    {
        if (request == null || string.IsNullOrWhiteSpace(request.BomCode) ||
            request.BomCode.Trim().Length > 50 || string.IsNullOrWhiteSpace(request.FinishedItem) ||
            request.FinishedItem.Trim().Length > 20 || request.BatchQuantity <= 0)
            return BadRequest(new { success = false, message = "A valid BOM, finished product and batch quantity greater than zero are required." });


        try
        {
            await using var cn = await OpenConnectionAsync(ct);
            await using var tx = await cn.BeginTransactionAsync(ct);

            try
            {
                string store;
                await using (var cmd = new MySqlCommand(
                    "SELECT store FROM tblproductionheader WHERE ID=@id AND status='Draft' AND store IN (SELECT code FROM JSON_TABLE(@assignedStores, '$[*]' COLUMNS(code VARCHAR(64) PATH '$')) AS assigned_stores) FOR UPDATE",
                    cn, (MySqlTransaction)tx))
                {
                    BindStores(cmd);
                    cmd.Parameters.AddWithValue("@id", id);
                    var value = await cmd.ExecuteScalarAsync(ct);
                    if (value == null || value == DBNull.Value)
                        return Conflict(new { success = false, message = "Production order was not found or is not in Draft status." });
                    store = Convert.ToString(value) ?? string.Empty;
                }

                const string headerSql = @"
                    SELECT h.code, h.description, h.item_code,
                           i.description_1 AS finished_description, i.unit_size
                    FROM tblbomheader h
                    LEFT JOIN tblinventory i ON i.item_code=h.item_code
                    WHERE h.code=@bom AND COALESCE(h.blocked,0)=0
                    LIMIT 1;";

                string finishedItem, finishedDescription, unit, bomDescription;
                await using (var cmd = new MySqlCommand(headerSql, cn, (MySqlTransaction)tx))
                {
                    cmd.Parameters.AddWithValue("@bom", request.BomCode.Trim());
                    await using var rd = await cmd.ExecuteReaderAsync(CommandBehavior.SingleRow, ct);
                    if (!await rd.ReadAsync(ct))
                        return NotFound(new { success = false, message = "BOM was not found or is blocked." });

                    bomDescription = ReadString(rd, "description");
                    finishedItem = ReadString(rd, "item_code");
                    finishedDescription = ReadString(rd, "finished_description");
                    unit = ReadString(rd, "unit_size");
                }

                if (!string.Equals(finishedItem, request.FinishedItem.Trim(), StringComparison.OrdinalIgnoreCase))
                    return BadRequest(new { success = false, message = $"BOM {request.BomCode.Trim()} belongs to finished product {finishedItem}, not the selected product {request.FinishedItem.Trim()}." });

                await using (var cmd = new MySqlCommand(@"SELECT COUNT(*) FROM tblproductionboms WHERE production_id=@id AND finished_item<>@item;", cn, (MySqlTransaction)tx))
                {
                    cmd.Parameters.AddWithValue("@id", id);
                    cmd.Parameters.AddWithValue("@item", finishedItem);
                    var otherProductBoms = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
                    if (otherProductBoms > 0)
                        return Conflict(new { success = false, message = "All BOMs on one production order must produce the same finished product." });
                }

                const string insertBomSql = @"
                    INSERT INTO tblproductionboms
                        (production_id, bom_code, finished_item, finished_description,
                         output_unit, batch_quantity, bom_description)
                    VALUES
                        (@productionId, @bom, @item, @finishedDescription,
                         @unit, @quantity, @description);";

                long productionBomId;
                await using (var cmd = new MySqlCommand(insertBomSql, cn, (MySqlTransaction)tx))
                {
                    cmd.Parameters.AddWithValue("@productionId", id);
                    cmd.Parameters.AddWithValue("@bom", request.BomCode.Trim());
                    cmd.Parameters.AddWithValue("@item", finishedItem);
                    cmd.Parameters.AddWithValue("@finishedDescription", DbValue(finishedDescription));
                    cmd.Parameters.AddWithValue("@unit", DbValue(unit));
                    cmd.Parameters.AddWithValue("@quantity", request.BatchQuantity);
                    cmd.Parameters.AddWithValue("@description", DbValue(bomDescription));
                    await cmd.ExecuteNonQueryAsync(ct);
                    productionBomId = cmd.LastInsertedId;
                }

                const string linesSql = @"
                    SELECT b.line_num, b.item_com, b.qty,
                           i.description_1 AS component_description,
                           i.unit_size,
                           COALESCE(m.cost_this_13,0) AS average_cost,
                           COALESCE(m.last_purchase_amnt,0) AS last_cost
                    FROM tblbomlines b
                    LEFT JOIN tblinventory i ON i.item_code=b.item_com
                    LEFT JOIN tblmultistoretrn m
                           ON m.item_code=b.item_com AND m.store_code=@store
                    WHERE b.bomcode=@bom
                    ORDER BY b.line_num, b.ID;";

                var snapshot = new List<(int Line, string Item, string Description,
                    string Unit, decimal BomQty, decimal AverageCost, decimal LastCost)>();

                await using (var cmd = new MySqlCommand(linesSql, cn, (MySqlTransaction)tx))
                {
                    cmd.Parameters.AddWithValue("@store", store);
                    cmd.Parameters.AddWithValue("@bom", request.BomCode.Trim());
                    await using var rd = await cmd.ExecuteReaderAsync(ct);
                    while (await rd.ReadAsync(ct))
                    {
                        snapshot.Add((
                            rd["line_num"] == DBNull.Value ? 0 : Convert.ToInt32(rd["line_num"]),
                            ReadString(rd, "item_com"),
                            ReadString(rd, "component_description"),
                            ReadString(rd, "unit_size"),
                            ReadDecimal(rd, "qty"),
                            ReadDecimal(rd, "average_cost"),
                            ReadDecimal(rd, "last_cost")));
                    }
                }

                if (snapshot.Count == 0)
                    return BadRequest(new { success = false, message = "The selected BOM has no component lines." });

                const string insertLineSql = @"
                    INSERT INTO tblproductionlines
                        (production_bom_id, line_num, item_code, description, unit,
                         bom_quantity, required_quantity, average_cost, last_cost)
                    VALUES
                        (@bomId, @line, @item, @description, @unit,
                         @bomQty, @requiredQty, @averageCost, @lastCost);";

                foreach (var line in snapshot)
                {
                    await using var cmd = new MySqlCommand(insertLineSql, cn, (MySqlTransaction)tx);
                    cmd.Parameters.AddWithValue("@bomId", productionBomId);
                    cmd.Parameters.AddWithValue("@line", line.Line);
                    cmd.Parameters.AddWithValue("@item", line.Item);
                    cmd.Parameters.AddWithValue("@description", DbValue(line.Description));
                    cmd.Parameters.AddWithValue("@unit", DbValue(line.Unit));
                    cmd.Parameters.AddWithValue("@bomQty", line.BomQty);
                    cmd.Parameters.AddWithValue("@requiredQty", line.BomQty * request.BatchQuantity);
                    cmd.Parameters.AddWithValue("@averageCost", line.AverageCost);
                    cmd.Parameters.AddWithValue("@lastCost", line.LastCost);
                    await cmd.ExecuteNonQueryAsync(ct);
                }

                await tx.CommitAsync(ct);
                return Ok(new
                {
                    success = true,
                    message = "BOM added to the production order. Component requirements and costs have been snapshotted; inventory has not been changed.",
                    productionBomId,
                    bomCode = request.BomCode.Trim(),
                    finishedItem,
                    batchQuantity = request.BatchQuantity,
                    componentCount = snapshot.Count
                });
            }
            catch (MySqlException ex) when (ex.Number == 1062)
            {
                await tx.RollbackAsync(ct);
                return Conflict(new { success = false, message = "This BOM has already been added to the production order." });
            }
            catch
            {
                await tx.RollbackAsync(ct);
                throw;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { return ServerError(ex, "add BOM to production order"); }
    }

    // DELETE api/production/123/boms/456 - Draft only.
    [HttpDelete("{id:long}/boms/{productionBomId:long}")]
    [CompanyOperation("DELETE", "production-management")]
    public async Task<IActionResult> RemoveBom(long id, long productionBomId, CancellationToken ct)
    {

        try
        {
            await using var cn = await OpenConnectionAsync(ct);

            const string sql = @"
                DELETE pb FROM tblproductionboms pb
                INNER JOIN tblproductionheader ph ON ph.ID=pb.production_id
                WHERE pb.ID=@bomId AND pb.production_id=@id
                  AND ph.status='Draft' AND ph.store IN (SELECT code FROM JSON_TABLE(@assignedStores, '$[*]' COLUMNS(code VARCHAR(64) PATH '$')) AS assigned_stores);";

            await using var cmd = new MySqlCommand(sql, cn);
            cmd.Parameters.AddWithValue("@bomId", productionBomId);
            BindStores(cmd);
            cmd.Parameters.AddWithValue("@id", id);

            if (await cmd.ExecuteNonQueryAsync(ct) == 0)
                return Conflict(new { success = false, message = "BOM could not be removed. Confirm the order is still in Draft status." });

            return Ok(new { success = true, message = "BOM removed from production order." });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { return ServerError(ex, "remove BOM from production order"); }
    }

    // POST api/production/123/release
    [HttpPost("{id:long}/release")]
    [CompanyOperation("POST", "production-management")]
    public async Task<IActionResult> Release(long id, CancellationToken ct)
    {

        try
        {
            await using var cn = await OpenConnectionAsync(ct);
            await using var tx = await cn.BeginTransactionAsync(ct);

            try
            {
                await using (var guard = new MySqlCommand(
                    "SELECT ID FROM tblproductionheader WHERE ID=@id AND status='Draft' AND store IN (SELECT code FROM JSON_TABLE(@assignedStores, '$[*]' COLUMNS(code VARCHAR(64) PATH '$')) AS assigned_stores) FOR UPDATE", cn, (MySqlTransaction)tx))
                {
                    guard.Parameters.AddWithValue("@id", id);
                    BindStores(guard);
                    if (await guard.ExecuteScalarAsync(ct) is null)
                        return NotFound(new { success = false, message = "Draft production order not found." });
                }
                int bomCount;
                await using (var cmd = new MySqlCommand(
                    "SELECT COUNT(*) FROM tblproductionboms WHERE production_id=@id",
                    cn, (MySqlTransaction)tx))
                {
                    cmd.Parameters.AddWithValue("@id", id);
                    bomCount = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
                }

                if (bomCount == 0)
                    return BadRequest(new { success = false, message = "Add at least one BOM before releasing this production order." });

                await using var update = new MySqlCommand(@"
                    UPDATE tblproductionheader
                    SET status='Scheduled'
                    WHERE ID=@id AND status='Draft' AND store IN (SELECT code FROM JSON_TABLE(@assignedStores, '$[*]' COLUMNS(code VARCHAR(64) PATH '$')) AS assigned_stores)
                      AND expected_completion_utc > planned_start_utc;",
                    cn, (MySqlTransaction)tx);
                BindStores(update);
                update.Parameters.AddWithValue("@id", id);

                if (await update.ExecuteNonQueryAsync(ct) == 0)
                    return Conflict(new { success = false, message = "Production order was not found, is not Draft, or has an invalid schedule." });

                await tx.CommitAsync(ct);
                return Ok(new { success = true, message = "Production order released and scheduled. No inventory has been changed.", status = "Scheduled" });
            }
            catch
            {
                await tx.RollbackAsync(ct);
                throw;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { return ServerError(ex, "release production order"); }
    }

    // POST api/production/123/manufacture
    // This is an explicit user action. It starts the production run; it does not
    // silently post stock or ledger movements. Those require the posting workflow.
    [HttpPost("{id:long}/manufacture")]
    [CompanyOperation("POST", "production-management")]
    public async Task<IActionResult> Manufacture(long id, CancellationToken ct)
    {

        try
        {
            await using var cn = await OpenConnectionAsync(ct);

            const string sql = @"
                UPDATE tblproductionheader
                SET status='In Progress',
                    actual_start_utc=COALESCE(actual_start_utc, UTC_TIMESTAMP())
                WHERE ID=@id AND status='Scheduled' AND store IN (SELECT code FROM JSON_TABLE(@assignedStores, '$[*]' COLUMNS(code VARCHAR(64) PATH '$')) AS assigned_stores)
                  AND EXISTS (SELECT 1 FROM tblproductionboms pb
                              WHERE pb.production_id=@id);";

            await using var cmd = new MySqlCommand(sql, cn);
            BindStores(cmd);
            cmd.Parameters.AddWithValue("@id", id);

            if (await cmd.ExecuteNonQueryAsync(ct) == 0)
                return Conflict(new { success = false, message = "Only a Scheduled production order with at least one BOM can be started." });

            return Ok(new
            {
                success = true,
                message = "Production run started. Inventory has not yet been posted; complete the production posting workflow before stock is updated.",
                status = "In Progress"
            });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { return ServerError(ex, "start manufacturing"); }
    }

    // POST api/production/123/complete
    [HttpPost("{id:long}/complete")]
    [CompanyOperation("POST", "production-management")]
    public async Task<IActionResult> Complete(long id, CancellationToken ct)
    {

        try
        {
            await using var cn = await OpenConnectionAsync(ct);

            const string sql = @"
                UPDATE tblproductionheader
                SET status='Completed',
                    actual_completion_utc=UTC_TIMESTAMP()
                WHERE ID=@id AND status='In Progress' AND store IN (SELECT code FROM JSON_TABLE(@assignedStores, '$[*]' COLUMNS(code VARCHAR(64) PATH '$')) AS assigned_stores);";

            await using var cmd = new MySqlCommand(sql, cn);
            BindStores(cmd);
            cmd.Parameters.AddWithValue("@id", id);

            if (await cmd.ExecuteNonQueryAsync(ct) == 0)
                return Conflict(new { success = false, message = "Only an In Progress production order can be completed." });

            return Ok(new
            {
                success = true,
                message = "Production order marked Completed. Inventory posting must be handled by the production posting workflow.",
                status = "Completed"
            });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { return ServerError(ex, "complete production order"); }
    }

    // POST api/production/123/cancel
    [HttpPost("{id:long}/cancel")]
    [CompanyOperation("POST", "production-management")]
    public async Task<IActionResult> Cancel(long id, CancellationToken ct)
    {

        try
        {
            await using var cn = await OpenConnectionAsync(ct);

            const string sql = @"
                UPDATE tblproductionheader
                SET status='Cancelled'
                WHERE ID=@id AND status IN ('Draft','Scheduled') AND store IN (SELECT code FROM JSON_TABLE(@assignedStores, '$[*]' COLUMNS(code VARCHAR(64) PATH '$')) AS assigned_stores);";

            await using var cmd = new MySqlCommand(sql, cn);
            BindStores(cmd);
            cmd.Parameters.AddWithValue("@id", id);

            if (await cmd.ExecuteNonQueryAsync(ct) == 0)
                return Conflict(new { success = false, message = "Only Draft or Scheduled production orders can be cancelled." });

            return Ok(new { success = true, message = "Production order cancelled.", status = "Cancelled" });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { return ServerError(ex, "cancel production order"); }
    }

    // GET api/production/overdue
    // Read-only overdue orders; notification creation belongs in a separate authorized workflow.
    [HttpGet("overdue")]
    [CompanyOperation("GET", "production-management")]
    public async Task<IActionResult> Overdue(CancellationToken ct)
    {

        try
        {
            await using var cn = await OpenConnectionAsync(ct);

            const string sql = @"
                SELECT h.ID, h.production_no, h.store, h.status, h.priority, h.scheduling_method,
                       h.assigned_to, h.planned_start_utc, h.expected_completion_utc,
                       TIMESTAMPDIFF(MINUTE, h.expected_completion_utc, UTC_TIMESTAMP()) AS overdue_minutes
                FROM tblproductionheader h
                WHERE h.status IN ('Scheduled','In Progress')
                  AND h.store IN (SELECT code FROM JSON_TABLE(@assignedStores, '$[*]' COLUMNS(code VARCHAR(64) PATH '$')) AS assigned_stores)
                  AND h.expected_completion_utc < UTC_TIMESTAMP()
                ORDER BY h.expected_completion_utc;";

            var rows = new List<object>();
            await using (var cmd = new MySqlCommand(sql, cn))
            {
                BindStores(cmd);
                await using var rd = await cmd.ExecuteReaderAsync(ct);
                while (await rd.ReadAsync(ct))
                {
                    rows.Add(new
                    {
                        id = ReadLong(rd, "ID"),
                        productionNo = ReadString(rd, "production_no"),
                        store = ReadString(rd, "store"),
                        status = ReadString(rd, "status"),
                        priority = ReadString(rd, "priority"),
                        schedulingMethod = ReadString(rd, "scheduling_method"),
                        assignedTo = ReadString(rd, "assigned_to"),
                        plannedStart = ReadDateTime(rd, "planned_start_utc"),
                        expectedCompletion = ReadDateTime(rd, "expected_completion_utc"),
                        overdueMinutes = ReadLong(rd, "overdue_minutes")
                    });
                }
            }

            return Ok(new { success = true, count = rows.Count, data = rows });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { return ServerError(ex, "load overdue production orders"); }
    }
}
