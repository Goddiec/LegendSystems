using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;
using LegendSystems.API.Authentication;


namespace LegendSystems.API.Controllers
{
    [ApiController]
    [Route("api/employee-self-service/expenses")]
    [Authorize]
    public sealed class ExpenseClaimsController : ControllerBase
    {
        private readonly IWebHostEnvironment _environment;
        private readonly ILogger<ExpenseClaimsController> _logger;
        private CompanyScope? Scope => HttpContext.Items[OperationalCompanySessions.ScopeItem] as CompanyScope;
        private string Username => Scope?.Username ?? "";

        public ExpenseClaimsController(IWebHostEnvironment environment, ILogger<ExpenseClaimsController> logger)
        { _environment = environment; _logger = logger; }

        private Task<MySqlConnection> OpenCompanyAsync(CancellationToken ct) =>
            CompanyOperationalConnection.OpenAsync(HttpContext,
                () => throw new InvalidOperationException("A central company session is required."), ct);

        private async Task<(long userId, long employeeId, string employeeNo, string userCode, string store, string departmentCode)> ResolveEmployee(MySqlConnection cn, CancellationToken ct)
        {
            if (Scope is not { } scope || scope.ErpUser == 0 || scope.ErpUser > long.MaxValue) throw new UnauthorizedAccessException("Invalid login user ID.");
            var uid = (long)scope.ErpUser;
            const string sql = @"
SELECT u.idx,u.code,e.ID AS EmployeeId,e.employee_number,
       COALESCE(d.department_code,'') AS DepartmentCode
FROM tblusers u
INNER JOIN tblbo_hr_employees e ON e.employee_number COLLATE utf8mb4_unicode_ci = NULLIF(TRIM(IFNULL(u.HR_ID,'')),'') COLLATE utf8mb4_unicode_ci
LEFT JOIN tblbo_hr_employments em ON em.employee_id=e.ID AND em.is_primary=1
LEFT JOIN tblbo_hr_departments d ON d.ID=em.department_id
WHERE u.idx=@uid AND IFNULL(u.blocked,0)=0 LIMIT 1;";
            await using var cmd = new MySqlCommand(sql, cn); cmd.Parameters.AddWithValue("@uid", uid);
            await using var rd = await cmd.ExecuteReaderAsync(ct);
            if (!await rd.ReadAsync(ct)) throw new InvalidOperationException("Your BackOffice account is not linked to an active HR employee record.");
            return (uid, Convert.ToInt64(rd["EmployeeId"]), Convert.ToString(rd["employee_number"]) ?? "", Convert.ToString(rd["code"]) ?? "", scope.Stores.Where(x => x.Length == 3).OrderBy(x => x, StringComparer.Ordinal).FirstOrDefault() ?? "", Convert.ToString(rd["DepartmentCode"]) ?? "");
        }

        [HttpGet("requests")]
        [CompanyOperation("GET", "employee-self-profile")]
        public async Task<IActionResult> GetMyClaims(CancellationToken ct)
        {
            if (Scope is null) return Forbid();
            try
            {
                await using var cn = await OpenCompanyAsync(ct); var emp = await ResolveEmployee(cn, ct);
                const string sql = @"SELECT ID,RequestNumber,ClaimCategory,ExpenseDate,Amount,Merchant,PaymentMethod,CostCentre,Description,Status,SubmittedAt,FinanceComment
FROM tblbo_hr_expenseclaims WHERE EmployeeId=@employee AND RequestedByUserId=@userId ORDER BY SubmittedAt DESC,ID DESC LIMIT 300;";
                var rows = new List<object>(); await using var cmd = new MySqlCommand(sql, cn); cmd.Parameters.AddWithValue("@employee", emp.employeeId); cmd.Parameters.AddWithValue("@userId", emp.userId);
                await using var rd = await cmd.ExecuteReaderAsync(ct);
                while (await rd.ReadAsync(ct)) rows.Add(new { id = Convert.ToInt64(rd["ID"]), reference = Convert.ToString(rd["RequestNumber"]), category = Convert.ToString(rd["ClaimCategory"]), expenseDate = Convert.ToDateTime(rd["ExpenseDate"]).ToString("yyyy-MM-dd"), amount = Convert.ToDecimal(rd["Amount"]), merchant = rd["Merchant"] == DBNull.Value ? null : Convert.ToString(rd["Merchant"]), paymentMethod = Convert.ToString(rd["PaymentMethod"]), costCentre = rd["CostCentre"] == DBNull.Value ? null : Convert.ToString(rd["CostCentre"]), description = Convert.ToString(rd["Description"]), status = Convert.ToString(rd["Status"]), submittedAt = Convert.ToDateTime(rd["SubmittedAt"]).ToString("yyyy-MM-dd HH:mm"), comment = rd["FinanceComment"] == DBNull.Value ? null : Convert.ToString(rd["FinanceComment"]) });
                return Ok(new { success = true, data = rows });
            }
            catch (UnauthorizedAccessException ex) { return Unauthorized(new { success = false, message = ex.Message }); }
            catch (InvalidOperationException ex) { _logger.LogWarning(ex, "Expense claim profile unavailable"); return BadRequest(new { success = false, message = "Unable to resolve your employee profile." }); }
            catch (Exception ex) { _logger.LogError(ex, "Unable to load expense claims"); return StatusCode(500, new { success = false, message = "Unable to load expense claims." }); }
        }

