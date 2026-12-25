using LegendSystems.API.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using MySqlConnector;

namespace LegendSystems.API.Controllers
{
    public sealed class JobCardLineDto
    {
        public string? Technician { get; set; }
        public string? Description { get; set; }
        public decimal Hours { get; set; }
        public decimal Rate { get; set; }
        public string? Code { get; set; }
        public decimal Qty { get; set; }
        public decimal Price { get; set; }
        public decimal Tax { get; set; }
    }

    public sealed class JobCardSaveRequestDto
    {
        public string JobDate { get; set; } = "";
        public string Status { get; set; } = "Open";
        public string Priority { get; set; } = "Normal";
        public string AssignedTo { get; set; } = "";
        public string Customer { get; set; } = "";
        public string Contact { get; set; } = "";
        public string Phone { get; set; } = "";
        public string Email { get; set; } = "";
        public string ItemCategory { get; set; } = "";
        public string ItemDescription { get; set; } = "";
        public string ItemBrand { get; set; } = "";
        public string ItemModel { get; set; } = "";
        public string SerialNo { get; set; } = "";
        public string Accessories { get; set; } = "";
        public string ItemCondition { get; set; } = "";
        public string PromisedDate { get; set; } = "";
        public string Store { get; set; } = "";
        public string Complaint { get; set; } = "";
        public string Instructions { get; set; } = "";
        public string ServiceType { get; set; } = "";
        public decimal QuoteAmount { get; set; }
        public string ReceivedBy { get; set; } = "";
        public string Inspection { get; set; } = "";
        public string Approval { get; set; } = "";
        public string Warranty { get; set; } = "";
        public string WarrantyRef { get; set; } = "";
        public List<JobCardLineDto> Labour { get; set; } = new();
        public List<JobCardLineDto> Parts { get; set; } = new();
    }

    public sealed class JobCardSettingsRequestDto
    {
        public string StoreCode { get; set; } = "";
        public string LabourLedgerAccount { get; set; } = "";
    }

    [ApiController]
    [Route("api/job-cards")]
    [Authorize]
    public sealed class JobCardsController : ControllerBase, IAsyncActionFilter
    {
        private readonly ILogger<JobCardsController> _logger;

        public JobCardsController(ILogger<JobCardsController> logger)
        {
            _logger = logger;
        }

        private CompanyScope? Scope => HttpContext.Items[OperationalCompanySessions.ScopeItem] as CompanyScope;
        private string UserId => Scope?.ErpUser.ToString() ?? "";
        private string Username => Scope?.Username ?? "";
        private bool AllowsStore(string? store) => Scope != null && !string.IsNullOrWhiteSpace(store) && Scope.Stores.Contains(store.Trim(), StringComparer.Ordinal);
        private Task<MySqlConnection> OpenCompanyAsync(CancellationToken ct) => CompanyOperationalConnection.OpenAsync(HttpContext, () => throw new InvalidOperationException("A central company session is required."), ct);

        [NonAction]
        public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
        {
            if (Scope is not { ErpAdministrator: true })
            {
                _logger.LogWarning("Job Card access denied: administrator required. Trace={Trace}", HttpContext.TraceIdentifier);
                context.Result = new ForbidResult();
                return;
            }
            await next();
        }

        // Job Card labour is invoiced as a General Ledger line (type G), never as inventory.
        // The configured account is maintained per store.
        [HttpGet("settings/ledger-accounts")]
        [CompanyOperation("GET", "job-card-management", "store", StoreQuery = "store")]
        public async Task<IActionResult> GetLabourLedgerAccounts([FromQuery] string store, CancellationToken ct)
        {
            store = (store ?? "").Trim();
            if (store.Length != 3)
                return BadRequest(new { success = false, message = "Select a valid store before loading ledger accounts." });

            try
            {
                if (!AllowsStore(store)) return Forbid();
                await using var con = await OpenCompanyAsync(ct);
                const string sql = @"
                    SELECT Number AS AccountCode, Description
                    FROM tblledger
                    WHERE Store = @store
                      AND COALESCE(TRIM(Number), '') <> ''
                      AND COALESCE(Category, '') <> 'B60'
                    ORDER BY Number;";
                var accounts = new List<object>();
                await using var cmd = new MySqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@store", store);
                await using var rd = await cmd.ExecuteReaderAsync(ct);
                while (await rd.ReadAsync(ct))
                    accounts.Add(new
                    {
                        code = Convert.ToString(rd["AccountCode"]) ?? "",
                        description = Convert.ToString(rd["Description"]) ?? ""
                    });

                return Ok(new { success = true, data = accounts });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unable to load Job Card labour ledger accounts for store {Store}.", store);
                return StatusCode(500, new { success = false, message = "Unable to load ledger accounts. Check the API log." });
            }
        }

