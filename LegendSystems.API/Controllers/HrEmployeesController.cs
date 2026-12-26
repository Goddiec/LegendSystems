using LegendSystems.API.Authentication;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using MySqlConnector;
using System.Globalization;

namespace LegendSystems.API.Controllers
{
    [ApiController]
    [Route("api/hr")]
    [Authorize]
    public sealed class HrEmployeesController : ControllerBase
    {
        private readonly ILogger<HrEmployeesController> _logger;
        private readonly IWebHostEnvironment _environment;

        public HrEmployeesController(
            ILogger<HrEmployeesController> logger,
            IWebHostEnvironment environment)
        {
            _logger = logger;
            _environment = environment;
        }

        private CompanyScope? Scope => HttpContext.Items[OperationalCompanySessions.ScopeItem] as CompanyScope;
        private IActionResult? ValidateAccess() => Scope is { ErpAdministrator: true } ? null : Forbid();
        private Task<MySqlConnection> OpenCompanyAsync(CancellationToken ct) =>
            CompanyOperationalConnection.OpenAsync(HttpContext,
                () => throw new InvalidOperationException("A validated company session is required."), ct);

        private IActionResult ServerError(Exception ex, string operation)
        {
            if (ex is OperationCanceledException && HttpContext.RequestAborted.IsCancellationRequested)
                return StatusCode(499);
            _logger.LogError(ex, "HR API error during {Operation}.", operation);
            return StatusCode(500, new { success = false, message = $"Unable to {operation}. Check the API log for details." });
        }

        // GET api/hr/dashboard
        [HttpGet("dashboard")]
        [CompanyOperation("GET", "hr-management")]
        public async Task<IActionResult> Dashboard(CancellationToken ct)
        {
            var accessError = ValidateAccess();
            if (accessError != null) return accessError;
            const string sql = @"
SELECT
 (SELECT COUNT(*) FROM tblbo_hr_employees) AS totalEmployees,
 (SELECT COUNT(*) FROM tblbo_hr_employments WHERE is_primary=1 AND employment_status='Active') AS activeEmployees,
 (SELECT COUNT(*) FROM tblbo_hr_employments WHERE is_primary=1 AND employment_status='On Leave') AS onLeave,
 (SELECT COUNT(*) FROM tblbo_hr_employments WHERE is_primary=1 AND employment_status='Inactive') AS inactiveEmployees,
 (SELECT COUNT(*) FROM tblbo_hr_employees WHERE YEAR(created_at)=YEAR(CURDATE()) AND MONTH(created_at)=MONTH(CURDATE())) AS newThisMonth,
 (SELECT COUNT(*) FROM tblbo_hr_departments WHERE is_active=1) AS departments;";
            try
            {
                await using var cn = await OpenCompanyAsync(ct);
                await using var cmd = new MySqlCommand(sql, cn);
                await using var r = await cmd.ExecuteReaderAsync(ct);
                await r.ReadAsync(ct);
                return Ok(new
                {
                    success = true,
                    data = new
                    {
                        totalEmployees = Convert.ToInt32(r["totalEmployees"]),
                        activeEmployees = Convert.ToInt32(r["activeEmployees"]),
                        onLeave = Convert.ToInt32(r["onLeave"]),
                        inactiveEmployees = Convert.ToInt32(r["inactiveEmployees"]),
                        newThisMonth = Convert.ToInt32(r["newThisMonth"]),
                        departments = Convert.ToInt32(r["departments"])
                    }
                });
            }
            catch (Exception ex) { return ServerError(ex, "load HR dashboard"); }
        }

