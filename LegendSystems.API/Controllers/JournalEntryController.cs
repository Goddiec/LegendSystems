using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using MySqlConnector;
using System;
using System.Globalization;
using LegendSystems.API.Authentication;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Text.RegularExpressions;

namespace LegendSystems.API.Controllers
{
    [ApiController]
    [Route("api/journalentry")]
    [Authorize]
    public class JournalEntryController : ControllerBase, IAsyncActionFilter
    {
        private readonly ILogger<JournalEntryController> _logger;
        public JournalEntryController(ILogger<JournalEntryController> logger) => _logger = logger;
        private CompanyScope? Scope => HttpContext.Items[OperationalCompanySessions.ScopeItem] as CompanyScope;
        private string GetUsername() => Scope?.Username ?? "";
        private bool AllowsStore(string store) => Scope is { } scope && scope.Stores.Contains(store, StringComparer.Ordinal);
        private Task<MySqlConnection> OpenCompanyAsync(CancellationToken ct) =>
            CompanyOperationalConnection.OpenAsync(HttpContext, () => throw new InvalidOperationException("Central company session required."), ct);

        [NonAction]
        public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
        {
            if (Scope is not { } scope || !scope.Permissions.TryGetValue("ERPJournalEntry", out var permission) || permission != 1)
            {
                context.Result = new ForbidResult();
                return;
            }
            await next();
        }

        // GET: api/journalentry/lines?store=001&entryType=10&startDate=2026-03-01&endDate=2027-02-28
        // Returns only the logged-in user's unposted journal lines for the selected scope.
        [HttpGet("lines")]
        [CompanyOperation("GET", "ERPJournalEntry", "store", "entryType", "startDate", "endDate", StoreQuery = "store")]
        public async Task<IActionResult> GetLines(
            [FromQuery] string store,
            [FromQuery] string entryType,
            [FromQuery] DateTime startDate,
            [FromQuery] DateTime endDate,
            CancellationToken cancellationToken)
        {
            try
            {
                string username = GetUsername();
                if (string.IsNullOrWhiteSpace(username))
                    return Unauthorized(new { success = false, message = "Unable to determine the logged-in username." });

                store = (store ?? "").Trim();
                if (store.Length != 3)
                    return BadRequest(new { success = false, message = "A valid store is required." });
                if (!AllowsStore(store)) return Forbid();

                entryType = (entryType ?? "").Trim();
                if (string.IsNullOrWhiteSpace(entryType))
                    return BadRequest(new { success = false, message = "A journal entry type is required." });
                if (startDate == default || endDate == default || startDate.Date > endDate.Date)
                    return BadRequest(new { success = false, message = "A valid financial-year date range is required." });
                await using var connection = await OpenCompanyAsync(cancellationToken);

                const string sql = @"
                    SELECT
                        ID AS id,
                        DATE_FORMAT(date, '%Y-%m-%d') AS date,
                        account AS account,
                        reference AS reference,
                        description AS description,
                        credit AS amount,
                        contra_account AS contraAccount,
                        DC AS dc,
                        GDC AS gcs,
                        TaxType AS taxType,
                        Tax AS tax
                    FROM tbljournalentry
                    WHERE UserID = @userId
                      AND Store = @store
                      AND type = @entryType
                      AND Status = 0
                      AND date >= @startDate
                      AND date <= @endDate
                    ORDER BY date, ID;";

                await using var command = new MySqlCommand(sql, connection);
                command.Parameters.AddWithValue("@userId", username);
                command.Parameters.AddWithValue("@store", store);
                command.Parameters.AddWithValue("@entryType", entryType);
                command.Parameters.AddWithValue("@startDate", startDate.Date);
                command.Parameters.AddWithValue("@endDate", endDate.Date);

                var lines = new System.Collections.Generic.List<object>();
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    lines.Add(new
                    {
                        id = reader.GetInt32("id"),
                        date = reader.GetString("date"),
                        account = reader.IsDBNull(reader.GetOrdinal("account")) ? "" : reader.GetString("account"),
                        reference = reader.IsDBNull(reader.GetOrdinal("reference")) ? "" : reader.GetString("reference"),
                        description = reader.IsDBNull(reader.GetOrdinal("description")) ? "" : reader.GetString("description"),
                        amount = reader.IsDBNull(reader.GetOrdinal("amount")) ? 0m : reader.GetDecimal("amount"),
                        contraAccount = reader.IsDBNull(reader.GetOrdinal("contraAccount")) ? "" : reader.GetString("contraAccount"),
                        dc = reader.IsDBNull(reader.GetOrdinal("dc")) ? "D" : reader.GetString("dc"),
                        gcs = reader.IsDBNull(reader.GetOrdinal("gcs")) ? "G" : reader.GetString("gcs"),
                        taxType = reader.IsDBNull(reader.GetOrdinal("taxType")) ? "" : reader.GetString("taxType"),
                        tax = reader.IsDBNull(reader.GetOrdinal("tax")) ? 0m : reader.GetDecimal("tax")
                    });
                }

                return Ok(new { success = true, data = lines });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load pending journal entry lines.");
                return StatusCode(500, new { success = false, message = "Failed to load journal entry lines." });
            }
        }