        [HttpGet("settings")]
        [CompanyOperation("GET", "job-card-management", "store", StoreQuery = "store")]
        public async Task<IActionResult> GetJobCardSettings([FromQuery] string store, CancellationToken ct)
        {
            store = (store ?? "").Trim();
            if (store.Length != 3)
                return BadRequest(new { success = false, message = "Select a valid store." });

            try
            {
                if (!AllowsStore(store)) return Forbid();
                await using var con = await OpenCompanyAsync(ct);
                const string sql = @"
                    SELECT LabourLedgerAccount
                    FROM tblbo_jobcardsettings
                    WHERE Store = @store
                    LIMIT 1;";
                await using var cmd = new MySqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@store", store);
                var value = await cmd.ExecuteScalarAsync(ct);
                return Ok(new
                {
                    success = true,
                    storeCode = store,
                    labourLedgerAccount = value == null || value == DBNull.Value ? "" : Convert.ToString(value)
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unable to load Job Card settings for store {Store}.", store);
                return StatusCode(500, new { success = false, message = "Unable to load Job Card settings. Ensure the Job Card settings migration has been applied." });
            }
        }

        [HttpPut("settings")]
        [CompanyOperation("PUT", "job-card-management", MaxBodyBytes = 262144)]
        public async Task<IActionResult> SaveJobCardSettings([FromBody] JobCardSettingsRequestDto request, CancellationToken ct)
        {
            if (request == null)
                return BadRequest(new { success = false, message = "Settings are required." });

            var store = (request.StoreCode ?? "").Trim();
            var ledgerAccount = (request.LabourLedgerAccount ?? "").Trim();
            if (store.Length != 3 || string.IsNullOrWhiteSpace(ledgerAccount))
                return BadRequest(new { success = false, message = "Select a store and a Labour Ledger Account." });

            if (!AllowsStore(store)) return Forbid();
            await using var con = await OpenCompanyAsync(ct);
            await using var tx = await con.BeginTransactionAsync(ct);
            try
            {
                const string verifySql = @"
                    SELECT COUNT(*)
                    FROM tblledger
                    WHERE Store = @store
                      AND Number = @account
                      AND COALESCE(Category, '') <> 'B60';";
                await using (var verify = new MySqlCommand(verifySql, con, (MySqlTransaction)tx))
                {
                    verify.Parameters.AddWithValue("@store", store);
                    verify.Parameters.AddWithValue("@account", ledgerAccount);
                    if (Convert.ToInt32(await verify.ExecuteScalarAsync(ct)) == 0)
                        return BadRequest(new { success = false, message = "The selected ledger account does not exist for this store or is not a valid General Ledger account." });
                }

                const string saveSql = @"
                    INSERT INTO tblbo_jobcardsettings
                        (Store, LabourLedgerAccount, UpdatedBy, UpdatedAt)
                    VALUES
                        (@store, @account, @by, NOW())
                    ON DUPLICATE KEY UPDATE
                        LabourLedgerAccount = VALUES(LabourLedgerAccount),
                        UpdatedBy = VALUES(UpdatedBy),
                        UpdatedAt = NOW();";
                await using (var save = new MySqlCommand(saveSql, con, (MySqlTransaction)tx))
                {
                    save.Parameters.AddWithValue("@store", store);
                    save.Parameters.AddWithValue("@account", ledgerAccount);
                    save.Parameters.AddWithValue("@by", Username);
                    await save.ExecuteNonQueryAsync(ct);
                }

                await tx.CommitAsync(ct);
                return Ok(new { success = true, message = "Job Card labour ledger account saved.", storeCode = store, labourLedgerAccount = ledgerAccount });
            }
            catch (Exception ex)
            {
                await tx.RollbackAsync(CancellationToken.None);
                _logger.LogError(ex, "Unable to save Job Card settings for store {Store}.", store);
                return StatusCode(500, new { success = false, message = "Unable to save Job Card settings. Check the API log." });
            }
        }

        private async Task<string> GetUserCodeAsync(MySqlConnection con, CancellationToken ct)
        {
            if (!int.TryParse(UserId, out int id)) return "";
            await using var cmd = new MySqlCommand("SELECT code FROM tblusers WHERE idx=@id AND COALESCE(blocked,0)=0 LIMIT 1", con);
            cmd.Parameters.AddWithValue("@id", id);
            return Convert.ToString(await cmd.ExecuteScalarAsync(ct)) ?? "";
        }

        [HttpGet("lookups")]
        [CompanyOperation("GET", "job-card-management")]
        public async Task<IActionResult> GetLookups(CancellationToken ct)
        {
            try
            {
                await using var con = await OpenCompanyAsync(ct);
                var stores = new List<object>();
                await using (var cmd = new MySqlCommand(@"SELECT code AS Code, IFNULL(NULLIF(TRIM(alias),''),TRIM(description)) AS Description FROM tblmultistore WHERE COALESCE(TRIM(description),'')<>'' ORDER BY code", con))
                await using (var rd = await cmd.ExecuteReaderAsync(ct))
                    while (await rd.ReadAsync(ct))
                        if (AllowsStore(Convert.ToString(rd["Code"]))) stores.Add(new { code = Convert.ToString(rd["Code"]), description = Convert.ToString(rd["Description"]) });

                var technicians = new List<object>();
                await using (var cmd = new MySqlCommand(@"SELECT idx AS UserId, code AS UserCode, username AS Username FROM tblusers WHERE COALESCE(blocked,0)=0 AND COALESCE(TRIM(code),'')<>'' ORDER BY username", con))
                await using (var rd = await cmd.ExecuteReaderAsync(ct))
                    while (await rd.ReadAsync(ct))
                        technicians.Add(new { userId = Convert.ToInt64(rd["UserId"]), code = Convert.ToString(rd["UserCode"]), name = Convert.ToString(rd["Username"]) });

                return Ok(new { success = true, stores, technicians });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unable to load job card lookups.");
                return StatusCode(500, new { success = false, message = "Unable to load job card lookups. Check the API log." });
            }
        }

        // Submitting a job card creates the source record and Approval Centre request atomically.
        [HttpPost]
        [CompanyOperation("POST", "job-card-management", MaxBodyBytes = 262144)]
        public async Task<IActionResult> Create([FromBody] JobCardSaveRequestDto request, CancellationToken ct)
        {
            if (request == null || string.IsNullOrWhiteSpace(request.Customer) ||
                string.IsNullOrWhiteSpace(request.ItemDescription) || string.IsNullOrWhiteSpace(request.Complaint) ||
                string.IsNullOrWhiteSpace(request.Store))
                return BadRequest(new { success = false, message = "Customer, item description, reported problem and store are required." });

            if (!DateTime.TryParse(request.JobDate, out var jobDate)) jobDate = DateTime.Today;
            DateTime? promised = DateTime.TryParse(request.PromisedDate, out var promisedDate) ? promisedDate.Date : null;
            var priority = new[] { "Low", "Normal", "High", "Urgent" }.Contains(request.Priority) ? request.Priority : "Normal";
            var store = request.Store.Trim();
            var userCode = "";

            if (!AllowsStore(store)) return Forbid();
            await using var con = await OpenCompanyAsync(ct);
            userCode = await GetUserCodeAsync(con, ct);
            if (string.IsNullOrWhiteSpace(userCode))
                return Unauthorized(new { success = false, message = "Could not resolve the logged-in user code." });

            await using var tx = await con.BeginTransactionAsync(ct);
            try
            {
                decimal estimate = request.QuoteAmount;
                if (estimate <= 0)
                {
                    estimate = request.Labour.Sum(x => Math.Max(0, x.Hours) * Math.Max(0, x.Rate))
                        + request.Parts.Sum(x => Math.Max(0, x.Qty) * Math.Max(0, x.Price) * (1 + Math.Max(0, x.Tax) / 100m));
                }
                if (estimate < 0) throw new InvalidOperationException("The estimated job amount cannot be negative.");

                // A job card must have an active JOB_CARD route before it can be submitted.
                const string routeSql = @"SELECT RuleName FROM tblapprovalrule
WHERE RequestType='JOB_CARD' AND IsActive=1
AND (Store IS NULL OR Store='' OR Store=@store)
AND (DepartmentCode IS NULL OR DepartmentCode='')
AND (MinimumAmount IS NULL OR MinimumAmount<=@amount)
AND (MaximumAmount IS NULL OR MaximumAmount>=@amount)
AND (EffectiveFrom IS NULL OR EffectiveFrom<=CURDATE())
AND (EffectiveTo IS NULL OR EffectiveTo>=CURDATE())
ORDER BY (Store=@store) DESC, ID DESC LIMIT 1;";
                string routeName;
                await using (var route = new MySqlCommand(routeSql, con, (MySqlTransaction)tx))
                {
                    route.Parameters.AddWithValue("@store", store);
                    route.Parameters.AddWithValue("@amount", estimate);
                    routeName = Convert.ToString(await route.ExecuteScalarAsync(ct)) ?? "";
                }
                if (string.IsNullOrWhiteSpace(routeName))
                    return BadRequest(new { success = false, message = "No active JOB_CARD approval route matches this store and estimated amount. Create and activate a Job Card route in Approval Centre > Approval Setup." });

                var steps = new List<(int no, string name, string type, string user, string role, int required)>();
                const string stepsSql = @"SELECT StepNo,StepName,ApproverType,ApproverUserId,ApproverRole,RequiredApprovals
FROM tblapprovalrule WHERE RequestType='JOB_CARD' AND RuleName=@route AND IsActive=1
AND (Store IS NULL OR Store='' OR Store=@store)
AND (DepartmentCode IS NULL OR DepartmentCode='')
AND (MinimumAmount IS NULL OR MinimumAmount<=@amount)
AND (MaximumAmount IS NULL OR MaximumAmount>=@amount)
AND (EffectiveFrom IS NULL OR EffectiveFrom<=CURDATE()) AND (EffectiveTo IS NULL OR EffectiveTo>=CURDATE())
ORDER BY StepNo,ID;";
                await using (var cmd = new MySqlCommand(stepsSql, con, (MySqlTransaction)tx))
                {
                    cmd.Parameters.AddWithValue("@route", routeName);
                    cmd.Parameters.AddWithValue("@store", store);
                    cmd.Parameters.AddWithValue("@amount", estimate);
                    await using var rd = await cmd.ExecuteReaderAsync(ct);
                    while (await rd.ReadAsync(ct))
                        steps.Add((steps.Count + 1, Convert.ToString(rd["StepName"]) ?? "Approval step",
                            Convert.ToString(rd["ApproverType"]) ?? "User", Convert.ToString(rd["ApproverUserId"]) ?? "",
                            Convert.ToString(rd["ApproverRole"]) ?? "", Convert.ToInt32(rd["RequiredApprovals"])));
                }
                if (steps.Count == 0 || steps.Any(x => x.type != "User" || string.IsNullOrWhiteSpace(x.user)))
                    return BadRequest(new { success = false, message = "Every Job Card approval step must be assigned to a specific active user in Approval Setup." });

                long? assignedUserId = long.TryParse(request.AssignedTo, out var techId) ? techId : null;
                string? technicianName = null, technicianCode = null;
                if (assignedUserId.HasValue)
                {
                    await using var tech = new MySqlCommand("SELECT username,code FROM tblusers WHERE idx=@id AND COALESCE(blocked,0)=0 LIMIT 1", con, (MySqlTransaction)tx);
                    tech.Parameters.AddWithValue("@id", assignedUserId.Value);
                    await using var tr = await tech.ExecuteReaderAsync(ct);
                    if (await tr.ReadAsync(ct)) { technicianName = Convert.ToString(tr["username"]); technicianCode = Convert.ToString(tr["code"]); }
                    else throw new InvalidOperationException("The selected technician is not an active user.");
                }

                const string insertSql = @"INSERT INTO tblbo_jobcards
(JobCardNumber,Store,JobDate,JobStatus,Priority,AssignedTechnicianUserId,AssignedTechnicianCode,AssignedTechnicianName,
CustomerCode,CustomerName,ContactPerson,ContactNumber,EmailAddress,ItemCategory,ItemDescription,ItemBrand,ItemModel,
SerialNumber,AccessoriesReceived,ItemCondition,ExpectedCompletionDate,Complaint,WorkInstructions,ServiceType,QuoteAmount,
ReceivedBy,InitialAssessment,CustomerQuoteApproval,WarrantyType,WarrantyReference,SubmittedBy)
VALUES(@temp,@store,@date,'Pending Approval',@priority,@techId,@techCode,@techName,
@customerCode,@customer,@contact,@phone,@email,@category,@item,@brand,@model,@serial,@accessories,@condition,@promised,
@complaint,@instructions,@service,@quote,@received,@inspection,@approval,@warranty,@warrantyRef,@submitted);
SELECT LAST_INSERT_ID();";
                long jobId;
                await using (var cmd = new MySqlCommand(insertSql, con, (MySqlTransaction)tx))
                {
                    cmd.Parameters.AddWithValue("@temp", "TMP-" + Guid.NewGuid().ToString("N"));
                    cmd.Parameters.AddWithValue("@store", store);
                    cmd.Parameters.AddWithValue("@date", jobDate.Date);
                    cmd.Parameters.AddWithValue("@priority", priority);
                    cmd.Parameters.AddWithValue("@techId", assignedUserId.HasValue ? assignedUserId.Value : DBNull.Value);
                    cmd.Parameters.AddWithValue("@techCode", (object?)technicianCode ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@techName", (object?)technicianName ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@customerCode", request.Customer.Trim());
                    cmd.Parameters.AddWithValue("@customer", request.Customer.Trim());
                    cmd.Parameters.AddWithValue("@contact", NullIfBlank(request.Contact));
                    cmd.Parameters.AddWithValue("@phone", NullIfBlank(request.Phone));
                    cmd.Parameters.AddWithValue("@email", NullIfBlank(request.Email));
                    cmd.Parameters.AddWithValue("@category", NullIfBlank(request.ItemCategory));
                    cmd.Parameters.AddWithValue("@item", request.ItemDescription.Trim());
                    cmd.Parameters.AddWithValue("@brand", NullIfBlank(request.ItemBrand));
                    cmd.Parameters.AddWithValue("@model", NullIfBlank(request.ItemModel));
                    cmd.Parameters.AddWithValue("@serial", NullIfBlank(request.SerialNo));
                    cmd.Parameters.AddWithValue("@accessories", NullIfBlank(request.Accessories));
                    cmd.Parameters.AddWithValue("@condition", NullIfBlank(request.ItemCondition));
                    cmd.Parameters.AddWithValue("@promised", promised.HasValue ? promised.Value : DBNull.Value);
                    cmd.Parameters.AddWithValue("@complaint", request.Complaint.Trim());
                    cmd.Parameters.AddWithValue("@instructions", NullIfBlank(request.Instructions));
                    cmd.Parameters.AddWithValue("@service", string.IsNullOrWhiteSpace(request.ServiceType) ? "Repair" : request.ServiceType.Trim());
                    cmd.Parameters.AddWithValue("@quote", estimate);
                    cmd.Parameters.AddWithValue("@received", NullIfBlank(request.ReceivedBy));
                    cmd.Parameters.AddWithValue("@inspection", NullIfBlank(request.Inspection));
                    cmd.Parameters.AddWithValue("@approval", NullIfBlank(request.Approval));
                    cmd.Parameters.AddWithValue("@warranty", NullIfBlank(request.Warranty));
                    cmd.Parameters.AddWithValue("@warrantyRef", NullIfBlank(request.WarrantyRef));
                    cmd.Parameters.AddWithValue("@submitted", Username);
                    jobId = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct));
                }
                string jobNo = $"JC-{DateTime.Today:yyyy}-{jobId:D6}";
                await using (var update = new MySqlCommand("UPDATE tblbo_jobcards SET JobCardNumber=@no WHERE ID=@id", con, (MySqlTransaction)tx))
                { update.Parameters.AddWithValue("@no", jobNo); update.Parameters.AddWithValue("@id", jobId); await update.ExecuteNonQueryAsync(ct); }

                foreach (var line in request.Labour)
                {
                    if (string.IsNullOrWhiteSpace(line.Description) || line.Hours <= 0 || line.Rate < 0) continue;
                    await using var cmd = new MySqlCommand(@"INSERT INTO tblbo_jobcardlabour
(JobCardId,EntryStage,TechnicianName,LabourDescription,HoursWorked,HourlyRate,LabourTotal,CreatedBy)
VALUES(@job,'Estimate',@tech,@description,@hours,@rate,@total,@by)", con, (MySqlTransaction)tx);
                    cmd.Parameters.AddWithValue("@job", jobId); cmd.Parameters.AddWithValue("@tech", NullIfBlank(line.Technician) ?? technicianName ?? "Unassigned");
                    cmd.Parameters.AddWithValue("@description", line.Description.Trim()); cmd.Parameters.AddWithValue("@hours", line.Hours);
                    cmd.Parameters.AddWithValue("@rate", line.Rate); cmd.Parameters.AddWithValue("@total", line.Hours * line.Rate);
                    cmd.Parameters.AddWithValue("@by", Username); await cmd.ExecuteNonQueryAsync(ct);
                }
                foreach (var line in request.Parts)
                {
                    if (string.IsNullOrWhiteSpace(line.Description) || line.Qty <= 0 || line.Price < 0) continue;
                    decimal net = line.Qty * line.Price, vat = net * line.Tax / 100m;
                    await using var cmd = new MySqlCommand(@"INSERT INTO tblbo_jobcardparts
(JobCardId,EntryStage,ItemCode,ItemDescription,Quantity,UnitPrice,VatRate,NetAmount,VatAmount,LineTotal,CreatedBy)
VALUES(@job,'Estimate',@code,@description,@qty,@price,@tax,@net,@vat,@total,@by)", con, (MySqlTransaction)tx);
                    cmd.Parameters.AddWithValue("@job", jobId); cmd.Parameters.AddWithValue("@code", NullIfBlank(line.Code));
                    cmd.Parameters.AddWithValue("@description", line.Description.Trim()); cmd.Parameters.AddWithValue("@qty", line.Qty);
                    cmd.Parameters.AddWithValue("@price", line.Price); cmd.Parameters.AddWithValue("@tax", line.Tax);
                    cmd.Parameters.AddWithValue("@net", net); cmd.Parameters.AddWithValue("@vat", vat);
                    cmd.Parameters.AddWithValue("@total", net + vat); cmd.Parameters.AddWithValue("@by", Username);
                    await cmd.ExecuteNonQueryAsync(ct);
                }

                const string approvalSql = @"INSERT INTO tblapprovalrequest
(RequestNumber,RequestType,SourceModule,SourceTable,SourceRecordId,SourceDocumentNumber,Store,RequestedBy,RequestedDate,
RequestTitle,RequestDescription,BusinessReason,Amount,CurrencyCode,Priority,Status,CurrentStepNo,CurrentApproverUserId,
CurrentApproverRole,SubmittedAt,CreatedBy)
VALUES(@number,'JOB_CARD','SERVICE','tblbo_jobcards',@source,@number,@store,@requester,NOW(),
@title,@description,@reason,@amount,'ZAR',@priority,'Pending',1,@approver,@role,NOW(),@createdBy);
SELECT LAST_INSERT_ID();";
                long approvalId;
                await using (var cmd = new MySqlCommand(approvalSql, con, (MySqlTransaction)tx))
                {
                    cmd.Parameters.AddWithValue("@number", "APR-" + jobNo);
                    cmd.Parameters.AddWithValue("@source", jobId); cmd.Parameters.AddWithValue("@store", store);
                    cmd.Parameters.AddWithValue("@requester", Username);
                    cmd.Parameters.AddWithValue("@title", "Service Job Card - " + request.ItemDescription.Trim());
                    cmd.Parameters.AddWithValue("@description", $"{jobNo} · {request.Customer.Trim()} · {request.ItemDescription.Trim()} · {request.ServiceType}");
                    cmd.Parameters.AddWithValue("@reason", request.Complaint.Trim());
                    cmd.Parameters.AddWithValue("@amount", estimate); cmd.Parameters.AddWithValue("@priority", priority);
                    cmd.Parameters.AddWithValue("@approver", steps[0].user);
                    cmd.Parameters.AddWithValue("@role", string.IsNullOrWhiteSpace(steps[0].role) ? DBNull.Value : steps[0].role);
                    cmd.Parameters.AddWithValue("@createdBy", userCode);
                    approvalId = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct));
                }
                await using (var link = new MySqlCommand("UPDATE tblbo_jobcards SET ApprovalRequestId=@approval WHERE ID=@id", con, (MySqlTransaction)tx))
                { link.Parameters.AddWithValue("@approval", approvalId); link.Parameters.AddWithValue("@id", jobId); await link.ExecuteNonQueryAsync(ct); }

                for (int i = 0; i < steps.Count; i++)
                {
                    var step = steps[i];
                    await using var cmd = new MySqlCommand(@"INSERT INTO tblapprovalstep
(ApprovalRequestId,StepNo,StepName,ApproverType,ApproverUserId,ApproverRole,AssignedAt,Decision,IsMandatory,MinimumApprovals)
VALUES(@request,@no,@name,'User',@user,@role,@assigned,@decision,1,@required)", con, (MySqlTransaction)tx);
                    cmd.Parameters.AddWithValue("@request", approvalId); cmd.Parameters.AddWithValue("@no", step.no);
                    cmd.Parameters.AddWithValue("@name", step.name); cmd.Parameters.AddWithValue("@user", step.user);
                    cmd.Parameters.AddWithValue("@role", NullIfBlank(step.role));
                    cmd.Parameters.AddWithValue("@assigned", i == 0 ? DateTime.Now : DBNull.Value);
                    cmd.Parameters.AddWithValue("@decision", i == 0 ? "Pending" : "Waiting");
                    cmd.Parameters.AddWithValue("@required", Math.Max(1, step.required));
                    await cmd.ExecuteNonQueryAsync(ct);
                }
                await using (var hist = new MySqlCommand(@"INSERT INTO tblapprovalhistory
(ApprovalRequestId,ActionType,FromStatus,ToStatus,ActionBy,Comment)
VALUES(@id,'Submitted','Draft','Pending',@by,@comment)", con, (MySqlTransaction)tx))
                {
                    hist.Parameters.AddWithValue("@id", approvalId); hist.Parameters.AddWithValue("@by", Username);
                    hist.Parameters.AddWithValue("@comment", "Job card submitted for approval.");
                    await hist.ExecuteNonQueryAsync(ct);
                }
                await AddHistoryAsync(con, (MySqlTransaction)tx, jobId, "Submitted", "Job card submitted for approval.", Username, ct);
                await tx.CommitAsync(ct);
                return Ok(new
                {
                    success = true,
                    jobCardId = jobId,
                    jobCardNumber = jobNo,
                    approvalRequestId = approvalId,
                    approvalReference = "APR-" + jobNo,
                    status = "Pending Approval",
                    message = "Job card submitted to Approval Centre. Work cannot start until final approval."
                });
            }
            catch (Exception ex)
            {
                await tx.RollbackAsync(CancellationToken.None);
                _logger.LogError(ex, "Unable to create job card for store {Store}.", store);
                return StatusCode(500, new { success = false, message = "Unable to submit the job card. Check the API log for details." });
            }
        }

        [HttpPost("{id:long}/start")]
        [CompanyOperation("POST", "job-card-management")]
        public async Task<IActionResult> Start(long id, CancellationToken ct)
            => await ChangeOperationalStatus(id, "In Progress", "Started", "Job card work started.", ct);

        [HttpPost("{id:long}/complete")]
        [CompanyOperation("POST", "job-card-management")]
        public async Task<IActionResult> Complete(long id, CancellationToken ct)
            => await ChangeOperationalStatus(id, "Completed", "Completed", "Job card marked completed.", ct);

        [HttpPost("{id:long}/waiting-for-parts")]
        [CompanyOperation("POST", "job-card-management")]
        public async Task<IActionResult> WaitingForParts(long id, CancellationToken ct)
            => await ChangeOperationalStatus(id, "Waiting for Parts", "WaitingForParts", "Job card moved to Waiting for Parts.", ct);

        private async Task<IActionResult> ChangeOperationalStatus(long id, string next, string activity, string description, CancellationToken ct)
        {
            await using var con = await OpenCompanyAsync(ct);
            await using var tx = await con.BeginTransactionAsync(ct);
            try
            {
                string current;
                await using (var cmd = new MySqlCommand("SELECT JobStatus FROM tblbo_jobcards WHERE ID=@id AND Store IN (SELECT code FROM JSON_TABLE(@assigned, '$[*]' COLUMNS(code VARCHAR(64) PATH '$')) AS a) FOR UPDATE", con, (MySqlTransaction)tx))
                {
                    cmd.Parameters.AddWithValue("@id", id);
                    cmd.Parameters.AddWithValue("@assigned", System.Text.Json.JsonSerializer.Serialize(Scope!.Stores));
                    current = Convert.ToString(await cmd.ExecuteScalarAsync(ct)) ?? "";
                }
                if (string.IsNullOrWhiteSpace(current)) return NotFound(new { success = false, message = "Job card not found." });
                if (next == "In Progress" && current != "Approved")
                    return BadRequest(new { success = false, message = "A job card can only be started after final Approval Centre approval." });
                if (next == "Completed" && current != "In Progress" && current != "Waiting for Parts")
                    return BadRequest(new { success = false, message = "Only an In Progress or Waiting for Parts job can be completed." });
                if (next == "Waiting for Parts" && current != "In Progress")
                    return BadRequest(new { success = false, message = "Only an In Progress job can be moved to Waiting for Parts." });

                await using (var cmd = new MySqlCommand(@"UPDATE tblbo_jobcards SET JobStatus=@status,
StartedAt=CASE WHEN @status='In Progress' AND StartedAt IS NULL THEN NOW() ELSE StartedAt END,
CompletedAt=CASE WHEN @status='Completed' THEN NOW() ELSE CompletedAt END,UpdatedBy=@by WHERE ID=@id", con, (MySqlTransaction)tx))
                { cmd.Parameters.AddWithValue("@status", next); cmd.Parameters.AddWithValue("@by", Username); cmd.Parameters.AddWithValue("@id", id); await cmd.ExecuteNonQueryAsync(ct); }
                await AddHistoryAsync(con, (MySqlTransaction)tx, id, activity, description, Username, ct);
                await tx.CommitAsync(ct);
                return Ok(new { success = true, status = next, message = description });
            }
            catch (Exception ex)
            {
                await tx.RollbackAsync(CancellationToken.None);
                _logger.LogError(ex, "Unable to change job card {JobCardId} status.", id);
                return StatusCode(500, new { success = false, message = "Unable to update job card status." });
            }
        }


        // Actual labour can only be recorded after the job has been approved and started.
        [HttpPost("{id:long}/labour")]
        [CompanyOperation("POST", "job-card-management", MaxBodyBytes = 262144)]
        public async Task<IActionResult> AddLabour(long id, [FromBody] JobCardLineDto line, CancellationToken ct)
        {
            if (line == null || string.IsNullOrWhiteSpace(line.Description) || line.Hours <= 0 || line.Rate < 0 || line.Tax < 0)
                return BadRequest(new { success = false, message = "Enter a description, positive hours and valid hourly rate and VAT." });
            await using var con = await OpenCompanyAsync(ct);
            await using var tx = await con.BeginTransactionAsync(ct);
            try
            {
                await EnsureJobInProgressAsync(con, (MySqlTransaction)tx, id, ct);
                await using var cmd = new MySqlCommand(@"INSERT INTO tblbo_jobcardlabour
(JobCardId,EntryStage,TechnicianName,LabourDescription,HoursWorked,HourlyRate,VatRate,LabourTotal,CreatedBy)
VALUES(@job,'Actual',@technician,@description,@hours,@rate,@vat,@total,@by)", con, (MySqlTransaction)tx);
                cmd.Parameters.AddWithValue("@job", id);
                cmd.Parameters.AddWithValue("@technician", NullIfBlank(line.Technician) ?? Username);
                cmd.Parameters.AddWithValue("@description", line.Description.Trim());
                cmd.Parameters.AddWithValue("@hours", line.Hours);
                cmd.Parameters.AddWithValue("@rate", line.Rate);
                cmd.Parameters.AddWithValue("@vat", line.Tax);
                cmd.Parameters.AddWithValue("@total", line.Hours * line.Rate);
                cmd.Parameters.AddWithValue("@by", Username);
                await cmd.ExecuteNonQueryAsync(ct);
                await AddHistoryAsync(con, (MySqlTransaction)tx, id, "LabourAdded", $"Actual labour added: {line.Description.Trim()} ({line.Hours} hours).", Username, ct);
                await tx.CommitAsync(ct);
                return Ok(new { success = true, message = "Actual labour saved." });
            }
            catch (Exception ex)
            {
                await tx.RollbackAsync(CancellationToken.None);
                _logger.LogError(ex, "Unable to add labour to job card {JobCardId}.", id);
                return StatusCode(500, new { success = false, message = "Unable to save labour." });
            }
        }

        [HttpPost("{id:long}/parts")]
        [CompanyOperation("POST", "job-card-management", MaxBodyBytes = 262144)]
        public async Task<IActionResult> AddPart(long id, [FromBody] JobCardLineDto line, CancellationToken ct)
        {
            if (line == null || string.IsNullOrWhiteSpace(line.Description) || line.Qty <= 0 || line.Price < 0 || line.Tax < 0)
                return BadRequest(new { success = false, message = "Enter a description, positive quantity and valid price and VAT." });
            await using var con = await OpenCompanyAsync(ct);
            await using var tx = await con.BeginTransactionAsync(ct);
            try
            {
                await EnsureJobInProgressAsync(con, (MySqlTransaction)tx, id, ct);
                decimal net = line.Qty * line.Price, vat = net * line.Tax / 100m;
                await using var cmd = new MySqlCommand(@"INSERT INTO tblbo_jobcardparts
(JobCardId,EntryStage,ItemCode,ItemDescription,Quantity,UnitPrice,VatRate,NetAmount,VatAmount,LineTotal,CreatedBy)
VALUES(@job,'Actual',@code,@description,@qty,@price,@tax,@net,@vat,@total,@by)", con, (MySqlTransaction)tx);
                cmd.Parameters.AddWithValue("@job", id); cmd.Parameters.AddWithValue("@code", NullIfBlank(line.Code));
                cmd.Parameters.AddWithValue("@description", line.Description.Trim()); cmd.Parameters.AddWithValue("@qty", line.Qty);
                cmd.Parameters.AddWithValue("@price", line.Price); cmd.Parameters.AddWithValue("@tax", line.Tax);
                cmd.Parameters.AddWithValue("@net", net); cmd.Parameters.AddWithValue("@vat", vat);
                cmd.Parameters.AddWithValue("@total", net + vat); cmd.Parameters.AddWithValue("@by", Username);
                await cmd.ExecuteNonQueryAsync(ct);
                await AddHistoryAsync(con, (MySqlTransaction)tx, id, "PartAdded", $"Actual part added: {line.Description.Trim()} x {line.Qty}.", Username, ct);
                await tx.CommitAsync(ct);
                return Ok(new { success = true, message = "Actual part saved." });
            }
            catch (Exception ex)
            {
                await tx.RollbackAsync(CancellationToken.None);
                _logger.LogError(ex, "Unable to add part to job card {JobCardId}.", id);
                return StatusCode(500, new { success = false, message = "Unable to save part." });
            }
        }

        // Updates editable job details and estimated lines without changing the immutable job number,
        // workflow status, approval request, or actual labour/parts audit entries.
        [HttpPut("{id:long}")]
        public Task<IActionResult> Update(long id, [FromBody] JobCardSaveRequestDto request, CancellationToken ct)
            => Task.FromResult<IActionResult>(StatusCode(403, new { success = false, message = "This operation requires further workflow validation." }));

        private async Task<IActionResult> UpdateCore(long id, [FromBody] JobCardSaveRequestDto request, CancellationToken ct)
        {
            if (request == null || string.IsNullOrWhiteSpace(request.Customer) ||
                string.IsNullOrWhiteSpace(request.ItemDescription) || string.IsNullOrWhiteSpace(request.Complaint) ||
                string.IsNullOrWhiteSpace(request.Store))
                return BadRequest(new { success = false, message = "Customer, item description, reported problem and store are required." });

            if (!DateTime.TryParse(request.JobDate, out var jobDate)) jobDate = DateTime.Today;
            DateTime? promised = DateTime.TryParse(request.PromisedDate, out var promisedDate) ? promisedDate.Date : null;
            if (!AllowsStore(request.Store)) return Forbid();
            await using var con = await OpenCompanyAsync(ct);
            await using var tx = await con.BeginTransactionAsync(ct);
            try
            {
                string currentStatus;
                await using (var check = new MySqlCommand("SELECT JobStatus FROM tblbo_jobcards WHERE ID=@id AND Store IN (SELECT code FROM JSON_TABLE(@assigned, '$[*]' COLUMNS(code VARCHAR(64) PATH '$')) AS a) FOR UPDATE", con, (MySqlTransaction)tx))
                {
                    check.Parameters.AddWithValue("@id", id);
                    check.Parameters.AddWithValue("@assigned", System.Text.Json.JsonSerializer.Serialize(Scope!.Stores));
                    currentStatus = Convert.ToString(await check.ExecuteScalarAsync(ct)) ?? "";
                }
                if (string.IsNullOrWhiteSpace(currentStatus)) return NotFound(new { success = false, message = "Job card not found." });
                if (new[] { "Completed", "Invoiced", "Cancelled" }.Contains(currentStatus, StringComparer.OrdinalIgnoreCase))
                    return BadRequest(new { success = false, message = $"A {currentStatus} job card cannot be edited." });

                long? technicianId = long.TryParse(request.AssignedTo, out var techId) ? techId : null;
                string? technicianCode = null, technicianName = null;
                if (technicianId.HasValue)
                {
                    await using var tech = new MySqlCommand("SELECT username,code FROM tblusers WHERE idx=@id AND COALESCE(blocked,0)=0 LIMIT 1", con, (MySqlTransaction)tx);
                    tech.Parameters.AddWithValue("@id", technicianId.Value);
                    await using var tr = await tech.ExecuteReaderAsync(ct);
                    if (!await tr.ReadAsync(ct)) return BadRequest(new { success = false, message = "The selected technician is not an active user." });
                    technicianName = Convert.ToString(tr["username"]); technicianCode = Convert.ToString(tr["code"]);
                }

                const string updateSql = @"UPDATE tblbo_jobcards SET
JobDate=@date,Priority=@priority,AssignedTechnicianUserId=@techId,AssignedTechnicianCode=@techCode,AssignedTechnicianName=@techName,
Store=@store,CustomerCode=@customerCode,CustomerName=@customer,ContactPerson=@contact,ContactNumber=@phone,EmailAddress=@email,
ItemCategory=@category,ItemDescription=@item,ItemBrand=@brand,ItemModel=@model,SerialNumber=@serial,AccessoriesReceived=@accessories,
ItemCondition=@condition,ExpectedCompletionDate=@promised,Complaint=@complaint,WorkInstructions=@instructions,ServiceType=@service,
QuoteAmount=@quote,ReceivedBy=@received,InitialAssessment=@inspection,CustomerQuoteApproval=@approval,WarrantyType=@warranty,WarrantyReference=@warrantyRef,
UpdatedBy=@by WHERE ID=@id";
                await using (var cmd = new MySqlCommand(updateSql, con, (MySqlTransaction)tx))
                {
                    cmd.Parameters.AddWithValue("@date", jobDate.Date); cmd.Parameters.AddWithValue("@priority", request.Priority);
                    cmd.Parameters.AddWithValue("@techId", technicianId.HasValue ? technicianId.Value : DBNull.Value);
                    cmd.Parameters.AddWithValue("@techCode", (object?)technicianCode ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@techName", (object?)technicianName ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@store", request.Store.Trim()); cmd.Parameters.AddWithValue("@customerCode", request.Customer.Trim());
                    cmd.Parameters.AddWithValue("@customer", request.Customer.Trim()); cmd.Parameters.AddWithValue("@contact", NullIfBlank(request.Contact));
                    cmd.Parameters.AddWithValue("@phone", NullIfBlank(request.Phone)); cmd.Parameters.AddWithValue("@email", NullIfBlank(request.Email));
                    cmd.Parameters.AddWithValue("@category", NullIfBlank(request.ItemCategory)); cmd.Parameters.AddWithValue("@item", request.ItemDescription.Trim());
                    cmd.Parameters.AddWithValue("@brand", NullIfBlank(request.ItemBrand)); cmd.Parameters.AddWithValue("@model", NullIfBlank(request.ItemModel));
                    cmd.Parameters.AddWithValue("@serial", NullIfBlank(request.SerialNo)); cmd.Parameters.AddWithValue("@accessories", NullIfBlank(request.Accessories));
                    cmd.Parameters.AddWithValue("@condition", NullIfBlank(request.ItemCondition)); cmd.Parameters.AddWithValue("@promised", promised.HasValue ? promised.Value : DBNull.Value);
                    cmd.Parameters.AddWithValue("@complaint", request.Complaint.Trim()); cmd.Parameters.AddWithValue("@instructions", NullIfBlank(request.Instructions));
                    cmd.Parameters.AddWithValue("@service", NullIfBlank(request.ServiceType)); cmd.Parameters.AddWithValue("@quote", request.QuoteAmount);
                    cmd.Parameters.AddWithValue("@received", NullIfBlank(request.ReceivedBy)); cmd.Parameters.AddWithValue("@inspection", NullIfBlank(request.Inspection));
                    cmd.Parameters.AddWithValue("@approval", NullIfBlank(request.Approval)); cmd.Parameters.AddWithValue("@warranty", NullIfBlank(request.Warranty));
                    cmd.Parameters.AddWithValue("@warrantyRef", NullIfBlank(request.WarrantyRef)); cmd.Parameters.AddWithValue("@by", Username);
                    cmd.Parameters.AddWithValue("@id", id); await cmd.ExecuteNonQueryAsync(ct);
                }

                // Replace estimate rows only. Actual work rows are retained as an audit trail.
                await using (var delLabour = new MySqlCommand("DELETE FROM tblbo_jobcardlabour WHERE JobCardId=@id AND EntryStage='Estimate'", con, (MySqlTransaction)tx))
                { delLabour.Parameters.AddWithValue("@id", id); await delLabour.ExecuteNonQueryAsync(ct); }
                await using (var delParts = new MySqlCommand("DELETE FROM tblbo_jobcardparts WHERE JobCardId=@id AND EntryStage='Estimate'", con, (MySqlTransaction)tx))
                { delParts.Parameters.AddWithValue("@id", id); await delParts.ExecuteNonQueryAsync(ct); }
                foreach (var line in request.Labour ?? new List<JobCardLineDto>())
                {
                    if (string.IsNullOrWhiteSpace(line.Description) || line.Hours <= 0 || line.Rate < 0) continue;
                    await using var cmd = new MySqlCommand(@"INSERT INTO tblbo_jobcardlabour(JobCardId,EntryStage,TechnicianName,LabourDescription,HoursWorked,HourlyRate,LabourTotal,CreatedBy) VALUES(@job,'Estimate',@tech,@description,@hours,@rate,@total,@by)", con, (MySqlTransaction)tx);
                    cmd.Parameters.AddWithValue("@job", id); cmd.Parameters.AddWithValue("@tech", NullIfBlank(line.Technician) ?? technicianName ?? "Unassigned");
                    cmd.Parameters.AddWithValue("@description", line.Description.Trim()); cmd.Parameters.AddWithValue("@hours", line.Hours);
                    cmd.Parameters.AddWithValue("@rate", line.Rate); cmd.Parameters.AddWithValue("@total", line.Hours * line.Rate); cmd.Parameters.AddWithValue("@by", Username);
                    await cmd.ExecuteNonQueryAsync(ct);
                }
                foreach (var line in request.Parts ?? new List<JobCardLineDto>())
                {
                    if (string.IsNullOrWhiteSpace(line.Description) || line.Qty <= 0 || line.Price < 0) continue;
                    decimal net = line.Qty * line.Price, vat = net * line.Tax / 100m;
                    await using var cmd = new MySqlCommand(@"INSERT INTO tblbo_jobcardparts(JobCardId,EntryStage,ItemCode,ItemDescription,Quantity,UnitPrice,VatRate,NetAmount,VatAmount,LineTotal,CreatedBy) VALUES(@job,'Estimate',@code,@description,@qty,@price,@tax,@net,@vat,@total,@by)", con, (MySqlTransaction)tx);
                    cmd.Parameters.AddWithValue("@job", id); cmd.Parameters.AddWithValue("@code", NullIfBlank(line.Code)); cmd.Parameters.AddWithValue("@description", line.Description.Trim());
                    cmd.Parameters.AddWithValue("@qty", line.Qty); cmd.Parameters.AddWithValue("@price", line.Price); cmd.Parameters.AddWithValue("@tax", line.Tax);
                    cmd.Parameters.AddWithValue("@net", net); cmd.Parameters.AddWithValue("@vat", vat); cmd.Parameters.AddWithValue("@total", net + vat); cmd.Parameters.AddWithValue("@by", Username);
                    await cmd.ExecuteNonQueryAsync(ct);
                }
                await AddHistoryAsync(con, (MySqlTransaction)tx, id, "JobCardUpdated", "Job details and estimated labour/parts were updated.", Username, ct);
                await tx.CommitAsync(ct);
                return Ok(new { success = true, message = "Job card changes saved successfully." });
            }
            catch (Exception ex)
            {
                await tx.RollbackAsync(ct);
                _logger.LogError(ex, "Unable to update job card {JobCardId}.", id);
                return StatusCode(500, new { success = false, message = "Unable to update job card. Check the API log." });
            }
        }


        /// <summary>
        /// Creates a pending Tax Invoice (doc_type 210) from the actual job-card labour
        /// and parts. The job status is changed to Invoiced in the same transaction.
        /// </summary>
        [HttpPost("{id:long}/invoice")]
        public Task<IActionResult> CreatePendingInvoice(long id, CancellationToken ct)
            => Task.FromResult<IActionResult>(StatusCode(403, new { success = false, message = "This operation requires further workflow validation." }));

        private async Task<IActionResult> CreatePendingInvoiceCore(long id, CancellationToken ct)
        {
            await using var con = await OpenCompanyAsync(ct);
            await using var tx = await con.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, ct);

            try
            {
                string jobNumber, store, jobStatus, customerCode, customerName;
                DateTime jobDate;

                const string jobSql = @"
SELECT JobCardNumber, Store, JobStatus, CustomerCode, CustomerName, JobDate
FROM tblbo_jobcards
WHERE ID=@id
LIMIT 1
FOR UPDATE;";
                await using (var cmd = new MySqlCommand(jobSql, con, (MySqlTransaction)tx))
                {
                    cmd.Parameters.AddWithValue("@id", id);
                    await using var rd = await cmd.ExecuteReaderAsync(ct);
                    if (!await rd.ReadAsync(ct))
                        return NotFound(new { success = false, message = "Job card not found." });

                    jobNumber = Convert.ToString(rd["JobCardNumber"]) ?? "";
                    store = Convert.ToString(rd["Store"]) ?? "";
                    jobStatus = Convert.ToString(rd["JobStatus"]) ?? "";
                    customerCode = Convert.ToString(rd["CustomerCode"]) ?? "";
                    customerName = Convert.ToString(rd["CustomerName"]) ?? "";
                    jobDate = Convert.ToDateTime(rd["JobDate"]);
                }

                if (string.Equals(jobStatus, "Invoiced", StringComparison.OrdinalIgnoreCase))
                {
                    string existingReference = "";
                    await using (var existing = new MySqlCommand(@"
SELECT Description FROM tblbo_jobcardhistory
WHERE JobCardId=@id AND ActivityType='InvoiceCreated'
ORDER BY ID DESC LIMIT 1;", con, (MySqlTransaction)tx))
                    {
                        existing.Parameters.AddWithValue("@id", id);
                        existingReference = Convert.ToString(await existing.ExecuteScalarAsync(ct)) ?? "";
                    }
                    return Conflict(new
                    {
                        success = false,
                        alreadyInvoiced = true,
                        message = "This job card has already been invoiced.",
                        invoiceReference = existingReference
                    });
                }

                if (!string.Equals(jobStatus, "Completed", StringComparison.OrdinalIgnoreCase))
                    return BadRequest(new { success = false, message = "Only completed job cards can be invoiced." });

                if (store.Length != 3 || string.IsNullOrWhiteSpace(customerCode))
                    return BadRequest(new { success = false, message = "The job card is missing a valid store or customer code." });

                // Labour must use the configured General Ledger account. It is always
                // written as line type G and never treated as an inventory item.
                string labourLedgerAccount = "";
                await using (var settings = new MySqlCommand(@"
SELECT LabourLedgerAccount FROM tblbo_jobcardsettings
WHERE Store=@store LIMIT 1;", con, (MySqlTransaction)tx))
                {
                    settings.Parameters.AddWithValue("@store", store);
                    labourLedgerAccount = Convert.ToString(await settings.ExecuteScalarAsync(ct)) ?? "";
                }

                var labour = new List<(string Description, decimal Qty, decimal Rate, decimal Vat)>();
                await using (var cmd = new MySqlCommand(@"
SELECT LabourDescription, HoursWorked, HourlyRate, COALESCE(VatRate,0) AS VatRate
FROM tblbo_jobcardlabour
WHERE JobCardId=@id AND EntryStage='Actual'
ORDER BY ID;", con, (MySqlTransaction)tx))
                {
                    cmd.Parameters.AddWithValue("@id", id);
                    await using var rd = await cmd.ExecuteReaderAsync(ct);
                    while (await rd.ReadAsync(ct))
                        labour.Add((Convert.ToString(rd["LabourDescription"]) ?? "",
                            Convert.ToDecimal(rd["HoursWorked"]), Convert.ToDecimal(rd["HourlyRate"]),
                            Convert.ToDecimal(rd["VatRate"])));
                }

                var parts = new List<(string Code, string Description, decimal Qty, decimal Price, decimal Vat)>();
                await using (var cmd = new MySqlCommand(@"
SELECT ItemCode, ItemDescription, Quantity, UnitPrice, VatRate
FROM tblbo_jobcardparts
WHERE JobCardId=@id AND EntryStage='Actual'
ORDER BY ID;", con, (MySqlTransaction)tx))
                {
                    cmd.Parameters.AddWithValue("@id", id);
                    await using var rd = await cmd.ExecuteReaderAsync(ct);
                    while (await rd.ReadAsync(ct))
                        parts.Add((Convert.ToString(rd["ItemCode"]) ?? "",
                            Convert.ToString(rd["ItemDescription"]) ?? "",
                            Convert.ToDecimal(rd["Quantity"]), Convert.ToDecimal(rd["UnitPrice"]),
                            Convert.ToDecimal(rd["VatRate"])));
                }

                if (labour.Count == 0 && parts.Count == 0)
                    return BadRequest(new { success = false, message = "There are no actual labour or parts lines to invoice. Add the actual job costs before invoicing." });

                if (labour.Count > 0 && string.IsNullOrWhiteSpace(labourLedgerAccount))
                    return BadRequest(new { success = false, message = $"No Labour Ledger Account is configured for store {store}. Open Job Card Settings and select the account before invoicing." });

                if (parts.Any(x => string.IsNullOrWhiteSpace(x.Code)))
                    return BadRequest(new { success = false, message = "One or more actual parts lines have no item code. Correct the parts before invoicing." });

                // Verify the configured ledger account still exists for this store.
                if (labour.Count > 0)
                {
                    await using var verifyLedger = new MySqlCommand(@"
SELECT COUNT(*) FROM tblledger
WHERE Store=@store AND Number=@account AND COALESCE(Category,'') <> 'B60';",
                        con, (MySqlTransaction)tx);
                    verifyLedger.Parameters.AddWithValue("@store", store);
                    verifyLedger.Parameters.AddWithValue("@account", labourLedgerAccount);
                    if (Convert.ToInt32(await verifyLedger.ExecuteScalarAsync(ct)) == 0)
                        return BadRequest(new { success = false, message = "The configured Labour Ledger Account is no longer valid for this store. Update Job Card Settings before invoicing." });
                }

                // The SalesDocumentsController allocates pending tax invoices using
                // tblmultistore.tax_invoice + tblmultistore.code_2 and stores them as 210.
                string prefix;
                long nextCounter;
                const string numberSql = @"
SELECT COALESCE(tax_invoice,'') AS Prefix, COALESCE(code_2,0) AS CurrentCounter
FROM tblmultistore WHERE code=@store LIMIT 1 FOR UPDATE;";
                await using (var number = new MySqlCommand(numberSql, con, (MySqlTransaction)tx))
                {
                    number.Parameters.AddWithValue("@store", store);
                    await using var rd = await number.ExecuteReaderAsync(ct);
                    if (!await rd.ReadAsync(ct))
                        return NotFound(new { success = false, message = "The job card store was not found in tblmultistore." });
                    prefix = Convert.ToString(rd["Prefix"]) ?? "";
                    nextCounter = Convert.ToInt64(rd["CurrentCounter"]) + 1;
                }
                if (string.IsNullOrWhiteSpace(prefix))
                    return Conflict(new { success = false, message = $"The Tax Invoice number prefix is not configured for store {store}." });

                string documentNumber = prefix.Trim() + nextCounter.ToString("D5");
                await using (var increment = new MySqlCommand(
                    "UPDATE tblmultistore SET code_2=@counter WHERE code=@store;", con, (MySqlTransaction)tx))
                {
                    increment.Parameters.AddWithValue("@counter", nextCounter);
                    increment.Parameters.AddWithValue("@store", store);
                    if (await increment.ExecuteNonQueryAsync(ct) != 1)
                        throw new InvalidOperationException("Unable to reserve the next Tax Invoice number.");
                }

                string salesUser = Username;
                string salesCode = "";
                if (int.TryParse(UserId, out int authenticatedUserId))
                {
                    await using var salesUserCommand = new MySqlCommand(
                        "SELECT code FROM tblusers WHERE idx=@id AND COALESCE(blocked,0)=0 LIMIT 1;",
                        con, (MySqlTransaction)tx);
                    salesUserCommand.Parameters.AddWithValue("@id", authenticatedUserId);
                    salesCode = Convert.ToString(await salesUserCommand.ExecuteScalarAsync(ct)) ?? "";
                }
                DateTime saleDate = DateTime.Today;
                TimeSpan saleTime = DateTime.Now.TimeOfDay;

                decimal totalExcl = 0m, totalTax = 0m, totalIncl = 0m;
                decimal totalCost = 0m;

                var invoiceLines = new List<(string Code, string Description, decimal Qty,
                    decimal Price, decimal TaxPercent, string Type, string Unit, string Category)>();

                foreach (var line in labour)
                {
                    decimal lineExcl = Math.Round(line.Qty * line.Rate, 3, MidpointRounding.AwayFromZero);
                    decimal lineTax = Math.Round(lineExcl * line.Vat / 100m, 3, MidpointRounding.AwayFromZero);
                    invoiceLines.Add((labourLedgerAccount, line.Description, line.Qty,
                        line.Rate, line.Vat, "G", "HR", ""));
                    totalExcl += lineExcl;
                    totalTax += lineTax;
                }

                foreach (var line in parts)
                {
                    decimal lineExcl = Math.Round(line.Qty * line.Price, 3, MidpointRounding.AwayFromZero);
                    decimal lineTax = Math.Round(lineExcl * line.Vat / 100m, 3, MidpointRounding.AwayFromZero);
                    string category = "";
                    await using (var categoryCmd = new MySqlCommand(@"
SELECT COALESCE(c.description,'')
FROM tblinventory i
LEFT JOIN tblinventorycategory c ON c.code=i.category_main
WHERE i.item_code=@item LIMIT 1;", con, (MySqlTransaction)tx))
                    {
                        categoryCmd.Parameters.AddWithValue("@item", line.Code.Trim());
                        category = Convert.ToString(await categoryCmd.ExecuteScalarAsync(ct)) ?? "";
                    }
                    invoiceLines.Add((line.Code.Trim(), line.Description, line.Qty,
                        line.Price, line.Vat, "I", "EA", category));
                    totalExcl += lineExcl;
                    totalTax += lineTax;
                }

                totalIncl = Math.Round(totalExcl + totalTax, 3, MidpointRounding.AwayFromZero);

                const string insertHeaderSql = @"
INSERT INTO tblsalesheader
(
 doc_number,till_num,user_id,doc_type,doc_desc,sale_date,sale_time,total_incl,
 disc_percent,discount,total_tax,customer,sales_code,store,
 delivery_1,delivery_2,delivery_3,delivery_4,delivery_5,reference_1,
 total_cost,weight_total,items_total,status,import_status,total_tender,
 cash,credit_card,eft,debit_card,cheque,voucher,account
)
VALUES
(
 @number,'001',@user,210,'TAX INVOICE',@date,@time,@incl,
 0,0,@tax,@customer,@salesCode,@store,
 '','','','','',@reference,
 @cost,0,@excl,'pending',0,@incl,
 0,0,0,0,0,0,@incl
);";
                await using (var header = new MySqlCommand(insertHeaderSql, con, (MySqlTransaction)tx))
                {
                    header.Parameters.AddWithValue("@number", documentNumber);
                    header.Parameters.AddWithValue("@user", salesUser);
                    header.Parameters.AddWithValue("@date", saleDate);
                    header.Parameters.AddWithValue("@time", saleTime);
                    header.Parameters.AddWithValue("@incl", totalIncl);
                    header.Parameters.AddWithValue("@tax", totalTax);
                    header.Parameters.AddWithValue("@customer", customerCode);
                    header.Parameters.AddWithValue("@salesCode", salesCode);
                    header.Parameters.AddWithValue("@store", store);
                    header.Parameters.AddWithValue("@reference", jobNumber);
                    header.Parameters.AddWithValue("@cost", totalCost);
                    header.Parameters.AddWithValue("@excl", totalExcl);
                    await header.ExecuteNonQueryAsync(ct);
                }

                const string insertLineSql = @"
INSERT INTO tblsaleslines
(
 doc_number,item_code,description,quantity,excl_price,incl_price,tax,tax_per,
 incl_line_total,store,total_incl_disc,sale_date,sale_time,customer,cost_price,
 tax_type,rep_code,doc_type,unit,category,discount,discount_perc,period,type,status,
 int_line_excl,int_line_incl,int_line_tax,int_line_total
)
VALUES
(
 @number,@code,@description,@qty,@exclPrice,@inclPrice,@tax,@taxPercent,
 @lineIncl,@store,@lineIncl,@date,@time,@customer,0,
 '',@salesCode,'210',@unit,@category,0,0,'01',@lineType,-1,
 @lineExcl,@lineIncl,@tax,@lineIncl
);";
                foreach (var line in invoiceLines)
                {
                    decimal lineExcl = Math.Round(line.Qty * line.Price, 3, MidpointRounding.AwayFromZero);
                    decimal lineTax = Math.Round(lineExcl * line.TaxPercent / 100m, 3, MidpointRounding.AwayFromZero);
                    decimal lineIncl = Math.Round(lineExcl + lineTax, 3, MidpointRounding.AwayFromZero);
                    decimal inclUnit = Math.Round(line.Price * (1m + line.TaxPercent / 100m), 3, MidpointRounding.AwayFromZero);
                    await using var lineCmd = new MySqlCommand(insertLineSql, con, (MySqlTransaction)tx);
                    lineCmd.Parameters.AddWithValue("@number", documentNumber);
                    lineCmd.Parameters.AddWithValue("@code", line.Code);
                    lineCmd.Parameters.AddWithValue("@description", line.Description);
                    lineCmd.Parameters.AddWithValue("@qty", line.Qty);
                    lineCmd.Parameters.AddWithValue("@exclPrice", line.Price);
                    lineCmd.Parameters.AddWithValue("@inclPrice", inclUnit);
                    lineCmd.Parameters.AddWithValue("@tax", lineTax);
                    lineCmd.Parameters.AddWithValue("@taxPercent", line.TaxPercent);
                    lineCmd.Parameters.AddWithValue("@lineIncl", lineIncl);
                    lineCmd.Parameters.AddWithValue("@store", store);
                    lineCmd.Parameters.AddWithValue("@date", saleDate);
                    lineCmd.Parameters.AddWithValue("@time", saleTime);
                    lineCmd.Parameters.AddWithValue("@customer", customerCode);
                    lineCmd.Parameters.AddWithValue("@salesCode", salesCode);
                    lineCmd.Parameters.AddWithValue("@unit", line.Unit);
                    lineCmd.Parameters.AddWithValue("@category", line.Category);
                    lineCmd.Parameters.AddWithValue("@lineType", line.Type);
                    lineCmd.Parameters.AddWithValue("@lineExcl", lineExcl);
                    await lineCmd.ExecuteNonQueryAsync(ct);
                }

                await using (var updateJob = new MySqlCommand(@"
UPDATE tblbo_jobcards
SET JobStatus='Invoiced', UpdatedBy=@by
WHERE ID=@id AND JobStatus='Completed';", con, (MySqlTransaction)tx))
                {
                    updateJob.Parameters.AddWithValue("@by", Username);
                    updateJob.Parameters.AddWithValue("@id", id);
                    if (await updateJob.ExecuteNonQueryAsync(ct) != 1)
                        throw new InvalidOperationException("The job card status changed before invoicing could be completed.");
                }

                await AddHistoryAsync(con, (MySqlTransaction)tx, id, "InvoiceCreated",
                    $"Pending sales invoice {documentNumber} created (doc_type 210).", Username, ct);

                await tx.CommitAsync(ct);
                return Ok(new
                {
                    success = true,
                    message = "Pending invoice created successfully.",
                    jobCardId = id,
                    jobCardNumber = jobNumber,
                    documentNumber,
                    docType = 210,
                    status = "Invoiced",
                    totalExclusive = totalExcl,
                    vat = totalTax,
                    totalInclusive = totalIncl
                });
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                await tx.RollbackAsync(CancellationToken.None);
                return StatusCode(499);
            }
            catch (MySqlException ex) when (ex.Number == 1062)
            {
                await tx.RollbackAsync(CancellationToken.None);
                _logger.LogWarning(ex, "Duplicate pending invoice number for job card {JobCardId}.", id);
                return Conflict(new { success = false, message = "The generated invoice number already exists. No job card status was changed. Please retry." });
            }
            catch (Exception ex)
            {
                await tx.RollbackAsync(CancellationToken.None);
                _logger.LogError(ex, "Unable to create pending invoice for job card {JobCardId}.", id);
                return StatusCode(500, new
                {
                    success = false,
                    message = "Unable to create the pending invoice. The transaction was rolled back."
                });
            }
        }

        [HttpGet("{id:long}")]
        [CompanyOperation("GET", "job-card-management")]
        public async Task<IActionResult> Get(long id, CancellationToken ct)
        {
            try
            {
                await using var con = await OpenCompanyAsync(ct);
                object? header;
                await using (var cmd = new MySqlCommand(@"SELECT * FROM tblbo_jobcards WHERE ID=@id LIMIT 1", con))
                {
                    cmd.Parameters.AddWithValue("@id", id);
                    await using var rd = await cmd.ExecuteReaderAsync(ct);
                    if (!await rd.ReadAsync(ct) || !AllowsStore(Convert.ToString(rd["Store"]))) return NotFound(new { success = false, message = "Job card not found." });
                    header = new
                    {
                        id = Convert.ToInt64(rd["ID"]),
                        jobCardNumber = Convert.ToString(rd["JobCardNumber"]),
                        jobDate = Convert.ToDateTime(rd["JobDate"]).ToString("yyyy-MM-dd"),
                        status = Convert.ToString(rd["JobStatus"]),
                        priority = Convert.ToString(rd["Priority"]),
                        assignedTo = rd["AssignedTechnicianUserId"] == DBNull.Value ? "" : Convert.ToString(rd["AssignedTechnicianUserId"]),
                        store = Convert.ToString(rd["Store"]),
                        customer = Convert.ToString(rd["CustomerName"]),
                        customerCode = Convert.ToString(rd["CustomerCode"]),
                        contact = Convert.ToString(rd["ContactPerson"]),
                        phone = Convert.ToString(rd["ContactNumber"]),
                        email = Convert.ToString(rd["EmailAddress"]),
                        itemCategory = Convert.ToString(rd["ItemCategory"]),
                        itemDescription = Convert.ToString(rd["ItemDescription"]),
                        itemBrand = Convert.ToString(rd["ItemBrand"]),
                        itemModel = Convert.ToString(rd["ItemModel"]),
                        serialNo = Convert.ToString(rd["SerialNumber"]),
                        accessories = Convert.ToString(rd["AccessoriesReceived"]),
                        itemCondition = Convert.ToString(rd["ItemCondition"]),
                        promisedDate = rd["ExpectedCompletionDate"] == DBNull.Value ? "" : Convert.ToDateTime(rd["ExpectedCompletionDate"]).ToString("yyyy-MM-dd"),
                        complaint = Convert.ToString(rd["Complaint"]),
                        instructions = Convert.ToString(rd["WorkInstructions"]),
                        serviceType = Convert.ToString(rd["ServiceType"]),
                        quoteAmount = Convert.ToDecimal(rd["QuoteAmount"]),
                        receivedBy = Convert.ToString(rd["ReceivedBy"]),
                        inspection = Convert.ToString(rd["InitialAssessment"]),
                        approval = Convert.ToString(rd["CustomerQuoteApproval"]),
                        warranty = Convert.ToString(rd["WarrantyType"]),
                        warrantyRef = Convert.ToString(rd["WarrantyReference"]),
                        approvalRequestId = rd["ApprovalRequestId"] == DBNull.Value ? (long?)null : Convert.ToInt64(rd["ApprovalRequestId"])
                    };
                }
                var labourLines = new List<object>();
                await using (var cmd = new MySqlCommand(@"SELECT EntryStage,TechnicianName,LabourDescription,HoursWorked,HourlyRate,LabourTotal FROM tblbo_jobcardlabour WHERE JobCardId=@id ORDER BY ID", con))
                {
                    cmd.Parameters.AddWithValue("@id", id);
                    await using var rd = await cmd.ExecuteReaderAsync(ct);
                    while (await rd.ReadAsync(ct)) labourLines.Add(new { stage = Convert.ToString(rd["EntryStage"]), technician = Convert.ToString(rd["TechnicianName"]), description = Convert.ToString(rd["LabourDescription"]), hours = Convert.ToDecimal(rd["HoursWorked"]), rate = Convert.ToDecimal(rd["HourlyRate"]), total = Convert.ToDecimal(rd["LabourTotal"]) });
                }
                var partLines = new List<object>();
                await using (var cmd = new MySqlCommand(@"SELECT EntryStage,ItemCode,ItemDescription,Quantity,UnitPrice,VatRate,NetAmount,VatAmount,LineTotal FROM tblbo_jobcardparts WHERE JobCardId=@id ORDER BY ID", con))
                {
                    cmd.Parameters.AddWithValue("@id", id);
                    await using var rd = await cmd.ExecuteReaderAsync(ct);
                    while (await rd.ReadAsync(ct)) partLines.Add(new { stage = Convert.ToString(rd["EntryStage"]), code = Convert.ToString(rd["ItemCode"]), description = Convert.ToString(rd["ItemDescription"]), qty = Convert.ToDecimal(rd["Quantity"]), price = Convert.ToDecimal(rd["UnitPrice"]), tax = Convert.ToDecimal(rd["VatRate"]), net = Convert.ToDecimal(rd["NetAmount"]), vat = Convert.ToDecimal(rd["VatAmount"]), total = Convert.ToDecimal(rd["LineTotal"]) });
                }
                var events = new List<object>();
                await using (var cmd = new MySqlCommand(@"SELECT ActivityType,Description,ChangedBy,ChangedAt FROM tblbo_jobcardhistory WHERE JobCardId=@id ORDER BY ChangedAt,ID", con))
                {
                    cmd.Parameters.AddWithValue("@id", id);
                    await using var rd = await cmd.ExecuteReaderAsync(ct);
                    while (await rd.ReadAsync(ct)) events.Add(new { activity = Convert.ToString(rd["ActivityType"]), description = Convert.ToString(rd["Description"]), by = Convert.ToString(rd["ChangedBy"]), date = Convert.ToDateTime(rd["ChangedAt"]).ToString("yyyy-MM-dd HH:mm:ss") });
                }
                return Ok(new { success = true, data = header, labour = labourLines, parts = partLines, history = events });
            }
            catch (Exception ex) { _logger.LogError(ex, "Unable to load job card {JobCardId}.", id); return StatusCode(500, new { success = false, message = "Unable to load job card." }); }
        }

        private async Task EnsureJobInProgressAsync(MySqlConnection con, MySqlTransaction tx, long id, CancellationToken ct)
        {
            await using var cmd = new MySqlCommand("SELECT JobStatus FROM tblbo_jobcards WHERE ID=@id AND Store IN (SELECT code FROM JSON_TABLE(@assigned, '$[*]' COLUMNS(code VARCHAR(64) PATH '$')) AS a) FOR UPDATE", con, tx);
            cmd.Parameters.AddWithValue("@id", id);
            cmd.Parameters.AddWithValue("@assigned", System.Text.Json.JsonSerializer.Serialize(Scope!.Stores));
            cmd.Parameters.AddWithValue("@assigned", System.Text.Json.JsonSerializer.Serialize(Scope!.Stores));
            var status = Convert.ToString(await cmd.ExecuteScalarAsync(ct)) ?? "";
            if (status != "In Progress")
                throw new InvalidOperationException("Actual labour and parts can only be recorded after Approval Centre approval and Start Job.");
        }

        [HttpGet]
        [CompanyOperation("GET", "job-card-management", "store", "status", "search", "technician", "fromDate", "toDate", "excludeInvoiced", StoreQuery = "store", AllowOmittedStore = true)]
        public async Task<IActionResult> List(
            [FromQuery] string? store,
            [FromQuery] string? status,
            [FromQuery] string? search,
            [FromQuery] string? technician,
            [FromQuery] string? fromDate,
            [FromQuery] string? toDate,
            [FromQuery] bool excludeInvoiced,
            CancellationToken ct)
        {
            if (!string.IsNullOrWhiteSpace(store) && !AllowsStore(store)) return Forbid();
            var rows = new List<object>();
            try
            {
                await using var con = await OpenCompanyAsync(ct);

                const string sql = @"SELECT ID,JobCardNumber,JobDate,JobStatus,Priority,Store,
CustomerName,CustomerCode,ItemDescription,SerialNumber,AssignedTechnicianName,QuoteAmount
FROM tblbo_jobcards
WHERE Store IN (SELECT code FROM JSON_TABLE(@assigned, '$[*]' COLUMNS(code VARCHAR(64) PATH '$')) AS a)
  AND (@store='' OR Store=@store)
  AND (@status='' OR JobStatus=@status)
  AND (@excludeInvoiced=0 OR @status<>'' OR JobStatus<>'Invoiced')
  AND (@technician='' OR COALESCE(AssignedTechnicianName,'') LIKE CONCAT('%',@technician,'%'))
  AND (@search='' OR JobCardNumber LIKE CONCAT('%',@search,'%')
       OR CustomerName LIKE CONCAT('%',@search,'%')
       OR CustomerCode LIKE CONCAT('%',@search,'%')
       OR ItemDescription LIKE CONCAT('%',@search,'%')
       OR COALESCE(SerialNumber,'') LIKE CONCAT('%',@search,'%')
       OR COALESCE(AssignedTechnicianName,'') LIKE CONCAT('%',@search,'%'))
  AND (@fromDate='' OR JobDate >= STR_TO_DATE(@fromDate,'%Y-%m-%d'))
  AND (@toDate='' OR JobDate < DATE_ADD(STR_TO_DATE(@toDate,'%Y-%m-%d'), INTERVAL 1 DAY))
ORDER BY ID DESC
LIMIT 1000;";
                await using var cmd = new MySqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@assigned", System.Text.Json.JsonSerializer.Serialize(Scope!.Stores));
                cmd.Parameters.AddWithValue("@store", store?.Trim() ?? "");
                cmd.Parameters.AddWithValue("@status", status?.Trim() ?? "");
                cmd.Parameters.AddWithValue("@excludeInvoiced", excludeInvoiced);
                cmd.Parameters.AddWithValue("@technician", technician?.Trim() ?? "");
                cmd.Parameters.AddWithValue("@search", search?.Trim() ?? "");
                cmd.Parameters.AddWithValue("@fromDate", fromDate?.Trim() ?? "");
                cmd.Parameters.AddWithValue("@toDate", toDate?.Trim() ?? "");

                await using var rd = await cmd.ExecuteReaderAsync(ct);
                while (await rd.ReadAsync(ct))
                {
                    rows.Add(new
                    {
                        id = Convert.ToInt64(rd["ID"]),
                        jobCardNumber = Convert.ToString(rd["JobCardNumber"]),
                        jobDate = Convert.ToDateTime(rd["JobDate"]).ToString("yyyy-MM-dd"),
                        status = Convert.ToString(rd["JobStatus"]),
                        priority = Convert.ToString(rd["Priority"]),
                        store = Convert.ToString(rd["Store"]),
                        customer = Convert.ToString(rd["CustomerName"]),
                        customerCode = Convert.ToString(rd["CustomerCode"]),
                        item = Convert.ToString(rd["ItemDescription"]),
                        serialNumber = rd["SerialNumber"] == DBNull.Value ? "" : Convert.ToString(rd["SerialNumber"]),
                        technician = rd["AssignedTechnicianName"] == DBNull.Value ? "" : Convert.ToString(rd["AssignedTechnicianName"]),
                        quoteAmount = Convert.ToDecimal(rd["QuoteAmount"])
                    });
                }
                return Ok(new { success = true, data = rows, count = rows.Count });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unable to list job cards.");
                return StatusCode(500, new { success = false, message = "Unable to load job cards." });
            }
        }

        private static object? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? DBNull.Value : value.Trim();

        private static async Task AddHistoryAsync(MySqlConnection con, MySqlTransaction tx, long jobId, string type, string description, string by, CancellationToken ct)
        {
            await using var cmd = new MySqlCommand(@"INSERT INTO tblbo_jobcardhistory(JobCardId,ActivityType,Description,ChangedBy)
VALUES(@job,@type,@description,@by)", con, tx);
            cmd.Parameters.AddWithValue("@job", jobId); cmd.Parameters.AddWithValue("@type", type);
            cmd.Parameters.AddWithValue("@description", description); cmd.Parameters.AddWithValue("@by", by);
            await cmd.ExecuteNonQueryAsync(ct);
        }
    }
}
