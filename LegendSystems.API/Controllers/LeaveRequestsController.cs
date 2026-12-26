using LegendSystems.API.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;
using LegendSystems.API.Services;

namespace LegendSystems.API.Controllers
{
    [ApiController]
    [Route("api/employee-self-service/leave")]
    [Authorize]
    public sealed class LeaveRequestsController : ControllerBase
    {
        private readonly IWebHostEnvironment _environment;
        private readonly ILogger<LeaveRequestsController> _logger;
        private CompanyScope? Scope => HttpContext.Items[OperationalCompanySessions.ScopeItem] as CompanyScope;
        private string Username => Scope?.Username ?? "";

        public LeaveRequestsController(IWebHostEnvironment environment, ILogger<LeaveRequestsController> logger)
        { _environment = environment; _logger = logger; }

        private Task<MySqlConnection> OpenConnectionAsync(CancellationToken ct) =>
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
            return (uid, Convert.ToInt64(rd["EmployeeId"]), Convert.ToString(rd["employee_number"]) ?? "", Convert.ToString(rd["code"]) ?? "", scope.Stores.OrderBy(x => x, StringComparer.Ordinal).FirstOrDefault() ?? "", Convert.ToString(rd["DepartmentCode"]) ?? "");
        }

        [HttpGet("balances")]
        [CompanyOperation("GET", "employee-self-profile")]
        public async Task<IActionResult> GetBalances(CancellationToken ct)
        {
            if (Scope is null) return Forbid();
            try
            {
                await using var cn = await OpenConnectionAsync(ct);

                // ResolveEmployee runs commands without an explicit transaction.
                // Resolve it before opening the balance transaction.
                var emp = await ResolveEmployee(cn, ct);

                await using var tx = await cn.BeginTransactionAsync(ct);
                var employmentStart = await EmployeeLeaveAccrualService.GetEmploymentStartDateAsync(cn, (MySqlTransaction)tx, emp.employeeId, ct);
                var workingDays = await EmployeeLeaveAccrualService.GetWorkingDaysAsync(cn, (MySqlTransaction)tx, emp.employeeId, ct);

                var types = new List<(long Id, string Code, string Name, bool RequiresDocument)>();
                const string typeSql = @"SELECT ID,LeaveCode,LeaveName,RequiresDocument
FROM tblbo_hr_leavetypes WHERE IsActive=1 ORDER BY SortOrder,LeaveName;";
                await using (var typeCmd = new MySqlCommand(typeSql, cn, (MySqlTransaction)tx))
                await using (var rd = await typeCmd.ExecuteReaderAsync(ct))
                {
                    while (await rd.ReadAsync(ct))
                        types.Add((Convert.ToInt64(rd["ID"]), Convert.ToString(rd["LeaveCode"]) ?? "",
                            Convert.ToString(rd["LeaveName"]) ?? "", Convert.ToBoolean(rd["RequiresDocument"])));
                }

                var rows = new List<object>();
                foreach (var type in types)
                {
                    if (string.Equals(type.Code, "ANNUAL", StringComparison.OrdinalIgnoreCase) && employmentStart.HasValue)
                    {
                        var annual = await EmployeeLeaveAccrualService.GetAnnualBalanceAsync(
                            cn, (MySqlTransaction)tx, emp.employeeId, type.Id, employmentStart.Value,
                            workingDays, DateTime.Today, ct);
                        rows.Add(new
                        {
                            id = type.Id,
                            code = type.Code,
                            name = type.Name,
                            requiresDocument = type.RequiresDocument,
                            isAccrualBased = true,
                            annual
                        });
                    }
                    else
                    {
                        decimal entitled = 0, carried = 0, adjustment = 0, used = 0, available = 0;
                        const string balanceSql = @"SELECT
COALESCE(EntitledDays,0),COALESCE(CarriedForwardDays,0),COALESCE(AdjustmentDays,0),COALESCE(UsedDays,0)
FROM tblbo_hr_leavebalances WHERE EmployeeId=@employee AND LeaveTypeId=@type AND LeaveYear=YEAR(CURDATE()) LIMIT 1;";
                        await using var balanceCmd = new MySqlCommand(balanceSql, cn, (MySqlTransaction)tx);
                        balanceCmd.Parameters.AddWithValue("@employee", emp.employeeId);
                        balanceCmd.Parameters.AddWithValue("@type", type.Id);
                        await using var br = await balanceCmd.ExecuteReaderAsync(ct);
                        if (await br.ReadAsync(ct))
                        {
                            entitled = Convert.ToDecimal(br.GetValue(0));
                            carried = Convert.ToDecimal(br.GetValue(1));
                            adjustment = Convert.ToDecimal(br.GetValue(2));
                            used = Convert.ToDecimal(br.GetValue(3));
                        }
                        available = entitled + carried + adjustment - used;
                        rows.Add(new
                        {
                            id = type.Id,
                            code = type.Code,
                            name = type.Name,
                            requiresDocument = type.RequiresDocument,
                            isAccrualBased = false,
                            entitled,
                            carriedForward = carried,
                            adjustment,
                            used,
                            pending = 0m,
                            available
                        });
                    }
                }

                await tx.CommitAsync(ct);
                return Ok(new
                {
                    success = true,
                    leaveYear = DateTime.Today.Year,
                    employmentStartDate = employmentStart?.ToString("yyyy-MM-dd"),
                    workingDays = workingDays.OrderBy(x => x).ToArray(),
                    workingDayNames = workingDays.OrderBy(x => x).Select(x => new[] { "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday" }[x - 1]).ToArray(),
                    data = rows
                });
            }
            catch (UnauthorizedAccessException) { return Forbid(); }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unable to load leave balances");
                return StatusCode(500, new { success = false, message = "Unable to load leave balances." });
            }
        }

        [HttpGet("requests")]
        [CompanyOperation("GET", "employee-self-profile")]
        public async Task<IActionResult> GetMyLeaveRequests(CancellationToken ct)
        {
            if (Scope is null) return Forbid();
            try
            {
                await using var cn = await OpenConnectionAsync(ct); var emp = await ResolveEmployee(cn, ct);
                const string sql = @"SELECT r.ID,r.RequestNumber,t.LeaveName,r.StartDate,r.EndDate,r.ReturnToWorkDate,r.RequestedDays,r.Status,r.SubmittedAt,r.Reason,r.HrComment
FROM tblbo_hr_leaverequests r INNER JOIN tblbo_hr_leavetypes t ON t.ID=r.LeaveTypeId
WHERE r.EmployeeId=@employee ORDER BY r.SubmittedAt DESC,r.ID DESC LIMIT 300;";
                var rows = new List<object>(); await using var cmd = new MySqlCommand(sql, cn); cmd.Parameters.AddWithValue("@employee", emp.employeeId);
                await using var rd = await cmd.ExecuteReaderAsync(ct); while (await rd.ReadAsync(ct)) rows.Add(new { id = Convert.ToInt64(rd["ID"]), reference = Convert.ToString(rd["RequestNumber"]), leaveType = Convert.ToString(rd["LeaveName"]), startDate = Convert.ToDateTime(rd["StartDate"]).ToString("yyyy-MM-dd"), endDate = Convert.ToDateTime(rd["EndDate"]).ToString("yyyy-MM-dd"), returnDate = rd["ReturnToWorkDate"] == DBNull.Value ? null : Convert.ToDateTime(rd["ReturnToWorkDate"]).ToString("yyyy-MM-dd"), days = Convert.ToDecimal(rd["RequestedDays"]), status = Convert.ToString(rd["Status"]), submittedAt = Convert.ToDateTime(rd["SubmittedAt"]).ToString("yyyy-MM-dd HH:mm"), reason = Convert.ToString(rd["Reason"]), comment = rd["HrComment"] == DBNull.Value ? null : Convert.ToString(rd["HrComment"]) });
                return Ok(new { success = true, data = rows });
            }
            catch (UnauthorizedAccessException) { return Forbid(); }
            catch (Exception ex) { _logger.LogError(ex, "Unable to load leave requests"); return StatusCode(500, new { success = false, message = "Unable to load leave requests." }); }
        }

        [HttpPost]
        [CompanyOperation("POST", "employee-self-profile", MaxBodyBytes = 30 * 1024 * 1024)]
        [Consumes("multipart/form-data")]
        [RequestSizeLimit(30 * 1024 * 1024)]
        public async Task<IActionResult> Submit([FromForm] LeaveSubmission form, CancellationToken ct)
        {
            if (Scope is null) return Forbid();
            if (string.IsNullOrWhiteSpace(form.LeaveTypeCode) || string.IsNullOrWhiteSpace(form.Reason) || form.StartDate == default || form.EndDate == default)
                return BadRequest(new { success = false, message = "Leave type, start date, end date and reason are required." });
            if (form.EndDate.Date < form.StartDate.Date) return BadRequest(new { success = false, message = "End date cannot be before start date." });
            if (form.ReturnToWorkDate.HasValue && form.ReturnToWorkDate.Value.Date <= form.EndDate.Date) return BadRequest(new { success = false, message = "Return-to-work date must be after the last leave date." });
            var savedPaths = new List<string>();
            try
            {
                await using var cn = await OpenConnectionAsync(ct); var emp = await ResolveEmployee(cn, ct);
                if (string.IsNullOrWhiteSpace(emp.store)) return Forbid();
                var employeeWorkingDays = await EmployeeLeaveAccrualService.GetWorkingDaysAsync(cn, null, emp.employeeId, ct);
                var requestedDays = EmployeeLeaveAccrualService.CountWorkingDays(form.StartDate.Date, form.EndDate.Date, employeeWorkingDays);
                if (requestedDays <= 0)
                    return BadRequest(new { success = false, message = "The selected date range contains no scheduled working days for your employee work schedule." });
                await using var tx = await cn.BeginTransactionAsync(ct);
                long leaveId, approvalId; string requestNo;
                try
                {
                    long leaveTypeId; string leaveName; bool requiresDoc;
                    await using (var typeCmd = new MySqlCommand("SELECT ID,LeaveName,RequiresDocument FROM tblbo_hr_leavetypes WHERE LeaveCode=@code AND IsActive=1 LIMIT 1", cn, (MySqlTransaction)tx))
                    { typeCmd.Parameters.AddWithValue("@code", form.LeaveTypeCode.Trim()); await using var tr = await typeCmd.ExecuteReaderAsync(ct); if (!await tr.ReadAsync(ct)) return BadRequest(new { success = false, message = "Please select a valid active leave type." }); leaveTypeId = Convert.ToInt64(tr["ID"]); leaveName = Convert.ToString(tr["LeaveName"]) ?? "Leave"; requiresDoc = Convert.ToBoolean(tr["RequiresDocument"]); }
                    if (requiresDoc && !form.Files.Any(f => f.Length > 0)) return BadRequest(new { success = false, message = "A supporting document is required for this leave type." });
                    const string insertLeave = @"INSERT INTO tblbo_hr_leaverequests (RequestNumber,EmployeeId,EmployeeNumber,RequestedByUserId,RequestedByUserCode,LeaveTypeId,StartDate,EndDate,ReturnToWorkDate,RequestedDays,ContactNumber,HandoverTo,Reason,Status) VALUES (@temp,@employee,@empNo,@userId,@userCode,@type,@start,@end,@return,@days,@contact,@handover,@reason,'Pending'); SELECT LAST_INSERT_ID();";
                    await using (var cmd = new MySqlCommand(insertLeave, cn, (MySqlTransaction)tx))
                    { cmd.Parameters.AddWithValue("@temp", "TMP-" + Guid.NewGuid().ToString("N")); cmd.Parameters.AddWithValue("@employee", emp.employeeId); cmd.Parameters.AddWithValue("@empNo", emp.employeeNo); cmd.Parameters.AddWithValue("@userId", emp.userId); cmd.Parameters.AddWithValue("@userCode", emp.userCode); cmd.Parameters.AddWithValue("@type", leaveTypeId); cmd.Parameters.AddWithValue("@start", form.StartDate.Date); cmd.Parameters.AddWithValue("@end", form.EndDate.Date); cmd.Parameters.AddWithValue("@return", (object?)form.ReturnToWorkDate?.Date ?? DBNull.Value); cmd.Parameters.AddWithValue("@days", Convert.ToDecimal(requestedDays)); cmd.Parameters.AddWithValue("@contact", (object?)form.ContactNumber ?? DBNull.Value); cmd.Parameters.AddWithValue("@handover", (object?)form.HandoverTo ?? DBNull.Value); cmd.Parameters.AddWithValue("@reason", form.Reason.Trim()); leaveId = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct)); }
                    requestNo = $"HR-LVE-{DateTime.Now:yyyy}-{leaveId:D6}";
                    await using (var num = new MySqlCommand("UPDATE tblbo_hr_leaverequests SET RequestNumber=@no WHERE ID=@id", cn, (MySqlTransaction)tx)) { num.Parameters.AddWithValue("@no", requestNo); num.Parameters.AddWithValue("@id", leaveId); await num.ExecuteNonQueryAsync(ct); }

                    // Match the same configured sequential approval routes used by the Approval Centre.
                    var steps = new List<(int no, string name, string type, string user, string role, int required)>(); string routeName = "";
                    const string routeSql = @"SELECT RuleName FROM tblapprovalrule WHERE RequestType='LEAVE_REQUEST' AND IsActive=1 AND (Store IS NULL OR Store='' OR Store=@store) AND (DepartmentCode IS NULL OR DepartmentCode='' OR DepartmentCode=@department) AND (EffectiveFrom IS NULL OR EffectiveFrom<=CURDATE()) AND (EffectiveTo IS NULL OR EffectiveTo>=CURDATE()) ORDER BY (Store=@store) DESC,(DepartmentCode=@department) DESC,ID DESC LIMIT 1;";
                    await using (var routeCmd = new MySqlCommand(routeSql, cn, (MySqlTransaction)tx)) { routeCmd.Parameters.AddWithValue("@store", emp.store); routeCmd.Parameters.AddWithValue("@department", emp.departmentCode); routeName = Convert.ToString(await routeCmd.ExecuteScalarAsync(ct)) ?? ""; }
                    if (string.IsNullOrWhiteSpace(routeName)) throw new InvalidOperationException("No active Leave Request approval route was found. Please ask an administrator to create and activate a LEAVE_REQUEST route in Approval Setup.");
                    const string ruleSql = @"SELECT StepNo,StepName,ApproverType,ApproverUserId,ApproverRole,RequiredApprovals FROM tblapprovalrule WHERE RequestType='LEAVE_REQUEST' AND RuleName=@routeName AND IsActive=1 AND (Store IS NULL OR Store='' OR Store=@store) AND (DepartmentCode IS NULL OR DepartmentCode='' OR DepartmentCode=@department) AND (EffectiveFrom IS NULL OR EffectiveFrom<=CURDATE()) AND (EffectiveTo IS NULL OR EffectiveTo>=CURDATE()) ORDER BY StepNo,ID;";
                    await using (var rc = new MySqlCommand(ruleSql, cn, (MySqlTransaction)tx)) { rc.Parameters.AddWithValue("@routeName", routeName); rc.Parameters.AddWithValue("@store", emp.store); rc.Parameters.AddWithValue("@department", emp.departmentCode); await using var rr = await rc.ExecuteReaderAsync(ct); while (await rr.ReadAsync(ct)) { steps.Add((steps.Count + 1, Convert.ToString(rr["StepName"]) ?? $"Approval step {steps.Count + 1}", Convert.ToString(rr["ApproverType"]) ?? "User", Convert.ToString(rr["ApproverUserId"]) ?? "", Convert.ToString(rr["ApproverRole"]) ?? "", Convert.ToInt32(rr["RequiredApprovals"]))); } }
                    if (steps.Count == 0) throw new InvalidOperationException("The selected Leave Request route has no active approval steps.");
                    if (steps.Any(s => s.type != "User" || string.IsNullOrWhiteSpace(s.user))) throw new InvalidOperationException("Every Leave Request approval step must be assigned to a specific active user in Approval Setup.");
                    string firstUser = steps[0].user, firstRole = steps[0].role;
                    const string approvalSql = @"INSERT INTO tblapprovalrequest (RequestNumber,RequestType,SourceModule,SourceTable,SourceRecordId,SourceDocumentNumber,Store,DepartmentCode,RequestedBy,RequestedDate,RequestTitle,RequestDescription,BusinessReason,Amount,CurrencyCode,Priority,Status,CurrentStepNo,CurrentApproverUserId,CurrentApproverRole,SubmittedAt,CreatedBy) VALUES (@number,'LEAVE_REQUEST','HR','tblbo_hr_leaverequests',@source,@number,@store,@department,@requester,NOW(),@title,@description,@reason,NULL,'ZAR','Normal','Pending',1,@approver,@role,NOW(),@createdBy); SELECT LAST_INSERT_ID();";
                    await using (var ac = new MySqlCommand(approvalSql, cn, (MySqlTransaction)tx)) { ac.Parameters.AddWithValue("@number", requestNo); ac.Parameters.AddWithValue("@source", leaveId); ac.Parameters.AddWithValue("@store", emp.store); ac.Parameters.AddWithValue("@department", (object?)emp.departmentCode ?? DBNull.Value); ac.Parameters.AddWithValue("@requester", Username); ac.Parameters.AddWithValue("@title", $"Leave request - {leaveName}"); ac.Parameters.AddWithValue("@description", $"{form.StartDate:dd MMM yyyy} to {form.EndDate:dd MMM yyyy} ({requestedDays} scheduled working days)"); ac.Parameters.AddWithValue("@reason", form.Reason.Trim()); ac.Parameters.AddWithValue("@approver", firstUser); ac.Parameters.AddWithValue("@role", firstRole); ac.Parameters.AddWithValue("@createdBy", emp.userCode); approvalId = Convert.ToInt64(await ac.ExecuteScalarAsync(ct)); }
                    await using (var link = new MySqlCommand("UPDATE tblbo_hr_leaverequests SET ApprovalRequestId=@approval WHERE ID=@id", cn, (MySqlTransaction)tx)) { link.Parameters.AddWithValue("@approval", approvalId); link.Parameters.AddWithValue("@id", leaveId); await link.ExecuteNonQueryAsync(ct); }
                    for (int i = 0; i < steps.Count; i++)
                    {
                        var s = steps[i]; const string stepSql = @"INSERT INTO tblapprovalstep (ApprovalRequestId,StepNo,StepName,ApproverType,ApproverUserId,ApproverRole,AssignedAt,Decision,IsMandatory,MinimumApprovals) VALUES (@request,@no,@name,@type,@user,@role,@assigned,@decision,1,@required); SELECT LAST_INSERT_ID();";
                        long stepId; await using (var sc = new MySqlCommand(stepSql, cn, (MySqlTransaction)tx)) { sc.Parameters.AddWithValue("@request", approvalId); sc.Parameters.AddWithValue("@no", s.no); sc.Parameters.AddWithValue("@name", s.name); sc.Parameters.AddWithValue("@type", s.type); sc.Parameters.AddWithValue("@user", string.IsNullOrWhiteSpace(s.user) ? DBNull.Value : s.user); sc.Parameters.AddWithValue("@role", string.IsNullOrWhiteSpace(s.role) ? DBNull.Value : s.role); sc.Parameters.AddWithValue("@assigned", i == 0 ? DateTime.Now : (object)DBNull.Value); sc.Parameters.AddWithValue("@decision", i == 0 ? "Pending" : "Waiting"); sc.Parameters.AddWithValue("@required", s.required); stepId = Convert.ToInt64(await sc.ExecuteScalarAsync(ct)); }
                        if (i == 0) { await using var hist = new MySqlCommand("INSERT INTO tblapprovalhistory (ApprovalRequestId,ApprovalStepId,ActionType,FromStatus,ToStatus,ActionBy,Comment) VALUES (@request,@step,'Assigned','Draft','Pending',@by,@comment)", cn, (MySqlTransaction)tx); hist.Parameters.AddWithValue("@request", approvalId); hist.Parameters.AddWithValue("@step", stepId); hist.Parameters.AddWithValue("@by", Username); hist.Parameters.AddWithValue("@comment", "Leave request submitted to " + routeName); await hist.ExecuteNonQueryAsync(ct); }
                    }
                    await using (var hist = new MySqlCommand("INSERT INTO tblapprovalhistory (ApprovalRequestId,ActionType,FromStatus,ToStatus,ActionBy,Comment) VALUES (@request,'Submitted','Draft','Pending',@by,@comment)", cn, (MySqlTransaction)tx)) { hist.Parameters.AddWithValue("@request", approvalId); hist.Parameters.AddWithValue("@by", Username); hist.Parameters.AddWithValue("@comment", "Employee submitted a leave request."); await hist.ExecuteNonQueryAsync(ct); }

                    var upload = Path.Combine(_environment.ContentRootPath, "App_Data", "LeaveRequests", Scope!.Company.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), leaveId.ToString()); Directory.CreateDirectory(upload);
                    var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".pdf", ".png", ".jpg", ".jpeg", ".doc", ".docx" };
                    foreach (var file in form.Files) { if (file.Length == 0) continue; if (file.Length > 10 * 1024 * 1024) throw new InvalidOperationException($"{file.FileName} exceeds the 10 MB limit."); var ext = Path.GetExtension(file.FileName); if (!allowed.Contains(ext)) throw new InvalidOperationException($"File type {ext} is not allowed."); var stored = Guid.NewGuid().ToString("N") + ext.ToLowerInvariant(); var path = Path.Combine(upload, stored); await using (var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { savedPaths.Add(path); await file.CopyToAsync(fs, ct); } await using var fileCmd = new MySqlCommand("INSERT INTO tblapprovalattachment (ApprovalRequestId,FileName,StoredFileName,StoragePath,ContentType,FileSize,UploadedBy) VALUES (@request,@name,@stored,@path,@content,@size,@by)", cn, (MySqlTransaction)tx); fileCmd.Parameters.AddWithValue("@request", approvalId); fileCmd.Parameters.AddWithValue("@name", Path.GetFileName(file.FileName)); fileCmd.Parameters.AddWithValue("@stored", stored); fileCmd.Parameters.AddWithValue("@path", path); fileCmd.Parameters.AddWithValue("@content", (object?)file.ContentType ?? DBNull.Value); fileCmd.Parameters.AddWithValue("@size", file.Length); fileCmd.Parameters.AddWithValue("@by", emp.userCode); await fileCmd.ExecuteNonQueryAsync(ct); }
                    await tx.CommitAsync(ct);
                    return Ok(new { success = true, message = "Your leave request has been submitted to the Approval Centre.", data = new { id = leaveId, reference = requestNo, approvalRequestId = approvalId, status = "Pending", requestedDays } });
                }
                catch { await tx.RollbackAsync(CancellationToken.None); throw; }
            }
            catch (UnauthorizedAccessException) { return Forbid(); }
            catch (InvalidOperationException ex) { foreach (var p in savedPaths) { try { System.IO.File.Delete(p); } catch { } } _logger.LogWarning(ex, "Leave submission validation failed"); return BadRequest(new { success = false, message = "Unable to submit leave request. Check the supporting documents and approval configuration." }); }
            catch (Exception ex) { foreach (var p in savedPaths) { try { System.IO.File.Delete(p); } catch { } } _logger.LogError(ex, "Unable to submit leave request"); return StatusCode(500, new { success = false, message = "Unable to submit leave request. Please try again or contact HR." }); }
        }

        public sealed class LeaveSubmission
        {
            public string LeaveTypeCode { get; set; } = ""; public DateTime StartDate { get; set; }
            public DateTime EndDate { get; set; }
            public DateTime? ReturnToWorkDate { get; set; }
            public string? ContactNumber { get; set; }
            public string? HandoverTo { get; set; }
            public string Reason { get; set; } = ""; public List<IFormFile> Files { get; set; } = new();
        }
    }
}
