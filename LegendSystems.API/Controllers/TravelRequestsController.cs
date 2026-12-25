using LegendSystems.API.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;

namespace LegendSystems.API.Controllers
{
    [ApiController]
    [Route("api/employee-self-service/travel")]
    [Authorize]
    public sealed class TravelRequestsController : ControllerBase
    {
        private readonly IWebHostEnvironment _environment;
        private readonly ILogger<TravelRequestsController> _logger;
        private CompanyScope? Scope => HttpContext.Items[OperationalCompanySessions.ScopeItem] as CompanyScope;
        private string Username => Scope?.Username ?? "";
        public TravelRequestsController(IWebHostEnvironment environment, ILogger<TravelRequestsController> logger)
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
WHERE u.idx=@uid AND IFNULL(u.blocked,0)=0 AND e.is_active=1 LIMIT 1;";
            await using var cmd = new MySqlCommand(sql, cn);
            cmd.Parameters.AddWithValue("@uid", uid);
            await using var rd = await cmd.ExecuteReaderAsync(ct);
            if (!await rd.ReadAsync(ct)) throw new InvalidOperationException("Your BackOffice account is not linked to an active HR employee record.");
            return (uid, Convert.ToInt64(rd["EmployeeId"]), Convert.ToString(rd["employee_number"]) ?? "", Convert.ToString(rd["code"]) ?? "", scope.Stores.OrderBy(x => x, StringComparer.Ordinal).FirstOrDefault() ?? "", Convert.ToString(rd["DepartmentCode"]) ?? "");
        }

        [HttpGet("requests")]
        [CompanyOperation("GET", "employee-self-profile")]
        public async Task<IActionResult> GetMyRequests(CancellationToken ct)
        {
            if (Scope is null) return Forbid();

            try
            {
                await using var cn = await OpenConnectionAsync(ct);
                var employee = await ResolveEmployee(cn, ct);
                const string sql = @"SELECT ID,RequestNumber,Purpose,Destination,DepartureDate,ReturnDate,Transport,AccommodationRequired,EstimatedCost,CostCentre,Details,Status,HrComment,SubmittedAt
FROM tblbo_hr_travelrequests WHERE EmployeeId=@employee ORDER BY SubmittedAt DESC,ID DESC LIMIT 300;";
                var rows = new List<object>();
                await using var cmd = new MySqlCommand(sql, cn);
                cmd.Parameters.AddWithValue("@employee", employee.employeeId);
                await using var rd = await cmd.ExecuteReaderAsync(ct);
                while (await rd.ReadAsync(ct))
                    rows.Add(new
                    {
                        id = Convert.ToInt64(rd["ID"]),
                        reference = Convert.ToString(rd["RequestNumber"]),
                        purpose = Convert.ToString(rd["Purpose"]),
                        destination = Convert.ToString(rd["Destination"]),
                        departureDate = Convert.ToDateTime(rd["DepartureDate"]).ToString("yyyy-MM-dd"),
                        returnDate = Convert.ToDateTime(rd["ReturnDate"]).ToString("yyyy-MM-dd"),
                        transport = Convert.ToString(rd["Transport"]),
                        accommodationRequired = Convert.ToBoolean(rd["AccommodationRequired"]),
                        estimatedCost = rd["EstimatedCost"] == DBNull.Value ? (decimal?)null : Convert.ToDecimal(rd["EstimatedCost"]),
                        costCentre = rd["CostCentre"] == DBNull.Value ? null : Convert.ToString(rd["CostCentre"]),
                        details = Convert.ToString(rd["Details"]),
                        status = Convert.ToString(rd["Status"]),
                        comment = rd["HrComment"] == DBNull.Value ? null : Convert.ToString(rd["HrComment"]),
                        submittedAt = Convert.ToDateTime(rd["SubmittedAt"]).ToString("yyyy-MM-dd HH:mm")
                    });
                return Ok(new { success = true, data = rows });
            }
            catch (UnauthorizedAccessException ex) { return Unauthorized(new { success = false, message = "Unable to process the travel request. Verify employee assignment and approval setup." }); }
            catch (InvalidOperationException ex) { return BadRequest(new { success = false, message = "Unable to process the travel request. Verify employee assignment and approval setup." }); }
            catch (Exception ex) { _logger.LogError(ex, "Unable to load employee travel requests"); return StatusCode(500, new { success = false, message = "Unable to load business travel requests." }); }
        }