        // POST: api/journalentry/line
        [HttpPost("line")]
        [CompanyOperation("POST", "ERPJournalEntry", MaxBodyBytes = 65536)]
        public async Task<IActionResult> SaveLine(
            [FromBody] SaveJournalEntryLineRequest request,
            CancellationToken cancellationToken)
        {
            try
            {
                if (request == null || request.Row == null)
                    return BadRequest(new
                    {
                        success = false,
                        message = "Invalid journal entry request."
                    });

                string username = GetUsername();

                if (string.IsNullOrWhiteSpace(username))
                    return Unauthorized(new
                    {
                        success = false,
                        message = "Unable to determine the logged-in username."
                    });

                string store = (request.Store ?? "").Trim();

                if (store.Length != 3)
                    return BadRequest(new
                    {
                        success = false,
                        message = "A valid store is required."
                    });

                if (!AllowsStore(store)) return Forbid();

                var row = request.Row;

                if (string.IsNullOrWhiteSpace(row.Account) ||
                    string.IsNullOrWhiteSpace(row.Reference) ||
                    string.IsNullOrWhiteSpace(row.Description) ||
                    string.IsNullOrWhiteSpace(row.ContraAccount))
                {
                    return BadRequest(new
                    {
                        success = false,
                        message = "Account, reference, description and contra account are required."
                    });
                }

                if (string.IsNullOrWhiteSpace(request.EntryType))
                    return BadRequest(new
                    {
                        success = false,
                        message = "Select a journal entry type."
                    });

                string dc = (row.DC ?? "").Trim().ToUpperInvariant();
                string gcs = (row.GCS ?? "").Trim().ToUpperInvariant();

                if (dc != "D" && dc != "C")
                    return BadRequest(new
                    {
                        success = false,
                        message = "DC must be D or C."
                    });

                if (gcs != "G" && gcs != "C" && gcs != "S")
                    return BadRequest(new
                    {
                        success = false,
                        message = "Invalid GCS value."
                    });

                if (row.Amount <= 0)
                    return BadRequest(new
                    {
                        success = false,
                        message = "Amount must be greater than zero."
                    });

                if (row.Tax < 0 || row.Tax > row.Amount)
                    return BadRequest(new
                    {
                        success = false,
                        message = "Invalid tax amount."
                    });

                if (!DateTime.TryParseExact(
                    row.Date,
                    "yyyy-MM-dd",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out DateTime postingDate))
                {
                    return BadRequest(new
                    {
                        success = false,
                        message = "Invalid journal date."
                    });
                }
                await using var connection =
                    await OpenCompanyAsync(cancellationToken);

                // Resolve the financial period from tblledgerparameters.
                int period = await ResolvePeriodAsync(
                    connection,
                    postingDate,
                    request.IsLastYear,
                    cancellationToken);

                string taxType = (row.TaxType ?? "").Trim();

                if (taxType.Length > 3)
                    taxType = taxType.Substring(0, 3);

                const string insertSql = @"
                    INSERT INTO tbljournalentry
                    (
                        period,
                        date,
                        account,
                        reference,
                        description,
                        debit,
                        credit,
                        contra_account,
                        DC,
                        type,
                        GDC,
                        TaxType,
                        Tax,
                        UserID,
                        Store,
                        Status,
                        UpdateType
                    )
                    VALUES
                    (
                        @period,
                        @date,
                        @account,
                        @reference,
                        @description,
                        0.00,
                        @credit,
                        @contra_account,
                        @dc,
                        @type,
                        @gdc,
                        @taxType,
                        @tax,
                        @userId,
                        @store,
                        0,
                        0
                    );";

                const string updateSql = @"
                    UPDATE tbljournalentry
                    SET
                        period = @period,
                        date = @date,
                        account = @account,
                        reference = @reference,
                        description = @description,
                        debit = 0.00,
                        credit = @credit,
                        contra_account = @contra_account,
                        DC = @dc,
                        type = @type,
                        GDC = @gdc,
                        TaxType = @taxType,
                        Tax = @tax,
                        Store = @store,
                        UpdateType = 0
                    WHERE ID = @id
                      AND UserID = @userId
                      AND Store = @store
                      AND Status = 0
                      AND UpdateType = 0;";

                await using var command = new MySqlCommand(
                    request.Id > 0 ? updateSql : insertSql,
                    connection);

                command.Parameters.AddWithValue("@period",
                    period.ToString("D2", CultureInfo.InvariantCulture));

                command.Parameters.AddWithValue("@date", postingDate.Date);
                command.Parameters.AddWithValue("@account", row.Account.Trim());
                command.Parameters.AddWithValue("@reference", row.Reference.Trim());
                command.Parameters.AddWithValue("@description", row.Description.Trim());

                // Following the requested mapping: amount is saved in credit.
                command.Parameters.AddWithValue("@credit", row.Amount);

                command.Parameters.AddWithValue("@contra_account",
                    row.ContraAccount.Trim());

                command.Parameters.AddWithValue("@dc", dc);
                command.Parameters.AddWithValue("@type", request.EntryType.Trim());
                command.Parameters.AddWithValue("@gdc", gcs);
                command.Parameters.AddWithValue("@taxType", taxType);
                command.Parameters.AddWithValue("@tax", row.Tax);
                command.Parameters.AddWithValue("@userId", username);
                command.Parameters.AddWithValue("@store", store);

                int savedId;

                if (request.Id > 0)
                {
                    command.Parameters.AddWithValue("@id", request.Id);

                    int affected = await command.ExecuteNonQueryAsync(
                        cancellationToken);

                    if (affected == 0)
                        return NotFound(new
                        {
                            success = false,
                            message = "Journal line was not found or is no longer editable."
                        });

                    savedId = request.Id;
                }
                else
                {
                    await command.ExecuteNonQueryAsync(cancellationToken);
                    savedId = (int)command.LastInsertedId;
                }

                _logger.LogInformation(
                    "Journal entry line {JournalId} saved by {Username} for store {Store}.",
                    savedId, username, store);

                return Ok(new
                {
                    success = true,
                    message = "Journal line saved successfully.",
                    data = new
                    {
                        id = savedId,
                        period = period.ToString("D2"),
                        userId = username,
                        store
                    }
                });
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
                return StatusCode(499);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to save journal entry line.");

                return StatusCode(500, new
                {
                    success = false,
                    message = "Failed to save journal entry line."
                });
            }
        }

