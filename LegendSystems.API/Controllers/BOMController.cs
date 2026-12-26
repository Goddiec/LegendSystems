using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;
using System.Data;
using LegendSystems.API.Authentication;

namespace LegendSystems.API.Controllers;

[ApiController]
[Route("api/bom-edit")]
[Route("api/bom")]
[Authorize]
public sealed class BOMController : ControllerBase
{
    private readonly ILogger<BOMController> _logger;

    public BOMController(ILogger<BOMController> logger)
    {
        _logger = logger;
    }

    private CompanyScope? Scope => HttpContext.Items[OperationalCompanySessions.ScopeItem] as CompanyScope;
    private bool Allowed(string? store) => !string.IsNullOrWhiteSpace(store) && Scope?.Stores.Contains(store.Trim(), StringComparer.Ordinal) == true;
    private IActionResult StoreDenied() => StatusCode(403, new { success = false, message = "Store access denied." });
    private Task<MySqlConnection> OpenAsync(CancellationToken ct) =>
        CompanyOperationalConnection.OpenAsync(HttpContext, () => throw new InvalidOperationException("Central company session required."), ct);
    private string StoreFilter(string column) => Scope is { Stores.Count: > 0 } scope
        ? column + " IN (" + string.Join(",", scope.Stores.Select((_, i) => "@allowed" + i)) + ")" : "1=0";
    private void BindStores(MySqlCommand cmd)
    {
        if (Scope is { } scope)
            for (int i = 0; i < scope.Stores.Count; i++) cmd.Parameters.AddWithValue("@allowed" + i, scope.Stores[i]);
    }
    // Lock all matching headers and lines before modifying a reference.
    private async Task<bool> CanModifyAsync(MySqlConnection cn, MySqlTransaction tx, string code, CancellationToken ct)
    {
        foreach (var sql in new[] { "SELECT store FROM tblbomheader WHERE code=@code FOR UPDATE", "SELECT store FROM tblbomlines WHERE bomcode=@code FOR UPDATE" })
        {
            await using var cmd = new MySqlCommand(sql, cn, tx);
            cmd.Parameters.AddWithValue("@code", code);
            await using var rd = await cmd.ExecuteReaderAsync(ct);
            while (await rd.ReadAsync(ct)) if (!Allowed(S(rd, "store"))) return false;
        }
        return true;
    }

    private IActionResult ServerError(Exception ex, string operation)
    {
        _logger.LogError(ex, "BOM {Operation} failed. Trace: {TraceId}", operation, HttpContext.TraceIdentifier);
        return StatusCode(500, new { success = false, message = $"Unable to {operation}. Check the API log for details.", traceId = HttpContext.TraceIdentifier });
    }

