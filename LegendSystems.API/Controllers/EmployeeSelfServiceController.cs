using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;
using LegendSystems.API.Authentication;
using System.Text.Json;


namespace LegendSystems.API.Controllers
{
    [ApiController]
    [Route("api/employee-self-service")]
    [Authorize]
    public sealed class EmployeeSelfServiceController : ControllerBase
    {
        private readonly IWebHostEnvironment _environment;
        private readonly ILogger<EmployeeSelfServiceController> _logger;

        private CompanyScope? Scope => HttpContext.Items[OperationalCompanySessions.ScopeItem] as CompanyScope;
        private string UserId => Scope?.ErpUser.ToString() ?? "";
        private string UserCode => Scope?.Username ?? "";

        public EmployeeSelfServiceController(
            IWebHostEnvironment environment,
            ILogger<EmployeeSelfServiceController> logger)
        {
            _environment = environment;
            _logger = logger;
        }

        private Task<MySqlConnection> OpenCompanyAsync(CancellationToken ct) =>
            CompanyOperationalConnection.OpenAsync(HttpContext,
                () => throw new InvalidOperationException("A central company session is required."), ct);

        [HttpGet("requests")]
        [CompanyOperation("GET", "employee-self-profile", "status")]
        public async Task<IActionResult> GetMyRequests(
            [FromQuery] string status = "",
            CancellationToken ct = default)
        {
            if (Scope is null || !long.TryParse(UserId, out var userId))
                return Forbid();

            try
            {
                await using var connection = await OpenCompanyAsync(ct);
                const string sql = @"
SELECT ID, RequestNumber, RequestType, RequestTitle, SubmissionData,
       Status, HrComment, SubmittedAt, ReviewedAt
FROM tblbo_hr_employeechanges
WHERE RequestedByUserId = @userId
  AND (@status = '' OR Status = @status)
ORDER BY SubmittedAt DESC, ID DESC
LIMIT 500;";

                var rows = new List<object>();
                await using var cmd = new MySqlCommand(sql, connection);
                cmd.Parameters.AddWithValue("@userId", userId);
                cmd.Parameters.AddWithValue("@status", (status ?? "").Trim());
                await using var reader = await cmd.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                {
                    var json = reader["SubmissionData"] == DBNull.Value ? "{}" : Convert.ToString(reader["SubmissionData"]) ?? "{}";
                    using var doc = JsonDocument.Parse(json);
                    var root = doc.RootElement;
                    string Read(string name) => root.TryGetProperty(name, out var value) ? value.ToString() : "";

                    var submitted = Convert.ToDateTime(reader["SubmittedAt"]);
                    rows.Add(new
                    {
                        id = Convert.ToInt64(reader["ID"]),
                        refNo = Convert.ToString(reader["RequestNumber"]),
                        requestType = Convert.ToString(reader["RequestType"]),
                        title = Convert.ToString(reader["RequestTitle"]),
                        date = submitted.ToString("yyyy-MM-dd HH:mm"),
                        status = Convert.ToString(reader["Status"]),
                        details = string.Join(" · ", new[] { Read("firstName"), Read("surname"), Read("mobile"), Read("email") }.Where(x => !string.IsNullOrWhiteSpace(x))),
                        value = "—",
                        hrComment = reader["HrComment"] == DBNull.Value ? "" : Convert.ToString(reader["HrComment"]),
                        reviewedAt = reader["ReviewedAt"] == DBNull.Value ? null : Convert.ToDateTime(reader["ReviewedAt"]).ToString("yyyy-MM-dd HH:mm"),
                        submittedData = root.Clone()
                    });
                }
                return Ok(new { success = true, data = rows });
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return StatusCode(499); }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load employee self-service requests for user {UserId}", UserId);
                return StatusCode(500, new { success = false, message = "Unable to load your requests." });
            }
        }