        // GET: api/journalentry/batch?type=10&store=001
        // Loads shared update-batch rows plus the logged-in user's own update rows.
        [HttpGet("batch")]
        [CompanyOperation("GET", "ERPJournalEntry", "type", "store", "userId", StoreQuery = "store")]
        public async Task<IActionResult> GetJournalBatch(
            [FromQuery] string type,
            [FromQuery] string store,
            [FromQuery] string? userId = null,
            CancellationToken cancellationToken = default)
        {
            try
            {
                // Do not trust a userId supplied by the browser. Always scope user-owned
                // rows to the identity authenticated by the API.
                string username = GetUsername();
                if (string.IsNullOrWhiteSpace(username))
                    return Unauthorized(new
                    {
                        success = false,
                        message = "Unable to determine the logged-in username."
                    });

                store = (store ?? "").Trim();
                if (store.Length != 3)
                    return BadRequest(new
                    {
                        success = false,
                        message = "A valid store is required."
                    });

                if (!AllowsStore(store)) return Forbid();
                type = (type ?? "").Trim();

                if (string.IsNullOrWhiteSpace(type))
                    return BadRequest(new
                    {
                        success = false,
                        message = "A journal entry type is required."
                    });
                await using var connection = await OpenCompanyAsync(cancellationToken);

                const string sql = @"
                    SELECT
                        ID AS id,
                        period AS period,
                        DATE_FORMAT(date, '%Y-%m-%d') AS date,
                        GDC AS gcs,
                        account AS account,
                        reference AS reference,
                        description AS description,
                        TaxType AS taxType,
                        Tax AS tax,
                        credit AS amount,
                        DC AS dc,
                        contra_account AS contraAccount,
                        Status AS status
                    FROM tbljournalentry
                    WHERE type = @type
                      AND Store = @store
                      AND Status IN (0, 99)
                      AND (
                            UpdateType = 1
                            OR (UpdateType = 0 AND UserID = @userId)
                          )
                    ORDER BY ID;";

                await using var command = new MySqlCommand(sql, connection);
                command.Parameters.AddWithValue("@type", type);
                command.Parameters.AddWithValue("@store", store);
                command.Parameters.AddWithValue("@userId", username);

                var items = new System.Collections.Generic.List<object>();
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);

                while (await reader.ReadAsync(cancellationToken))
                {
                    int idOrdinal = reader.GetOrdinal("id");
                    int dateOrdinal = reader.GetOrdinal("date");
                    int taxOrdinal = reader.GetOrdinal("tax");
                    int amountOrdinal = reader.GetOrdinal("amount");

                    items.Add(new
                    {
                        id = reader.IsDBNull(idOrdinal) ? 0 : Convert.ToInt32(reader.GetValue(idOrdinal)),
                        period = reader["period"] == DBNull.Value ? "" : Convert.ToString(reader["period"]),
                        date = reader.IsDBNull(dateOrdinal) ? "" : Convert.ToString(reader.GetValue(dateOrdinal)),
                        gcs = reader["gcs"] == DBNull.Value ? "G" : Convert.ToString(reader["gcs"]),
                        account = reader["account"] == DBNull.Value ? "" : Convert.ToString(reader["account"]),
                        reference = reader["reference"] == DBNull.Value ? "" : Convert.ToString(reader["reference"]),
                        description = reader["description"] == DBNull.Value ? "" : Convert.ToString(reader["description"]),
                        taxType = reader["taxType"] == DBNull.Value ? "" : Convert.ToString(reader["taxType"]),
                        tax = reader.IsDBNull(taxOrdinal) ? 0m : Convert.ToDecimal(reader.GetValue(taxOrdinal)),
                        amount = reader.IsDBNull(amountOrdinal) ? 0m : Convert.ToDecimal(reader.GetValue(amountOrdinal)),
                        dc = reader["dc"] == DBNull.Value ? "D" : Convert.ToString(reader["dc"]),
                        contraAccount = reader["contraAccount"] == DBNull.Value ? "" : Convert.ToString(reader["contraAccount"]),
                        status = reader["status"] == DBNull.Value ? 0 : Convert.ToInt32(reader["status"])
                    });
                }

                return Ok(new
                {
                    success = true,
                    count = items.Count,
                    data = items
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return StatusCode(499);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load journal update batch for store {Store}, type {Type}.", store, type);
                return StatusCode(500, new
                {
                    success = false,
                    message = "Failed to load journal update batch."
                });
            }
        }

        private static async Task<int> ResolvePeriodAsync(
            MySqlConnection connection,
            DateTime postingDate,
            bool lastYear,
            CancellationToken cancellationToken)
        {
            string suffix = lastYear ? "Last" : "This";

            var columns = new System.Collections.Generic.List<string>();

            for (int i = 1; i <= 13; i++)
            {
                string number = i.ToString("D2");

                columns.Add($"`PeriodStart{number}{suffix}`");
                columns.Add($"`PeriodEnd{number}{suffix}`");
            }

            string sql = $@"
                SELECT {string.Join(", ", columns)}
                FROM tblledgerparameters
                ORDER BY ID
                LIMIT 1;";

            await using var command = new MySqlCommand(sql, connection);
            await using var reader = await command.ExecuteReaderAsync(
                cancellationToken);

            if (!await reader.ReadAsync(cancellationToken))
                throw new InvalidOperationException(
                    "Ledger parameters have not been configured.");

            for (int i = 1; i <= 13; i++)
            {
                string number = i.ToString("D2");
                string startColumn = $"PeriodStart{number}{suffix}";
                string endColumn = $"PeriodEnd{number}{suffix}";

                int startIndex = reader.GetOrdinal(startColumn);
                int endIndex = reader.GetOrdinal(endColumn);

                if (reader.IsDBNull(startIndex) || reader.IsDBNull(endIndex))
                    continue;

                DateTime start = reader.GetDateTime(startIndex).Date;
                DateTime end = reader.GetDateTime(endIndex).Date;

                if (postingDate.Date >= start && postingDate.Date <= end)
                    return i;
            }

            throw new InvalidOperationException(
                $"Date {postingDate:yyyy-MM-dd} does not fall into any configured {(lastYear ? "last-year" : "current-year")} financial period.");
        }


        private sealed class PostingJournalLine
        {
            public int ID { get; set; }
            public string AccNum { get; set; } = "";
            public string ContraAcc { get; set; } = "";
            public decimal Amount { get; set; }
            public string DC { get; set; } = "";
            public string Gcs { get; set; } = "";
            public DateTime TranDate { get; set; }
            public string Reference { get; set; } = "";
            public string Description { get; set; } = "";
            public decimal Tax { get; set; }
            public string TaxType { get; set; } = "";
            public string Store { get; set; } = "";
            public string UserID { get; set; } = "";
            public string Type { get; set; } = "";
        }

        private static async Task InsertLedgerTransactionAsync(
            MySqlConnection c, MySqlTransaction tx, string gdc, string account,
            string period, PostingJournalLine line, decimal amount, decimal tax,
            string linkAccount, CancellationToken ct)
        {
            const string sql = @"
                INSERT INTO tblledgertrn
                (GDC, Acc, Per, Date, Reference, Amount, Tax, Description, UserID,
                 LinkAcc, Store, Type, POSReference, TaxReport, TaxReportType)
                VALUES
                (@gdc,@acc,@per,@date,@ref,@amt,@tax,@desc,@user,@link,@store,@type,@posref,1,@taxType);";
            await using var cmd = new MySqlCommand(sql, c, tx);
            cmd.Parameters.AddWithValue("@gdc", gdc ?? "");
            cmd.Parameters.AddWithValue("@acc", account ?? "");
            cmd.Parameters.AddWithValue("@per", period);
            cmd.Parameters.AddWithValue("@date", line.TranDate);
            cmd.Parameters.AddWithValue("@ref", line.Reference ?? "");
            cmd.Parameters.AddWithValue("@amt", amount);
            cmd.Parameters.AddWithValue("@tax", tax);
            cmd.Parameters.AddWithValue("@desc", line.Description ?? "");
            cmd.Parameters.AddWithValue("@user", line.UserID ?? "");
            cmd.Parameters.AddWithValue("@link", linkAccount ?? "");
            cmd.Parameters.AddWithValue("@store", line.Store ?? "");
            cmd.Parameters.AddWithValue("@type", "J" + (line.Type ?? ""));
            cmd.Parameters.AddWithValue("@posref", line.Reference ?? "");
            cmd.Parameters.AddWithValue("@taxType", line.TaxType ?? "");
            await cmd.ExecuteNonQueryAsync(ct);
        }

        private static async Task UpdateLedgerBalanceAsync(
            MySqlConnection c, MySqlTransaction tx, string column, string account,
            string store, decimal amount, CancellationToken ct)
        {
            // Column is selected only from fixed, internally generated period names.
            if (!Regex.IsMatch(column ?? "", @"^(BalanceThis|BalanceLast)(0[1-9]|1[0-3])$"))
                throw new InvalidOperationException("Invalid ledger balance period column.");
            if (string.IsNullOrWhiteSpace(account)) return;
            string sql = $"UPDATE tblledger SET `{column}`=`{column}`+@amount WHERE Number=@account AND Store=@store;";
            await ExecuteAsync(c, tx, sql, ct,
                P("@amount", amount), P("@account", account), P("@store", store));
        }

        private static async Task UpdateControlLedgerAsync(
            MySqlConnection c, MySqlTransaction tx, string column, string account,
            string store, decimal amount, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(account)) return;
            if (account.Length >= 3 && !account.EndsWith("000", StringComparison.Ordinal))
            {
                string parent = account.Length > 4 ? account.Substring(0, 4) + "000" : account;
                await UpdateLedgerBalanceAsync(c, tx, column, parent, store, amount, ct);
                await UpdateLedgerBalanceAsync(c, tx, column, account, store, amount, ct);
            }
            else
            {
                await UpdateLedgerBalanceAsync(c, tx, column, account, store, amount, ct);
            }
        }


        // POST: api/journalentry/post-batch
        // Posts only the selected store + entry type, including shared UpdateType=1 rows
        // and the current user's own UpdateType=0 rows. All writes are transactional.
        [HttpPost("post-batch")]
        public IActionResult PostBatch([FromBody] PostJournalBatchRequest request, CancellationToken ct)
            => StatusCode(403, new { success = false, message = "Journal posting is pending financial validation." });