        // GET api/hr/employees?page=1&pageSize=50&search=&status=&departmentId=
        [HttpGet("employees")]
        [CompanyOperation("GET", "hr-management", "page", "pageSize", "search", "status", "departmentId")]
        public async Task<IActionResult> Employees(
            [FromQuery] int page = 1, [FromQuery] int pageSize = 50,
            [FromQuery] string search = "", [FromQuery] string status = "",
            [FromQuery] long? departmentId = null, CancellationToken ct = default)
        {
            var accessError = ValidateAccess();
            if (accessError != null) return accessError;
            page = Math.Max(1, page);
            pageSize = Math.Clamp(pageSize, 1, 200);
            search = search?.Trim() ?? "";
            status = status?.Trim() ?? "";

            // Read directly from the HR tables instead of relying on
            // vwbo_hr_employee_directory. The latest primary employment row
            // is selected in case older data contains more than one primary row.
            const string fromWhere = @"
FROM tblbo_hr_employees e
LEFT JOIN
(
    SELECT em1.*
    FROM tblbo_hr_employments em1
    INNER JOIN
    (
        SELECT employee_id, MAX(ID) AS latest_id
        FROM tblbo_hr_employments
        WHERE is_primary = 1
        GROUP BY employee_id
    ) latest ON latest.latest_id = em1.ID
) em ON em.employee_id = e.ID
LEFT JOIN tblbo_hr_departments d ON d.ID = em.department_id
LEFT JOIN tblbo_hr_positions p ON p.ID = em.position_id
WHERE
    (@search = ''
        OR e.employee_number LIKE @pattern
        OR e.first_name LIKE @pattern
        OR e.middle_name LIKE @pattern
        OR e.surname LIKE @pattern
        OR CONCAT_WS(' ', e.first_name, NULLIF(e.middle_name, ''), e.surname) LIKE @pattern
        OR COALESCE(e.personal_email, '') LIKE @pattern
        OR COALESCE(em.work_email, '') LIKE @pattern
        OR COALESCE(e.mobile_number, '') LIKE @pattern)
    AND (@status = '' OR COALESCE(em.employment_status, '') = @status)
    AND (@departmentId IS NULL OR em.department_id = @departmentId)";

            try
            {
                await using var cn = await OpenCompanyAsync(ct);

                long total;
                await using (var count = new MySqlCommand("SELECT COUNT(*) " + fromWhere, cn))
                {
                    count.Parameters.AddWithValue("@search", search);
                    count.Parameters.AddWithValue("@pattern", $"%{search}%");
                    count.Parameters.AddWithValue("@status", status);
                    count.Parameters.AddWithValue("@departmentId",
                        departmentId.HasValue ? departmentId.Value : DBNull.Value);

                    total = Convert.ToInt64(
                        await count.ExecuteScalarAsync(ct),
                        CultureInfo.InvariantCulture);
                }

                var rows = new List<object>();
                const string sql = @"
SELECT
    e.ID AS employee_id,
    e.employee_number,
    e.first_name,
    e.middle_name,
    e.surname,
    CONCAT_WS(' ', e.first_name, NULLIF(e.middle_name, ''), e.surname) AS employee_name,
    e.personal_email,
    e.mobile_number,
    em.work_email,
    d.department_code,
    d.department_name,
    p.position_code,
    p.position_title,
    em.employment_type,
    em.employment_status,
    em.start_date,
    em.end_date,
    em.work_location,
    em.cost_centre
" + fromWhere + @"
ORDER BY e.surname, e.first_name, e.ID
LIMIT @take OFFSET @skip;";

                await using (var cmd = new MySqlCommand(sql, cn))
                {
                    cmd.Parameters.AddWithValue("@search", search);
                    cmd.Parameters.AddWithValue("@pattern", $"%{search}%");
                    cmd.Parameters.AddWithValue("@status", status);
                    cmd.Parameters.AddWithValue("@departmentId",
                        departmentId.HasValue ? departmentId.Value : DBNull.Value);
                    cmd.Parameters.AddWithValue("@take", pageSize);
                    cmd.Parameters.AddWithValue("@skip", (long)(page - 1) * pageSize);

                    await using var r = await cmd.ExecuteReaderAsync(ct);
                    while (await r.ReadAsync(ct))
                        rows.Add(ReadDirectoryRow(r));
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
            catch (Exception ex)
            {
                return ServerError(ex, "load employees");
            }
        }

        // GET api/hr/employees/123
        [HttpGet("employees/{id:long}")]
        [CompanyOperation("GET", "hr-management")]
        public async Task<IActionResult> Employee(long id, CancellationToken ct)
        {
            var accessError = ValidateAccess();
            if (accessError != null) return accessError;
            try
            {
                await using var cn = await OpenCompanyAsync(ct);
                const string sql = @"
SELECT e.*, em.ID AS employment_id, em.department_id, d.department_name,
 em.position_id, p.position_title, em.employment_type, em.employment_status,
 em.start_date, em.end_date, em.reporting_manager_employee_id, em.work_location,
 em.cost_centre, em.probation_end_date, em.work_email,
 b.bank_name, b.account_holder, b.account_number, b.branch_code, b.account_type
FROM tblbo_hr_employees e
LEFT JOIN tblbo_hr_employments em ON em.employee_id=e.ID AND em.is_primary=1
LEFT JOIN tblbo_hr_departments d ON d.ID=em.department_id
LEFT JOIN tblbo_hr_positions p ON p.ID=em.position_id
LEFT JOIN tblbo_hr_employee_bank_details b ON b.employee_id=e.ID
WHERE e.ID=@id LIMIT 1";
                await using var cmd = new MySqlCommand(sql, cn);
                cmd.Parameters.AddWithValue("@id", id);
                await using var r = await cmd.ExecuteReaderAsync(ct);
                if (!await r.ReadAsync(ct)) return NotFound(new { success = false, message = "Employee not found." });
                var data = new Dictionary<string, object?>();
                for (var i = 0; i < r.FieldCount; i++) data[r.GetName(i)] = r.IsDBNull(i) ? null : r.GetValue(i);
                return Ok(new { success = true, data });
            }
            catch (Exception ex) { return ServerError(ex, "load employee details"); }
        }

        // POST api/hr/employees
        [HttpPost("employees")]
        [CompanyOperation("POST", "hr-management", MaxBodyBytes = 65536)]
        public async Task<IActionResult> CreateEmployee([FromBody] EmployeeSaveDto dto, CancellationToken ct)
        {
            var accessError = ValidateAccess();
            if (accessError != null) return accessError;
            if (dto == null || string.IsNullOrWhiteSpace(dto.FirstName) || string.IsNullOrWhiteSpace(dto.Surname))
                return BadRequest(new { success = false, message = "First name and surname are required." });
            if (dto.DepartmentId <= 0 || dto.StartDate == default)
                return BadRequest(new { success = false, message = "Department and employment start date are required." });

            await using var cn = await OpenCompanyAsync(ct);
            await using var tx = await cn.BeginTransactionAsync(ct);
            try
            {
                var employeeNumber = string.IsNullOrWhiteSpace(dto.EmployeeNumber)
                    ? await NextEmployeeNumber(cn, tx, ct) : dto.EmployeeNumber.Trim();

                const string employeeSql = @"
INSERT INTO tblbo_hr_employees
(employee_number,first_name,middle_name,surname,preferred_name,date_of_birth,gender,identity_number,
 nationality,marital_status,mobile_number,alternative_number,personal_email,residential_address,
 emergency_contact_name,emergency_contact_number,emergency_contact_relationship,is_active)
VALUES
(@number,@first,@middle,@surname,@preferred,@dob,@gender,@identity,@nationality,@marital,@mobile,
 @alternative,@email,@address,@emergencyName,@emergencyNumber,@emergencyRelationship,1);
SELECT LAST_INSERT_ID();";
                long employeeId;
                await using (var cmd = new MySqlCommand(employeeSql, cn, (MySqlTransaction)tx))
                {
                    AddEmployeeParameters(cmd, dto, employeeNumber);
                    employeeId = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture);
                }
                await SaveEmployment(cn, (MySqlTransaction)tx, employeeId, dto, ct);
                await SaveBankDetails(cn, (MySqlTransaction)tx, employeeId, dto, ct);
                await tx.CommitAsync(ct);
                return Ok(new { success = true, message = "Employee created successfully.", data = new { id = employeeId, employeeNumber } });
            }
            catch (MySqlException ex) when (ex.Number == 1062)
            {
                await tx.RollbackAsync(ct);
                return Conflict(new { success = false, message = "Employee number, identity number or email already exists." });
            }
            catch (Exception ex)
            {
                await tx.RollbackAsync(ct);
                return ServerError(ex, "create employee");
            }
        }

        // PUT api/hr/employees/123
        [HttpPut("employees/{id:long}")]
        [CompanyOperation("PUT", "hr-management", MaxBodyBytes = 65536)]
        public async Task<IActionResult> UpdateEmployee(long id, [FromBody] EmployeeSaveDto dto, CancellationToken ct)
        {
            var accessError = ValidateAccess();
            if (accessError != null) return accessError;
            if (dto == null || string.IsNullOrWhiteSpace(dto.FirstName) || string.IsNullOrWhiteSpace(dto.Surname))
                return BadRequest(new { success = false, message = "First name and surname are required." });
            if (dto.DepartmentId <= 0 || dto.StartDate == default)
                return BadRequest(new { success = false, message = "Department and employment start date are required." });

            await using var cn = await OpenCompanyAsync(ct);
            await using var tx = await cn.BeginTransactionAsync(ct);
            try
            {
                const string sql = @"
UPDATE tblbo_hr_employees SET first_name=@first,middle_name=@middle,surname=@surname,
 preferred_name=@preferred,date_of_birth=@dob,gender=@gender,identity_number=@identity,
 nationality=@nationality,marital_status=@marital,mobile_number=@mobile,alternative_number=@alternative,
 personal_email=@email,residential_address=@address,emergency_contact_name=@emergencyName,
 emergency_contact_number=@emergencyNumber,emergency_contact_relationship=@emergencyRelationship
WHERE ID=@id";
                await using (var cmd = new MySqlCommand(sql, cn, (MySqlTransaction)tx))
                {
                    AddEmployeeParameters(cmd, dto, dto.EmployeeNumber ?? "");
                    cmd.Parameters.AddWithValue("@id", id);
                    if (await cmd.ExecuteNonQueryAsync(ct) == 0)
                    {
                        await tx.RollbackAsync(ct);
                        return NotFound(new { success = false, message = "Employee not found." });
                    }
                }
                await SaveEmployment(cn, (MySqlTransaction)tx, id, dto, ct);
                await SaveBankDetails(cn, (MySqlTransaction)tx, id, dto, ct);
                await tx.CommitAsync(ct);
                return Ok(new { success = true, message = "Employee updated successfully." });
            }
            catch (MySqlException ex) when (ex.Number == 1062)
            {
                await tx.RollbackAsync(ct);
                return Conflict(new { success = false, message = "Identity number or email is already assigned to another employee." });
            }
            catch (Exception ex)
            {
                await tx.RollbackAsync(ct);
                return ServerError(ex, "update employee");
            }
        }

        // GET api/hr/departments
        [HttpGet("departments")]
        [CompanyOperation("GET", "hr-management", "activeOnly")]
        public async Task<IActionResult> Departments([FromQuery] bool activeOnly = true, CancellationToken ct = default)
        {
            var accessError = ValidateAccess();
            if (accessError != null) return accessError;
            try
            {
                var rows = new List<object>();
                await using var cn = await OpenCompanyAsync(ct);
                const string sql = @"SELECT d.ID,d.department_code,d.department_name,d.department_head_employee_id,d.description,d.is_active,
 (SELECT COUNT(*) FROM tblbo_hr_employments e WHERE e.department_id=d.ID AND e.is_primary=1 AND e.employment_status='Active') AS employee_count
 FROM tblbo_hr_departments d WHERE (@active=0 OR d.is_active=1) ORDER BY d.department_name";
                await using var cmd = new MySqlCommand(sql, cn); cmd.Parameters.AddWithValue("@active", activeOnly ? 1 : 0);
                await using var r = await cmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct)) rows.Add(new
                {
                    id = r.GetInt64("ID"),
                    code = r["department_code"].ToString(),
                    name = r["department_name"].ToString(),
                    headEmployeeId = r.IsDBNull(r.GetOrdinal("department_head_employee_id")) ? (long?)null : r.GetInt64("department_head_employee_id"),
                    description = r["description"]?.ToString(),
                    isActive = Convert.ToBoolean(r["is_active"]),
                    employeeCount = Convert.ToInt32(r["employee_count"])
                });
                return Ok(new { success = true, data = rows });
            }
            catch (Exception ex) { return ServerError(ex, "load departments"); }
        }