        [HttpPost]
        [CompanyOperation("POST", "employee-self-profile", MaxBodyBytes = 30 * 1024 * 1024)]
        [RequestSizeLimit(30 * 1024 * 1024)]
        public async Task<IActionResult> Submit([FromForm] TravelRequestSubmission form, CancellationToken ct)
        {
            if (Scope is null) return Forbid();

            if (string.IsNullOrWhiteSpace(form.Purpose) || string.IsNullOrWhiteSpace(form.Destination) ||
                form.DepartureDate == default || form.ReturnDate == default || form.ReturnDate.Date < form.DepartureDate.Date ||
                string.IsNullOrWhiteSpace(form.Details) || (form.EstimatedCost.HasValue && form.EstimatedCost.Value < 0))
                return BadRequest(new { success = false, message = "Travel purpose, destination, valid departure and return dates, and itinerary details are required. Return date cannot be before departure date." });

            var files = form.Files?.Where(f => f != null && f.Length > 0).ToList() ?? new List<IFormFile>();
            var savedPaths = new List<string>();
            try
            {
                await using var cn = await OpenConnectionAsync(ct);
                var employee = await ResolveEmployee(cn, ct);
                if (string.IsNullOrWhiteSpace(employee.store)) return Forbid();
                await using var tx = await cn.BeginTransactionAsync(ct);
                try
                {
                    const string insertSql = @"INSERT INTO tblbo_hr_travelrequests
(RequestNumber,EmployeeId,EmployeeNumber,RequestedByUserId,RequestedByUserCode,Purpose,Destination,DepartureDate,ReturnDate,Transport,AccommodationRequired,EstimatedCost,CostCentre,Details,Status)
VALUES(@temp,@employee,@employeeNo,@userId,@userCode,@purpose,@destination,@departure,@return,@transport,@accommodation,@cost,@costCentre,@details,'Pending'); SELECT LAST_INSERT_ID();";
                    long travelId;
                    await using (var cmd = new MySqlCommand(insertSql, cn, (MySqlTransaction)tx))
                    {
                        cmd.Parameters.AddWithValue("@temp", "TMP-" + Guid.NewGuid().ToString("N"));
                        cmd.Parameters.AddWithValue("@employee", employee.employeeId); cmd.Parameters.AddWithValue("@employeeNo", employee.employeeNo);
                        cmd.Parameters.AddWithValue("@userId", employee.userId); cmd.Parameters.AddWithValue("@userCode", employee.userCode);
                        cmd.Parameters.AddWithValue("@purpose", form.Purpose.Trim()); cmd.Parameters.AddWithValue("@destination", form.Destination.Trim());
                        cmd.Parameters.AddWithValue("@departure", form.DepartureDate.Date); cmd.Parameters.AddWithValue("@return", form.ReturnDate.Date);
                        cmd.Parameters.AddWithValue("@transport", string.IsNullOrWhiteSpace(form.Transport) ? "Not specified" : form.Transport.Trim());
                        cmd.Parameters.AddWithValue("@accommodation", form.AccommodationRequired);
                        cmd.Parameters.AddWithValue("@cost", form.EstimatedCost.HasValue ? form.EstimatedCost.Value : DBNull.Value);
                        cmd.Parameters.AddWithValue("@costCentre", (object?)form.CostCentre?.Trim() ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@details", form.Details.Trim());
                        travelId = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct));
                    }
                    var requestNo = $"TRV-{DateTime.Now:yyyy}-{travelId:D6}";
                    await using (var updateNo = new MySqlCommand("UPDATE tblbo_hr_travelrequests SET RequestNumber=@number WHERE ID=@id", cn, (MySqlTransaction)tx))
                    { updateNo.Parameters.AddWithValue("@number", requestNo); updateNo.Parameters.AddWithValue("@id", travelId); await updateNo.ExecuteNonQueryAsync(ct); }

                    string routeName;
                    const string routeSql = @"SELECT RuleName FROM tblapprovalrule WHERE RequestType='TRAVEL_REQUEST' AND IsActive=1
AND (Store IS NULL OR Store='' OR Store=@store) AND (DepartmentCode IS NULL OR DepartmentCode='' OR DepartmentCode=@department)
AND (MinimumAmount IS NULL OR (@amount IS NOT NULL AND MinimumAmount<=@amount))
AND (MaximumAmount IS NULL OR (@amount IS NOT NULL AND MaximumAmount>=@amount))
AND (EffectiveFrom IS NULL OR EffectiveFrom<=CURDATE()) AND (EffectiveTo IS NULL OR EffectiveTo>=CURDATE())
ORDER BY (Store=@store) DESC,(DepartmentCode=@department) DESC,ID DESC LIMIT 1;";
                    await using (var routeCmd = new MySqlCommand(routeSql, cn, (MySqlTransaction)tx))
                    {
                        routeCmd.Parameters.AddWithValue("@store", employee.store); routeCmd.Parameters.AddWithValue("@department", employee.departmentCode);
                        routeCmd.Parameters.AddWithValue("@amount", form.EstimatedCost.HasValue ? form.EstimatedCost.Value : DBNull.Value);
                        routeName = Convert.ToString(await routeCmd.ExecuteScalarAsync(ct)) ?? "";
                    }
                    if (string.IsNullOrWhiteSpace(routeName)) throw new InvalidOperationException("No active Business Travel approval route matched this employee and estimated cost. Create and activate a TRAVEL_REQUEST route in Approval Setup.");

                    var steps = new List<(int no, string name, string type, string user, string role, int required)>();
                    const string ruleSql = @"SELECT StepNo,StepName,ApproverType,ApproverUserId,ApproverRole,RequiredApprovals FROM tblapprovalrule
WHERE RequestType='TRAVEL_REQUEST' AND RuleName=@route AND IsActive=1 AND (Store IS NULL OR Store='' OR Store=@store) AND (DepartmentCode IS NULL OR DepartmentCode='' OR DepartmentCode=@department) AND (MinimumAmount IS NULL OR (@amount IS NOT NULL AND MinimumAmount<=@amount)) AND (MaximumAmount IS NULL OR (@amount IS NOT NULL AND MaximumAmount>=@amount)) AND (EffectiveFrom IS NULL OR EffectiveFrom<=CURDATE()) AND (EffectiveTo IS NULL OR EffectiveTo>=CURDATE()) ORDER BY StepNo,ID;";
                    await using (var rc = new MySqlCommand(ruleSql, cn, (MySqlTransaction)tx))
                    {
                        rc.Parameters.AddWithValue("@route", routeName);
                        rc.Parameters.AddWithValue("@store", employee.store);
                        rc.Parameters.AddWithValue("@department", employee.departmentCode);
                        rc.Parameters.AddWithValue("@amount", form.EstimatedCost.HasValue ? form.EstimatedCost.Value : DBNull.Value);
                        await using var rr = await rc.ExecuteReaderAsync(ct);
                        while (await rr.ReadAsync(ct)) steps.Add((steps.Count + 1, Convert.ToString(rr["StepName"]) ?? $"Approval step {steps.Count + 1}", Convert.ToString(rr["ApproverType"]) ?? "User", Convert.ToString(rr["ApproverUserId"]) ?? "", Convert.ToString(rr["ApproverRole"]) ?? "", Convert.ToInt32(rr["RequiredApprovals"])));
                    }
                    if (steps.Count == 0) throw new InvalidOperationException("The selected Business Travel route has no active approval steps.");
                    if (steps.Any(s => s.type != "User" || string.IsNullOrWhiteSpace(s.user))) throw new InvalidOperationException("Every Business Travel approval step must be assigned to a specific active user in Approval Setup.");

                    const string approvalSql = @"INSERT INTO tblapprovalrequest(RequestNumber,RequestType,SourceModule,SourceTable,SourceRecordId,SourceDocumentNumber,Store,DepartmentCode,RequestedBy,RequestedDate,RequestTitle,RequestDescription,BusinessReason,Amount,CurrencyCode,Priority,Status,CurrentStepNo,CurrentApproverUserId,CurrentApproverRole,SubmittedAt,CreatedBy)
VALUES(@number,'TRAVEL_REQUEST','HR','tblbo_hr_travelrequests',@source,@number,@store,@department,@requester,NOW(),@title,@description,@reason,@amount,'ZAR','Normal','Pending',1,@approver,@role,NOW(),@createdBy); SELECT LAST_INSERT_ID();";
                    long approvalId;
                    await using (var ac = new MySqlCommand(approvalSql, cn, (MySqlTransaction)tx))
                    {
                        ac.Parameters.AddWithValue("@number", requestNo); ac.Parameters.AddWithValue("@source", travelId);
                        ac.Parameters.AddWithValue("@store", employee.store); ac.Parameters.AddWithValue("@department", (object?)employee.departmentCode ?? DBNull.Value);
                        ac.Parameters.AddWithValue("@requester", Username); ac.Parameters.AddWithValue("@title", "Business travel - " + form.Destination.Trim());
                        ac.Parameters.AddWithValue("@description", $"{form.Purpose.Trim()} · {form.Destination.Trim()} · {form.DepartureDate:dd MMM yyyy} to {form.ReturnDate:dd MMM yyyy}");
                        ac.Parameters.AddWithValue("@reason", form.Details.Trim()); ac.Parameters.AddWithValue("@amount", form.EstimatedCost.HasValue ? form.EstimatedCost.Value : DBNull.Value);
                        ac.Parameters.AddWithValue("@approver", steps[0].user); ac.Parameters.AddWithValue("@role", string.IsNullOrWhiteSpace(steps[0].role) ? DBNull.Value : steps[0].role);
                        ac.Parameters.AddWithValue("@createdBy", employee.userCode); approvalId = Convert.ToInt64(await ac.ExecuteScalarAsync(ct));
                    }
                    await using (var link = new MySqlCommand("UPDATE tblbo_hr_travelrequests SET ApprovalRequestId=@approval WHERE ID=@id", cn, (MySqlTransaction)tx))
                    { link.Parameters.AddWithValue("@approval", approvalId); link.Parameters.AddWithValue("@id", travelId); await link.ExecuteNonQueryAsync(ct); }

                    for (int i = 0; i < steps.Count; i++)
                    {
                        var step = steps[i]; long stepId;
                        const string stepSql = @"INSERT INTO tblapprovalstep(ApprovalRequestId,StepNo,StepName,ApproverType,ApproverUserId,ApproverRole,AssignedAt,Decision,IsMandatory,MinimumApprovals)
VALUES(@request,@no,@name,@type,@user,@role,@assigned,@decision,1,@required); SELECT LAST_INSERT_ID();";
                        await using (var sc = new MySqlCommand(stepSql, cn, (MySqlTransaction)tx))
                        {
                            sc.Parameters.AddWithValue("@request", approvalId); sc.Parameters.AddWithValue("@no", step.no); sc.Parameters.AddWithValue("@name", step.name);
                            sc.Parameters.AddWithValue("@type", step.type); sc.Parameters.AddWithValue("@user", step.user); sc.Parameters.AddWithValue("@role", string.IsNullOrWhiteSpace(step.role) ? DBNull.Value : step.role);
                            sc.Parameters.AddWithValue("@assigned", i == 0 ? DateTime.Now : (object)DBNull.Value); sc.Parameters.AddWithValue("@decision", i == 0 ? "Pending" : "Waiting");
                            sc.Parameters.AddWithValue("@required", step.required); stepId = Convert.ToInt64(await sc.ExecuteScalarAsync(ct));
                        }
                        if (i == 0)
                        {
                            await using var history = new MySqlCommand("INSERT INTO tblapprovalhistory(ApprovalRequestId,ApprovalStepId,ActionType,FromStatus,ToStatus,ActionBy,Comment) VALUES(@request,@step,'Assigned','Draft','Pending',@by,@comment)", cn, (MySqlTransaction)tx);
                            history.Parameters.AddWithValue("@request", approvalId); history.Parameters.AddWithValue("@step", stepId); history.Parameters.AddWithValue("@by", Username); history.Parameters.AddWithValue("@comment", "Business travel request submitted to " + routeName); await history.ExecuteNonQueryAsync(ct);
                        }
                    }
                    await using (var history = new MySqlCommand("INSERT INTO tblapprovalhistory(ApprovalRequestId,ActionType,FromStatus,ToStatus,ActionBy,Comment) VALUES(@request,'Submitted','Draft','Pending',@by,@comment)", cn, (MySqlTransaction)tx))
                    { history.Parameters.AddWithValue("@request", approvalId); history.Parameters.AddWithValue("@by", Username); history.Parameters.AddWithValue("@comment", "Employee submitted a business travel request."); await history.ExecuteNonQueryAsync(ct); }

                    var uploadRoot = Path.Combine(_environment.ContentRootPath, "App_Data", "TravelRequests", Scope!.Company.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), travelId.ToString());
                    var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".pdf", ".png", ".jpg", ".jpeg", ".doc", ".docx", ".xlsx", ".xls" };
                    foreach (var file in files)
                    {
                        if (file.Length > 10 * 1024 * 1024) throw new InvalidOperationException($"{file.FileName} exceeds the 10 MB limit.");
                        var extension = Path.GetExtension(file.FileName);
                        if (!allowed.Contains(extension)) throw new InvalidOperationException($"File type {extension} is not allowed for travel supporting documents.");
                        Directory.CreateDirectory(uploadRoot);
                        var stored = Guid.NewGuid().ToString("N") + extension.ToLowerInvariant(); var path = Path.Combine(uploadRoot, stored);
                        await using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        { savedPaths.Add(path); await file.CopyToAsync(stream, ct); }
                        await using var fileCmd = new MySqlCommand("INSERT INTO tblapprovalattachment(ApprovalRequestId,FileName,StoredFileName,StoragePath,ContentType,FileSize,UploadedBy) VALUES(@request,@name,@stored,@path,@content,@size,@by)", cn, (MySqlTransaction)tx);
                        fileCmd.Parameters.AddWithValue("@request", approvalId); fileCmd.Parameters.AddWithValue("@name", Path.GetFileName(file.FileName)); fileCmd.Parameters.AddWithValue("@stored", stored);
                        fileCmd.Parameters.AddWithValue("@path", path); fileCmd.Parameters.AddWithValue("@content", (object?)file.ContentType ?? DBNull.Value); fileCmd.Parameters.AddWithValue("@size", file.Length); fileCmd.Parameters.AddWithValue("@by", employee.userCode);
                        await fileCmd.ExecuteNonQueryAsync(ct);
                    }
                    await tx.CommitAsync(ct);
                    return Ok(new { success = true, message = "Business travel request submitted to the Approval Centre.", data = new { id = travelId, reference = requestNo, approvalRequestId = approvalId, status = "Pending" } });
                }
                catch { await tx.RollbackAsync(CancellationToken.None); throw; }
            }
            catch (UnauthorizedAccessException ex) { foreach (var path in savedPaths) { try { System.IO.File.Delete(path); } catch { } } return Unauthorized(new { success = false, message = "Unable to process the travel request. Verify employee assignment and approval setup." }); }
            catch (InvalidOperationException ex) { foreach (var path in savedPaths) { try { System.IO.File.Delete(path); } catch { } } return BadRequest(new { success = false, message = "Unable to process the travel request. Verify employee assignment and approval setup." }); }
            catch (Exception ex) { foreach (var path in savedPaths) { try { System.IO.File.Delete(path); } catch { } } _logger.LogError(ex, "Unable to submit business travel request"); return StatusCode(500, new { success = false, message = "Unable to submit business travel request. Please try again or contact HR." }); }
        }

        public sealed class TravelRequestSubmission
        {
            public string Purpose { get; set; } = ""; public string Destination { get; set; } = "";
            public DateTime DepartureDate { get; set; }
            public DateTime ReturnDate { get; set; }
            public string? Transport { get; set; }
            public bool AccommodationRequired { get; set; }
            public decimal? EstimatedCost { get; set; }
            public string? CostCentre { get; set; }
            public string Details { get; set; } = ""; public List<IFormFile> Files { get; set; } = new();
        }
    }
}