        // Legacy Update Batch route. Opt-in only after accounting and approval validation.
        [HttpPost("/api/journal-entry/post-all")]
        [CompanyOperation("POST", "ERPJournalEntry", MaxBodyBytes = 4096)]
        public async Task<IActionResult> PostAll([FromBody] System.Text.Json.JsonElement request, CancellationToken ct)
        {
            if (request.ValueKind != System.Text.Json.JsonValueKind.Object || request.EnumerateObject().Any())
                return BadRequest(new { success = false, message = "Send an empty JSON object; identity is taken from the company session." });
            if (Scope is not { } scope || string.IsNullOrWhiteSpace(scope.Username)) return Forbid();
            if (!await CompanyLicensingPolicy.CheckAsync(HttpContext, scope))
                return new EmptyResult();
            var stores = scope.Stores.Distinct(StringComparer.Ordinal).ToArray();
            if (stores.Length == 0) return Forbid();
            try
            {
                await using var c = await OpenCompanyAsync(ct);
                await using var tx = await c.BeginTransactionAsync(ct);
                var names = stores.Select((_, i) => "@store" + i).ToArray();
                var lines = new List<PostingJournalLine>();
                var refs = new List<string>();
                int pending = 0;
                await using (var cmd = new MySqlCommand($@"
                    SELECT ID, account AS AccNum, contra_account AS ContraAcc,
                    IFNULL(credit,0) AS Amount, DC, GDC AS Gcs, date AS TranDate,
                    reference AS Reference, description AS Description, IFNULL(Tax,0) AS Tax,
                    TaxType, Store, UserID, type AS Type, Status
                    FROM tbljournalentry WHERE UserID=@user AND Store IN ({string.Join(",", names)})
                    AND Status IN (0,99) ORDER BY ID FOR UPDATE;", c, tx))
                {
                    cmd.Parameters.AddWithValue("@user", scope.Username);
                    for (int i=0;i<stores.Length;i++) cmd.Parameters.AddWithValue(names[i],stores[i]);
                    await using var r = await cmd.ExecuteReaderAsync(ct);
                    while (await r.ReadAsync(ct))
                    {
                        if (Convert.ToInt32(r["Status"]) == 99)
                        {
                            pending++;
                            if (refs.Count < 10) refs.Add(SafeText(r,"Reference") is { Length: > 0 } label ? label : "#" + r["ID"]);
                            continue;
                        }
                        lines.Add(new PostingJournalLine { ID=Convert.ToInt32(r["ID"]), AccNum=SafeText(r,"AccNum"), ContraAcc=SafeText(r,"ContraAcc"), Amount=Convert.ToDecimal(r["Amount"]), DC=SafeText(r,"DC"), Gcs=SafeText(r,"Gcs"), TranDate=Convert.ToDateTime(r["TranDate"]), Reference=SafeText(r,"Reference"), Description=SafeText(r,"Description"), Tax=Convert.ToDecimal(r["Tax"]), TaxType=SafeText(r,"TaxType"), Store=SafeText(r,"Store"), UserID=scope.Username, Type=SafeText(r,"Type") });
                    }
                }
                foreach (var line in lines)
                {
                    await PostLegacyLineAsync(c, tx, line, ct);
                    await LegendSystems.API.Services.AuditTrailService.RecordOperationAsync(c, tx, HttpContext, line.Store, line.ID.ToString(CultureInfo.InvariantCulture), "Finance", "Posted", "Journal batch", "Journal line posted", ct);
                }
                await tx.CommitAsync(ct);
                return Ok(new { success=true, posted=lines.Count, pendingSkipped=pending, pendingRefs=refs, pendingMore=Math.Max(0,pending-refs.Count) });
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return StatusCode(499); }
            catch (Exception ex)
            {
                _logger.LogError(ex,"Update Batch failed; verify batch status before retrying.");
                return StatusCode(500,new { success=false,message="Journal posting failed. Verify batch status before retrying." });
            }
        }

        private static async Task PostLegacyLineAsync(MySqlConnection c, MySqlTransaction tx, PostingJournalLine line, CancellationToken ct)
        {
            if (line.Amount <= 0 || line.DC is not ("D" or "C") || line.Gcs is not ("G" or "C" or "S") || string.IsNullOrWhiteSpace(line.AccNum) || string.IsNullOrWhiteSpace(line.ContraAcc))
                throw new InvalidOperationException("Invalid journal line.");
            string period = "", year = "";
            var columns = new List<string>();
            foreach (var y in new[] { "This", "Last" })
                for (int i=1;i<=13;i++) { columns.Add($"PeriodStart{i:D2}{y}"); columns.Add($"PeriodEnd{i:D2}{y}"); }
            await using (var cmd = new MySqlCommand("SELECT " + string.Join(",",columns) + " FROM tblledgerparameters ORDER BY ID LIMIT 1 FOR UPDATE",c,tx))
            await using (var r = await cmd.ExecuteReaderAsync(ct))
            {
                if (!await r.ReadAsync(ct)) throw new InvalidOperationException("Missing ledger periods.");
                foreach (var y in new[] { "This", "Last" })
                    for (int i=1;i<=13;i++)
                    {
                        var start=r[$"PeriodStart{i:D2}{y}"]; var end=r[$"PeriodEnd{i:D2}{y}"];
                        if (period.Length==0 && start!=DBNull.Value && end!=DBNull.Value && line.TranDate.Date>=Convert.ToDateTime(start).Date && line.TranDate.Date<=Convert.ToDateTime(end).Date) { period=i.ToString("D2"); year=y; }
                    }
            }
            if (period.Length==0) throw new InvalidOperationException("Journal date outside configured periods.");
            string balanceColumn="Balance"+year+period;
            string SupbalanceColumn=(year=="This"?"Balance":"LastBalance")+period;
            string CusbalanceColumn=(year=="This"?"Balance":"LastBal")+period;
            decimal taxValue=0;
            if (!string.IsNullOrWhiteSpace(line.TaxType))
            {
                await using var cmd=new MySqlCommand("SELECT tax_value FROM tbltaxtypes WHERE tax_code=@tax LIMIT 1",c,tx);
                cmd.Parameters.AddWithValue("@tax",line.TaxType);
                var value=await cmd.ExecuteScalarAsync(ct);
                if (value==null || value==DBNull.Value) throw new InvalidOperationException("Unknown tax code.");
                taxValue=Convert.ToDecimal(value);
            }
            if (taxValue<0) throw new InvalidOperationException("Invalid tax rate.");
            decimal taxAmount=taxValue>0 ? line.Amount-line.Amount/((100+taxValue)/100) : 0;
            decimal signedAmount=line.DC=="D"?line.Amount:-line.Amount;
            decimal signedTax=line.DC=="D"?taxAmount:-taxAmount;
            if (Math.Abs(line.Tax-taxAmount)>0.01m) throw new InvalidOperationException("Saved tax differs from calculated tax.");
            string taxControl,supplierControl,customerControl;
            await using (var cmd=new MySqlCommand("SELECT tax_control,supplier_control,customer_control FROM tblgroups WHERE code=@store LIMIT 1",c,tx))
            {
                cmd.Parameters.AddWithValue("@store",line.Store);
                await using var r=await cmd.ExecuteReaderAsync(ct);
                if (!await r.ReadAsync(ct)) throw new InvalidOperationException("Missing group controls.");
                taxControl=SafeText(r,"tax_control"); supplierControl=SafeText(r,"supplier_control"); customerControl=SafeText(r,"customer_control");
            }
                await ExecuteLegacyWriteAsync(c, tx, ct, @"
                INSERT INTO tblledgertrn (GDC, Acc, Per, Date, Reference, Amount, Tax, Description, UserID, LinkAcc, Store, Type, POSReference, TaxReport, TaxReportType)
                                  VALUES (@gdc, @acc, @per, @date, @ref, @amt, @tax, @desc, @user, @link, @store, @type, @posref, @taxreport, @taxreporttye)",
                    new MySqlParameter("@gdc", line.Gcs ?? ""),
                    new MySqlParameter("@acc", line.AccNum ?? ""),
                    new MySqlParameter("@per", period),
                    new MySqlParameter("@date", line.TranDate),
                    new MySqlParameter("@ref", line.Reference ?? ""),
                    new MySqlParameter("@amt", signedAmount),
                    new MySqlParameter("@tax", signedTax),
                    new MySqlParameter("@desc", line.Description ?? ""),
                    new MySqlParameter("@user", line.UserID ?? ""),
                    new MySqlParameter("@link", line.ContraAcc ?? ""),
                    new MySqlParameter("@store", line.Store ?? ""),
                    new MySqlParameter("@type", "J" + line.Type ?? ""),
                    new MySqlParameter("@posref", line.Reference ?? ""),
                    new MySqlParameter("@taxreport", 1),
                    new MySqlParameter("@taxreporttye", line.TaxType ?? "")
                );

                if (line.Gcs == "G")
                {
                    if (line.AccNum.Substring(line.AccNum.Length - 3) != "000")
                    {
                        await ExecuteLegacyWriteAsync(c, tx, ct, 
                            $@"UPDATE tblledger SET {balanceColumn} = {balanceColumn} + @amt WHERE Number=@num AND Store=@store;",
                            new MySqlParameter("@amt", signedAmount),
                            new MySqlParameter("@store", line.Store),
                            new MySqlParameter("@num", line.AccNum.Remove(4) + "000"));

                        await ExecuteLegacyWriteAsync(c, tx, ct, 
                            $@"UPDATE tblledger SET {balanceColumn} = {balanceColumn} + @amt WHERE Number=@num AND Store=@store;",
                            new MySqlParameter("@amt", signedAmount),
                            new MySqlParameter("@store", line.Store),
                            new MySqlParameter("@num", line.AccNum));
                    }
                    else
                    {
                        await ExecuteLegacyWriteAsync(c, tx, ct, 
                             $@"UPDATE tblledger SET Status = 0, {balanceColumn} = {balanceColumn} + @amt WHERE Number=@num AND Store=@store;",
                             new MySqlParameter("@amt", signedAmount),
                             new MySqlParameter("@store", line.Store),
                             new MySqlParameter("@num", line.AccNum));
                    }
                }
                else if (line.Gcs == "S")
                {
                    //UPDATING SUPPLIER
                    await ExecuteLegacyWriteAsync(c, tx, ct, 
                             $@"UPDATE tblsuppliers SET Status = 0, {SupbalanceColumn} = {SupbalanceColumn} + @amt WHERE Code=@num AND Store=@store;",
                             new MySqlParameter("@amt", signedAmount),
                             new MySqlParameter("@store", line.Store),
                             new MySqlParameter("@num", line.AccNum));

                    //UPDATING SUPPLIER CONTROL ACCOUNT
                    if (supplierControl.Substring(supplierControl.Length - 3) != "000")
                    {
                        await ExecuteLegacyWriteAsync(c, tx, ct, 
                            $@"UPDATE tblledger SET {balanceColumn} = {balanceColumn} + @amt WHERE Number=@num AND Store=@store;",
                            new MySqlParameter("@amt", signedAmount),
                            new MySqlParameter("@store", line.Store),
                            new MySqlParameter("@num", supplierControl.Remove(4) + "000"));

                        await ExecuteLegacyWriteAsync(c, tx, ct, 
                            $@"UPDATE tblledger SET {balanceColumn} = {balanceColumn} + @amt WHERE Number=@num AND Store=@store;",
                            new MySqlParameter("@amt", signedAmount),
                            new MySqlParameter("@store", line.Store),
                            new MySqlParameter("@num", supplierControl));
                    }
                    else
                    {
                        await ExecuteLegacyWriteAsync(c, tx, ct, 
                             $@"UPDATE tblledger SET Status = 0, {balanceColumn} = {balanceColumn} + @amt WHERE Number=@num AND Store=@store;",
                             new MySqlParameter("@amt", signedAmount),
                             new MySqlParameter("@store", line.Store),
                             new MySqlParameter("@num", supplierControl));
                    }
                }
                else if (line.Gcs == "C")
                {
                    //UPDATING SUPPLIER
                    await ExecuteLegacyWriteAsync(c, tx, ct, 
                             $@"UPDATE tblcustomers SET t1=0, t2=0, t3=0, t4=0, t5=0, t6=0, t7=0, t8=0, t9=0, t10=0, Status = 0, {CusbalanceColumn} = {CusbalanceColumn} + @amt WHERE Code=@num AND Store=@store;",
                             new MySqlParameter("@amt", signedAmount),
                             new MySqlParameter("@store", line.Store),
                             new MySqlParameter("@num", line.AccNum));

                    //UPDATING SUPPLIER CONTROL ACCOUNT
                    if (customerControl.Substring(customerControl.Length - 3) != "000")
                    {
                        await ExecuteLegacyWriteAsync(c, tx, ct, 
                            $@"UPDATE tblledger SET {balanceColumn} = {balanceColumn} + @amt WHERE Number=@num AND Store=@store;",
                            new MySqlParameter("@amt", signedAmount),
                            new MySqlParameter("@store", line.Store),
                            new MySqlParameter("@num", customerControl.Remove(4) + "000"));

                        await ExecuteLegacyWriteAsync(c, tx, ct, 
                            $@"UPDATE tblledger SET {balanceColumn} = {balanceColumn} + @amt WHERE Number=@num AND Store=@store;",
                            new MySqlParameter("@amt", signedAmount),
                            new MySqlParameter("@store", line.Store),
                            new MySqlParameter("@num", customerControl));
                    }
                    else
                    {
                        await ExecuteLegacyWriteAsync(c, tx, ct, 
                             $@"UPDATE tblledger SET Status = 0, {balanceColumn} = {balanceColumn} + @amt WHERE Number=@num AND Store=@store;",
                             new MySqlParameter("@amt", signedAmount),
                             new MySqlParameter("@store", line.Store),
                             new MySqlParameter("@num", customerControl));
                    }
                }

                if (line.Type == "16" || line.Type == "17" || line.Type == "18" || line.Type == "25" || line.Type == "26" || line.Type == "27" || line.Type == "33" || line.Type == "34" || line.Type == "35")
                {
                    if (signedTax != 0)
                    {
                        await ExecuteLegacyWriteAsync(c, tx, ct, @"
                        INSERT INTO tblledgertrn (GDC, Acc, Per, Date, Reference, Amount, Tax, Description, UserID, LinkAcc, Store, Type, POSReference, TaxReport, TaxReportType)
                                          VALUES (@gdc, @acc, @per, @date, @ref, @amt, @tax, @desc, @user, @link, @store, @type, @posref, @taxreport, @taxreporttye)",
                   new MySqlParameter("@gdc", "G"),
                   new MySqlParameter("@acc", taxControl),
                   new MySqlParameter("@per", period),
                   new MySqlParameter("@date", line.TranDate),
                   new MySqlParameter("@ref", "ZContras"),
                   new MySqlParameter("@amt", -signedTax),
                   new MySqlParameter("@tax", "0.00"),
                   new MySqlParameter("@desc", line.Description),
                   new MySqlParameter("@user", line.UserID),
                   new MySqlParameter("@link", line.AccNum),
                   new MySqlParameter("@store", line.Store),
                   new MySqlParameter("@type", "J" + line.Type),
                   new MySqlParameter("@posref", line.Reference),
                   new MySqlParameter("@taxreport", 1),
                   new MySqlParameter("@taxreporttye", line.TaxType)
               );

                        if (taxControl.Substring(taxControl.Length - 3) != "000")
                        {
                            await ExecuteLegacyWriteAsync(c, tx, ct, 
                                $@"UPDATE tblledger SET {balanceColumn} = {balanceColumn} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -signedTax),
                                new MySqlParameter("@store", line.Store),
                                new MySqlParameter("@num", taxControl.Remove(4) + "000"));

                            await ExecuteLegacyWriteAsync(c, tx, ct, 
                                $@"UPDATE tblledger SET {balanceColumn} = {balanceColumn} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -signedTax),
                                new MySqlParameter("@store", line.Store),
                                new MySqlParameter("@num", taxControl));
                        }
                        else
                        {
                            await ExecuteLegacyWriteAsync(c, tx, ct, 
                                 $@"UPDATE tblledger SET Status = 0, {balanceColumn} = {balanceColumn} + @amt WHERE Number=@num AND Store=@store;",
                                 new MySqlParameter("@amt", -signedTax),
                                 new MySqlParameter("@store", line.Store),
                                 new MySqlParameter("@num", taxControl));
                        }
                    }

                    await ExecuteLegacyWriteAsync(c, tx, ct, @"
                                    INSERT INTO tblledgertrn (GDC, Acc, Per, Date, Reference, Amount, Tax, Description, UserID, LinkAcc, Store, Type, POSReference, TaxReport, TaxReportType)
                                                        VALUES (@gdc, @acc, @per, @date, @ref, @amt, @tax, @desc, @user, @link, @store, @type, @posref, @taxreport, @taxreporttye)",
                    new MySqlParameter("@gdc", "G"),
                    new MySqlParameter("@acc", line.ContraAcc),
                    new MySqlParameter("@per", period),
                    new MySqlParameter("@date", line.TranDate),
                    new MySqlParameter("@ref", line.Reference),
                    new MySqlParameter("@amt", -(signedAmount - signedTax)),
                    new MySqlParameter("@tax", signedTax),
                    new MySqlParameter("@desc", line.Description),
                    new MySqlParameter("@user", line.UserID),
                    new MySqlParameter("@link", line.AccNum),
                    new MySqlParameter("@store", line.Store),
                    new MySqlParameter("@type", "J" + line.Type),
                    new MySqlParameter("@posref", line.Reference),
                    new MySqlParameter("@taxreport", 1),
                    new MySqlParameter("@taxreporttye", line.TaxType)
                );

                    if (line.ContraAcc.Substring(line.ContraAcc.Length - 3) != "000")
                    {
                        await ExecuteLegacyWriteAsync(c, tx, ct, 
                            $@"UPDATE tblledger SET {balanceColumn} = {balanceColumn} + @amt WHERE Number=@num AND Store=@store;",
                            new MySqlParameter("@amt", -(signedAmount - signedTax)),
                            new MySqlParameter("@store", line.Store),
                            new MySqlParameter("@num", line.ContraAcc.Remove(4) + "000"));

                        await ExecuteLegacyWriteAsync(c, tx, ct, 
                            $@"UPDATE tblledger SET {balanceColumn} = {balanceColumn} + @amt WHERE Number=@num AND Store=@store;",
                            new MySqlParameter("@amt", -(signedAmount - signedTax)),
                            new MySqlParameter("@store", line.Store),
                            new MySqlParameter("@num", line.ContraAcc));
                    }
                    else
                    {
                        await ExecuteLegacyWriteAsync(c, tx, ct, 
                             $@"UPDATE tblledger SET Status = 0, {balanceColumn} = {balanceColumn} + @amt WHERE Number=@num AND Store=@store;",
                             new MySqlParameter("@amt", -(signedAmount - signedTax)),
                             new MySqlParameter("@store", line.Store),
                             new MySqlParameter("@num", line.ContraAcc));
                    }
                }
                else
                {
                    if (line.Tax != 0)
                    {
                        await ExecuteLegacyWriteAsync(c, tx, ct, @"
                                        INSERT INTO tblledgertrn (GDC, Acc, Per, Date, Reference, Amount, Tax, Description, UserID, LinkAcc, Store, Type, POSReference, TaxReport, TaxReportType)
                                                            VALUES (@gdc, @acc, @per, @date, @ref, @amt, @tax, @desc, @user, @link, @store, @type, @posref, @taxreport, @taxreporttye)",
                    new MySqlParameter("@gdc", "G"),
                    new MySqlParameter("@acc", taxControl),
                    new MySqlParameter("@per", period),
                    new MySqlParameter("@date", line.TranDate),
                    new MySqlParameter("@ref", line.Reference),
                    new MySqlParameter("@amt", -signedTax),
                    new MySqlParameter("@tax", "0.00"),
                    new MySqlParameter("@desc", line.Description),
                    new MySqlParameter("@user", line.UserID),
                    new MySqlParameter("@link", line.AccNum),
                    new MySqlParameter("@store", line.Store),
                    new MySqlParameter("@type", "J" + line.Type),
                    new MySqlParameter("@posref", line.Reference),
                    new MySqlParameter("@taxreport", 1),
                    new MySqlParameter("@taxreporttye", line.TaxType)
                );

                        if (taxControl.Substring(taxControl.Length - 3) != "000")
                        {
                            await ExecuteLegacyWriteAsync(c, tx, ct, 
                                $@"UPDATE tblledger SET {balanceColumn} = {balanceColumn} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -signedTax),
                                new MySqlParameter("@store", line.Store),
                                new MySqlParameter("@num", taxControl.Remove(4) + "000"));

                            await ExecuteLegacyWriteAsync(c, tx, ct, 
                                $@"UPDATE tblledger SET {balanceColumn} = {balanceColumn} + @amt WHERE Number=@num AND Store=@store;",
                                new MySqlParameter("@amt", -signedTax),
                                new MySqlParameter("@store", line.Store),
                                new MySqlParameter("@num", taxControl));
                        }
                        else
                        {
                            await ExecuteLegacyWriteAsync(c, tx, ct, 
                                 $@"UPDATE tblledger SET Status = 0, {balanceColumn} = {balanceColumn} + @amt WHERE Number=@num AND Store=@store;",
                                 new MySqlParameter("@amt", -signedTax),
                                 new MySqlParameter("@store", line.Store),
                                 new MySqlParameter("@num", taxControl));
                        }
                    }

                    await ExecuteLegacyWriteAsync(c, tx, ct, @"
                                        INSERT INTO tblledgertrn (GDC, Acc, Per, Date, Reference, Amount, Tax, Description, UserID, LinkAcc, Store, Type, POSReference, TaxReport, TaxReportType)
                                                            VALUES (@gdc, @acc, @per, @date, @ref, @amt, @tax, @desc, @user, @link, @store, @type, @posref, @taxreport, @taxreporttye)",
                           new MySqlParameter("@gdc", "G"),
                           new MySqlParameter("@acc", line.ContraAcc),
                           new MySqlParameter("@per", period),
                           new MySqlParameter("@date", line.TranDate),
                           new MySqlParameter("@ref", line.Reference),
                           new MySqlParameter("@amt", -(signedAmount - signedTax)),
                           new MySqlParameter("@tax", "0.00"),
                           new MySqlParameter("@desc", line.Description),
                           new MySqlParameter("@user", line.UserID),
                           new MySqlParameter("@link", line.AccNum),
                           new MySqlParameter("@store", line.Store),
                           new MySqlParameter("@type", "J" + line.Type),
                           new MySqlParameter("@posref", line.Reference),
                           new MySqlParameter("@taxreport", 1),
                           new MySqlParameter("@taxreporttye", line.TaxType)
                       );

                    if (line.Type == "32")
                    {
                        await ExecuteLegacyWriteAsync(c, tx, ct, @"
                                        INSERT INTO tblmatch (customer, doc_number, store, doc_type, total, sale_date)
                                                          VALUES (@customer, @doc_number, @store, @doc_type, @total, @sale_date)",
                           new MySqlParameter("@customer", line.AccNum),
                           new MySqlParameter("@doc_number", line.Reference),
                           new MySqlParameter("@store", line.Store),
                           new MySqlParameter("@doc_type", "J32"),
                           new MySqlParameter("@total", signedAmount),
                           new MySqlParameter("@sale_date", line.TranDate)
                       );
                    }

                    if (line.Type == "24")
                    {
                        await ExecuteLegacyWriteAsync(c, tx, ct, @"
                                        INSERT INTO tblmatch (supplier, doc_number, store, doc_type, total, sale_date)
                                                          VALUES (@supplier, @doc_number, @store, @doc_type, @total, @sale_date)",
                           new MySqlParameter("@supplier", line.AccNum),
                           new MySqlParameter("@doc_number", line.Reference),
                           new MySqlParameter("@store", line.Store),
                           new MySqlParameter("@doc_type", "J24"),
                           new MySqlParameter("@total", -signedAmount),
                           new MySqlParameter("@sale_date", line.TranDate)
                       );
                    }

                    if (line.ContraAcc.Substring(line.ContraAcc.Length - 3) != "000")
                    {
                        await ExecuteLegacyWriteAsync(c, tx, ct, 
                            $@"UPDATE tblledger SET {balanceColumn} = {balanceColumn} + @amt WHERE Number=@num AND Store=@store;",
                            new MySqlParameter("@amt", -(signedAmount - signedTax)),
                            new MySqlParameter("@store", line.Store),
                            new MySqlParameter("@num", line.ContraAcc.Remove(4) + "000"));

                        await ExecuteLegacyWriteAsync(c, tx, ct, 
                            $@"UPDATE tblledger SET {balanceColumn} = {balanceColumn} + @amt WHERE Number=@num AND Store=@store;",
                            new MySqlParameter("@amt", -(signedAmount - signedTax)),
                            new MySqlParameter("@store", line.Store),
                            new MySqlParameter("@num", line.ContraAcc));
                    }
                    else
                    {
                        await ExecuteLegacyWriteAsync(c, tx, ct, 
                             $@"UPDATE tblledger SET Status = 0, {balanceColumn} = {balanceColumn} + @amt WHERE Number=@num AND Store=@store;",
                             new MySqlParameter("@amt", -(signedAmount - signedTax)),
                             new MySqlParameter("@store", line.Store),
                             new MySqlParameter("@num", line.ContraAcc));
                    }
                }

            await ExecuteLegacyWriteAsync(c,tx,ct,"UPDATE tbljournalentry SET Status=1 WHERE ID=@id AND Status=0 AND UserID=@user AND Store=@store", P("@id",line.ID),P("@user",line.UserID),P("@store",line.Store));
        }

        private static async Task ExecuteLegacyWriteAsync(MySqlConnection c, MySqlTransaction tx, CancellationToken ct, string sql, params MySqlParameter[] parameters)
        {
            if (await ExecuteAsync(c,tx,sql,ct,parameters)!=1)
                throw new InvalidOperationException("Journal write did not affect exactly one record.");
        }

        private async Task<IActionResult> PostBatchCore(
            [FromBody] PostJournalBatchRequest request,
            CancellationToken ct)
        {
            string username = GetUsername();
            if (string.IsNullOrWhiteSpace(username))
                return Unauthorized(new { success = false, message = "Unable to determine logged-in username." });

            string store = (request?.Store ?? "").Trim();
            string entryType = (request?.EntryType ?? "").Trim();

            if (store.Length != 3)
                return BadRequest(new { success = false, message = "A valid store is required." });
            if (!AllowsStore(store)) return Forbid();

            if (string.IsNullOrWhiteSpace(entryType))
                return BadRequest(new { success = false, message = "A journal entry type is required." });

            try
            {
                await using var c = await OpenCompanyAsync(ct);
                await using var tx = await c.BeginTransactionAsync(ct);

                try
                {
                    var lines = new List<PostingJournalLine>();
                    await using (var cmd = new MySqlCommand(@"
                        SELECT ID, account AS AccNum, contra_account AS ContraAcc,
                               IFNULL(credit,0) AS Amount, DC, GDC AS Gcs,
                               date AS TranDate, reference AS Reference,
                               description AS Description, IFNULL(Tax,0) AS Tax,
                               IFNULL(TaxType,'') AS TaxType, Store, UserID, type AS Type
                        FROM tbljournalentry
                        WHERE Store=@store AND type=@type AND Status=0
                          AND (UpdateType=1 OR (UpdateType=0 AND UserID=@user))
                        ORDER BY ID FOR UPDATE;", c, tx))
                    {
                        cmd.Parameters.AddWithValue("@store", store);
                        cmd.Parameters.AddWithValue("@type", entryType);
                        cmd.Parameters.AddWithValue("@user", username);
                        await using var r = await cmd.ExecuteReaderAsync(ct);
                        while (await r.ReadAsync(ct))
                        {
                            lines.Add(new PostingJournalLine
                            {
                                ID = Convert.ToInt32(r["ID"]),
                                AccNum = SafeText(r, "AccNum"),
                                ContraAcc = SafeText(r, "ContraAcc"),
                                Amount = SafeDecimal(r, "Amount"),
                                DC = SafeText(r, "DC").Trim().ToUpperInvariant(),
                                Gcs = SafeText(r, "Gcs").Trim().ToUpperInvariant(),
                                TranDate = SafeDate(r, "TranDate"),
                                Reference = SafeText(r, "Reference"),
                                Description = SafeText(r, "Description"),
                                Tax = SafeDecimal(r, "Tax"),
                                TaxType = SafeText(r, "TaxType"),
                                Store = SafeText(r, "Store"),
                                UserID = SafeText(r, "UserID"),
                                Type = SafeText(r, "Type")
                            });
                        }
                    }

                    if (lines.Count == 0)
                    {
                        await tx.RollbackAsync(CancellationToken.None);
                        return BadRequest(new { success = false, message = "No unposted journal lines were found for this store and entry type." });
                    }

                    decimal debitTotal = lines.Where(x => x.DC == "D").Sum(x => x.Amount);
                    decimal creditTotal = lines.Where(x => x.DC == "C").Sum(x => x.Amount);
                    if (Math.Abs(debitTotal - creditTotal) > 0.005m)
                    {
                        await tx.RollbackAsync(CancellationToken.None);
                        return BadRequest(new
                        {
                            success = false,
                            message = "Journal batch is not balanced. Debit and credit totals must match.",
                            debit = debitTotal,
                            credit = creditTotal,
                            difference = debitTotal - creditTotal
                        });
                    }

                    foreach (var line in lines)
                    {
                        if (line.Amount <= 0m)
                            throw new InvalidOperationException($"Journal line {line.ID} has an invalid amount.");
                        if (line.DC != "D" && line.DC != "C")
                            throw new InvalidOperationException($"Journal line {line.ID} has an invalid D/C value.");
                        if (line.Gcs != "G" && line.Gcs != "C" && line.Gcs != "S")
                            throw new InvalidOperationException($"Journal line {line.ID} has an invalid GCS value.");
                        if (string.IsNullOrWhiteSpace(line.AccNum) || string.IsNullOrWhiteSpace(line.ContraAcc))
                            throw new InvalidOperationException($"Journal line {line.ID} is missing an account or contra account.");
                    }

                    var periodRanges = new List<(DateTime Start, DateTime End, string Period, bool Last)>();
                    await using (var cmd = new MySqlCommand("SELECT * FROM tblledgerparameters LIMIT 1;", c, tx))
                    await using (var r = await cmd.ExecuteReaderAsync(ct))
                    {
                        if (!await r.ReadAsync(ct))
                            throw new InvalidOperationException("Ledger parameters not configured.");

                        for (int i = 1; i <= 13; i++)
                        {
                            string n = i.ToString("D2", CultureInfo.InvariantCulture);
                            foreach (bool last in new[] { false, true })
                            {
                                string suffix = last ? "Last" : "This";
                                string startName = "PeriodStart" + n + suffix;
                                string endName = "PeriodEnd" + n + suffix;
                                if (!r.IsDBNull(r.GetOrdinal(startName)) && !r.IsDBNull(r.GetOrdinal(endName)))
                                    periodRanges.Add((Convert.ToDateTime(r[startName]).Date, Convert.ToDateTime(r[endName]).Date, n, last));
                            }
                        }
                    }

                    foreach (var line in lines)
                    {
                        var match = periodRanges.FirstOrDefault(x =>
                            line.TranDate.Date >= x.Start && line.TranDate.Date <= x.End);
                        if (match == default)
                            throw new InvalidOperationException($"Journal date {line.TranDate:yyyy-MM-dd} is outside configured financial periods.");

                        string period = match.Period;
                        string ledgerBalanceColumn = (match.Last ? "BalanceLast" : "BalanceThis") + period;
                        string subBalanceColumn = (match.Last ? "LastBalance" : "Balance") + period;
                        string customerBalanceColumn = (match.Last ? "LastBal" : "Balance") + period;

                        decimal taxRate = 0m;
                        if (!string.IsNullOrWhiteSpace(line.TaxType))
                        {
                            await using var taxCmd = new MySqlCommand(
                                "SELECT tax_value FROM tbltaxtypes WHERE tax_code=@tax LIMIT 1;", c, tx);
                            taxCmd.Parameters.AddWithValue("@tax", line.TaxType);
                            object value = await taxCmd.ExecuteScalarAsync(ct);
                            if (value != null && value != DBNull.Value)
                                taxRate = Convert.ToDecimal(value, CultureInfo.InvariantCulture);
                        }

                        decimal taxAmount = taxRate > 0m
                            ? line.Amount - (line.Amount / ((100m + taxRate) / 100m))
                            : 0m;
                        decimal signedAmount = line.DC == "D" ? line.Amount : -line.Amount;
                        decimal signedTax = line.DC == "D" ? taxAmount : -taxAmount;

                        string taxControl, supplierControl, customerControl;
                        await using (var groupCmd = new MySqlCommand(@"
                            SELECT IFNULL(tax_control,''), IFNULL(supplier_control,''), IFNULL(customer_control,'')
                            FROM tblgroups WHERE code=@store LIMIT 1;", c, tx))
                        {
                            groupCmd.Parameters.AddWithValue("@store", line.Store);
                            await using var gr = await groupCmd.ExecuteReaderAsync(ct);
                            if (!await gr.ReadAsync(ct))
                                throw new InvalidOperationException($"Group control accounts are not configured for store {line.Store}.");
                            taxControl = Convert.ToString(gr.GetValue(0)) ?? "";
                            supplierControl = Convert.ToString(gr.GetValue(1)) ?? "";
                            customerControl = Convert.ToString(gr.GetValue(2)) ?? "";
                        }

                        await InsertLedgerTransactionAsync(c, tx, line.Gcs, line.AccNum, period,
                            line, signedAmount, signedTax, line.ContraAcc, ct);

                        if (line.Gcs == "G")
                        {
                            await UpdateControlLedgerAsync(c, tx, ledgerBalanceColumn, line.AccNum, line.Store, signedAmount, ct);
                        }
                        else if (line.Gcs == "S")
                        {
                            await ExecuteAsync(c, tx,
                                $"UPDATE tblsuppliers SET Status=0, `{subBalanceColumn}`=`{subBalanceColumn}`+@amount WHERE Code=@account AND Store=@store;",
                                ct, P("@amount", signedAmount), P("@account", line.AccNum), P("@store", line.Store));
                            await UpdateControlLedgerAsync(c, tx, ledgerBalanceColumn, supplierControl, line.Store, signedAmount, ct);
                        }
                        else if (line.Gcs == "C")
                        {
                            await ExecuteAsync(c, tx,
                                $"UPDATE tblcustomers SET Status=0, `{customerBalanceColumn}`=`{customerBalanceColumn}`+@amount WHERE Code=@account AND Store=@store;",
                                ct, P("@amount", signedAmount), P("@account", line.AccNum), P("@store", line.Store));
                            await UpdateControlLedgerAsync(c, tx, ledgerBalanceColumn, customerControl, line.Store, signedAmount, ct);
                        }

                        bool specialTaxType = new[] { "16", "17", "18", "25", "26", "27", "33", "34", "35" }.Contains(line.Type);
                        if (specialTaxType)
                        {
                            if (signedTax != 0m)
                            {
                                await InsertLedgerTransactionAsync(c, tx, "G", taxControl, period,
                                    line, -signedTax, 0m, line.AccNum, ct);
                                await UpdateControlLedgerAsync(c, tx, ledgerBalanceColumn, taxControl, line.Store, -signedTax, ct);
                            }

                            await InsertLedgerTransactionAsync(c, tx, "G", line.ContraAcc, period,
                                line, -(signedAmount - signedTax), signedTax, line.AccNum, ct);
                            await UpdateControlLedgerAsync(c, tx, ledgerBalanceColumn, line.ContraAcc, line.Store,
                                -(signedAmount - signedTax), ct);
                        }
                        else
                        {
                            if (line.Tax != 0m)
                            {
                                await InsertLedgerTransactionAsync(c, tx, "G", taxControl, period,
                                    line, -signedTax, 0m, line.AccNum, ct);
                                await UpdateControlLedgerAsync(c, tx, ledgerBalanceColumn, taxControl, line.Store, -signedTax, ct);
                            }

                            await InsertLedgerTransactionAsync(c, tx, "G", line.ContraAcc, period,
                                line, -(signedAmount - signedTax), 0m, line.AccNum, ct);

                            if (line.Type == "32")
                                await ExecuteAsync(c, tx,
                                    @"INSERT INTO tblmatch (customer,doc_number,store,doc_type,total,sale_date)
                                      VALUES (@account,@reference,@store,'J32',@total,@date);",
                                    ct, P("@account", line.AccNum), P("@reference", line.Reference),
                                    P("@store", line.Store), P("@total", signedAmount), P("@date", line.TranDate));

                            if (line.Type == "24")
                                await ExecuteAsync(c, tx,
                                    @"INSERT INTO tblmatch (supplier,doc_number,store,doc_type,total,sale_date)
                                      VALUES (@account,@reference,@store,'J24',@total,@date);",
                                    ct, P("@account", line.AccNum), P("@reference", line.Reference),
                                    P("@store", line.Store), P("@total", -signedAmount), P("@date", line.TranDate));

                            await UpdateControlLedgerAsync(c, tx, ledgerBalanceColumn, line.ContraAcc, line.Store,
                                -(signedAmount - signedTax), ct);
                        }

                        await ExecuteAsync(c, tx, @"
                            UPDATE tbljournalentry
                            SET Status=1
                            WHERE ID=@id AND Store=@store AND type=@type AND Status=0
                              AND (UpdateType=1 OR (UpdateType=0 AND UserID=@user));",
                            ct, P("@id", line.ID), P("@store", store), P("@type", entryType), P("@user", username));
                    }

                    // Pending-approval rows are intentionally not posted.
                    int pendingCount;
                    await using (var pendingCmd = new MySqlCommand(@"
                        SELECT COUNT(*) FROM tbljournalentry
                        WHERE Store=@store AND type=@type AND Status=99
                          AND (UpdateType=1 OR (UpdateType=0 AND UserID=@user));", c, tx))
                    {
                        pendingCmd.Parameters.AddWithValue("@store", store);
                        pendingCmd.Parameters.AddWithValue("@type", entryType);
                        pendingCmd.Parameters.AddWithValue("@user", username);
                        pendingCount = Convert.ToInt32(await pendingCmd.ExecuteScalarAsync(ct));
                    }

                    await LegendSystems.API.Services.AuditTrailService.RecordOperationAsync(c, tx, HttpContext,
                        store, lines[0].ID.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        "Finance", "Posted", "Journal batch", "Journal batch posted", ct);
                    await tx.CommitAsync(ct);
                    return Ok(new
                    {
                        success = true,
                        posted = lines.Count,
                        pendingSkipped = pendingCount,
                        debit = debitTotal,
                        credit = creditTotal,
                        message = "Journal batch posted successfully. Ledger and control balances updated."
                    });
                }
                catch
                {
                    await tx.RollbackAsync(CancellationToken.None);
                    throw;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return StatusCode(499);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to post journal batch for store {Store}, type {Type}.", store, entryType);
                return StatusCode(500, new
                {
                    success = false,
                    message = "Journal posting failed. No changes were committed."
                });
            }
        }

        private static async Task<int> ExecuteAsync(
            MySqlConnection connection, MySqlTransaction transaction,
            string sql, CancellationToken ct, params MySqlParameter[] parameters)
        {
            await using var command = new MySqlCommand(sql, connection, transaction);
            if (parameters != null && parameters.Length > 0)
                command.Parameters.AddRange(parameters);
            return await command.ExecuteNonQueryAsync(ct);
        }

        private static MySqlParameter P(string name, object value) =>
            new MySqlParameter(name, value ?? DBNull.Value);

        private static string SafeText(MySqlDataReader reader, string column)
        {
            int ordinal = reader.GetOrdinal(column);
            return reader.IsDBNull(ordinal) ? "" : Convert.ToString(reader.GetValue(ordinal), CultureInfo.InvariantCulture) ?? "";
        }

        private static decimal SafeDecimal(MySqlDataReader reader, string column)
        {
            int ordinal = reader.GetOrdinal(column);
            return reader.IsDBNull(ordinal) ? 0m : Convert.ToDecimal(reader.GetValue(ordinal), CultureInfo.InvariantCulture);
        }

        private static DateTime SafeDate(MySqlDataReader reader, string column)
        {
            int ordinal = reader.GetOrdinal(column);
            return reader.IsDBNull(ordinal) ? DateTime.MinValue : Convert.ToDateTime(reader.GetValue(ordinal), CultureInfo.InvariantCulture);
        }

        [HttpDelete("line/{id:int}")]
        [CompanyOperation("DELETE", "ERPJournalEntry", "store", StoreQuery = "store")]
        public async Task<IActionResult> DeleteLine(
            int id,
            [FromQuery] string store,
            CancellationToken cancellationToken)
        {
            try
            {
                string username = GetUsername();

                if (string.IsNullOrWhiteSpace(username))
                    return Unauthorized(new
                    {
                        success = false,
                        message = "Unable to determine logged-in username."
                    });

                store = (store ?? "").Trim();

                if (store.Length != 3)
                    return BadRequest(new
                    {
                        success = false,
                        message = "A valid store is required."
                    });

                if (!AllowsStore(store)) return Forbid();

                await using var connection = await OpenCompanyAsync(cancellationToken);

                const string sql = @"
            DELETE FROM tbljournalentry
            WHERE ID = @id
              AND UserID = @userId
              AND Store = @store
              AND Status = 0
                      AND UpdateType = 0;";

                await using var command = new MySqlCommand(sql, connection);

                command.Parameters.AddWithValue("@id", id);
                command.Parameters.AddWithValue("@userId", username);
                command.Parameters.AddWithValue("@store", store);

                int affected = await command.ExecuteNonQueryAsync(cancellationToken);

                if (affected == 0)
                    return NotFound(new
                    {
                        success = false,
                        message = "Journal line was not found or cannot be deleted."
                    });

                return Ok(new
                {
                    success = true,
                    message = "Journal line deleted successfully."
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to delete journal entry {Id}.", id);

                return StatusCode(500, new
                {
                    success = false,
                    message = "Failed to delete journal line."
                });
            }
        }



    }


    public class PostJournalBatchRequest
    {
        public string Store { get; set; } = "";
        public string EntryType { get; set; } = "";
    }

    public class SaveJournalEntryLineRequest
    {
        public int Id { get; set; }
        public string Store { get; set; } = "";
        public string EntryType { get; set; } = "";
        public bool IsLastYear { get; set; }
        public JournalEntryLineDto Row { get; set; } = new();
    }

    public class JournalEntryLineDto
    {
        public string Date { get; set; } = "";
        public string Account { get; set; } = "";
        public string Reference { get; set; } = "";
        public string Description { get; set; } = "";
        public string ContraAccount { get; set; } = "";
        public string GCS { get; set; } = "";
        public string DC { get; set; } = "";
        public string TaxType { get; set; } = "";
        public decimal Amount { get; set; }
        public decimal Tax { get; set; }
    }
}