    [HttpGet("initialize")]
    [CompanyOperation("GET", "ERPEditItem")]
    public async Task<IActionResult> Initialize(CancellationToken ct)
    {
        if (Scope is null) return StoreDenied();
        try
        {
            await using var cn = await OpenAsync(ct);
            var stores = new List<object>();
            await using (var cmd = new MySqlCommand("SELECT code AS Code, COALESCE(NULLIF(TRIM(alias),''),description) AS Description FROM tblmultistore WHERE " + StoreFilter("code") + " ORDER BY code", cn))
            {
                BindStores(cmd); await using var rd = await cmd.ExecuteReaderAsync(ct);
                while (await rd.ReadAsync(ct)) stores.Add(new { code = S(rd, "Code"), description = S(rd, "Description") });
            }
            bool hasBom;
            await using (var cmd = new MySqlCommand("SELECT EXISTS(SELECT 1 FROM tblbomheader WHERE " + StoreFilter("store") + " LIMIT 1)", cn))
            { BindStores(cmd); hasBom = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct)) == 1; }
            return Ok(new { success = true, data = new { hasBom, stores } });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { return ServerError(ex, "initialize BOM data"); }
    }

    [HttpGet("next-number/{storeCode}")]
    [CompanyOperation("GET", "ERPEditItem")]
    public async Task<IActionResult> NextNumber(string storeCode, CancellationToken ct)
    {
        if (Scope is null) return StoreDenied();
        if (!Allowed(storeCode)) return StoreDenied();
        const string sql = "SELECT CONCAT(BOMCode, LPAD(code_12 + 1, 5, '0')) FROM tblmultistore WHERE code=@store LIMIT 1";
        try
        {
            await using var cn = await OpenAsync(ct);
            await using var cmd = new MySqlCommand(sql, cn); cmd.Parameters.AddWithValue("@store", storeCode);
            var value = await cmd.ExecuteScalarAsync(ct);
            if (value == null || value == DBNull.Value) return NotFound(new { success = false, message = "Store not found." });
            return Ok(new { success = true, bomReference = Convert.ToString(value) });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { return ServerError(ex, "generate BOM number"); }
    }


    [HttpGet("all")]
    [CompanyOperation("GET", "ERPEditItem", "page", "pageSize", "search", "status")]
    public async Task<IActionResult> GetAllBoms(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50,
        [FromQuery] string? search = null,
        [FromQuery] string? status = null,
        CancellationToken ct = default)
    {
        if (Scope is null) return StoreDenied();

        // Always limit the page size to 50.
        page = Math.Max(1, page);
        pageSize = 50;

        var offset = (page - 1) * pageSize;

        var conditions = new List<string> { StoreFilter("h.store") };

        if (!string.IsNullOrWhiteSpace(search))
        {
            conditions.Add(@"
            (
                h.code LIKE @search
                OR h.description LIKE @search
                OR h.item_code LIKE @search
                OR i.description_1 LIKE @search
            )");
        }

        if (string.Equals(status, "active",
            StringComparison.OrdinalIgnoreCase))
        {
            conditions.Add("COALESCE(h.blocked, 0) = 0");
        }
        else if (string.Equals(status, "blocked",
            StringComparison.OrdinalIgnoreCase))
        {
            conditions.Add("COALESCE(h.blocked, 0) <> 0");
        }

        var where = conditions.Count > 0
            ? "WHERE " + string.Join(" AND ", conditions)
            : "";

        var countSql = $@"
        SELECT COUNT(DISTINCT h.ID)
        FROM tblbomheader h
        LEFT JOIN tblinventory i
            ON i.item_code = h.item_code
        {where}";

        var dataSql = $@"
        SELECT
            h.code AS code,
            h.item_code AS itemCode,
            COALESCE(i.description_1, h.description, '') AS finishedProduct,

            (
                SELECT COUNT(*)
                FROM tblbomlines l
                WHERE l.bomcode = h.code AND l.store = h.store
            ) AS componentCount,

            CASE
                WHEN COALESCE(h.blocked, 0) = 0
                THEN 'Active'
                ELSE 'Blocked'
            END AS versionStatus

        FROM tblbomheader h

        LEFT JOIN tblinventory i
            ON i.item_code = h.item_code

        {where}

        ORDER BY h.code
        LIMIT @pageSize OFFSET @offset";

        try
        {
            await using var cn = await OpenAsync(ct);

            int totalItems;

            await using (var countCmd =
                new MySqlCommand(countSql, cn))
            {
                BindStores(countCmd);
                if (!string.IsNullOrWhiteSpace(search))
                    countCmd.Parameters.AddWithValue(
                        "@search", $"%{search.Trim()}%");

                totalItems = Convert.ToInt32(
                    await countCmd.ExecuteScalarAsync(ct));
            }

            var rows = new List<object>();

            await using (var cmd = new MySqlCommand(dataSql, cn))
            {
                BindStores(cmd);
                if (!string.IsNullOrWhiteSpace(search))
                    cmd.Parameters.AddWithValue(
                        "@search", $"%{search.Trim()}%");

                cmd.Parameters.AddWithValue("@pageSize", pageSize);
                cmd.Parameters.AddWithValue("@offset", offset);

                await using var rd = await cmd.ExecuteReaderAsync(ct);

                while (await rd.ReadAsync(ct))
                {
                    rows.Add(new
                    {
                        code = S(rd, "code"),
                        itemCode = S(rd, "itemCode"),
                        finishedProduct = S(rd, "finishedProduct"),
                        revision = (string?)null,
                        outputQty = (decimal?)null,
                        components = I(rd, "componentCount"),
                        effectiveFrom = (DateTime?)null,
                        versionStatus = S(rd, "versionStatus")
                    });
                }
            }

            var totalPages = (int)Math.Ceiling(
                totalItems / (double)pageSize);

            return Ok(new
            {
                success = true,
                data = rows,
                pagination = new
                {
                    page,
                    pageSize,
                    totalItems,
                    totalPages,
                    hasPreviousPage = page > 1,
                    hasNextPage = page < totalPages
                }
            });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return ServerError(ex, "load BOM records");
        }
    }


    [HttpGet("first")]
    [HttpGet("last")]
    [CompanyOperation("GET", "ERPEditItem")]
    public async Task<IActionResult> NavigateEnd(CancellationToken ct)
    {
        var isFirst = HttpContext.Request.Path.Value?.EndsWith("first", StringComparison.OrdinalIgnoreCase) == true;
        return await GetNavigationCode(isFirst ? "ASC" : "DESC", null, ct);
    }

    [HttpPost("previous")]
    [CompanyOperation("POST", "ERPEditItem", MaxBodyBytes = 1048576)]
    public Task<IActionResult> Previous([FromBody] BomNavigationRequest request, CancellationToken ct) => GetNavigationCode("DESC", request?.CurrentCode, ct);

    [HttpPost("next")]
    [CompanyOperation("POST", "ERPEditItem", MaxBodyBytes = 1048576)]
    public Task<IActionResult> Next([FromBody] BomNavigationRequest request, CancellationToken ct) => GetNavigationCode("ASC", request?.CurrentCode, ct);

    private async Task<IActionResult> GetNavigationCode(string direction, string? current, CancellationToken ct)
    {
        if (Scope is null) return StoreDenied();
        var op = direction == "ASC" ? ">" : "<";
        var order = direction;
        var sql = string.IsNullOrWhiteSpace(current)
            ? $"SELECT code FROM tblbomheader WHERE {StoreFilter("store")} ORDER BY id {order} LIMIT 1"
            : $"SELECT code FROM tblbomheader WHERE {StoreFilter("store")} AND code {op} @code ORDER BY code {order} LIMIT 1";
        try
        {
            await using var cn = await OpenAsync(ct);
            await using var cmd = new MySqlCommand(sql, cn);
            BindStores(cmd);
            if (!string.IsNullOrWhiteSpace(current)) cmd.Parameters.AddWithValue("@code", current.Trim());
            var code = await cmd.ExecuteScalarAsync(ct);
            if (code == null || code == DBNull.Value) return NotFound(new { success = false, message = "No matching BOM record found." });
            return Ok(new { success = true, code = Convert.ToString(code) });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { return ServerError(ex, "navigate BOM records"); }
    }

    [HttpGet("{code}")]
    [CompanyOperation("GET", "ERPEditItem")]
    public async Task<IActionResult> GetBom(string code, CancellationToken ct)
    {
        if (Scope is null) return StoreDenied();
        string sql = @"SELECT h.ID, h.code, h.description, h.description2, h.item_code,
            h.blocked, h.print_details, h.lock_item, h.update_price, h.store,
            h.labour_cost, h.direct_cost, h.other_cost, h.notes, h.price_1, h.price_2,
            h.price_3, h.price_4, h.price_5, h.price_6, h.price_7, h.price_8, h.price_9, h.price_10,
            i.description_1 AS item_description, i.unit_size,
            s.description AS store_description
            FROM tblbomheader h
            LEFT JOIN tblinventory i ON i.item_code=h.item_code
            LEFT JOIN tblmultistore s ON s.code=h.store
            WHERE h.code=@code AND " + StoreFilter("h.store") + " LIMIT 1";
        try
        {
            await using var cn = await OpenAsync(ct);
            object? header;
            string headerStore;
            await using (var cmd = new MySqlCommand(sql, cn))
            {
                BindStores(cmd);
                cmd.Parameters.AddWithValue("@code", code.Trim());
                await using var rd = await cmd.ExecuteReaderAsync(CommandBehavior.SingleRow, ct);
                if (!await rd.ReadAsync(ct)) return NotFound(new { success = false, message = "BOM not found." });
                headerStore = S(rd, "store");
                header = new
                {
                    id = I(rd, "ID"),
                    code = S(rd, "code"),
                    description = S(rd, "description"),
                    description2 = S(rd, "description2"),
                    itemCode = S(rd, "item_code"),
                    itemDescription = S(rd, "item_description"),
                    unit = S(rd, "unit_size"),
                    blocked = B(rd, "blocked"),
                    printDetails = B(rd, "print_details"),
                    lockBom = B(rd, "lock_item"),
                    updatePrice = B(rd, "update_price"),
                    storeCode = S(rd, "store"),
                    storeDescription = S(rd, "store_description"),
                    labourCost = D(rd, "labour_cost"),
                    directCost = D(rd, "direct_cost"),
                    otherCost = D(rd, "other_cost"),
                    notes = S(rd, "notes"),
                    prices = Enumerable.Range(1, 10).ToDictionary(n => $"price{n}", n => D(rd, $"price_{n}"))
                };
            }
            var lines = await LoadLines(cn, code.Trim(), headerStore, ct);
            return Ok(new { success = true, data = new { header, components = lines } });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { return ServerError(ex, "load BOM"); }
    }

    [HttpGet("bom-lines/{bomCode}")]
    [CompanyOperation("GET", "ERPEditItem", "storeCode")]
    public async Task<IActionResult> GetBomLines(string bomCode, [FromQuery] string? storeCode, CancellationToken ct)
    {
        if (Scope is null) return StoreDenied();
        if (!string.IsNullOrWhiteSpace(storeCode) && !Allowed(storeCode)) return StoreDenied();
        try { await using var cn = await OpenAsync(ct); return Ok(new { success = true, data = await LoadLines(cn, bomCode, storeCode, ct) }); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { return ServerError(ex, "load BOM components"); }
    }

    private async Task<List<object>> LoadLines(MySqlConnection cn, string bomCode, string? store, CancellationToken ct)
    {
        string sql = @"SELECT b.ID, b.line_num, b.store, b.item_code, b.item_com, b.ratio, b.qty,
            i.description_1 AS description, i.unit_size,
            COALESCE(m.cost_this_13,0) AS avg_cost, COALESCE(m.last_purchase_amnt,0) AS last_cost
            FROM tblbomlines b
            LEFT JOIN tblinventory i ON i.item_code=b.item_com
            LEFT JOIN tblmultistoretrn m ON m.item_code=b.item_com AND m.store_code=b.store
            WHERE b.bomcode=@bom AND (@store IS NULL OR b.store=@store) AND " + StoreFilter("b.store") + " AND EXISTS (SELECT 1 FROM tblbomheader h WHERE h.code=b.bomcode AND h.store=b.store) " + @"
            ORDER BY b.line_num, b.ID";
        var rows = new List<object>(); await using var cmd = new MySqlCommand(sql, cn);
        BindStores(cmd); cmd.Parameters.AddWithValue("@bom", bomCode); cmd.Parameters.AddWithValue("@store", string.IsNullOrWhiteSpace(store) ? DBNull.Value : store.Trim());
        await using var rd = await cmd.ExecuteReaderAsync(ct);
        while (await rd.ReadAsync(ct)) rows.Add(new { id = I(rd, "ID"), lineNumber = I(rd, "line_num"), storeCode = S(rd, "store"), manufacturedItemCode = S(rd, "item_code"), itemCode = S(rd, "item_com"), description = S(rd, "description"), ratio = D(rd, "ratio"), unit = S(rd, "unit_size"), quantity = D(rd, "qty"), avgCost = D(rd, "avg_cost"), lastCost = D(rd, "last_cost"), avgTotal = D(rd, "avg_cost") * D(rd, "qty"), lastTotal = D(rd, "last_cost") * D(rd, "qty") });
        return rows;
    }

    [HttpGet("bom-code-exists/{code}")]
    [CompanyOperation("GET", "ERPEditItem")]
    public async Task<IActionResult> CodeExists(string code, CancellationToken ct)
    {
        if (Scope is null) return StoreDenied();
        try { await using var cn = await OpenAsync(ct); await using var cmd = new MySqlCommand("SELECT EXISTS(SELECT 1 FROM tblbomheader WHERE code=@code AND " + StoreFilter("store") + ")", cn); BindStores(cmd); cmd.Parameters.AddWithValue("@code", code); var exists = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct)) == 1; return Ok(new { success = true, exists }); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { return ServerError(ex, "validate BOM reference"); }
    }

    [HttpGet("item-lookup")]
    [CompanyOperation("GET", "ERPEditItem", "itemCode", "storeCode")]
    public async Task<IActionResult> ItemLookup([FromQuery] string itemCode, [FromQuery] string storeCode, CancellationToken ct)
    {
        if (Scope is null) return StoreDenied();
        if (!Allowed(storeCode)) return StoreDenied();
        const string sql = @"SELECT i.item_code, i.description_1, i.unit_size, COALESCE(m.cost_this_13,0) avg_cost, COALESCE(m.last_purchase_amnt,0) last_cost
            FROM tblinventory i LEFT JOIN tblmultistoretrn m ON m.item_code=i.item_code AND m.store_code=@store
            WHERE i.item_code=@item LIMIT 1";
        try { await using var cn = await OpenAsync(ct); await using var cmd = new MySqlCommand(sql, cn); cmd.Parameters.AddWithValue("@item", itemCode.Trim()); cmd.Parameters.AddWithValue("@store", storeCode.Trim()); await using var rd = await cmd.ExecuteReaderAsync(CommandBehavior.SingleRow, ct); if (!await rd.ReadAsync(ct)) return NotFound(new { success = false, message = "Item not found." }); return Ok(new { success = true, data = new { itemCode = S(rd, "item_code"), description = S(rd, "description_1"), unit = S(rd, "unit_size"), avgCost = D(rd, "avg_cost"), lastCost = D(rd, "last_cost") } }); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { return ServerError(ex, "look up inventory item"); }
    }

    [HttpGet("validate-manufactured-item")]
    [CompanyOperation("GET", "ERPEditItem", "itemCode", "storeCode")]
    public async Task<IActionResult> ValidateManufacturedItem([FromQuery] string itemCode, [FromQuery] string storeCode, CancellationToken ct)
    {
        if (Scope is null) return StoreDenied();
        if (!Allowed(storeCode)) return StoreDenied();
        try { await using var cn = await OpenAsync(ct); await using var cmd = new MySqlCommand("SELECT i.item_code,i.description_1 FROM tblinventory i INNER JOIN tblmultistoretrn m ON m.item_code=i.item_code AND m.store_code=@store WHERE i.item_code=@item LIMIT 1", cn); cmd.Parameters.AddWithValue("@item", itemCode.Trim()); cmd.Parameters.AddWithValue("@store", storeCode.Trim()); await using var rd = await cmd.ExecuteReaderAsync(CommandBehavior.SingleRow, ct); if (!await rd.ReadAsync(ct)) return Ok(new { success = true, exist = false }); return Ok(new { success = true, exist = true, itemCode = S(rd, "item_code"), description = S(rd, "description_1") }); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { return ServerError(ex, "validate manufactured item"); }
    }

    [HttpGet("item-prices/{itemCode}")]
    [CompanyOperation("GET", "ERPEditItem", "storeCode")]
    public async Task<IActionResult> ItemPrices(string itemCode, [FromQuery] string? storeCode, CancellationToken ct)
    {
        if (Scope is null) return StoreDenied();
        if (!string.IsNullOrWhiteSpace(storeCode) && !Allowed(storeCode)) return StoreDenied();
        var fields = string.Join(",", Enumerable.Range(1, 8).SelectMany(n => new[] { $"selling_incl_{n}", $"selling_excl_{n}" }));
        var sql = $"SELECT {fields} FROM tblmultistoretrn WHERE item_code=@item AND (@store IS NULL OR store_code=@store) AND {StoreFilter("store_code")} ORDER BY store_code LIMIT 1";
        try { await using var cn = await OpenAsync(ct); await using var cmd = new MySqlCommand(sql, cn); BindStores(cmd); cmd.Parameters.AddWithValue("@item", itemCode); cmd.Parameters.AddWithValue("@store", string.IsNullOrWhiteSpace(storeCode) ? DBNull.Value : storeCode.Trim()); await using var rd = await cmd.ExecuteReaderAsync(CommandBehavior.SingleRow, ct); if (!await rd.ReadAsync(ct)) return NotFound(new { success = false, message = "Item prices not found." }); var prices = new List<object>(); for (int n = 1; n <= 8; n++) prices.Add(new { priceList = n, exclusive = D(rd, $"selling_excl_{n}"), inclusive = D(rd, $"selling_incl_{n}") }); return Ok(new { success = true, data = prices }); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { return ServerError(ex, "load item selling prices"); }
    }

    [HttpGet("search")]
    [HttpGet("list")]
    [CompanyOperation("GET", "ERPEditItem", "search")]
    public async Task<IActionResult> Search([FromQuery] string? search, CancellationToken ct)
    {
        if (Scope is null) return StoreDenied();
        string sql = @"SELECT code,description,description2,item_code,store FROM tblbomheader
            WHERE (@term IS NULL OR code LIKE @like OR description LIKE @like OR description2 LIKE @like OR item_code LIKE @like) AND " + StoreFilter("store") + @"
            ORDER BY code LIMIT 200";
        try { var rows = new List<object>(); await using var cn = await OpenAsync(ct); await using var cmd = new MySqlCommand(sql, cn); BindStores(cmd); var term = string.IsNullOrWhiteSpace(search) ? null : search.Trim(); cmd.Parameters.AddWithValue("@term", term == null ? DBNull.Value : term); cmd.Parameters.AddWithValue("@like", term == null ? DBNull.Value : $"%{term}%"); await using var rd = await cmd.ExecuteReaderAsync(ct); while (await rd.ReadAsync(ct)) rows.Add(new { code = S(rd, "code"), description = S(rd, "description"), description2 = S(rd, "description2"), itemCode = S(rd, "item_code"), storeCode = S(rd, "store") }); return Ok(new { success = true, data = rows }); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { return ServerError(ex, "search BOM records"); }
    }

    [HttpPost("save")]
    [CompanyOperation("POST", "ERPEditItem", MaxBodyBytes = 1048576)]
    public Task<IActionResult> Save([FromBody] BomSaveRequest request, CancellationToken ct) => SaveCore(request, ct);
    [HttpPost("create")]
    [CompanyOperation("POST", "ERPEditItem", MaxBodyBytes = 1048576)]
    public Task<IActionResult> Create([FromBody] BomSaveRequest request, CancellationToken ct) => SaveCore(request, ct);
    [HttpPut("update")]
    [CompanyOperation("PUT", "ERPEditItem", MaxBodyBytes = 1048576)]
    public Task<IActionResult> Update([FromBody] BomSaveRequest request, CancellationToken ct) => SaveCore(request, ct);
    [HttpPost("check-and-save")]
    [CompanyOperation("POST", "ERPEditItem", MaxBodyBytes = 1048576)]
    public Task<IActionResult> CheckAndSave([FromBody] BomSaveRequest request, CancellationToken ct) => SaveCore(request, ct);

    private async Task<IActionResult> SaveCore(BomSaveRequest request, CancellationToken ct)
    {
        if (request == null || string.IsNullOrWhiteSpace(request.Code) || string.IsNullOrWhiteSpace(request.Store) || string.IsNullOrWhiteSpace(request.ItemCode))
            return BadRequest(new { success = false, message = "BOM reference, store and manufactured item are required." });
        if (request.Code.Length > 50 || request.Store.Length > 3) return BadRequest(new { success = false, message = "BOM reference or store code exceeds the allowed length." });
        if (!Allowed(request.Store)) return StoreDenied();
        request.Components ??= new();
        request.Prices ??= new();
        if (request.Components.Any(x => string.IsNullOrWhiteSpace(x.ItemCode) || x.Quantity < 0 || x.Ratio < 0)) return BadRequest(new { success = false, message = "Each component needs an item code and non-negative quantity and ratio." });
        if (Scope is null) return StoreDenied();
        const string update = @"UPDATE tblbomheader SET description=@description,description2=@description2,item_code=@item,
            blocked=@blocked,print_details=@print,lock_item=@locked,update_price=@updatePrice,store=@store,
            labour_cost=@labour,direct_cost=@direct,other_cost=@other,notes=@notes,
            price_1=@p1,price_2=@p2,price_3=@p3,price_4=@p4,price_5=@p5,price_6=@p6,price_7=@p7,price_8=@p8,price_9=@p9,price_10=@p10
            WHERE code=@code";
        const string insert = @"INSERT INTO tblbomheader(code,description,description2,item_code,blocked,print_details,lock_item,update_price,store,labour_cost,direct_cost,other_cost,notes,price_1,price_2,price_3,price_4,price_5,price_6,price_7,price_8,price_9,price_10)
            VALUES(@code,@description,@description2,@item,@blocked,@print,@locked,@updatePrice,@store,@labour,@direct,@other,@notes,@p1,@p2,@p3,@p4,@p5,@p6,@p7,@p8,@p9,@p10)";
        try
        {
            await using var cn = await OpenAsync(ct); await using var tx = await cn.BeginTransactionAsync(ct);
            try
            {
                if (!await CanModifyAsync(cn, (MySqlTransaction)tx, request.Code.Trim(), ct)) return StoreDenied();
                await using (var cmd = new MySqlCommand("SELECT EXISTS(SELECT 1 FROM tblbomheader WHERE code=@code)", cn, (MySqlTransaction)tx))
                { cmd.Parameters.AddWithValue("@code", request.Code.Trim()); var exists = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct)) == 1; await using var save = new MySqlCommand(exists ? update : insert, cn, (MySqlTransaction)tx); AddHeaderParameters(save, request); await save.ExecuteNonQueryAsync(ct); }
                await using (var del = new MySqlCommand("DELETE FROM tblbomlines WHERE bomcode=@code", cn, (MySqlTransaction)tx)) { del.Parameters.AddWithValue("@code", request.Code.Trim()); await del.ExecuteNonQueryAsync(ct); }
                const string lineSql = "INSERT INTO tblbomlines(bomcode,line_num,store,item_code,qty,item_com,ratio) VALUES(@bom,@line,@store,@item,@qty,@component,@ratio)";
                var lineNo = 0; foreach (var line in request.Components)
                {
                    await using var cmd = new MySqlCommand(lineSql, cn, (MySqlTransaction)tx);
                    cmd.Parameters.AddWithValue("@bom", request.Code.Trim()); cmd.Parameters.AddWithValue("@line", line.LineNumber > 0 ? line.LineNumber : ++lineNo);
                    cmd.Parameters.AddWithValue("@store", request.Store.Trim()); cmd.Parameters.AddWithValue("@item", request.ItemCode.Trim()); cmd.Parameters.AddWithValue("@qty", line.Quantity);
                    cmd.Parameters.AddWithValue("@component", line.ItemCode.Trim()); cmd.Parameters.AddWithValue("@ratio", line.Ratio); await cmd.ExecuteNonQueryAsync(ct);
                }
                await tx.CommitAsync(ct);
                return Ok(new { success = true, message = "BOM saved successfully.", code = request.Code.Trim(), componentCount = request.Components.Count });
            }
            catch { await tx.RollbackAsync(CancellationToken.None); throw; }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { return ServerError(ex, "save BOM"); }
    }

    private static void AddHeaderParameters(MySqlCommand c, BomSaveRequest r)
    {
        c.Parameters.AddWithValue("@code", r.Code.Trim()); c.Parameters.AddWithValue("@description", (object?)r.Description ?? DBNull.Value);
        c.Parameters.AddWithValue("@description2", (object?)r.Description2 ?? DBNull.Value); c.Parameters.AddWithValue("@item", r.ItemCode.Trim());
        c.Parameters.AddWithValue("@blocked", r.Blocked ? 1 : 0); c.Parameters.AddWithValue("@print", r.PrintDetails ? 1 : 0); c.Parameters.AddWithValue("@locked", r.LockBom ? 1 : 0); c.Parameters.AddWithValue("@updatePrice", r.UpdatePrice ? 1 : 0);
        c.Parameters.AddWithValue("@store", r.Store.Trim()); c.Parameters.AddWithValue("@labour", r.LabourCost); c.Parameters.AddWithValue("@direct", r.DirectCost); c.Parameters.AddWithValue("@other", r.OtherCost); c.Parameters.AddWithValue("@notes", (object?)r.Notes ?? DBNull.Value);
        for (int n = 1; n <= 10; n++) c.Parameters.AddWithValue($"@p{n}", r.Prices.TryGetValue(n, out var value) ? value : 0m);
    }

    [HttpDelete("delete-line/{bomCode}/{itemCom}")]
    [CompanyOperation("DELETE", "ERPEditItem")]
    public async Task<IActionResult> DeleteLine(string bomCode, string itemCom, CancellationToken ct)
    {
        if (Scope is null) return StoreDenied();
        try { await using var cn = await OpenAsync(ct); await using var tx = await cn.BeginTransactionAsync(ct); if (!await CanModifyAsync(cn, (MySqlTransaction)tx, bomCode, ct)) return StoreDenied(); await using var cmd = new MySqlCommand("DELETE FROM tblbomlines WHERE bomcode=@bom AND item_com=@item AND " + StoreFilter("store"), cn, (MySqlTransaction)tx); BindStores(cmd); cmd.Parameters.AddWithValue("@bom", bomCode); cmd.Parameters.AddWithValue("@item", itemCom); var count = await cmd.ExecuteNonQueryAsync(ct); await tx.CommitAsync(ct); return Ok(new { success = true, deleted = count }); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { return ServerError(ex, "delete BOM component"); }
    }

    [HttpDelete("delete/{code}")]
    [CompanyOperation("DELETE", "ERPEditItem")]
    public async Task<IActionResult> Delete(string code, CancellationToken ct)
    {
        if (Scope is null) return StoreDenied();
        try { await using var cn = await OpenAsync(ct); await using var tx = await cn.BeginTransactionAsync(ct); try { if (!await CanModifyAsync(cn, (MySqlTransaction)tx, code, ct)) return StoreDenied(); await using (var lines = new MySqlCommand("DELETE FROM tblbomlines WHERE bomcode=@code", cn, (MySqlTransaction)tx)) { lines.Parameters.AddWithValue("@code", code); await lines.ExecuteNonQueryAsync(ct); } int count; await using (var head = new MySqlCommand("DELETE FROM tblbomheader WHERE code=@code", cn, (MySqlTransaction)tx)) { head.Parameters.AddWithValue("@code", code); count = await head.ExecuteNonQueryAsync(ct); } await tx.CommitAsync(ct); if (count == 0) return NotFound(new { success = false, message = "BOM not found." }); return Ok(new { success = true, message = "BOM deleted." }); } catch { await tx.RollbackAsync(CancellationToken.None); throw; } }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { return ServerError(ex, "delete BOM"); }
    }

    private static string S(MySqlDataReader r, string c) => r[c] is DBNull ? string.Empty : Convert.ToString(r[c]) ?? string.Empty;
    private static decimal D(MySqlDataReader r, string c) => r[c] is DBNull ? 0m : Convert.ToDecimal(r[c]);
    private static int I(MySqlDataReader r, string c) => r[c] is DBNull ? 0 : Convert.ToInt32(r[c]);
    private static bool B(MySqlDataReader r, string c) => I(r, c) != 0;
}

public sealed class BomNavigationRequest { public string? CurrentCode { get; set; } }
public sealed class BomSaveRequest
{
    public string Code { get; set; } = string.Empty; public string? Description { get; set; }
    public string? Description2 { get; set; }
    public string ItemCode { get; set; } = string.Empty; public string Store { get; set; } = string.Empty;
    public bool Blocked { get; set; }
    public bool PrintDetails { get; set; }
    public bool LockBom { get; set; }
    public bool UpdatePrice { get; set; }
    public decimal LabourCost { get; set; }
    public decimal DirectCost { get; set; }
    public decimal OtherCost { get; set; }
    public string? Notes { get; set; }
    public Dictionary<int, decimal> Prices { get; set; } = new(); public List<BomSaveLine> Components { get; set; } = new();
}
public sealed class BomSaveLine { public int LineNumber { get; set; } public string ItemCode { get; set; } = string.Empty; public decimal Quantity { get; set; } public decimal Ratio { get; set; } }
