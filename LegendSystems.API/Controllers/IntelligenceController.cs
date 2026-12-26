using LegendSystems.API.Authentication;
using LegendSystems.API.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using MySqlConnector;

namespace LegendSystems.API.Controllers;

[ApiController]
[Authorize]
[Route("api/intelligence")]
public sealed class IntelligenceController : ControllerBase
{
    public sealed record TextDocument(string Name, string Content);
    public sealed record Question(string Text, Guid? Conversation = null, bool ExternalInterpretation = false, TextDocument? Attachment = null, int Page = 1);

    [HttpPost("knowledge")]
    [CompanyOperation("POST", "learning-access", MaxBodyBytes = 2048)]
    [RequestSizeLimit(2048)]
    public async Task<IActionResult> Learn(Question question, CancellationToken ct)
    {
        if (CompanyAssignedStores.Resolve(HttpContext) is null) return Forbid();
        if (string.IsNullOrWhiteSpace(question.Text) || question.Text.Length > 1000) return BadRequest();
        try
        {
            var rules = await HttpContext.RequestServices.GetRequiredService<ErpKnowledge>().FindAsync(question.Text, ct);
            return Ok(new { rules = rules.Select(rule => new { rule.Id, rule.Version, rule.Title, rule.Explanation, rule.Source }) });
        }
        catch (Exception error) when (error is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            return StatusCode(503, new { message = "The verified ERP knowledge source is unavailable." });
        }
    }

    [HttpGet("history-context")]
    [CompanyOperation("GET", "ERPFinancialDash")]
    public async Task<IActionResult> HistoryContext(CancellationToken ct)
    {
        if (CompanyAssignedStores.Resolve(HttpContext) is not { Stores.Count: > 0 } scope ||
            !scope.Permissions.TryGetValue("ERPFinancialDash", out var permission) || permission != 1)
            return Forbid();

        var services = HttpContext.RequestServices;
        var config = services.GetRequiredService<IConfiguration>();
        if (!config.GetValue<bool>("Intelligence:Enabled") || !config.GetValue("Intelligence:HistoryEnabled", true))
            return StatusCode(503);
        try
        {
            if (CompanyLicensingPolicy.Enforced(config))
            {
                var store = services.GetRequiredService<CompanyLicensingStore>();
                var licence = await store.GetAsync(scope.Company.Id, ct);
                if (licence is null || !licence.CanWrite(store.Now) || !licence.Modules.Contains("ai"))
                    return Forbid();
            }
        }
        catch (MySqlException) { return StatusCode(503); }

        Response.Headers.CacheControl = "no-store";
        var fingerprint = IntelligenceHistory.Stamp(scope);
        return Ok(new { company = scope.Company.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
            user = scope.CentralUser.ToString(System.Globalization.CultureInfo.InvariantCulture), fingerprint });
    }

    public sealed record HistoryUpdate(string? Title, bool? Pinned, bool? Archived);

    [HttpGet("history")]
    [CompanyOperation("GET", "ERPFinancialDash", "page", "search")]
    public async Task<IActionResult> ListHistory(int page = 1, string? search = null, CancellationToken ct = default) =>
        await WithHistory(ct, async (history, scope) =>
        {
            if (page is < 1 or > 1000 || search is { Length: > 100 }) return BadRequest();
            return Ok(await history.List(scope, page, search?.Trim() ?? "", ct));
        });

    [HttpGet("history/{chat:guid}")]
    [CompanyOperation("GET", "ERPFinancialDash")]
    public async Task<IActionResult> GetHistory(Guid chat, CancellationToken ct) =>
        await WithHistory(ct, async (history, scope) =>
        {
            var turns = await history.Read(scope, chat, ct);
            return turns is null ? NotFound() : Ok(new
            {
                conversation = chat,
                turns = turns.Select(turn => new { turn.Question, turn.Result })
            });
        });

    [HttpPut("history/{chat:guid}")]
    [CompanyOperation("PUT", "ERPFinancialDash", MaxBodyBytes = 1024)]
    public async Task<IActionResult> UpdateHistory(Guid chat, HistoryUpdate update, CancellationToken ct) =>
        await WithHistory(ct, async (history, scope) =>
        {
            var title = update.Title?.Trim();
            if (title is { Length: 0 or > 100 } || title is not null && IntelligenceHistory.IsSensitive(title)) return BadRequest();
            return await history.Update(scope, chat, title, update.Pinned, update.Archived, ct) ? NoContent() : NotFound();
        });