        // POST api/hr/departments
        [HttpPost("departments")]
        [CompanyOperation("POST", "hr-management", MaxBodyBytes = 65536)]
        public async Task<IActionResult> CreateDepartment([FromBody] DepartmentSaveDto dto, CancellationToken ct)
        {
            var accessError = ValidateAccess();
            if (accessError != null) return accessError;
            if (dto == null || string.IsNullOrWhiteSpace(dto.Code) || string.IsNullOrWhiteSpace(dto.Name))
                return BadRequest(new { success = false, message = "Department code and name are required." });
            try
            {
                await using var cn = await OpenCompanyAsync(ct);
                const string sql = @"INSERT INTO tblbo_hr_departments(department_code,department_name,description,is_active)
VALUES(@code,@name,@description,@active)";
                await using var cmd = new MySqlCommand(sql, cn);
                cmd.Parameters.AddWithValue("@code", dto.Code.Trim()); cmd.Parameters.AddWithValue("@name", dto.Name.Trim());
                cmd.Parameters.AddWithValue("@description", (object?)dto.Description ?? DBNull.Value); cmd.Parameters.AddWithValue("@active", dto.IsActive);
                await cmd.ExecuteNonQueryAsync(ct);
                return Ok(new { success = true, message = "Department created successfully.", id = cmd.LastInsertedId });
            }
            catch (MySqlException ex) when (ex.Number == 1062) { return Conflict(new { success = false, message = "Department code or name already exists." }); }
            catch (Exception ex) { return ServerError(ex, "save department"); }
        }