        private static string BuildApprovalSummary(IReadOnlyDictionary<string, string> values)
        {
            var labels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["firstName"] = "First name",
                ["middleName"] = "Middle name",
                ["surname"] = "Surname",
                ["preferredName"] = "Preferred name",
                ["dob"] = "Date of birth",
                ["idNumber"] = "Identity number",
                ["nationality"] = "Nationality",
                ["marital"] = "Marital status",
                ["gender"] = "Gender",
                ["mobile"] = "Mobile number",
                ["altMobile"] = "Alternative number",
                ["email"] = "Personal email",
                ["address"] = "Residential address",
                ["emergencyName"] = "Emergency contact",
                ["emergencyRelationship"] = "Emergency relationship",
                ["emergencyPhone"] = "Emergency phone",
                ["bankName"] = "Bank name",
                ["accountHolder"] = "Account holder",
                ["accountNumber"] = "Account number",
                ["branchCode"] = "Branch code",
                ["accountType"] = "Account type"
            };
            var lines = values.Where(x => labels.ContainsKey(x.Key) && !string.IsNullOrWhiteSpace(x.Value))
                .Select(x => $"{labels[x.Key]}: {x.Value.Trim()}");
            return string.Join(Environment.NewLine, lines);
        }

        [HttpPost("details")]
        [CompanyOperation("POST", "employee-self-profile", MaxBodyBytes = 30 * 1024 * 1024)]
        [RequestSizeLimit(30 * 1024 * 1024)]
        public async Task<IActionResult> SubmitEmployeeDetails(CancellationToken ct)
        {
            if (Scope is null || !long.TryParse(UserId, out var userId))
                return Forbid();

            var savedFiles = new List<string>();
            try
            {
                if (!Request.HasFormContentType || !Request.ContentType!.StartsWith("multipart/form-data;", StringComparison.OrdinalIgnoreCase))
                    return BadRequest(new { success = false, message = "Please submit the employee details form." });

                var form = await Request.ReadFormAsync(ct);
                var firstName = form["firstName"].ToString().Trim();
                var surname = form["surname"].ToString().Trim();
                if (string.IsNullOrWhiteSpace(firstName) || string.IsNullOrWhiteSpace(surname))
                    return BadRequest(new { success = false, message = "First name and surname are required." });

                await using var connection = await OpenCompanyAsync(ct);

                // Resolve the employee from the authenticated BackOffice account only.
                // The browser is never allowed to choose another employee ID.
                const string employeeSql = @"
SELECT e.ID, e.employee_number, u.code, u.username,
       COALESCE(d.department_code, '') AS department_code
FROM tblusers u
INNER JOIN tblbo_hr_employees e
    ON e.employee_number COLLATE utf8mb4_unicode_ci =
       NULLIF(TRIM(IFNULL(u.HR_ID, '')), '') COLLATE utf8mb4_unicode_ci
LEFT JOIN tblbo_hr_employments em ON em.employee_id=e.ID AND em.is_primary=1
LEFT JOIN tblbo_hr_departments d ON d.ID=em.department_id
WHERE u.idx = @userId AND IFNULL(u.blocked, 0) = 0
LIMIT 1;";
                long employeeId;
                string employeeNumber;
                string userCode;
                string username;
                string approvalStore;
                string departmentCode;
                await using (var employeeCmd = new MySqlCommand(employeeSql, connection))
                {
                    employeeCmd.Parameters.AddWithValue("@userId", userId);
                    await using var employeeReader = await employeeCmd.ExecuteReaderAsync(ct);
                    if (!await employeeReader.ReadAsync(ct))
                        return Conflict(new { success = false, message = "Your BackOffice account is not linked to an HR employee record. Please contact HR." });
                    employeeId = Convert.ToInt64(employeeReader["ID"]);
                    employeeNumber = Convert.ToString(employeeReader["employee_number"]) ?? "";
                    userCode = Convert.ToString(employeeReader["code"]) ?? UserCode;
                    username = Convert.ToString(employeeReader["username"]) ?? User.Identity?.Name ?? userCode;
                    approvalStore = Scope!.Stores.Where(x => x.Length == 3).OrderBy(x => x, StringComparer.Ordinal).FirstOrDefault() ?? "";
                    departmentCode = Convert.ToString(employeeReader["department_code"]) ?? "";
                }

                if (string.IsNullOrEmpty(approvalStore)) return Forbid();

                var values = form.Keys
                    .Where(k => !string.Equals(k, "__RequestVerificationToken", StringComparison.OrdinalIgnoreCase))
                    .ToDictionary(k => k, k => form[k].ToString());
                var submissionJson = JsonSerializer.Serialize(values);

                await using var tx = await connection.BeginTransactionAsync(ct);
                long requestId;
                string requestNumber;
                try
                {
                    const string insertSql = @"
INSERT INTO tblbo_hr_employeechanges
(RequestNumber, EmployeeId, EmployeeNumber, RequestedByUserId, RequestedByUserCode,
 RequestType, RequestTitle, SubmissionData, Status)
VALUES (@temporaryNumber, @employeeId, @employeeNumber, @userId, @userCode,
 'EMPLOYEE_DETAILS_UPDATE', 'Employee details update', CAST(@data AS JSON), 'Pending');
SELECT LAST_INSERT_ID();";
                    await using (var cmd = new MySqlCommand(insertSql, connection, (MySqlTransaction)tx))
                    {
                        cmd.Parameters.AddWithValue("@temporaryNumber", "TMP-" + Guid.NewGuid().ToString("N"));
                        cmd.Parameters.AddWithValue("@employeeId", employeeId);
                        cmd.Parameters.AddWithValue("@employeeNumber", employeeNumber);
                        cmd.Parameters.AddWithValue("@userId", userId);
                        cmd.Parameters.AddWithValue("@userCode", userCode);
                        cmd.Parameters.AddWithValue("@data", submissionJson);
                        requestId = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct));
                    }

                    requestNumber = $"HR-CHG-{DateTime.UtcNow:yyyy}-{requestId:D6}";
                    await using (var numberCmd = new MySqlCommand(
                        "UPDATE tblbo_hr_employeechanges SET RequestNumber=@number WHERE ID=@id", connection, (MySqlTransaction)tx))
                    {
                        numberCmd.Parameters.AddWithValue("@number", requestNumber);
                        numberCmd.Parameters.AddWithValue("@id", requestId);
                        await numberCmd.ExecuteNonQueryAsync(ct);
                    }

                    // Create the corresponding generic Approval Centre request in this same transaction.
                    // If routing cannot be resolved, the employee submission is rolled back as well.
                    const string approvalType = "HR_EMPLOYEE_DETAILS_UPDATE";
                    var approvalSummary = BuildApprovalSummary(values);
                    var approvers = new List<(int StepNo, string StepName, string UserCode)>();
                    const string rulesSql = @"
SELECT StepNo, StepName, ApproverUserId
FROM tblapprovalrule
WHERE RequestType=@requestType
  AND IsActive=1
  AND (Store IS NULL OR Store=@store)
  AND (DepartmentCode IS NULL OR DepartmentCode='' OR DepartmentCode=@departmentCode)
  AND (EffectiveFrom IS NULL OR EffectiveFrom<=CURDATE())
  AND (EffectiveTo IS NULL OR EffectiveTo>=CURDATE())
  AND ApproverType='User'
  AND NULLIF(TRIM(IFNULL(ApproverUserId,'')), '') IS NOT NULL
ORDER BY StepNo, ID;";
                    await using (var rulesCmd = new MySqlCommand(rulesSql, connection, (MySqlTransaction)tx))
                    {
                        rulesCmd.Parameters.AddWithValue("@requestType", approvalType);
                        rulesCmd.Parameters.AddWithValue("@store", approvalStore);
                        rulesCmd.Parameters.AddWithValue("@departmentCode", departmentCode);
                        await using var rulesReader = await rulesCmd.ExecuteReaderAsync(ct);
                        while (await rulesReader.ReadAsync(ct))
                        {
                            approvers.Add((
                                Convert.ToInt32(rulesReader["StepNo"]),
                                Convert.ToString(rulesReader["StepName"]) ?? "HR Review",
                                Convert.ToString(rulesReader["ApproverUserId"]) ?? ""));
                        }
                    }

                    if (approvers.Count == 0)
                        throw new InvalidOperationException("No active HR approval rule was found.");

                    // Normalise step numbers to 1..N because the Approval Centre advances sequentially.
                    approvers = approvers.OrderBy(x => x.StepNo).Select((x, i) => (i + 1, x.StepName, x.UserCode)).ToList();
                    const string approvalInsert = @"
INSERT INTO tblapprovalrequest
(RequestNumber, RequestType, SourceModule, SourceTable, SourceRecordId, SourceDocumentNumber,
 Store, DepartmentCode, RequestedBy, RequestTitle, RequestDescription, BusinessReason,
 Priority, Status, CurrentStepNo, CurrentApproverUserId, SubmittedAt, CreatedBy)
VALUES
(@number, @type, 'HR', 'tblbo_hr_employeechanges', @sourceId, @documentNumber,
 @store, @departmentCode, @requestedBy, 'Employee details update', @description, @reason,
 'Normal', 'Pending', 1, @firstApprover, NOW(), @createdBy);
SELECT LAST_INSERT_ID();";
                    long approvalRequestId;
                    await using (var approvalCmd = new MySqlCommand(approvalInsert, connection, (MySqlTransaction)tx))
                    {
                        approvalCmd.Parameters.AddWithValue("@number", requestNumber);
                        approvalCmd.Parameters.AddWithValue("@type", approvalType);
                        approvalCmd.Parameters.AddWithValue("@sourceId", requestId);
                        approvalCmd.Parameters.AddWithValue("@documentNumber", requestNumber);
                        approvalCmd.Parameters.AddWithValue("@store", approvalStore);
                        approvalCmd.Parameters.AddWithValue("@departmentCode", string.IsNullOrWhiteSpace(departmentCode) ? DBNull.Value : departmentCode);
                        approvalCmd.Parameters.AddWithValue("@requestedBy", username);
                        approvalCmd.Parameters.AddWithValue("@description", approvalSummary);
                        approvalCmd.Parameters.AddWithValue("@reason", "Employee-submitted personal information update. Supporting documents are linked to the employee change request.");
                        approvalCmd.Parameters.AddWithValue("@firstApprover", approvers[0].UserCode);
                        approvalCmd.Parameters.AddWithValue("@createdBy", username);
                        approvalRequestId = Convert.ToInt64(await approvalCmd.ExecuteScalarAsync(ct));
                    }

                    for (var i = 0; i < approvers.Count; i++)
                    {
                        var approver = approvers[i];
                        const string stepSql = @"
INSERT INTO tblapprovalstep
(ApprovalRequestId, StepNo, StepName, ApproverType, ApproverUserId, AssignedAt, Decision)
VALUES (@approvalId, @stepNo, @stepName, 'User', @approver, @assignedAt, @decision);";
                        await using var stepCmd = new MySqlCommand(stepSql, connection, (MySqlTransaction)tx);
                        stepCmd.Parameters.AddWithValue("@approvalId", approvalRequestId);
                        stepCmd.Parameters.AddWithValue("@stepNo", i + 1);
                        stepCmd.Parameters.AddWithValue("@stepName", string.IsNullOrWhiteSpace(approver.StepName) ? "HR Review" : approver.StepName);
                        stepCmd.Parameters.AddWithValue("@approver", approver.UserCode);
                        stepCmd.Parameters.AddWithValue("@assignedAt", i == 0 ? DateTime.UtcNow : DBNull.Value);
                        stepCmd.Parameters.AddWithValue("@decision", i == 0 ? "Pending" : "Waiting");
                        await stepCmd.ExecuteNonQueryAsync(ct);
                    }

                    await using (var historyCmd = new MySqlCommand(@"
INSERT INTO tblapprovalhistory
(ApprovalRequestId, ActionType, FromStatus, ToStatus, ActionBy, Comment)
VALUES (@approvalId, 'Submitted', 'Draft', 'Pending', @by, 'Employee details submitted through Employee Self-Service.');", connection, (MySqlTransaction)tx))
                    {
                        historyCmd.Parameters.AddWithValue("@approvalId", approvalRequestId);
                        historyCmd.Parameters.AddWithValue("@by", username);
                        await historyCmd.ExecuteNonQueryAsync(ct);
                    }

                    var uploadRoot = Path.Combine(_environment.ContentRootPath, "App_Data", "EmployeeSelfService", Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Scope!.Company.Database))), requestId.ToString());
                    Directory.CreateDirectory(uploadRoot);
                    var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                        { ".pdf", ".png", ".jpg", ".jpeg", ".doc", ".docx" };
                    foreach (var file in form.Files)
                    {
                        if (file.Length == 0) continue;
                        if (file.Length > 10 * 1024 * 1024)
                            throw new InvalidOperationException($"{file.FileName} exceeds the 10 MB file limit.");
                        var extension = Path.GetExtension(file.FileName);
                        if (!allowed.Contains(extension))
                            throw new InvalidOperationException($"File type {extension} is not allowed.");

                        var storedName = $"{Guid.NewGuid():N}{extension.ToLowerInvariant()}";
                        var fullPath = Path.Combine(uploadRoot, storedName);
                        await using (var stream = new FileStream(fullPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        {
                            savedFiles.Add(fullPath);
                            await file.CopyToAsync(stream, ct);
                        }

                        const string fileSql = @"
INSERT INTO tblbo_hr_employeechangefiles
(EmployeeChangeId, OriginalFileName, StoredFileName, StoragePath, ContentType, FileSize)
VALUES (@requestId, @original, @stored, @path, @contentType, @size);";
                        await using var fileCmd = new MySqlCommand(fileSql, connection, (MySqlTransaction)tx);
                        fileCmd.Parameters.AddWithValue("@requestId", requestId);
                        fileCmd.Parameters.AddWithValue("@original", Path.GetFileName(file.FileName));
                        fileCmd.Parameters.AddWithValue("@stored", storedName);
                        fileCmd.Parameters.AddWithValue("@path", fullPath);
                        fileCmd.Parameters.AddWithValue("@contentType", (object?)file.ContentType ?? DBNull.Value);
                        fileCmd.Parameters.AddWithValue("@size", file.Length);
                        await fileCmd.ExecuteNonQueryAsync(ct);

                        const string approvalFileSql = @"
INSERT INTO tblapprovalattachment
(ApprovalRequestId, FileName, StoredFileName, StoragePath, ContentType, FileSize, UploadedBy)
VALUES (@approvalId, @fileName, @storedName, @path, @contentType, @size, @uploadedBy);";
                        await using var approvalFileCmd = new MySqlCommand(approvalFileSql, connection, (MySqlTransaction)tx);
                        approvalFileCmd.Parameters.AddWithValue("@approvalId", approvalRequestId);
                        approvalFileCmd.Parameters.AddWithValue("@fileName", Path.GetFileName(file.FileName));
                        approvalFileCmd.Parameters.AddWithValue("@storedName", storedName);
                        approvalFileCmd.Parameters.AddWithValue("@path", fullPath);
                        approvalFileCmd.Parameters.AddWithValue("@contentType", (object?)file.ContentType ?? DBNull.Value);
                        approvalFileCmd.Parameters.AddWithValue("@size", file.Length);
                        approvalFileCmd.Parameters.AddWithValue("@uploadedBy", username);
                        await approvalFileCmd.ExecuteNonQueryAsync(ct);
                    }

                    await tx.CommitAsync(ct);
                    return Ok(new
                    {
                        success = true,
                        message = "Your employee details have been submitted to HR for review.",
                        data = new { id = requestId, refNo = requestNumber, status = "Pending", approvalRequestId }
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
                foreach (var path in savedFiles) { try { System.IO.File.Delete(path); } catch { } }
                return StatusCode(499);
            }
            catch (InvalidOperationException ex)
            {
                foreach (var path in savedFiles) { try { System.IO.File.Delete(path); } catch { } }
                _logger.LogWarning(ex, "Employee submission validation failed.");
                return BadRequest(new { success = false, message = "Unable to validate the submission or approval routing. Contact HR." });
            }
            catch (MySqlException ex) when (ex.Number == 1062)
            {
                foreach (var path in savedFiles) { try { System.IO.File.Delete(path); } catch { } }
                _logger.LogWarning(ex, "Duplicate employee detail submission for user {UserId}", UserId);
                return Conflict(new { success = false, message = "A duplicate value was detected. Please check your ID number, email address and try again, or contact HR." });
            }
            catch (Exception ex)
            {
                foreach (var path in savedFiles) { try { System.IO.File.Delete(path); } catch { } }
                _logger.LogError(ex, "Failed to submit employee details for user {UserId}", UserId);
                return StatusCode(500, new { success = false, message = "Unable to submit your employee details. Please try again or contact HR." });
            }
        }
    }
}