    [HttpDelete("history/{chat:guid}")]
    [CompanyOperation("DELETE", "ERPFinancialDash")]
    public async Task<IActionResult> DeleteHistory(Guid chat, CancellationToken ct) =>
        await WithHistory(ct, async (history, scope) =>
        {
            await history.Delete(scope, chat, ct);
            return NoContent();
        });

    private async Task<IActionResult> WithHistory(CancellationToken ct, Func<IntelligenceHistory, CompanyScope, Task<IActionResult>> action)
    {
        var access = await HistoryContext(ct);
        if (access is not OkObjectResult || CompanyAssignedStores.Resolve(HttpContext) is not { } scope) return access;
        try { return await action(HttpContext.RequestServices.GetRequiredService<IntelligenceHistory>(), scope); }
        catch (MySqlException) { return StatusCode(503, new { message = "Server history is unavailable. Check company migration V083." }); }
        catch (InvalidOperationException) { return StatusCode(503, new { message = "Server history is unavailable for this company." }); }
    }

    [HttpPost("questions")]
    [CompanyOperation("POST", "ERPFinancialDash", MaxBodyBytes = 8192)]
    [RequestSizeLimit(8192)]
    public async Task<IActionResult> Ask(Question question, CancellationToken ct)
    {
        if (CompanyAssignedStores.Resolve(HttpContext) is not { } scope ||
            !scope.Permissions.TryGetValue("ERPFinancialDash", out var dashboard) || dashboard != 1)
            return Forbid();

        var services = HttpContext.RequestServices;
        var config = services.GetRequiredService<IConfiguration>();
        if (!config.GetValue<bool>("Intelligence:Enabled"))
            return StatusCode(503, new { message = "Intelligence is disabled for this deployment." });
        var logger = services.GetRequiredService<ILogger<IntelligenceController>>();
        try
        {
            if (CompanyLicensingPolicy.Enforced(config))
            {
                var store = services.GetRequiredService<CompanyLicensingStore>();
                var licence = await store.GetAsync(scope.Company.Id, ct);
                if (licence is null || !licence.CanWrite(store.Now) || !licence.Modules.Contains("ai"))
                    return StatusCode(403, new { message = "This company licence does not include Intelligence." });
            }
            if (scope.Stores.Count == 0) return Forbid();
            if (string.IsNullOrWhiteSpace(question.Text) || question.Text.Length > 1000)
                return BadRequest(new { message = "Enter a question of up to 1,000 characters." });

            if (question.Page is < 1 or > 10000) return BadRequest(new { message = "The requested page is out of range." });

            if (question.Attachment is { } attachment)
            {
                try
                {
                    var document = IntelligenceTextDocument.Inspect(attachment.Name ?? "", attachment.Content ?? "", question.Text);
                    logger.LogInformation("Intelligence document inspected for company {CompanyId}, user {UserId}.",
                        scope.Company.Id, scope.CentralUser);
                    return Ok(new { document });
                }
                catch (ArgumentException error)
                {
                    return BadRequest(new { message = error.Message });
                }
            }

            var history = services.GetRequiredService<IMemoryCache>();
            var key = (typeof(IntelligenceController), scope.Company.Id, scope.CentralUser, scope.ParentSession, User.FindFirst("jti")?.Value);
            var timezone = TimeZoneInfo.FindSystemTimeZoneById(
                config[$"Intelligence:Companies:{scope.Company.Id}:TimeZone"] ?? "UTC");
            var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, timezone).DateTime);
            history.TryGetValue(key, out (Guid Id, IntelligencePlan Plan) recent);
            var continuation = question.Conversation == recent.Id && recent.Id != Guid.Empty;
            var persistedHistory = config.GetValue("Intelligence:HistoryEnabled", true)
                ? services.GetService<IntelligenceHistory>() : null;
            var previous = continuation ? recent.Plan : null;
            if (previous is null && question.Conversation is { } savedId && persistedHistory is not null)
            {
                try { previous = (await persistedHistory.Read(scope, savedId, ct))?.LastOrDefault()?.Plan; }
                catch (MySqlException) { /* Live reporting remains available before V083 is applied. */ }
            }
            IntelligencePlan? plan;
            if (FinancialPeriodService.IsFiscal(question.Text))
            {
                var fiscal = FinancialPeriodService.Interpret(question.Text);
                if (fiscal is null)
                    return Ok(new { clarification = "Specify a configured financial year, accounting period, or numbered period range." });
                var subject = fiscal.Subject.Length == 0 && previous?.Group == "total" ? "sales" : fiscal.Subject;
                if (!System.Text.RegularExpressions.Regex.IsMatch(subject,
                        @"^(?:(?:show|give|report)(?: me)? (?:the )?)?(?:net sales|sales|turnover|gross profit)(?: (?:for )?(?:in |at |for )?(?:store|branch) [a-z0-9-]+)?(?: (?:with|as) (?:a )?(?:chart|graph|table))?$"))
                    return Ok(new { clarification = "Financial-period dates are supported for sales and gross profit. Specify the measure and an optional assigned store." });
                try
                {
                    var resolved = await services.GetRequiredService<FinancialPeriodService>().ResolveAsync(scope, fiscal, today, ct);
                    var end = resolved.Current.Until.AddDays(-1);
                    plan = IntelligenceQuestions.Interpret(FormattableString.Invariant(
                        $"{subject} from {resolved.Current.From:yyyy-MM-dd} to {end:yyyy-MM-dd}"), today, null);
                    if (plan is null || (resolved.Previous is not null && plan.Metric != "sales"))
                        return Ok(new { clarification = "This financial-period comparison is available for net sales." });
                    plan = plan with { Group = plan.Metric == "sales" ? "total" : plan.Group,
                        Store = plan.Store ?? (fiscal.Subject.Length == 0 ? previous?.Store : null),
                        Compare = resolved.Previous is not null, Fiscal = resolved.Current, FiscalComparison = resolved.Previous };
                }
                catch (InvalidOperationException error) { return Ok(new { clarification = error.Message }); }
                catch (MySqlException) { return Ok(new { clarification = "The accounting calendar could not be read for this company." }); }
            }
            else plan = IntelligenceQuestions.Interpret(question.Text, today, previous);
            if (plan is null && IntelligenceStockQuestions.Matches(question.Text))
                return Ok(new { clarification = "I understood this as a stock-on-hand question, but could not resolve all its filters. Try a quantity comparison, one store, or a top or bottom quantity ranking." });
            if (IntelligenceCustomerQuestions.IsDirectoryQuestion(question.Text))
            {
                if (!IntelligenceCapability.Allows(scope, "users"))
                    return StatusCode(403, new { message = "You do not have permission to access user administration information." });
                if (IntelligenceUserDirectory.Interpret(question.Text) is not { } directory)
                    return Ok(new { clarification = "User directory search supports all, active, blocked or administrator accounts and filtering by user group. Store and module permission filters are not supported yet." });
                var directoryResult = await IntelligenceUserDirectory.SearchAsync(HttpContext, today, directory, question.Page, ct);
                logger.LogInformation("Intelligence user directory returned {Rows} rows for company {CompanyId}, user {UserId}.",
                    directoryResult.Rows.Count, scope.Company.Id, scope.CentralUser);
                return Ok(new { result = directoryResult });
            }
            if (plan is null && System.Text.RegularExpressions.Regex.IsMatch(question.Text, @"\b(?:customers?|clients?)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                return Ok(new { clarification = "Customer search supports the customer directory, customers who purchased in a supported calendar period, and outstanding invoice reports. I could not verify all the requested conditions." });
            if (plan is null && System.Text.RegularExpressions.Regex.IsMatch(question.Text,
                @"\b(?:suppliers?|vendors?|ledger|trial balance|financial periods?|financial years?|tax invoices?|credit notes?|stores?|branches?)\b",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                return Ok(new { clarification = "The requested entity, reporting period or filter is not supported by this report. No broader report was substituted." });
            if (PersonalizationService.IsQuestion(question.Text))
                return Ok(new { clarification = "Open the Intelligence workspace to ask about birthdays, holidays or company events." });
            if (plan is null && question.ExternalInterpretation)
                plan = await services.GetRequiredService<IIntelligenceInterpreter>().InterpretAsync(scope, question.Text, today, ct);
            if (plan is null)
            {
                logger.LogInformation("Intelligence question was unsupported for company {CompanyId}.", scope.Company.Id);
                return Ok(new { clarification = "I could not match this question to a supported ERP report. For sales, include a reporting period. For inventory, specify stock on hand or stock valuation." });
            }

            if ((plan.Stock?.Store ?? plan.Store) is { } requestedStore)
            {
                var assignedStore = scope.Stores.FirstOrDefault(code => code.Equals(requestedStore, StringComparison.OrdinalIgnoreCase));
                if (assignedStore is null)
                    return StatusCode(403, new { message = "You do not have permission to access this information. Please contact your system administrator." });
                plan = plan.Stock is { } stock ? plan with { Stock = stock with { Store = assignedStore } } :
                    plan with { Store = assignedStore };
            }
            if (plan.Group == "forecast" && plan.Store is null && scope.Stores.Count != 1)
                return Ok(new { clarification = "Choose one assigned store for this sales forecast." });
            if (plan is { Fiscal: not null, Compare: true, FiscalComparison: null })
                return Ok(new { clarification = "For a financial comparison, specify the previous accounting period or the same period last year." });
            if (question.Page > 1 && plan.Group is not ("directory" or "buyers" or "documents" or "ledger" or "zero-ledger" or "sold-items") && (plan.Stock is null || plan.Stock.Limit.HasValue))
                return BadRequest(new { message = "This report does not support paging." });

            if (!IntelligenceCapability.Allows(scope, plan.Metric))
                return StatusCode(403, new { message = "You do not have permission to access this information. Please contact your system administrator." });

            var timer = System.Diagnostics.Stopwatch.StartNew();
            var result = await services.GetRequiredService<IntelligenceQuery>().ExecuteAsync(scope, plan, ct, question.Page);
            var id = (continuation || previous is not null) && question.Conversation.HasValue ? question.Conversation.Value : Guid.NewGuid();
            var retention = Math.Clamp(config.GetValue("Intelligence:ContextMinutes", 20), 1, 60);
            history.Set(key, (id, plan), TimeSpan.FromMinutes(retention));
            logger.LogInformation("Intelligence {Metric} completed in {ElapsedMs} ms for company {CompanyId}, user {UserId}.",
                plan.Metric, timer.ElapsedMilliseconds, scope.Company.Id, scope.CentralUser);
            var saved = false;
            if (persistedHistory is not null)
            {
                try { saved = await persistedHistory.Append(scope, id, new(question.Text, plan, result), ct); }
                catch (MySqlException error)
                {
                    logger.LogWarning("Intelligence history write unavailable for company {CompanyId}. MySQL {Number}.",
                        scope.Company.Id, error.Number);
                }
            }
            return Ok(new { conversation = id, result, saved });
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return StatusCode(504, new { message = "The report took too long. Try a shorter period." });
        }
        catch (Exception error) when (error is MySqlException or InvalidOperationException or ArgumentException or TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            logger.LogWarning("Intelligence unavailable for company {CompanyId}, user {UserId}, error type {ErrorType}, MySQL number {Number}.",
                scope.Company.Id, scope.CentralUser, error.GetType().Name, (error as MySqlException)?.Number);
            return StatusCode(503, new { message = "This report is unavailable for the selected company. Verify its Intelligence configuration and schema." });
        }
    }

    [HttpDelete("conversation")]
    [CompanyOperation("DELETE", "ERPFinancialDash")]
    public IActionResult Clear()
    {
        if (CompanyAssignedStores.Resolve(HttpContext) is not { } scope) return Forbid();
        HttpContext.RequestServices.GetRequiredService<IMemoryCache>().Remove(
            (typeof(IntelligenceController), scope.Company.Id, scope.CentralUser, scope.ParentSession, User.FindFirst("jti")?.Value));
        return NoContent();
    }
}
