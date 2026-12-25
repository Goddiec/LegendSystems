using MySqlConnector;
using System.Text.Json;
using LegendSystems.API.Authentication;
using LegendSystems.API.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
namespace LegendSystems.API.Controllers;
[ApiController, Authorize, Route("api/bankfeeds")]
public sealed class BankFeedsController(BanklinkService banklink, ILogger<BankFeedsController> logger) : ControllerBase
{
    [HttpGet("validate"), CompanyOperation("GET", "ERPProcessCashbook")]
    public Task<IActionResult> ValidateKey(CancellationToken ct) => Read("auth/validate", ct);
    [HttpGet("accounts"), CompanyOperation("GET", "ERPProcessCashbook")]
    public Task<IActionResult> Accounts(CancellationToken ct) => Read("accounts", ct);
    [HttpGet("accounts/{id}/transactions"), CompanyOperation("GET", "ERPProcessCashbook", "cursor")]
    public Task<IActionResult> Transactions(string id, [FromQuery] string? cursor, CancellationToken ct) => AccountRead(id, "transactions", cursor, ct);
    [HttpGet("accounts/{id}/balance"), CompanyOperation("GET", "ERPProcessCashbook")]
    public Task<IActionResult> Balance(string id, CancellationToken ct) => AccountRead(id, "balance", null, ct);
    [HttpPost("accounts/{id}/import"), CompanyOperation("POST", "ERPProcessCashbook", "cursor", MaxBodyBytes = 1024)]
    public async Task<IActionResult> Import(string id, [FromQuery] string? cursor, CancellationToken ct)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(id, @"\A[A-Za-z0-9_-]{1,128}\z") || cursor?.Length > 2048) return BadRequest();
        var result = await AccountRead(id, "transactions", cursor, ct);
        if (result is not OkObjectResult { Value: JsonElement payload }) return result;
        if (!payload.TryGetProperty("data", out var rows) || rows.ValueKind != JsonValueKind.Array) return StatusCode(502, new { message = "Unexpected transaction response." });
        await using var connection = await CompanyOperationalConnection.OpenAsync(HttpContext, () => throw new InvalidOperationException("Company scope required."), ct);
        await using var tx = await connection.BeginTransactionAsync(ct);
        int imported = 0;
        foreach (var row in rows.EnumerateArray())
        {
            if (row.GetProperty("account_id").GetString() != id) return StatusCode(502, new { message = "Account mismatch." });
            await using var cmd = new MySqlCommand(@"INSERT INTO tblbankfeedtransactions (account_id,provider_id,transaction_date,description,amount,currency,reference,bank_balance)
VALUES (@account,@id,@date,@description,@amount,@currency,@reference,@balance)
ON DUPLICATE KEY UPDATE provider_id=provider_id", connection, tx);
            cmd.Parameters.AddWithValue("@account", id);
            cmd.Parameters.AddWithValue("@id", row.GetProperty("id").GetString());
            cmd.Parameters.AddWithValue("@date", row.GetProperty("date").GetDateTimeOffset().UtcDateTime);
            cmd.Parameters.AddWithValue("@description", row.GetProperty("description").GetString() ?? "");
            cmd.Parameters.AddWithValue("@amount", row.GetProperty("amount").GetDecimal());
            cmd.Parameters.AddWithValue("@currency", row.GetProperty("currency").GetString());
            cmd.Parameters.AddWithValue("@reference", row.TryGetProperty("reference", out var r) && r.ValueKind == JsonValueKind.String ? (object)r.GetString()! : DBNull.Value);
            cmd.Parameters.AddWithValue("@balance", row.TryGetProperty("balance", out var b) && b.ValueKind == JsonValueKind.Number ? (object)b.GetDecimal() : DBNull.Value);
            await cmd.ExecuteNonQueryAsync(ct);
            imported++;
        }
        await tx.CommitAsync(ct);
        return Ok(new { processed = imported, response = payload });
    }

    [HttpGet("mapping-stores"), CompanyOperation("GET", "ERPProcessCashbook")]
    public async Task<IActionResult> MappingStores(CancellationToken ct)
    {
        if (HttpContext.Items[OperationalCompanySessions.ScopeItem] is not CompanyScope scope) return Forbid();
        if (!await CompanyLicensingPolicy.CheckAsync(HttpContext, scope)) return new EmptyResult();
        await using var connection = await CompanyOperationalConnection.OpenAsync(HttpContext, () => throw new InvalidOperationException("Company scope required."), ct);
        await using var cmd = new MySqlCommand("SELECT code, COALESCE(NULLIF(TRIM(alias), ''), description) FROM tblmultistore ORDER BY code", connection);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var stores = new List<object>();
        while (await reader.ReadAsync(ct))
            if (scope.Stores.Contains(reader.GetString(0), StringComparer.Ordinal)) stores.Add(new { code = reader.GetString(0), description = reader.IsDBNull(1) ? "" : reader.GetString(1) });
        return Ok(stores);
    }
    [HttpGet("accounts/{id}/mapping"), CompanyOperation("GET", "ERPProcessCashbook")]
    public async Task<IActionResult> GetMapping(string id, CancellationToken ct)
    {
        if (HttpContext.Items[OperationalCompanySessions.ScopeItem] is not CompanyScope scope) return Forbid();
        if (!await CompanyLicensingPolicy.CheckAsync(HttpContext, scope)) return new EmptyResult();
        if (!banklink.Configured(scope.Company.Id)) return BadRequest();
        await using var connection = await CompanyOperationalConnection.OpenAsync(HttpContext, () => throw new InvalidOperationException("Company scope required."), ct);
        await using var cmd = new MySqlCommand("SELECT store_code, ledger_number FROM tblbankfeedaccountmappings WHERE account_id=@id", connection);
        cmd.Parameters.AddWithValue("@id", id);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return Ok(new { mapped = false });
        if (!scope.Stores.Contains(reader.GetString(0), StringComparer.Ordinal)) return Forbid();
        return Ok(new { mapped = true, store = reader.GetString(0), ledger = reader.GetString(1) });
    }
    public sealed record MappingRequest(string Ledger);
    [HttpPost("accounts/{id}/mapping"), CompanyOperation("POST", "ERPProcessCashbook", "store", StoreQuery = "store", MaxBodyBytes = 1024)]
    public async Task<IActionResult> SaveMapping(string id, [FromQuery] string store, [FromBody] MappingRequest body, CancellationToken ct)
    {
        if (HttpContext.Items[OperationalCompanySessions.ScopeItem] is not CompanyScope scope || !scope.Stores.Contains(store, StringComparer.Ordinal)) return Forbid();
        if (!scope.ErpAdministrator) return Forbid();
        if (!System.Text.RegularExpressions.Regex.IsMatch(id, @"\A[A-Za-z0-9_-]{1,128}\z") || string.IsNullOrWhiteSpace(body.Ledger) || body.Ledger.Length > 45) return BadRequest();
        var result = await AccountRead(id, "balance", null, ct);
        if (result is not OkObjectResult) return result;
        await using var connection = await CompanyOperationalConnection.OpenAsync(HttpContext, () => throw new InvalidOperationException("Company scope required."), ct);
        await using var tx = await connection.BeginTransactionAsync(ct);
        await using var check = new MySqlCommand("SELECT COUNT(*) FROM tblledger WHERE Number=@ledger AND Store=@store AND Category='B60'", connection, tx);
        check.Parameters.AddWithValue("@ledger", body.Ledger); check.Parameters.AddWithValue("@store", store);
        if (Convert.ToInt64(await check.ExecuteScalarAsync(ct)) != 1) return BadRequest(new { message = "Select a valid cashbook for this branch." });
        // Insert only: remapping requires a separate audited workflow.
        await using var cmd = new MySqlCommand("INSERT INTO tblbankfeedaccountmappings(account_id,store_code,ledger_number) VALUES(@id,@store,@ledger)", connection, tx);
        cmd.Parameters.AddWithValue("@id", id); cmd.Parameters.AddWithValue("@store", store); cmd.Parameters.AddWithValue("@ledger", body.Ledger);
        try { await cmd.ExecuteNonQueryAsync(ct); }
        catch (MySqlException ex) when (ex.Number == 1062) { return Conflict(new { message = "Account already mapped. Remapping is not enabled." }); }
        await tx.CommitAsync(ct);
        return Ok(new { mapped = true });
    }

    private async Task<(string Store, string Ledger)?> RuleMapping(MySqlConnection c, string id, CompanyScope scope, CancellationToken ct)
    {
        await using var cmd = new MySqlCommand("SELECT store_code,ledger_number FROM tblbankfeedaccountmappings WHERE account_id=@id", c);
        cmd.Parameters.AddWithValue("@id", id);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct) || !scope.Stores.Contains(reader.GetString(0), StringComparer.Ordinal)) return null;
        return (reader.GetString(0), reader.GetString(1));
    }
    [HttpPost("accounts/{id}/rules"), CompanyOperation("POST", "ERPProcessCashbook", MaxBodyBytes = 4096)]
    public async Task<IActionResult> SaveRule(string id, [FromBody] BankFeedAllocationService.Rule rule, CancellationToken ct)
    {
        if (HttpContext.Items[OperationalCompanySessions.ScopeItem] is not CompanyScope scope || !scope.ErpAdministrator) return Forbid();
        if (!await CompanyLicensingPolicy.CheckAsync(HttpContext, scope)) return new EmptyResult();
        if (!banklink.Configured(scope.Company.Id) || !System.Text.RegularExpressions.Regex.IsMatch(id, @"\A[A-Za-z0-9_-]{1,128}\z") || !BankFeedAllocationService.Valid(rule)) return BadRequest(new { message = "Invalid rule or sandbox configuration." });
        await using var c = await CompanyOperationalConnection.OpenAsync(HttpContext, () => throw new InvalidOperationException("Company scope required."), ct);
        var mapping = await RuleMapping(c, id, scope, ct);
        if (mapping is null) return Forbid();
        if (!await BankFeedAllocationService.TargetValid(c, rule, mapping.Value.Store, mapping.Value.Ledger, ct)) return BadRequest(new { message = "Invalid account or tax code for the mapped branch." });
        await using var cmd = new MySqlCommand("INSERT INTO tblbankfeedallocationrules(account_id,name,match_field,match_mode,match_text,direction,gcs,target_account,tax_type,priority,enabled) VALUES(@id,@name,@field,@mode,@text,@direction,@gcs,@target,@tax,@priority,@enabled)", c);
        foreach (var pair in new Dictionary<string, object> { { "@id", id }, { "@name", rule.Name }, { "@field", rule.MatchField }, { "@mode", rule.MatchMode }, { "@text", rule.MatchText }, { "@direction", rule.Direction }, { "@gcs", rule.Gcs }, { "@target", rule.TargetAccount }, { "@tax", rule.TaxType }, { "@priority", rule.Priority }, { "@enabled", rule.Enabled } }) cmd.Parameters.AddWithValue(pair.Key, pair.Value);
        await cmd.ExecuteNonQueryAsync(ct); return Ok(new { saved = true });
    }
    [HttpGet("accounts/{id}/rules"), CompanyOperation("GET", "ERPProcessCashbook")]
    [HttpGet("accounts/{id}/suggestions")]
    public async Task<IActionResult> Rules(string id, CancellationToken ct)
    {
        if (HttpContext.Items[OperationalCompanySessions.ScopeItem] is not CompanyScope scope) return Forbid();
        if (!await CompanyLicensingPolicy.CheckAsync(HttpContext, scope)) return new EmptyResult();
        if (!banklink.Configured(scope.Company.Id) || !System.Text.RegularExpressions.Regex.IsMatch(id, @"\A[A-Za-z0-9_-]{1,128}\z")) return BadRequest();
        await using var c = await CompanyOperationalConnection.OpenAsync(HttpContext, () => throw new InvalidOperationException("Company scope required."), ct);
        var mapping = await RuleMapping(c, id, scope, ct); if (mapping is null) return Forbid();
        var rules = new List<BankFeedAllocationService.Rule>();
        await using (var cmd = new MySqlCommand("SELECT name,match_field,match_mode,match_text,direction,gcs,target_account,tax_type,priority,enabled FROM tblbankfeedallocationrules WHERE account_id=@id ORDER BY priority,id", c))
        {
            cmd.Parameters.AddWithValue("@id", id); await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) rules.Add(new(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetString(6), r.GetString(7), r.GetInt32(8), r.GetBoolean(9)));
        }
        if (!Request.Path.Value!.EndsWith("/suggestions", StringComparison.OrdinalIgnoreCase)) return Ok(rules);
        var valid = new List<BankFeedAllocationService.Rule>();
        foreach (var rule in rules) if (rule.Enabled && await BankFeedAllocationService.TargetValid(c, rule, mapping.Value.Store, mapping.Value.Ledger, ct)) valid.Add(rule);
        var customerReferences = await BankFeedAllocationService.CustomerReferencesAsync(c, mapping.Value.Store, ct);
        var suggestions = new List<object>();
        await using var query = new MySqlCommand("SELECT id,transaction_date,description,COALESCE(reference,''),amount,currency FROM tblbankfeedtransactions WHERE account_id=@id ORDER BY transaction_date DESC,id DESC LIMIT 1000", c);
        query.Parameters.AddWithValue("@id", id); await using var rows = await query.ExecuteReaderAsync(ct);
        while (await rows.ReadAsync(ct))
        {
            var reference = rows.GetString(3).Trim();
            var amount = rows.GetDecimal(4);
            BankFeedAllocationService.Rule? rule;
            if (amount > 0 && customerReferences.TryGetValue(reference, out var customerRule))
                rule = customerRule; // Do not fall back for blocked, ambiguous or other-branch references.
            else
                rule = valid.FirstOrDefault(r => BankFeedAllocationService.Matches(r, rows.GetString(2), rows.GetString(3), amount)); suggestions.Add(new { id = rows.GetInt64(0), date = rows.GetDateTime(1), description = rows.GetString(2), reference = rows.GetString(3), amount = rows.GetDecimal(4), currency = rows.GetString(5), rule });
        }
        return Ok(suggestions);
    }

    [HttpGet("accounts/{id}/allocation-accounts"), CompanyOperation("GET", "ERPProcessCashbook", "gcs", "q")]
    public async Task<IActionResult> AllocationAccounts(string id, [FromQuery] string gcs, [FromQuery] string? q, CancellationToken ct)
    {
        if (HttpContext.Items[OperationalCompanySessions.ScopeItem] is not CompanyScope scope) return Forbid();
        if (!await CompanyLicensingPolicy.CheckAsync(HttpContext, scope)) return new EmptyResult();
        if (!banklink.Configured(scope.Company.Id)) return BadRequest();
        await using var c = await CompanyOperationalConnection.OpenAsync(HttpContext, () => throw new InvalidOperationException("Company scope required."), ct);
        var mapping = await RuleMapping(c, id, scope, ct);
        if (mapping is null) return Forbid();
        var source = gcs switch { "G" => "SELECT Number AS code, Description AS description FROM tblledger WHERE Store=@store AND Number<>@bank", "C" => "SELECT Code AS code, Description AS description FROM tblcustomers WHERE Store=@store AND Blocked=0", "S" => "SELECT Code AS code, Description AS description FROM tblsuppliers WHERE Store=@store AND Blocked=0", _ => null };
        if (source is null || (q?.Length ?? 0) > 100) return BadRequest();
        await using var cmd = new MySqlCommand("SELECT code, COALESCE(description,'') FROM (" + source + ") a WHERE code LIKE @q OR description LIKE @q ORDER BY (code=@exact) DESC, code LIMIT 100", c);
        cmd.Parameters.AddWithValue("@store", mapping.Value.Store); cmd.Parameters.AddWithValue("@bank", mapping.Value.Ledger);
        cmd.Parameters.AddWithValue("@q", "%" + (q ?? "") + "%"); cmd.Parameters.AddWithValue("@exact", q ?? "");
        var result = new List<object>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) result.Add(new { code = r.GetString(0), description = r.GetString(1) });
        return Ok(result);
    }
    public sealed record ApprovalRequest(long TransactionId, string Gcs, string TargetAccount, string TaxType, string? PreviousGcs = null, string? PreviousTargetAccount = null, string? PreviousTaxType = null);
    [HttpGet("accounts/{id}/approvals"), CompanyOperation("GET", "ERPProcessCashbook")]
    public async Task<IActionResult> Approvals(string id, CancellationToken ct)
    {
        if (HttpContext.Items[OperationalCompanySessions.ScopeItem] is not CompanyScope scope) return Forbid();
        if (!await CompanyLicensingPolicy.CheckAsync(HttpContext, scope)) return new EmptyResult();
        if (!banklink.Configured(scope.Company.Id)) return BadRequest();
        await using var c = await CompanyOperationalConnection.OpenAsync(HttpContext, () => throw new InvalidOperationException("Company scope required."), ct);
        if (await RuleMapping(c, id, scope, ct) is null) return Forbid();
        await using var cmd = new MySqlCommand(@"SELECT a.transaction_id,a.gcs,a.target_account,a.tax_type FROM tblbankfeedapprovals a JOIN tblbankfeedtransactions t ON t.id=a.transaction_id WHERE t.account_id=@id", c);
        cmd.Parameters.AddWithValue("@id", id);
        var result = new List<object>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) result.Add(new { id = r.GetInt64(0), gcs = r.GetString(1), targetAccount = r.GetString(2), taxType = r.GetString(3) });
        return Ok(result);
    }
    [HttpPost("accounts/{id}/approvals"), CompanyOperation("POST", "ERPProcessCashbook", MaxBodyBytes = 2048)]
    public async Task<IActionResult> Approve(string id, [FromBody] ApprovalRequest body, CancellationToken ct)
    {
        if (HttpContext.Items[OperationalCompanySessions.ScopeItem] is not CompanyScope scope || !scope.ErpAdministrator) return Forbid();
        if (!await CompanyLicensingPolicy.CheckAsync(HttpContext, scope)) return new EmptyResult();
        if (!banklink.Configured(scope.Company.Id)) return BadRequest();
        await using var c = await CompanyOperationalConnection.OpenAsync(HttpContext, () => throw new InvalidOperationException("Company scope required."), ct);
        var mapping = await RuleMapping(c, id, scope, ct);
        if (mapping is null) return Forbid();
        var rule = new BankFeedAllocationService.Rule("Manual approval", "description", "equals", "manual", "both", body.Gcs, body.TargetAccount, body.TaxType, 0, true);
        if (!await BankFeedAllocationService.TargetValid(c, rule, mapping.Value.Store, mapping.Value.Ledger, ct)) return BadRequest(new { message = "Invalid allocation or tax code." });
        if (body.PreviousGcs is not null)
        {
            // Compare the previous allocation to avoid silently overwriting another user's changes.
            await using var update = new MySqlCommand(@"UPDATE tblbankfeedapprovals a
                JOIN tblbankfeedtransactions t ON t.id=a.transaction_id
                JOIN tblbankfeedaccountmappings m ON m.account_id=t.account_id
                SET a.gcs=@gcs,a.target_account=@target,a.tax_type=@tax,a.approved_by=@user,a.approved_at=CURRENT_TIMESTAMP
                WHERE t.id=@tid AND t.account_id=@id AND t.amount<>0
                AND a.store_code=@store AND a.ledger_number=@ledger AND m.store_code=@store AND m.ledger_number=@ledger
                AND a.gcs=@oldgcs AND a.target_account=@oldtarget AND a.tax_type=@oldtax", c);
            update.Parameters.AddWithValue("@tid", body.TransactionId);
            update.Parameters.AddWithValue("@id", id);
            update.Parameters.AddWithValue("@store", mapping.Value.Store);
            update.Parameters.AddWithValue("@ledger", mapping.Value.Ledger);
            update.Parameters.AddWithValue("@gcs", body.Gcs);
            update.Parameters.AddWithValue("@target", body.TargetAccount);
            update.Parameters.AddWithValue("@tax", body.TaxType);
            update.Parameters.AddWithValue("@user", scope.ErpUser);
            update.Parameters.AddWithValue("@oldgcs", body.PreviousGcs);
            update.Parameters.AddWithValue("@oldtarget", body.PreviousTargetAccount);
            update.Parameters.AddWithValue("@oldtax", body.PreviousTaxType);
            if (await update.ExecuteNonQueryAsync(ct) != 1) return Conflict(new { message = "Allocation changed or is no longer eligible. Refresh and review again." });
            return Ok(new { approved = true, posted = false, updated = true });
        }
        await using var cmd = new MySqlCommand(@"INSERT INTO tblbankfeedapprovals(transaction_id,store_code,ledger_number,gcs,target_account,tax_type,approved_by)
            SELECT t.id,m.store_code,m.ledger_number,@gcs,@target,@tax,@user FROM tblbankfeedtransactions t JOIN tblbankfeedaccountmappings m ON m.account_id=t.account_id
            WHERE t.id=@tid AND t.account_id=@id AND t.amount<>0 AND m.store_code=@store AND m.ledger_number=@ledger", c);
        cmd.Parameters.AddWithValue("@tid", body.TransactionId); cmd.Parameters.AddWithValue("@id", id);
        cmd.Parameters.AddWithValue("@store", mapping.Value.Store); cmd.Parameters.AddWithValue("@ledger", mapping.Value.Ledger);
        cmd.Parameters.AddWithValue("@gcs", body.Gcs); cmd.Parameters.AddWithValue("@target", body.TargetAccount); cmd.Parameters.AddWithValue("@tax", body.TaxType); cmd.Parameters.AddWithValue("@user", scope.ErpUser);
        try { if (await cmd.ExecuteNonQueryAsync(ct) != 1) return NotFound(new { message = "Transaction not eligible." }); }
        catch (MySqlException ex) when (ex.Number == 1062) { return Conflict(new { message = "Transaction already approved." }); }
        return Ok(new { approved = true, posted = false });
    }

    private Task<IActionResult> AccountRead(string id, string operation, string? cursor, CancellationToken ct)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(id, @"\A[A-Za-z0-9_-]{1,128}\z") || cursor?.Length > 2048)
            return Task.FromResult<IActionResult>(BadRequest(new { message = "Invalid account or cursor." }));
        return Read($"accounts/{id}/{operation}" + (string.IsNullOrEmpty(cursor) ? "" : "?cursor=" + Uri.EscapeDataString(cursor)), ct);
    }
    private async Task<IActionResult> Read(string path, CancellationToken ct)
    {
        if (HttpContext.Items[OperationalCompanySessions.ScopeItem] is not CompanyScope scope ||
            !scope.Permissions.TryGetValue("ERPProcessCashbook", out var permission) || permission != 1) return Forbid();
        if (!await CompanyLicensingPolicy.CheckAsync(HttpContext, scope)) return new EmptyResult();
        if (!banklink.Configured(scope.Company.Id)) return StatusCode(503, new { message = "Configure a company-specific Banklink test key first." });
        try { return Ok(await banklink.ReadAsync(scope.Company.Id, path, ct)); }
        catch (HttpRequestException ex) { logger.LogWarning("Banklink sandbox request failed: {Status}", ex.StatusCode); return StatusCode(502, new { message = $"Banklink request failed ({(int?)ex.StatusCode})." }); }
        catch (System.Text.Json.JsonException) { return StatusCode(502, new { message = "Invalid Banklink response." }); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return StatusCode(504, new { message = "Banklink timed out." }); }
    }
}