        // GET api/hr/positions?departmentId=1
        [HttpGet("positions")]
        [CompanyOperation("GET", "hr-management", "departmentId", "activeOnly")]
        public async Task<IActionResult> Positions([FromQuery] long? departmentId = null, [FromQuery] bool activeOnly = true, CancellationToken ct = default)
        {
            var accessError = ValidateAccess();
            if (accessError != null) return accessError;
            try
            {
                var rows = new List<object>();
                await using var cn = await OpenCompanyAsync(ct);
                const string sql = @"SELECT p.ID,p.position_code,p.department_id,d.department_name,p.position_title,p.description,p.is_active
FROM tblbo_hr_positions p INNER JOIN tblbo_hr_departments d ON d.ID=p.department_id
WHERE (@departmentId IS NULL OR p.department_id=@departmentId) AND (@active=0 OR p.is_active=1)
ORDER BY d.department_name,p.position_title";
                await using var cmd = new MySqlCommand(sql, cn);
                cmd.Parameters.AddWithValue("@departmentId", departmentId.HasValue ? departmentId.Value : DBNull.Value);
                cmd.Parameters.AddWithValue("@active", activeOnly ? 1 : 0);
                await using var r = await cmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct)) rows.Add(new
                {
                    id = r.GetInt64("ID"),
                    code = r["position_code"].ToString(),
                    departmentId = r.GetInt64("department_id"),
                    departmentName = r["department_name"].ToString(),
                    title = r["position_title"].ToString(),
                    description = r["description"]?.ToString(),
                    isActive = Convert.ToBoolean(r["is_active"])
                });
                return Ok(new { success = true, data = rows });
            }
            catch (Exception ex) { return ServerError(ex, "load positions"); }
        }

        // POST api/hr/positions
        [HttpPost("positions")]
        [CompanyOperation("POST", "hr-management", MaxBodyBytes = 65536)]
        public async Task<IActionResult> CreatePosition([FromBody] PositionSaveDto dto, CancellationToken ct)
        {
            var accessError = ValidateAccess();
            if (accessError != null) return accessError;
            if (dto == null || string.IsNullOrWhiteSpace(dto.Code) || string.IsNullOrWhiteSpace(dto.Title) || dto.DepartmentId <= 0)
                return BadRequest(new { success = false, message = "Position code, title and department are required." });
            try
            {
                await using var cn = await OpenCompanyAsync(ct);
                const string sql = @"INSERT INTO tblbo_hr_positions(position_code,department_id,position_title,description,is_active)
VALUES(@code,@department,@title,@description,@active)";
                await using var cmd = new MySqlCommand(sql, cn);
                cmd.Parameters.AddWithValue("@code", dto.Code.Trim()); cmd.Parameters.AddWithValue("@department", dto.DepartmentId);
                cmd.Parameters.AddWithValue("@title", dto.Title.Trim()); cmd.Parameters.AddWithValue("@description", (object?)dto.Description ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@active", dto.IsActive);
                await cmd.ExecuteNonQueryAsync(ct);
                return Ok(new { success = true, message = "Position created successfully.", id = cmd.LastInsertedId });
            }
            catch (MySqlException ex) when (ex.Number == 1062) { return Conflict(new { success = false, message = "Position code or title already exists in this department." }); }
            catch (Exception ex) { return ServerError(ex, "save position"); }
        }


        // Employee document storage is kept outside wwwroot in one fixed HR folder.
        private string GetDocumentStorageRoot()
        {
            // Store HR documents under the application data folder.
            // The database name is not selected from request headers.
            return Path.Combine(
                _environment.ContentRootPath,
                "App_Data",
                "HRDocuments",
                Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Scope!.Company.ToString()))));
        }

        private static readonly HashSet<string> AllowedDocumentExtensions =
            new(StringComparer.OrdinalIgnoreCase)
            { ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".jpg", ".jpeg", ".png" };

        private const long MaxEmployeeDocumentBytes = 15 * 1024 * 1024;

        // GET api/hr/employees/123/documents
        [HttpGet("employees/{employeeId:long}/documents")]
        [CompanyOperation("GET", "hr-management")]
        public Task<IActionResult> EmployeeDocuments(long employeeId, CancellationToken ct)
            => GetDocuments(employeeId, ct);

        // GET api/hr/documents?employeeId=123 (omit employeeId to list all documents)
        [HttpGet("documents")]
        [CompanyOperation("GET", "hr-management", "employeeId")]
        public async Task<IActionResult> GetDocuments([FromQuery] long? employeeId = null, CancellationToken ct = default)
        {
            var accessError = ValidateAccess();
            if (accessError != null) return accessError;
            try
            {
                await using var cn = await OpenCompanyAsync(ct);

                const string sql = @"
SELECT doc.ID,doc.employee_id,doc.document_name,doc.document_type,doc.file_name,
       doc.mime_type,doc.file_size_bytes,doc.uploaded_at,doc.expiry_date,
       CASE
           WHEN doc.document_status='Archived' THEN 'Archived'
           WHEN doc.expiry_date IS NOT NULL AND doc.expiry_date < CURDATE() THEN 'Expired'
           WHEN doc.expiry_date IS NOT NULL AND doc.expiry_date <= DATE_ADD(CURDATE(), INTERVAL 30 DAY) THEN 'Expiring'
           ELSE 'Current'
       END AS document_status,
       doc.notes,e.employee_number,
       CONCAT_WS(' ',e.first_name,NULLIF(e.middle_name,''),e.surname) AS employee_name
FROM tblbo_hr_employee_documents doc
INNER JOIN tblbo_hr_employees e ON e.ID=doc.employee_id
WHERE (@employeeId IS NULL OR doc.employee_id=@employeeId)
ORDER BY doc.uploaded_at DESC,doc.ID DESC";

                var rows = new List<object>();
                await using var cmd = new MySqlCommand(sql, cn);
                cmd.Parameters.AddWithValue("@employeeId",
                    employeeId.HasValue ? employeeId.Value : DBNull.Value);

                await using var reader = await cmd.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                {
                    rows.Add(new
                    {
                        id = reader.GetInt64("ID"),
                        employeeId = reader.GetInt64("employee_id"),
                        employeeNumber = reader["employee_number"]?.ToString(),
                        employeeName = reader["employee_name"]?.ToString(),
                        documentName = reader["document_name"]?.ToString(),
                        documentType = reader["document_type"]?.ToString(),
                        fileName = reader["file_name"]?.ToString(),
                        mimeType = reader["mime_type"]?.ToString(),
                        fileSizeBytes = reader.IsDBNull(reader.GetOrdinal("file_size_bytes"))
                            ? (long?)null : reader.GetInt64("file_size_bytes"),
                        uploadedAt = reader["uploaded_at"],
                        expiryDate = reader["expiry_date"] == DBNull.Value ? null : reader["expiry_date"],
                        documentStatus = reader["document_status"]?.ToString(),
                        notes = reader["notes"]?.ToString()
                    });
                }

                return Ok(new { success = true, data = rows });
            }
            catch (Exception ex) { return ServerError(ex, "load employee documents"); }
        }

        // POST api/hr/employees/123/documents (multipart/form-data)
        [HttpPost("employees/{employeeId:long}/documents")]
        [CompanyOperation("POST", "hr-management", MaxBodyBytes = 16 * 1024 * 1024)]
        [Consumes("multipart/form-data")]
        [RequestSizeLimit(MaxEmployeeDocumentBytes + 1024 * 1024)]
        public async Task<IActionResult> UploadEmployeeDocument(
            long employeeId, [FromForm] EmployeeDocumentUploadDto dto, CancellationToken ct)
        {
            var accessError = ValidateAccess();
            if (accessError != null) return accessError;
            if (dto == null || dto.File == null || dto.File.Length == 0)
                return BadRequest(new { success = false, message = "Please select a document to upload." });

            if (string.IsNullOrWhiteSpace(dto.DocumentName) ||
                string.IsNullOrWhiteSpace(dto.DocumentType))
                return BadRequest(new { success = false, message = "Document name and document type are required." });

            if (dto.File.Length > MaxEmployeeDocumentBytes)
                return BadRequest(new { success = false, message = "The maximum document size is 15 MB." });

            var originalName = Path.GetFileName(dto.File.FileName);
            var extension = Path.GetExtension(originalName);
            if (string.IsNullOrWhiteSpace(extension) || !AllowedDocumentExtensions.Contains(extension))
                return BadRequest(new { success = false, message = "Unsupported file type. Upload PDF, Word, Excel or image documents." });

            string? savedPath = null;
            try
            {
                await using var cn = await OpenCompanyAsync(ct);

                await using (var employeeCheck = new MySqlCommand(
                    "SELECT COUNT(*) FROM tblbo_hr_employees WHERE ID=@id", cn))
                {
                    employeeCheck.Parameters.AddWithValue("@id", employeeId);
                    if (Convert.ToInt32(await employeeCheck.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture) == 0)
                        return NotFound(new { success = false, message = "Employee not found." });
                }

                var storageRoot = GetDocumentStorageRoot();
                var employeeFolder = Path.Combine(storageRoot, employeeId.ToString(CultureInfo.InvariantCulture));
                Directory.CreateDirectory(employeeFolder);

                // Use a generated physical filename; the original file name is retained as document metadata.
                var storedFileName = $"{Guid.NewGuid():N}{extension.ToLowerInvariant()}";
                savedPath = Path.Combine(employeeFolder, storedFileName);

                await using (var output = new FileStream(
                    savedPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                    81920, FileOptions.Asynchronous | FileOptions.SequentialScan))
                {
                    await dto.File.CopyToAsync(output, ct);
                }

                var relativePath = Path.GetRelativePath(storageRoot, savedPath)
                    .Replace(Path.DirectorySeparatorChar, '/');

                const string insertSql = @"
INSERT INTO tblbo_hr_employee_documents
(employee_id,document_name,document_type,file_name,file_path,mime_type,file_size_bytes,
 expiry_date,document_status,notes)
VALUES
(@employee,@name,@type,@fileName,@path,@mime,@size,@expiry,'Current',@notes);
SELECT LAST_INSERT_ID();";

                await using var cmd = new MySqlCommand(insertSql, cn);
                cmd.Parameters.AddWithValue("@employee", employeeId);
                cmd.Parameters.AddWithValue("@name", dto.DocumentName.Trim());
                cmd.Parameters.AddWithValue("@type", dto.DocumentType.Trim());
                cmd.Parameters.AddWithValue("@fileName", storedFileName);
                cmd.Parameters.AddWithValue("@path", relativePath);
                cmd.Parameters.AddWithValue("@mime",
                    string.IsNullOrWhiteSpace(dto.File.ContentType) ? DBNull.Value : dto.File.ContentType);
                cmd.Parameters.AddWithValue("@size", dto.File.Length);
                cmd.Parameters.AddWithValue("@expiry",
                    dto.ExpiryDate.HasValue ? dto.ExpiryDate.Value.Date : DBNull.Value);
                cmd.Parameters.AddWithValue("@notes",
                    string.IsNullOrWhiteSpace(dto.Notes) ? DBNull.Value : dto.Notes.Trim());

                var documentId = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture);
                return Ok(new
                {
                    success = true,
                    message = "Employee document uploaded successfully.",
                    data = new { id = documentId, employeeId, documentName = dto.DocumentName.Trim() }
                });
            }
            catch (Exception ex)
            {
                if (!string.IsNullOrWhiteSpace(savedPath) && System.IO.File.Exists(savedPath))
                {
                    try { System.IO.File.Delete(savedPath); } catch { /* preserve the original API error */ }
                }
                return ServerError(ex, "upload employee document");
            }
        }

        // GET api/hr/documents/123/download
        [HttpGet("documents/{documentId:long}/download")]
        [CompanyOperation("GET", "hr-management")]
        public async Task<IActionResult> DownloadEmployeeDocument(long documentId, CancellationToken ct)
        {
            var accessError = ValidateAccess();
            if (accessError != null) return accessError;
            try
            {
                await using var cn = await OpenCompanyAsync(ct);

                const string sql = @"
SELECT employee_id,document_name,file_name,file_path,mime_type
FROM tblbo_hr_employee_documents WHERE ID=@id LIMIT 1";
                await using var cmd = new MySqlCommand(sql, cn);
                cmd.Parameters.AddWithValue("@id", documentId);

                string relativePath, displayName, mimeType;
                long employeeId;
                await using (var reader = await cmd.ExecuteReaderAsync(ct))
                {
                    if (!await reader.ReadAsync(ct))
                        return NotFound(new { success = false, message = "Document not found." });

                    employeeId = reader.GetInt64("employee_id");
                    relativePath = reader["file_path"]?.ToString() ?? "";
                    displayName = reader["document_name"]?.ToString() ?? "employee-document";
                    mimeType = reader["mime_type"]?.ToString() ?? "application/octet-stream";
                }

                var storageRoot = GetDocumentStorageRoot();
                var fullPath = Path.GetFullPath(Path.Combine(
                    storageRoot, relativePath.Replace('/', Path.DirectorySeparatorChar)));
                var rootWithSeparator = Path.GetFullPath(storageRoot) + Path.DirectorySeparatorChar;

                if (!fullPath.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase))
                    return BadRequest(new { success = false, message = "Invalid document storage path." });

                if (!System.IO.File.Exists(fullPath))
                    return NotFound(new { success = false, message = "The stored document file could not be found." });

                var extension = Path.GetExtension(fullPath);
                var downloadName = Path.GetFileNameWithoutExtension(displayName);
                if (string.IsNullOrWhiteSpace(downloadName)) downloadName = "employee-document";
                downloadName = downloadName + extension;

                var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                return File(stream, "application/octet-stream", downloadName);
            }
            catch (Exception ex) { return ServerError(ex, "download employee document"); }
        }

        // POST api/hr/documents/123/archive
        [HttpPost("documents/{documentId:long}/archive")]
        [CompanyOperation("POST", "hr-management")]
        public async Task<IActionResult> ArchiveEmployeeDocument(long documentId, CancellationToken ct)
        {
            var accessError = ValidateAccess();
            if (accessError != null) return accessError;
            try
            {
                await using var cn = await OpenCompanyAsync(ct);
                const string sql = @"UPDATE tblbo_hr_employee_documents
SET document_status='Archived' WHERE ID=@id AND document_status<>'Archived'";
                await using var cmd = new MySqlCommand(sql, cn);
                cmd.Parameters.AddWithValue("@id", documentId);
                var changed = await cmd.ExecuteNonQueryAsync(ct);
                if (changed == 0)
                    return NotFound(new { success = false, message = "Document not found or already archived." });

                return Ok(new { success = true, message = "Document archived successfully." });
            }
            catch (Exception ex) { return ServerError(ex, "archive employee document"); }
        }

        private static object ReadDirectoryRow(MySqlDataReader r) => new
        {
            id = Convert.ToInt64(r["employee_id"]),
            employeeNumber = r["employee_number"]?.ToString(),
            firstName = r["first_name"]?.ToString(),
            middleName = r["middle_name"]?.ToString(),
            surname = r["surname"]?.ToString(),
            employeeName = r["employee_name"]?.ToString(),
            personalEmail = r["personal_email"]?.ToString(),
            mobileNumber = r["mobile_number"]?.ToString(),
            workEmail = r["work_email"]?.ToString(),
            departmentCode = r["department_code"]?.ToString(),
            departmentName = r["department_name"]?.ToString(),
            positionCode = r["position_code"]?.ToString(),
            positionTitle = r["position_title"]?.ToString(),
            employmentType = r["employment_type"]?.ToString(),
            employmentStatus = r["employment_status"]?.ToString(),
            startDate = r["start_date"] == DBNull.Value ? null : r["start_date"],
            endDate = r["end_date"] == DBNull.Value ? null : r["end_date"],
            workLocation = r["work_location"]?.ToString(),
            costCentre = r["cost_centre"]?.ToString()
        };

        private static async Task<string> NextEmployeeNumber(MySqlConnection cn, MySqlTransaction tx, CancellationToken ct)
        {
            const string sql = @"SELECT COALESCE(MAX(CAST(SUBSTRING(employee_number,4) AS UNSIGNED)),0)+1
FROM tblbo_hr_employees WHERE employee_number REGEXP '^EMP[0-9]+$'";
            await using var cmd = new MySqlCommand(sql, cn, tx);
            var next = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture);
            return "EMP" + next.ToString("D6", CultureInfo.InvariantCulture);
        }

        private static void AddEmployeeParameters(MySqlCommand cmd, EmployeeSaveDto d, string number)
        {
            cmd.Parameters.AddWithValue("@number", string.IsNullOrWhiteSpace(number) ? DBNull.Value : number);
            cmd.Parameters.AddWithValue("@first", d.FirstName.Trim()); cmd.Parameters.AddWithValue("@middle", (object?)d.MiddleName ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@surname", d.Surname.Trim()); cmd.Parameters.AddWithValue("@preferred", (object?)d.PreferredName ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@dob", d.DateOfBirth.HasValue ? d.DateOfBirth.Value.Date : DBNull.Value);
            cmd.Parameters.AddWithValue("@gender", (object?)d.Gender ?? DBNull.Value); cmd.Parameters.AddWithValue("@identity", (object?)d.IdentityNumber ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@nationality", (object?)d.Nationality ?? DBNull.Value); cmd.Parameters.AddWithValue("@marital", (object?)d.MaritalStatus ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@mobile", (object?)d.MobileNumber ?? DBNull.Value); cmd.Parameters.AddWithValue("@alternative", (object?)d.AlternativeNumber ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@email", (object?)d.PersonalEmail ?? DBNull.Value); cmd.Parameters.AddWithValue("@address", (object?)d.ResidentialAddress ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@emergencyName", (object?)d.EmergencyContactName ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@emergencyNumber", (object?)d.EmergencyContactNumber ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@emergencyRelationship", (object?)d.EmergencyContactRelationship ?? DBNull.Value);
        }

        private static async Task SaveBankDetails(MySqlConnection cn, MySqlTransaction tx, long employeeId, EmployeeSaveDto d, CancellationToken ct)
        {
            bool hasAny = new[] { d.BankName, d.AccountHolder, d.AccountNumber, d.BranchCode, d.AccountType }
                .Any(x => !string.IsNullOrWhiteSpace(x));

            if (!hasAny)
            {
                await using var delete = new MySqlCommand(
                    "DELETE FROM tblbo_hr_employee_bank_details WHERE employee_id=@employee", cn, tx);
                delete.Parameters.AddWithValue("@employee", employeeId);
                await delete.ExecuteNonQueryAsync(ct);
                return;
            }

            const string sql = @"
INSERT INTO tblbo_hr_employee_bank_details
(employee_id,bank_name,account_holder,account_number,branch_code,account_type)
VALUES (@employee,@bank,@holder,@account,@branch,@type)
ON DUPLICATE KEY UPDATE bank_name=VALUES(bank_name),account_holder=VALUES(account_holder),
 account_number=VALUES(account_number),branch_code=VALUES(branch_code),account_type=VALUES(account_type),
 updated_at=CURRENT_TIMESTAMP";
            await using var cmd = new MySqlCommand(sql, cn, tx);
            cmd.Parameters.AddWithValue("@employee", employeeId);
            cmd.Parameters.AddWithValue("@bank", DbText(d.BankName));
            cmd.Parameters.AddWithValue("@holder", DbText(d.AccountHolder));
            cmd.Parameters.AddWithValue("@account", DbText(d.AccountNumber));
            cmd.Parameters.AddWithValue("@branch", DbText(d.BranchCode));
            cmd.Parameters.AddWithValue("@type", DbText(d.AccountType));
            await cmd.ExecuteNonQueryAsync(ct);
        }

        private static object DbText(string? value) =>
            string.IsNullOrWhiteSpace(value) ? DBNull.Value : value.Trim();

        private static async Task SaveEmployment(MySqlConnection cn, MySqlTransaction tx, long employeeId, EmployeeSaveDto d, CancellationToken ct)
        {
            const string sql = @"
INSERT INTO tblbo_hr_employments
(employee_id,department_id,position_id,employment_type,employment_status,start_date,end_date,
 reporting_manager_employee_id,work_location,cost_centre,probation_end_date,work_email,is_primary)
VALUES
(@employee,@department,@position,@type,@status,@start,@end,@manager,@location,@costCentre,@probation,@workEmail,1)
ON DUPLICATE KEY UPDATE department_id=VALUES(department_id),position_id=VALUES(position_id),
 employment_type=VALUES(employment_type),employment_status=VALUES(employment_status),
 start_date=VALUES(start_date),end_date=VALUES(end_date),reporting_manager_employee_id=VALUES(reporting_manager_employee_id),
 work_location=VALUES(work_location),cost_centre=VALUES(cost_centre),probation_end_date=VALUES(probation_end_date),work_email=VALUES(work_email)";
            // Existing primary employment is updated explicitly; the unique work-email key is not used as an employee key.
            const string updateExisting = @"UPDATE tblbo_hr_employments SET department_id=@department,position_id=@position,
 employment_type=@type,employment_status=@status,start_date=@start,end_date=@end,
 reporting_manager_employee_id=@manager,work_location=@location,cost_centre=@costCentre,
 probation_end_date=@probation,work_email=@workEmail WHERE employee_id=@employee AND is_primary=1";
            await using var update = new MySqlCommand(updateExisting, cn, tx);
            AddEmploymentParameters(update, employeeId, d);
            await using (var exists = new MySqlCommand(
                "SELECT COUNT(*) FROM tblbo_hr_employments WHERE employee_id=@employee AND is_primary=1", cn, tx))
            {
                exists.Parameters.AddWithValue("@employee", employeeId);
                var hasPrimary = Convert.ToInt32(await exists.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture) > 0;
                if (hasPrimary)
                {
                    await update.ExecuteNonQueryAsync(ct);
                }
                else
                {
                    await using var insert = new MySqlCommand(sql, cn, tx);
                    AddEmploymentParameters(insert, employeeId, d);
                    await insert.ExecuteNonQueryAsync(ct);
                }
            }
        }

        private static void AddEmploymentParameters(MySqlCommand cmd, long employeeId, EmployeeSaveDto d)
        {
            cmd.Parameters.AddWithValue("@employee", employeeId); cmd.Parameters.AddWithValue("@department", d.DepartmentId);
            cmd.Parameters.AddWithValue("@position", d.PositionId.HasValue ? d.PositionId.Value : DBNull.Value);
            cmd.Parameters.AddWithValue("@type", string.IsNullOrWhiteSpace(d.EmploymentType) ? "Permanent" : d.EmploymentType);
            cmd.Parameters.AddWithValue("@status", string.IsNullOrWhiteSpace(d.EmploymentStatus) ? "Active" : d.EmploymentStatus);
            cmd.Parameters.AddWithValue("@start", d.StartDate.Date); cmd.Parameters.AddWithValue("@end", d.EndDate.HasValue ? d.EndDate.Value.Date : DBNull.Value);
            cmd.Parameters.AddWithValue("@manager", d.ReportingManagerEmployeeId.HasValue ? d.ReportingManagerEmployeeId.Value : DBNull.Value);
            cmd.Parameters.AddWithValue("@location", (object?)d.WorkLocation ?? DBNull.Value); cmd.Parameters.AddWithValue("@costCentre", (object?)d.CostCentre ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@probation", d.ProbationEndDate.HasValue ? d.ProbationEndDate.Value.Date : DBNull.Value);
            cmd.Parameters.AddWithValue("@workEmail", (object?)d.WorkEmail ?? DBNull.Value);
        }
    }

    public sealed class EmployeeSaveDto
    {
        public string? EmployeeNumber { get; set; }
        public string FirstName { get; set; } = "";
        public string? MiddleName { get; set; }
        public string Surname { get; set; } = "";
        public string? PreferredName { get; set; }
        public DateTime? DateOfBirth { get; set; }
        public string? Gender { get; set; }
        public string? IdentityNumber { get; set; }
        public string? Nationality { get; set; }
        public string? MaritalStatus { get; set; }
        public string? MobileNumber { get; set; }
        public string? AlternativeNumber { get; set; }
        public string? PersonalEmail { get; set; }
        public string? ResidentialAddress { get; set; }
        public string? EmergencyContactName { get; set; }
        public string? EmergencyContactNumber { get; set; }
        public string? EmergencyContactRelationship { get; set; }
        public long DepartmentId { get; set; }
        public long? PositionId { get; set; }
        public string? EmploymentType { get; set; } = "Permanent";
        public string? EmploymentStatus { get; set; } = "Active";
        public DateTime StartDate { get; set; }
        public DateTime? EndDate { get; set; }
        public long? ReportingManagerEmployeeId { get; set; }
        public string? WorkLocation { get; set; }
        public string? CostCentre { get; set; }
        public DateTime? ProbationEndDate { get; set; }
        public string? WorkEmail { get; set; }
        public string? BankName { get; set; }
        public string? AccountHolder { get; set; }
        public string? AccountNumber { get; set; }
        public string? BranchCode { get; set; }
        public string? AccountType { get; set; }
    }
    public sealed class DepartmentSaveDto
    {
        public string Code { get; set; } = "";
        public string Name { get; set; } = "";
        public string? Description { get; set; }
        public bool IsActive { get; set; } = true;
    }
    public sealed class EmployeeDocumentUploadDto
    {
        public string DocumentName { get; set; } = "";
        public string DocumentType { get; set; } = "";
        public DateTime? ExpiryDate { get; set; }
        public string? Notes { get; set; }
        public IFormFile? File { get; set; }
    }
    public sealed class PositionSaveDto
    {
        public string Code { get; set; } = "";
        public long DepartmentId { get; set; }
        public string Title { get; set; } = "";
        public string? Description { get; set; }
        public bool IsActive { get; set; } = true;
    }
}