        [HttpPost]
        [CompanyOperation("POST", "employee-self-profile", MaxBodyBytes = 30 * 1024 * 1024)]
        [Consumes("multipart/form-data")]
        [RequestSizeLimit(30 * 1024 * 1024)]
        public async Task<IActionResult> Submit([FromForm] ExpenseClaimSubmission form, CancellationToken ct)
        {
            if (Scope is null) return Forbid();
            if (string.IsNullOrWhiteSpace(form.ClaimCategory) || form.ExpenseDate == default || form.Amount <= 0 || string.IsNullOrWhiteSpace(form.Description))
                return BadRequest(new { success = false, message = "Category, expense date, amount and business purpose are required." });
            var files = form.Files?.Where(f => f != null && f.Length > 0).ToList() ?? new List<IFormFile>();
            if (files.Count == 0) return BadRequest(new { success = false, message = "Please attach at least one receipt or proof of payment." });
            var savedPaths = new List<string>();
            try
            {
                await using var cn = await OpenCompanyAsync(ct); var emp = await ResolveEmployee(cn, ct);
                if (string.IsNullOrEmpty(emp.store)) return Forbid();
                await using var tx = await cn.BeginTransactionAsync(ct);
                try
                {
                    const string insertSql = @"INSERT INTO tblbo_hr_expenseclaims(RequestNumber,EmployeeId,EmployeeNumber,RequestedByUserId,RequestedByUserCode,ClaimCategory,ExpenseDate,Amount,Merchant,PaymentMethod,CostCentre,Description,Status)
VALUES(@temp,@employee,@employeeNo,@userId,@userCode,@category,@date,@amount,@merchant,@payment,@costCentre,@description,'Pending'); SELECT LAST_INSERT_ID();";
                    long claimId;
                    await using (var cmd = new MySqlCommand(insertSql, cn, (MySqlTransaction)tx))
                    {
                        cmd.Parameters.AddWithValue("@temp", "TMP-" + Guid.NewGuid().ToString("N")); cmd.Parameters.AddWithValue("@employee", emp.employeeId); cmd.Parameters.AddWithValue("@employeeNo", emp.employeeNo); cmd.Parameters.AddWithValue("@userId", emp.userId); cmd.Parameters.AddWithValue("@userCode", emp.userCode); cmd.Parameters.AddWithValue("@category", form.ClaimCategory.Trim()); cmd.Parameters.AddWithValue("@date", form.ExpenseDate.Date); cmd.Parameters.AddWithValue("@amount", form.Amount); cmd.Parameters.AddWithValue("@merchant", (object?)form.Merchant?.Trim() ?? DBNull.Value); cmd.Parameters.AddWithValue("@payment", string.IsNullOrWhiteSpace(form.PaymentMethod) ? "Paid personally" : form.PaymentMethod.Trim()); cmd.Parameters.AddWithValue("@costCentre", (object?)form.CostCentre?.Trim() ?? DBNull.Value); cmd.Parameters.AddWithValue("@description", form.Description.Trim()); claimId = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct));
                    }
                    var requestNo = $"EXP-{DateTime.Now:yyyy}-{claimId:D6}";
                    await using (var updateNo = new MySqlCommand("UPDATE tblbo_hr_expenseclaims SET RequestNumber=@no WHERE ID=@id", cn, (MySqlTransaction)tx)) { updateNo.Parameters.AddWithValue("@no", requestNo); updateNo.Parameters.AddWithValue("@id", claimId); await updateNo.ExecuteNonQueryAsync(ct); }

                    string routeName = "";
                    const string routeSql = @"SELECT RuleName FROM tblapprovalrule WHERE RequestType='EXPENSE_CLAIM' AND IsActive=1
AND (Store IS NULL OR Store='' OR Store=@store) AND (DepartmentCode IS NULL OR DepartmentCode='' OR DepartmentCode=@department)
AND (MinimumAmount IS NULL OR MinimumAmount<=@amount) AND (MaximumAmount IS NULL OR MaximumAmount>=@amount)
AND (EffectiveFrom IS NULL OR EffectiveFrom<=CURDATE()) AND (EffectiveTo IS NULL OR EffectiveTo>=CURDATE())
ORDER BY (Store=@store) DESC,(DepartmentCode=@department) DESC,ID DESC LIMIT 1;";
                    await using (var routeCmd = new MySqlCommand(routeSql, cn, (MySqlTransaction)tx)) { routeCmd.Parameters.AddWithValue("@store", emp.store); routeCmd.Parameters.AddWithValue("@department", emp.departmentCode); routeCmd.Parameters.AddWithValue("@amount", form.Amount); routeName = Convert.ToString(await routeCmd.ExecuteScalarAsync(ct)) ?? ""; }
                    if (string.IsNullOrWhiteSpace(routeName)) throw new InvalidOperationException("No active Expense Claim approval route matched this employee, store, department and amount. Ask an administrator to create and activate an EXPENSE_CLAIM route in Approval Setup.");
                    var steps = new List<(int no, string name, string type, string user, string role, int required)>();
                    const string ruleSql = @"SELECT StepNo,StepName,ApproverType,ApproverUserId,ApproverRole,RequiredApprovals FROM tblapprovalrule WHERE RequestType='EXPENSE_CLAIM' AND RuleName=@route AND IsActive=1 AND (Store IS NULL OR Store='' OR Store=@store) AND (DepartmentCode IS NULL OR DepartmentCode='' OR DepartmentCode=@department) AND (MinimumAmount IS NULL OR MinimumAmount<=@amount) AND (MaximumAmount IS NULL OR MaximumAmount>=@amount) AND (EffectiveFrom IS NULL OR EffectiveFrom<=CURDATE()) AND (EffectiveTo IS NULL OR EffectiveTo>=CURDATE()) ORDER BY StepNo,ID;";
                    await using (var rc = new MySqlCommand(ruleSql, cn, (MySqlTransaction)tx)) { rc.Parameters.AddWithValue("@route", routeName); rc.Parameters.AddWithValue("@store", emp.store); rc.Parameters.AddWithValue("@department", emp.departmentCode); rc.Parameters.AddWithValue("@amount", form.Amount); await using var rr = await rc.ExecuteReaderAsync(ct); while (await rr.ReadAsync(ct)) steps.Add((steps.Count + 1, Convert.ToString(rr["StepName"]) ?? $"Approval step {steps.Count + 1}", Convert.ToString(rr["ApproverType"]) ?? "User", Convert.ToString(rr["ApproverUserId"]) ?? "", Convert.ToString(rr["ApproverRole"]) ?? "", Convert.ToInt32(rr["RequiredApprovals"]))); }
                    if (steps.Count == 0) throw new InvalidOperationException("The selected Expense Claim route has no active approval steps.");
                    if (steps.Any(s => s.type != "User" || string.IsNullOrWhiteSpace(s.user))) throw new InvalidOperationException("Every Expense Claim approval step must be assigned to a specific user in Approval Setup.");
                    long approvalId;
                    const string approvalSql = @"INSERT INTO tblapprovalrequest(RequestNumber,RequestType,SourceModule,SourceTable,SourceRecordId,SourceDocumentNumber,Store,DepartmentCode,RequestedBy,RequestedDate,RequestTitle,RequestDescription,BusinessReason,Amount,CurrencyCode,Priority,Status,CurrentStepNo,CurrentApproverUserId,CurrentApproverRole,SubmittedAt,CreatedBy)
VALUES(@number,'EXPENSE_CLAIM','HR','tblbo_hr_expenseclaims',@source,@number,@store,@department,@requester,NOW(),@title,@description,@reason,@amount,'ZAR','Normal','Pending',1,@approver,@role,NOW(),@createdBy); SELECT LAST_INSERT_ID();";
                    await using (var ac = new MySqlCommand(approvalSql, cn, (MySqlTransaction)tx)) { ac.Parameters.AddWithValue("@number", requestNo); ac.Parameters.AddWithValue("@source", claimId); ac.Parameters.AddWithValue("@store", emp.store); ac.Parameters.AddWithValue("@department", (object?)emp.departmentCode ?? DBNull.Value); ac.Parameters.AddWithValue("@requester", Username); ac.Parameters.AddWithValue("@title", $"Expense claim - {form.ClaimCategory.Trim()}"); ac.Parameters.AddWithValue("@description", $"{form.ExpenseDate:dd MMM yyyy} · {form.ClaimCategory.Trim()} · {form.Amount:N2} ZAR"); ac.Parameters.AddWithValue("@reason", form.Description.Trim()); ac.Parameters.AddWithValue("@amount", form.Amount); ac.Parameters.AddWithValue("@approver", steps[0].user); ac.Parameters.AddWithValue("@role", string.IsNullOrWhiteSpace(steps[0].role) ? DBNull.Value : steps[0].role); ac.Parameters.AddWithValue("@createdBy", emp.userCode); approvalId = Convert.ToInt64(await ac.ExecuteScalarAsync(ct)); }
                    await using (var link = new MySqlCommand("UPDATE tblbo_hr_expenseclaims SET ApprovalRequestId=@approval WHERE ID=@id", cn, (MySqlTransaction)tx)) { link.Parameters.AddWithValue("@approval", approvalId); link.Parameters.AddWithValue("@id", claimId); await link.ExecuteNonQueryAsync(ct); }
                    for (int i = 0; i < steps.Count; i++)
                    {
                        var s = steps[i]; const string stepSql = @"INSERT INTO tblapprovalstep(ApprovalRequestId,StepNo,StepName,ApproverType,ApproverUserId,ApproverRole,AssignedAt,Decision,IsMandatory,MinimumApprovals) VALUES(@request,@no,@name,@type,@user,@role,@assigned,@decision,1,@required); SELECT LAST_INSERT_ID();";
                        long stepId; await using (var sc = new MySqlCommand(stepSql, cn, (MySqlTransaction)tx)) { sc.Parameters.AddWithValue("@request", approvalId); sc.Parameters.AddWithValue("@no", s.no); sc.Parameters.AddWithValue("@name", s.name); sc.Parameters.AddWithValue("@type", s.type); sc.Parameters.AddWithValue("@user", s.user); sc.Parameters.AddWithValue("@role", string.IsNullOrWhiteSpace(s.role) ? DBNull.Value : s.role); sc.Parameters.AddWithValue("@assigned", i == 0 ? DateTime.Now : (object)DBNull.Value); sc.Parameters.AddWithValue("@decision", i == 0 ? "Pending" : "Waiting"); sc.Parameters.AddWithValue("@required", s.required); stepId = Convert.ToInt64(await sc.ExecuteScalarAsync(ct)); }
                        if (i == 0) { await using var hist = new MySqlCommand("INSERT INTO tblapprovalhistory(ApprovalRequestId,ApprovalStepId,ActionType,FromStatus,ToStatus,ActionBy,Comment) VALUES(@request,@step,'Assigned','Draft','Pending',@by,@comment)", cn, (MySqlTransaction)tx); hist.Parameters.AddWithValue("@request", approvalId); hist.Parameters.AddWithValue("@step", stepId); hist.Parameters.AddWithValue("@by", Username); hist.Parameters.AddWithValue("@comment", "Expense claim submitted to " + routeName); await hist.ExecuteNonQueryAsync(ct); }
                    }
                    await using (var hist = new MySqlCommand("INSERT INTO tblapprovalhistory(ApprovalRequestId,ActionType,FromStatus,ToStatus,ActionBy,Comment) VALUES(@request,'Submitted','Draft','Pending',@by,@comment)", cn, (MySqlTransaction)tx)) { hist.Parameters.AddWithValue("@request", approvalId); hist.Parameters.AddWithValue("@by", Username); hist.Parameters.AddWithValue("@comment", "Employee submitted an expense claim."); await hist.ExecuteNonQueryAsync(ct); }

                    var upload = Path.Combine(_environment.ContentRootPath, "App_Data", "ExpenseClaims", Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Scope!.Company.Database))), claimId.ToString()); Directory.CreateDirectory(upload);
                    var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".pdf", ".png", ".jpg", ".jpeg" };
                    foreach (var file in files) { if (file.Length > 10 * 1024 * 1024) throw new InvalidOperationException($"{file.FileName} exceeds the 10 MB limit."); var ext = Path.GetExtension(file.FileName); if (!allowed.Contains(ext)) throw new InvalidOperationException($"File type {ext} is not allowed. Use PDF, JPG or PNG."); var stored = Guid.NewGuid().ToString("N") + ext.ToLowerInvariant(); var path = Path.Combine(upload, stored); await using (var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { savedPaths.Add(path); await file.CopyToAsync(fs, ct); } await using var fileCmd = new MySqlCommand("INSERT INTO tblapprovalattachment(ApprovalRequestId,FileName,StoredFileName,StoragePath,ContentType,FileSize,UploadedBy) VALUES(@request,@name,@stored,@path,@content,@size,@by)", cn, (MySqlTransaction)tx); fileCmd.Parameters.AddWithValue("@request", approvalId); fileCmd.Parameters.AddWithValue("@name", Path.GetFileName(file.FileName)); fileCmd.Parameters.AddWithValue("@stored", stored); fileCmd.Parameters.AddWithValue("@path", path); fileCmd.Parameters.AddWithValue("@content", (object?)file.ContentType ?? DBNull.Value); fileCmd.Parameters.AddWithValue("@size", file.Length); fileCmd.Parameters.AddWithValue("@by", emp.userCode); await fileCmd.ExecuteNonQueryAsync(ct); }
                    await tx.CommitAsync(ct);
                    return Ok(new { success = true, message = "Expense claim submitted to the Approval Centre.", data = new { id = claimId, reference = requestNo, approvalRequestId = approvalId, status = "Pending", amount = form.Amount } });
                }
                catch { await tx.RollbackAsync(CancellationToken.None); throw; }
            }
            catch (UnauthorizedAccessException ex) { foreach (var p in savedPaths) { try { System.IO.File.Delete(p); } catch { } } return Unauthorized(new { success = false, message = ex.Message }); }
            catch (InvalidOperationException ex) { foreach (var p in savedPaths) { try { System.IO.File.Delete(p); } catch { } } _logger.LogWarning(ex, "Expense claim validation failed"); return BadRequest(new { success = false, message = "Unable to validate the claim, approval route or attachments." }); }
            catch (Exception ex) { foreach (var p in savedPaths) { try { System.IO.File.Delete(p); } catch { } } _logger.LogError(ex, "Unable to submit expense claim"); return StatusCode(500, new { success = false, message = "Unable to submit expense claim. Please try again or contact Finance." }); }
        }

        public sealed class ExpenseClaimSubmission
        {
            public string ClaimCategory { get; set; } = ""; public DateTime ExpenseDate { get; set; }
            public decimal Amount { get; set; }
            public string? Merchant { get; set; }
            public string? PaymentMethod { get; set; }
            public string? CostCentre { get; set; }
            public string Description { get; set; } = ""; public List<IFormFile> Files { get; set; } = new();
        }
    }
}
