using LegendSystems.API.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using MySqlConnector;
using System.Data;
using System.Text;
using System.Text.Json;

namespace LegendSystems.API.Controllers
{
    [ApiController]
    [Route("api/payroll")]
    [Authorize]
    public sealed class PayrollController : ControllerBase, IAsyncActionFilter
    {
        private readonly ILogger<PayrollController> _logger;

        public PayrollController(
            ILogger<PayrollController> logger)
        {
            _logger = logger;
        }

        [NonAction]
        public async Task OnActionExecutionAsync(
            ActionExecutingContext context,
            ActionExecutionDelegate next)
        {
            if (Scope is not { ErpAdministrator: true })
            {
                context.Result = new ForbidResult();
                return;
            }
            await next();
        }

        private CompanyScope? Scope => HttpContext.Items[OperationalCompanySessions.ScopeItem] as CompanyScope;

        private Task<MySqlConnection> OpenConnectionAsync(CancellationToken ct) =>
            CompanyOperationalConnection.OpenAsync(HttpContext,
                () => throw new InvalidOperationException("A central company session is required."), ct);

        private IActionResult ServerError(Exception ex, string operation)
        {
            _logger.LogError(ex, "Payroll API error during {Operation}.", operation);
            return StatusCode(500, new
            {
                success = false,
                message = $"Unable to {operation}. Check the API log for details."
            });
        }

        private string CurrentUser => Scope?.Username ?? throw new InvalidOperationException("A central company session is required.");

        // GET api/payroll/dashboard
        [HttpGet("dashboard")]
        [CompanyOperation("GET", "payroll-management")]
        public async Task<IActionResult> Dashboard(CancellationToken ct)
        {
            const string sql = @"
SELECT
    (SELECT COUNT(*) FROM tblbo_hr_employees e
        INNER JOIN tblbo_hr_employments em ON em.employee_id=e.ID
        WHERE em.is_primary=1 AND em.employment_status='Active' AND e.is_active=1) AS activeEmployees,
    (SELECT COUNT(*) FROM tblbo_payroll_runs
        WHERE run_status='Pending Approval') AS pendingRuns,
    (SELECT COUNT(*) FROM tblbo_payroll_runs
        WHERE run_status='Processed'
          AND YEAR(created_at)=YEAR(CURDATE())
          AND MONTH(created_at)=MONTH(CURDATE())) AS processedRuns,
    (SELECT COALESCE(SUM(gross_total),0) FROM tblbo_payroll_runs
        WHERE run_status IN ('Approved','Processed')
          AND period_id IN (SELECT ID FROM tblbo_payroll_periods
              WHERE period_start <= CURDATE() AND period_end >= CURDATE())) AS grossTotal,
    (SELECT COALESCE(SUM(net_total),0) FROM tblbo_payroll_runs
        WHERE run_status IN ('Approved','Processed')
          AND period_id IN (SELECT ID FROM tblbo_payroll_periods
              WHERE period_start <= CURDATE() AND period_end >= CURDATE())) AS netTotal;";

            try
            {
                await using var cn = await OpenConnectionAsync(ct);
                await using var cmd = new MySqlCommand(sql, cn);
                await using var r = await cmd.ExecuteReaderAsync(ct);
                await r.ReadAsync(ct);

                return Ok(new
                {
                    success = true,
                    data = new
                    {
                        activeEmployees = Convert.ToInt32(r["activeEmployees"]),
                        pendingRuns = Convert.ToInt32(r["pendingRuns"]),
                        processedRuns = Convert.ToInt32(r["processedRuns"]),
                        grossTotal = Convert.ToDecimal(r["grossTotal"]),
                        netTotal = Convert.ToDecimal(r["netTotal"])
                    }
                });
            }
            catch (Exception ex) { return ServerError(ex, "load payroll dashboard"); }
        }

        // GET api/payroll/employees?search=
        // Employee list is sourced from the HR employee directory, not sample names.
        [HttpGet("employees")]
        [CompanyOperation("GET", "payroll-management", "search", "activeOnly")]
        public async Task<IActionResult> Employees(
            [FromQuery] string search = "",
            [FromQuery] bool activeOnly = true,
            CancellationToken ct = default)
        {
            const string sql = @"
SELECT
    e.ID AS employeeId,
    e.employee_number AS employeeNumber,
    CONCAT_WS(' ', e.first_name, NULLIF(e.middle_name,''), e.surname) AS employeeName,
    d.department_name AS departmentName,
    p.position_title AS positionTitle,
    em.employment_status AS employmentStatus,
    em.start_date AS startDate
FROM tblbo_hr_employees e
LEFT JOIN tblbo_hr_employments em
    ON em.employee_id=e.ID AND em.is_primary=1
LEFT JOIN tblbo_hr_departments d ON d.ID=em.department_id
LEFT JOIN tblbo_hr_positions p ON p.ID=em.position_id
WHERE
    (@ActiveOnly=0 OR (e.is_active=1 AND em.employment_status='Active'))
    AND (@Search='' OR e.employee_number LIKE @LikeSearch
         OR e.first_name LIKE @LikeSearch OR e.middle_name LIKE @LikeSearch
         OR e.surname LIKE @LikeSearch
         OR CONCAT_WS(' ',e.first_name,NULLIF(e.middle_name,''),e.surname) LIKE @LikeSearch)
ORDER BY e.surname,e.first_name;";

            try
            {
                await using var cn = await OpenConnectionAsync(ct);
                await using var cmd = new MySqlCommand(sql, cn);
                cmd.Parameters.AddWithValue("@ActiveOnly", activeOnly ? 1 : 0);
                cmd.Parameters.AddWithValue("@Search", search.Trim());
                cmd.Parameters.AddWithValue("@LikeSearch", "%" + search.Trim() + "%");

                var data = new List<object>();
                await using var r = await cmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                {
                    data.Add(new
                    {
                        employeeId = Convert.ToInt64(r["employeeId"]),
                        employeeNumber = r["employeeNumber"]?.ToString(),
                        employeeName = r["employeeName"]?.ToString(),
                        departmentName = r["departmentName"] == DBNull.Value ? null : r["departmentName"].ToString(),
                        positionTitle = r["positionTitle"] == DBNull.Value ? null : r["positionTitle"].ToString(),
                        employmentStatus = r["employmentStatus"] == DBNull.Value ? null : r["employmentStatus"].ToString(),
                        startDate = r["startDate"] == DBNull.Value ? null : Convert.ToDateTime(r["startDate"]).ToString("yyyy-MM-dd")
                    });
                }

                return Ok(new { success = true, data });
            }
            catch (Exception ex) { return ServerError(ex, "load payroll employees"); }
        }

        // GET api/payroll/employee-payroll
        [HttpGet("employee-payroll")]
        [CompanyOperation("GET", "payroll-management", "search", "frequency")]
        public async Task<IActionResult> EmployeePayroll(
            [FromQuery] string search = "",
            [FromQuery] string frequency = "",
            CancellationToken ct = default)
        {
            const string sql = @"
SELECT
    e.ID AS employeeId,
    e.employee_number AS employeeNumber,
    CONCAT_WS(' ',e.first_name,NULLIF(e.middle_name,''),e.surname) AS employeeName,
    d.department_name AS departmentName,
    p.position_title AS positionTitle,
    s.ID AS salaryRecordId,
    s.pay_frequency AS payFrequency,
    s.basic_salary AS basicSalary,
    s.effective_from AS effectiveFrom,
    s.effective_to AS effectiveTo,
    s.record_status AS recordStatus,
    COALESCE((
        SELECT SUM(CASE
            WHEN c.component_category='Earning' AND ec.is_active=1
            THEN CASE ec.calculation_method
                WHEN 'Percentage' THEN s.basic_salary * ec.amount_or_rate / 100
                ELSE ec.amount_or_rate
            END
            ELSE 0 END)
        FROM tblbo_payroll_employee_components ec
        INNER JOIN tblbo_payroll_components c ON c.ID=ec.component_id
        WHERE ec.employee_id=e.ID AND ec.is_active=1
          AND ec.effective_from<=CURDATE()
          AND (ec.effective_to IS NULL OR ec.effective_to>=CURDATE())
    ),0) AS recurringEarnings
FROM tblbo_hr_employees e
LEFT JOIN tblbo_hr_employments em ON em.employee_id=e.ID AND em.is_primary=1
LEFT JOIN tblbo_hr_departments d ON d.ID=em.department_id
LEFT JOIN tblbo_hr_positions p ON p.ID=em.position_id
LEFT JOIN tblbo_payroll_employee_salary s
    ON s.employee_id=e.ID AND s.record_status='Active'
    AND s.effective_from<=CURDATE()
    AND (s.effective_to IS NULL OR s.effective_to>=CURDATE())
WHERE
    (@Search='' OR e.employee_number LIKE @LikeSearch
     OR CONCAT_WS(' ',e.first_name,NULLIF(e.middle_name,''),e.surname) LIKE @LikeSearch)
    AND (@Frequency='' OR s.pay_frequency=@Frequency)
ORDER BY e.surname,e.first_name;";

            try
            {
                await using var cn = await OpenConnectionAsync(ct);
                await using var cmd = new MySqlCommand(sql, cn);
                cmd.Parameters.AddWithValue("@Search", search.Trim());
                cmd.Parameters.AddWithValue("@LikeSearch", "%" + search.Trim() + "%");
                cmd.Parameters.AddWithValue("@Frequency", frequency.Trim());

                var data = new List<object>();
                await using var r = await cmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                {
                    decimal basic = r["basicSalary"] == DBNull.Value ? 0 : Convert.ToDecimal(r["basicSalary"]);
                    decimal recurring = Convert.ToDecimal(r["recurringEarnings"]);
                    data.Add(new
                    {
                        employeeId = Convert.ToInt64(r["employeeId"]),
                        employeeNumber = r["employeeNumber"]?.ToString(),
                        employeeName = r["employeeName"]?.ToString(),
                        departmentName = r["departmentName"] == DBNull.Value ? null : r["departmentName"].ToString(),
                        positionTitle = r["positionTitle"] == DBNull.Value ? null : r["positionTitle"].ToString(),
                        salaryRecordId = r["salaryRecordId"] == DBNull.Value ? (long?)null : Convert.ToInt64(r["salaryRecordId"]),
                        payFrequency = r["payFrequency"] == DBNull.Value ? null : r["payFrequency"].ToString(),
                        basicSalary = basic,
                        recurringEarnings = recurring,
                        grossPackage = basic + recurring,
                        effectiveFrom = r["effectiveFrom"] == DBNull.Value ? null : Convert.ToDateTime(r["effectiveFrom"]).ToString("yyyy-MM-dd"),
                        recordStatus = r["recordStatus"] == DBNull.Value ? "Not Configured" : r["recordStatus"].ToString()
                    });
                }

                return Ok(new { success = true, data });
            }
            catch (Exception ex) { return ServerError(ex, "load employee payroll records"); }
        }

        // GET api/payroll/employees/{employeeId}/salary-history
        [HttpGet("employees/{employeeId:long}/salary-history")]
        [CompanyOperation("GET", "payroll-management")]
        public async Task<IActionResult> SalaryHistory(long employeeId, CancellationToken ct)
        {
            const string sql = @"
SELECT ID AS id, pay_frequency AS payFrequency, basic_salary AS basicSalary,
       effective_from AS effectiveFrom, effective_to AS effectiveTo,
       record_status AS recordStatus, notes
FROM tblbo_payroll_employee_salary
WHERE employee_id=@EmployeeId
ORDER BY effective_from DESC, ID DESC;";

            try
            {
                await using var cn = await OpenConnectionAsync(ct);
                await using var cmd = new MySqlCommand(sql, cn);
                cmd.Parameters.AddWithValue("@EmployeeId", employeeId);
                var data = new List<object>();
                await using var r = await cmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                {
                    data.Add(new
                    {
                        id = Convert.ToInt64(r["id"]),
                        payFrequency = r["payFrequency"].ToString(),
                        basicSalary = Convert.ToDecimal(r["basicSalary"]),
                        effectiveFrom = Convert.ToDateTime(r["effectiveFrom"]).ToString("yyyy-MM-dd"),
                        effectiveTo = r["effectiveTo"] == DBNull.Value ? null : Convert.ToDateTime(r["effectiveTo"]).ToString("yyyy-MM-dd"),
                        recordStatus = r["recordStatus"].ToString(),
                        notes = r["notes"] == DBNull.Value ? null : r["notes"].ToString()
                    });
                }
                return Ok(new { success = true, data });
            }
            catch (Exception ex) { return ServerError(ex, "load salary history"); }
        }

        // POST api/payroll/employees/{employeeId}/salary
        [HttpPost("employees/{employeeId:long}/salary")]
        [CompanyOperation("POST", "payroll-management", MaxBodyBytes = 262144)]
        public async Task<IActionResult> SaveSalary(
            long employeeId, [FromBody] SaveSalaryRequest request, CancellationToken ct)
        {
            if (request == null ||
                !new[] { "Monthly", "Fortnightly", "Weekly" }.Contains(request.PayFrequency) ||
                request.BasicSalary <= 0 ||
                request.EffectiveFrom == default)
            {
                return BadRequest(new { success = false, message = "Enter a valid pay frequency, effective date and a basic salary greater than zero." });
            }

            await using var cn = await OpenConnectionAsync(ct);
            await using var tx = await cn.BeginTransactionAsync(ct);

            try
            {
                await using (var employeeCheck = new MySqlCommand(
                    "SELECT COUNT(*) FROM tblbo_hr_employees WHERE ID=@Id;", cn, tx))
                {
                    employeeCheck.Parameters.AddWithValue("@Id", employeeId);
                    if (Convert.ToInt32(await employeeCheck.ExecuteScalarAsync(ct)) == 0)
                        return NotFound(new { success = false, message = "Employee was not found." });
                }

                // Close the salary record that overlaps the new effective date.
                const string closeSql = @"
UPDATE tblbo_payroll_employee_salary
SET effective_to=DATE_SUB(@EffectiveFrom, INTERVAL 1 DAY),
    record_status='Superseded'
WHERE employee_id=@EmployeeId
  AND record_status='Active'
  AND effective_from<@EffectiveFrom
  AND (effective_to IS NULL OR effective_to>=@EffectiveFrom);";

                await using (var close = new MySqlCommand(closeSql, cn, tx))
                {
                    close.Parameters.AddWithValue("@EffectiveFrom", request.EffectiveFrom.Date);
                    close.Parameters.AddWithValue("@EmployeeId", employeeId);
                    await close.ExecuteNonQueryAsync(ct);
                }

                // Prevent two active salary records from overlapping from the same date onward.
                const string cancelFutureSql = @"
UPDATE tblbo_payroll_employee_salary
SET record_status='Superseded'
WHERE employee_id=@EmployeeId
  AND record_status='Active'
  AND effective_from>@EffectiveFrom;";

                await using (var future = new MySqlCommand(cancelFutureSql, cn, tx))
                {
                    future.Parameters.AddWithValue("@EffectiveFrom", request.EffectiveFrom.Date);
                    future.Parameters.AddWithValue("@EmployeeId", employeeId);
                    await future.ExecuteNonQueryAsync(ct);
                }

                const string insertSql = @"
INSERT INTO tblbo_payroll_employee_salary
(employee_id,pay_frequency,basic_salary,effective_from,record_status,notes,created_by)
VALUES
(@EmployeeId,@Frequency,@Salary,@EffectiveFrom,'Active',@Notes,@CreatedBy)
ON DUPLICATE KEY UPDATE
 ID=LAST_INSERT_ID(ID),
 pay_frequency=VALUES(pay_frequency),
 basic_salary=VALUES(basic_salary),
 effective_to=NULL,
 record_status='Active',
 notes=VALUES(notes),
 created_by=VALUES(created_by);";

                long newId;
                await using (var insert = new MySqlCommand(insertSql, cn, tx))
                {
                    insert.Parameters.AddWithValue("@EmployeeId", employeeId);
                    insert.Parameters.AddWithValue("@Frequency", request.PayFrequency);
                    insert.Parameters.AddWithValue("@Salary", request.BasicSalary);
                    insert.Parameters.AddWithValue("@EffectiveFrom", request.EffectiveFrom.Date);
                    insert.Parameters.AddWithValue("@Notes", (object?)request.Notes ?? DBNull.Value);
                    insert.Parameters.AddWithValue("@CreatedBy", CurrentUser);
                    await insert.ExecuteNonQueryAsync(ct);
                    newId = insert.LastInsertedId;
                }

                await tx.CommitAsync(ct);
                return Ok(new { success = true, message = "Employee salary record saved.", data = new { id = newId } });
            }
            catch (Exception ex)
            {
                await tx.RollbackAsync(ct);
                if (ex is MySqlException mysql && mysql.Number == 1062)
                    return Conflict(new { success = false, message = "A salary record already exists for this employee and effective date. Refresh the page and try again." });
                return ServerError(ex, "save employee salary record");
            }
        }

        // GET api/payroll/components
        [HttpGet("components")]
        [CompanyOperation("GET", "payroll-management", "enabledOnly")]
        public async Task<IActionResult> Components(
            [FromQuery] bool enabledOnly = true, CancellationToken ct = default)
        {
            const string sql = @"
SELECT ID AS id, component_code AS componentCode, component_name AS componentName,
       component_category AS componentCategory, calculation_method AS calculationMethod,
       default_value AS defaultValue, percentage_basis AS percentageBasis,
       is_taxable AS isTaxable, affects_paye AS affectsPaye, affects_uif AS affectsUif,
       affects_sdl AS affectsSdl, is_statutory AS isStatutory,
       gl_account_code AS glAccountCode, is_enabled AS isEnabled, display_order AS displayOrder
FROM tblbo_payroll_components
WHERE (@EnabledOnly=0 OR is_enabled=1)
ORDER BY display_order,component_name;";

            try
            {
                await using var cn = await OpenConnectionAsync(ct);
                await using var cmd = new MySqlCommand(sql, cn);
                cmd.Parameters.AddWithValue("@EnabledOnly", enabledOnly ? 1 : 0);
                var data = new List<object>();
                await using var r = await cmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                {
                    data.Add(new
                    {
                        id = Convert.ToInt64(r["id"]),
                        componentCode = r["componentCode"].ToString(),
                        componentName = r["componentName"].ToString(),
                        componentCategory = r["componentCategory"].ToString(),
                        calculationMethod = r["calculationMethod"].ToString(),
                        defaultValue = r["defaultValue"] == DBNull.Value ? null : (decimal?)Convert.ToDecimal(r["defaultValue"]),
                        percentageBasis = r["percentageBasis"] == DBNull.Value ? null : r["percentageBasis"].ToString(),
                        isTaxable = Convert.ToBoolean(r["isTaxable"]),
                        affectsPaye = Convert.ToBoolean(r["affectsPaye"]),
                        affectsUif = Convert.ToBoolean(r["affectsUif"]),
                        affectsSdl = Convert.ToBoolean(r["affectsSdl"]),
                        isStatutory = Convert.ToBoolean(r["isStatutory"]),
                        glAccountCode = r["glAccountCode"] == DBNull.Value ? null : r["glAccountCode"].ToString(),
                        isEnabled = Convert.ToBoolean(r["isEnabled"]),
                        displayOrder = Convert.ToInt32(r["displayOrder"])
                    });
                }
                return Ok(new { success = true, data });
            }
            catch (Exception ex) { return ServerError(ex, "load payroll components"); }
        }

        // POST api/payroll/components
        [HttpPost("components")]
        [CompanyOperation("POST", "payroll-management", MaxBodyBytes = 262144)]
        public async Task<IActionResult> SaveComponent(
            [FromBody] SaveComponentRequest request, CancellationToken ct)
        {
            if (request == null || string.IsNullOrWhiteSpace(request.ComponentCode) ||
                string.IsNullOrWhiteSpace(request.ComponentName) ||
                !new[] { "Earning", "Deduction", "EmployerContribution" }.Contains(request.ComponentCategory) ||
                !new[] { "FixedAmount", "Percentage", "Manual", "Statutory" }.Contains(request.CalculationMethod))
            {
                return BadRequest(new { success = false, message = "Enter a valid component code, name, category and calculation method." });
            }

            const string sql = @"
INSERT INTO tblbo_payroll_components
(component_code,component_name,component_category,calculation_method,default_value,
 percentage_basis,is_taxable,affects_paye,affects_uif,affects_sdl,is_statutory,
 gl_account_code,is_enabled,display_order)
VALUES
(@Code,@Name,@Category,@Method,@Value,@Basis,@Taxable,@Paye,@Uif,@Sdl,@Statutory,
 @Account,@Enabled,@Order)
ON DUPLICATE KEY UPDATE
 component_name=VALUES(component_name),
 component_category=VALUES(component_category),
 calculation_method=VALUES(calculation_method),
 default_value=VALUES(default_value),
 percentage_basis=VALUES(percentage_basis),
 is_taxable=VALUES(is_taxable),
 affects_paye=VALUES(affects_paye),
 affects_uif=VALUES(affects_uif),
 affects_sdl=VALUES(affects_sdl),
 is_statutory=VALUES(is_statutory),
 gl_account_code=VALUES(gl_account_code),
 is_enabled=VALUES(is_enabled),
 display_order=VALUES(display_order);";

            try
            {
                await using var cn = await OpenConnectionAsync(ct);
                await using var cmd = new MySqlCommand(sql, cn);
                cmd.Parameters.AddWithValue("@Code", request.ComponentCode.Trim().ToUpperInvariant());
                cmd.Parameters.AddWithValue("@Name", request.ComponentName.Trim());
                cmd.Parameters.AddWithValue("@Category", request.ComponentCategory);
                cmd.Parameters.AddWithValue("@Method", request.CalculationMethod);
                cmd.Parameters.AddWithValue("@Value", (object?)request.DefaultValue ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@Basis", (object?)request.PercentageBasis ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@Taxable", request.IsTaxable);
                cmd.Parameters.AddWithValue("@Paye", request.AffectsPaye);
                cmd.Parameters.AddWithValue("@Uif", request.AffectsUif);
                cmd.Parameters.AddWithValue("@Sdl", request.AffectsSdl);
                cmd.Parameters.AddWithValue("@Statutory", request.IsStatutory);
                cmd.Parameters.AddWithValue("@Account", (object?)request.GlAccountCode ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@Enabled", request.IsEnabled);
                cmd.Parameters.AddWithValue("@Order", request.DisplayOrder);
                await cmd.ExecuteNonQueryAsync(ct);
                return Ok(new { success = true, message = "Payroll component saved." });
            }
            catch (Exception ex) { return ServerError(ex, "save payroll component"); }
        }

        // GET api/payroll/periods
        [HttpGet("periods")]
        [CompanyOperation("GET", "payroll-management")]
        public async Task<IActionResult> Periods(CancellationToken ct)
        {
            const string sql = @"
SELECT ID AS id,period_code AS periodCode,period_name AS periodName,
       pay_frequency AS payFrequency,period_start AS periodStart,
       period_end AS periodEnd,pay_date AS payDate,period_status AS periodStatus
FROM tblbo_payroll_periods
ORDER BY period_start DESC,pay_frequency;";

            try
            {
                await using var cn = await OpenConnectionAsync(ct);
                await using var cmd = new MySqlCommand(sql, cn);
                var data = new List<object>();
                await using var r = await cmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                {
                    data.Add(new
                    {
                        id = Convert.ToInt64(r["id"]),
                        periodCode = r["periodCode"].ToString(),
                        periodName = r["periodName"].ToString(),
                        payFrequency = r["payFrequency"].ToString(),
                        periodStart = Convert.ToDateTime(r["periodStart"]).ToString("yyyy-MM-dd"),
                        periodEnd = Convert.ToDateTime(r["periodEnd"]).ToString("yyyy-MM-dd"),
                        payDate = Convert.ToDateTime(r["payDate"]).ToString("yyyy-MM-dd"),
                        periodStatus = r["periodStatus"].ToString()
                    });
                }
                return Ok(new { success = true, data });
            }
            catch (Exception ex) { return ServerError(ex, "load payroll periods"); }
        }

        // POST api/payroll/periods
        [HttpPost("periods")]
        [CompanyOperation("POST", "payroll-management", MaxBodyBytes = 262144)]
        public async Task<IActionResult> CreatePeriod(
            [FromBody] CreatePeriodRequest request, CancellationToken ct)
        {
            if (request == null ||
                !new[] { "Monthly", "Fortnightly", "Weekly" }.Contains(request.PayFrequency) ||
                string.IsNullOrWhiteSpace(request.PeriodCode) ||
                request.PeriodEnd < request.PeriodStart ||
                request.PayDate == default)
            {
                return BadRequest(new { success = false, message = "Enter a valid period code, frequency, start date, end date and pay date." });
            }

            const string sql = @"
INSERT INTO tblbo_payroll_periods
(period_code,period_name,pay_frequency,period_start,period_end,pay_date,period_status)
VALUES (@Code,@Name,@Frequency,@Start,@End,@PayDate,'Open');";

            try
            {
                await using var cn = await OpenConnectionAsync(ct);
                await using var cmd = new MySqlCommand(sql, cn);
                cmd.Parameters.AddWithValue("@Code", request.PeriodCode.Trim());
                cmd.Parameters.AddWithValue("@Name", string.IsNullOrWhiteSpace(request.PeriodName) ? request.PeriodCode.Trim() : request.PeriodName.Trim());
                cmd.Parameters.AddWithValue("@Frequency", request.PayFrequency);
                cmd.Parameters.AddWithValue("@Start", request.PeriodStart.Date);
                cmd.Parameters.AddWithValue("@End", request.PeriodEnd.Date);
                cmd.Parameters.AddWithValue("@PayDate", request.PayDate.Date);
                await cmd.ExecuteNonQueryAsync(ct);
                return Ok(new { success = true, message = "Payroll period created.", data = new { id = cmd.LastInsertedId } });
            }
            catch (MySqlException ex) when (ex.Number == 1062)
            {
                return Conflict(new { success = false, message = "A payroll period with this code or frequency and date range already exists." });
            }
            catch (Exception ex) { return ServerError(ex, "create payroll period"); }
        }


        // GET api/payroll/statutory/configuration?taxYear=2027
        [HttpGet("statutory/configuration")]
        [CompanyOperation("GET", "payroll-management", "taxYear")]
        public async Task<IActionResult> StatutoryConfiguration([FromQuery] string taxYear = "2027", CancellationToken ct = default)
        {
            try
            {
                await using var cn = await OpenConnectionAsync(ct);
                long? tableId = null;
                string? tableName = null;
                string? effectiveFrom = null;
                string? effectiveTo = null;
                await using (var cmd = new MySqlCommand(@"
SELECT ID,tax_table_name,effective_from,effective_to
FROM tblbo_payroll_tax_tables
WHERE tax_year=@TaxYear AND is_active=1
ORDER BY effective_from DESC,ID DESC LIMIT 1;", cn))
                {
                    cmd.Parameters.AddWithValue("@TaxYear", taxYear);
                    await using var rd = await cmd.ExecuteReaderAsync(ct);
                    if (await rd.ReadAsync(ct))
                    {
                        tableId = rd.GetInt64(0);
                        tableName = rd.GetString(1);
                        effectiveFrom = rd.GetDateTime(2).ToString("yyyy-MM-dd");
                        effectiveTo = rd.IsDBNull(3) ? null : rd.GetDateTime(3).ToString("yyyy-MM-dd");
                    }
                }

                var brackets = new List<object>();
                var rebates = new List<object>();
                if (tableId.HasValue)
                {
                    await using (var cmd = new MySqlCommand(@"
SELECT bracket_order,income_from,income_to,base_tax,marginal_rate
FROM tblbo_payroll_tax_brackets WHERE tax_table_id=@Id ORDER BY bracket_order;", cn))
                    {
                        cmd.Parameters.AddWithValue("@Id", tableId.Value);
                        await using var rd = await cmd.ExecuteReaderAsync(ct);
                        while (await rd.ReadAsync(ct)) brackets.Add(new
                        {
                            order = rd.GetInt32(0),
                            incomeFrom = rd.GetDecimal(1),
                            incomeTo = rd.IsDBNull(2) ? (decimal?)null : rd.GetDecimal(2),
                            baseTax = rd.GetDecimal(3),
                            marginalRate = rd.GetDecimal(4)
                        });
                    }
                    await using (var cmd = new MySqlCommand(@"
SELECT age_from,age_to,rebate_amount FROM tblbo_payroll_tax_rebates
WHERE tax_table_id=@Id ORDER BY age_from;", cn))
                    {
                        cmd.Parameters.AddWithValue("@Id", tableId.Value);
                        await using var rd = await cmd.ExecuteReaderAsync(ct);
                        while (await rd.ReadAsync(ct)) rebates.Add(new
                        {
                            ageFrom = rd.GetInt32(0),
                            ageTo = rd.IsDBNull(1) ? (int?)null : rd.GetInt32(1),
                            rebate = rd.GetDecimal(2)
                        });
                    }
                }

                var rates = new List<object>();
                await using (var cmd = new MySqlCommand(@"
SELECT rate_code,rate_name,employee_rate,employer_rate,earnings_ceiling,fixed_amount,
       calculation_basis,effective_from,effective_to,source_reference
FROM tblbo_payroll_statutory_rates
WHERE tax_year=@TaxYear AND is_enabled=1
ORDER BY rate_code;", cn))
                {
                    cmd.Parameters.AddWithValue("@TaxYear", taxYear);
                    await using var rd = await cmd.ExecuteReaderAsync(ct);
                    while (await rd.ReadAsync(ct)) rates.Add(new
                    {
                        rateCode = rd.GetString(0),
                        rateName = rd.GetString(1),
                        employeeRate = rd.IsDBNull(2) ? (decimal?)null : rd.GetDecimal(2),
                        employerRate = rd.IsDBNull(3) ? (decimal?)null : rd.GetDecimal(3),
                        earningsCeiling = rd.IsDBNull(4) ? (decimal?)null : rd.GetDecimal(4),
                        fixedAmount = rd.IsDBNull(5) ? (decimal?)null : rd.GetDecimal(5),
                        calculationBasis = rd.IsDBNull(6) ? null : rd.GetString(6),
                        effectiveFrom = rd.GetDateTime(7).ToString("yyyy-MM-dd"),
                        effectiveTo = rd.IsDBNull(8) ? null : rd.GetDateTime(8).ToString("yyyy-MM-dd"),
                        sourceReference = rd.IsDBNull(9) ? null : rd.GetString(9)
                    });
                }
                return Ok(new { success = true, data = new { taxYear, tableId, tableName, effectiveFrom, effectiveTo, brackets, rebates, rates } });
            }
            catch (Exception ex) { return ServerError(ex, "load statutory payroll configuration"); }
        }

        // GET api/payroll/runs/{runId}/preview
        // Calculates a provisional South African PAYE/UIF/SDL estimate for the configured tax year.
        // It remains read-only and does not save snapshots or change the run status.
        [HttpGet("runs/{runId:long}/preview")]
        [CompanyOperation("GET", "payroll-management")]
        public async Task<IActionResult> PreviewRun(long runId, CancellationToken ct)
        {
            try
            {
                await using var cn = await OpenConnectionAsync(ct);

                DateTime periodStart, periodEnd;
                string frequency, status, runNumber;
                long? departmentId;
                await using (var cmd = new MySqlCommand(@"
SELECT r.run_number,r.run_status,r.department_id,p.period_start,p.period_end,p.pay_frequency
FROM tblbo_payroll_runs r
JOIN tblbo_payroll_periods p ON p.ID=r.period_id
WHERE r.ID=@Id;", cn))
                {
                    cmd.Parameters.AddWithValue("@Id", runId);
                    await using var rd = await cmd.ExecuteReaderAsync(ct);
                    if (!await rd.ReadAsync(ct))
                        return NotFound(new { success = false, message = "Pay run not found." });
                    runNumber = rd.GetString(0);
                    status = rd.GetString(1);
                    departmentId = rd.IsDBNull(2) ? null : rd.GetInt64(2);
                    periodStart = rd.GetDateTime(3).Date;
                    periodEnd = rd.GetDateTime(4).Date;
                    frequency = rd.GetString(5);
                }

                if (status != "Draft")
                    return Conflict(new { success = false, message = "Only Draft runs can be previewed." });

                int periodsPerYear = frequency switch
                {
                    "Monthly" => 12,
                    "Fortnightly" => 26,
                    "Weekly" => 52,
                    _ => 0
                };
                if (periodsPerYear == 0)
                    return BadRequest(new { success = false, message = "Unsupported payroll frequency." });

                string taxYear = (periodEnd.Month >= 3 ? periodEnd.Year + 1 : periodEnd.Year).ToString();
                long? taxTableId = null;
                await using (var cmd = new MySqlCommand(@"
SELECT ID FROM tblbo_payroll_tax_tables
WHERE tax_year=@TaxYear AND is_active=1
  AND effective_from<=@PeriodEnd AND (effective_to IS NULL OR effective_to>=@PeriodEnd)
ORDER BY effective_from DESC,ID DESC LIMIT 1;", cn))
                {
                    cmd.Parameters.AddWithValue("@TaxYear", taxYear);
                    cmd.Parameters.AddWithValue("@PeriodEnd", periodEnd.Date);
                    var value = await cmd.ExecuteScalarAsync(ct);
                    if (value != null && value != DBNull.Value) taxTableId = Convert.ToInt64(value);
                }

                var taxBrackets = new List<(decimal From, decimal? To, decimal BaseTax, decimal Rate)>();
                var ageRebates = new List<(int AgeFrom, int? AgeTo, decimal Rebate)>();
                if (taxTableId.HasValue)
                {
                    await using (var cmd = new MySqlCommand(@"
SELECT income_from,income_to,base_tax,marginal_rate
FROM tblbo_payroll_tax_brackets WHERE tax_table_id=@TableId
ORDER BY bracket_order;", cn))
                    {
                        cmd.Parameters.AddWithValue("@TableId", taxTableId.Value);
                        await using var rd = await cmd.ExecuteReaderAsync(ct);
                        while (await rd.ReadAsync(ct))
                            taxBrackets.Add((rd.GetDecimal(0), rd.IsDBNull(1) ? null : rd.GetDecimal(1), rd.GetDecimal(2), rd.GetDecimal(3)));
                    }
                    await using (var cmd = new MySqlCommand(@"
SELECT age_from,age_to,rebate_amount
FROM tblbo_payroll_tax_rebates WHERE tax_table_id=@TableId ORDER BY age_from;", cn))
                    {
                        cmd.Parameters.AddWithValue("@TableId", taxTableId.Value);
                        await using var rd = await cmd.ExecuteReaderAsync(ct);
                        while (await rd.ReadAsync(ct))
                            ageRebates.Add((Convert.ToInt32(rd.GetValue(0)), rd.IsDBNull(1) ? null : Convert.ToInt32(rd.GetValue(1)), rd.GetDecimal(2)));
                    }
                }

                decimal uifEmployeeRate = 0, uifEmployerRate = 0, uifMonthlyCeiling = 0;
                decimal sdlEmployerRate = 0, sdlAnnualThreshold = 0;
                bool hasUifRate = false, hasSdlRate = false;
                await using (var cmd = new MySqlCommand(@"
SELECT rate_code,employee_rate,employer_rate,earnings_ceiling,fixed_amount
FROM tblbo_payroll_statutory_rates
WHERE tax_year=@TaxYear AND is_enabled=1
  AND effective_from<=@PeriodEnd AND (effective_to IS NULL OR effective_to>=@PeriodEnd);", cn))
                {
                    cmd.Parameters.AddWithValue("@TaxYear", taxYear);
                    cmd.Parameters.AddWithValue("@PeriodEnd", periodEnd.Date);
                    await using var rd = await cmd.ExecuteReaderAsync(ct);
                    while (await rd.ReadAsync(ct))
                    {
                        var code = rd.GetString(0);
                        if (code.Equals("UIF", StringComparison.OrdinalIgnoreCase))
                        {
                            hasUifRate = true;
                            uifEmployeeRate = rd.IsDBNull(1) ? 0 : rd.GetDecimal(1);
                            uifEmployerRate = rd.IsDBNull(2) ? 0 : rd.GetDecimal(2);
                            uifMonthlyCeiling = rd.IsDBNull(3) ? 0 : rd.GetDecimal(3);
                        }
                        else if (code.Equals("SDL", StringComparison.OrdinalIgnoreCase))
                        {
                            hasSdlRate = true;
                            sdlEmployerRate = rd.IsDBNull(2) ? 0 : rd.GetDecimal(2);
                            sdlAnnualThreshold = rd.IsDBNull(4) ? 0 : rd.GetDecimal(4);
                        }
                    }
                }

                var employees = new List<(long Id, string Number, string Name, DateTime? Dob, decimal Basic)>();
                await using (var cmd = new MySqlCommand(@"
SELECT e.ID,e.employee_number,
       CONCAT_WS(' ',e.first_name,NULLIF(e.middle_name,''),e.surname),
       e.date_of_birth,s.basic_salary
FROM tblbo_hr_employees e
JOIN tblbo_hr_employments em ON em.employee_id=e.ID
 AND em.is_primary=1 AND em.employment_status='Active'
JOIN tblbo_payroll_employee_salary s ON s.ID=(
 SELECT s2.ID FROM tblbo_payroll_employee_salary s2
 WHERE s2.employee_id=e.ID AND s2.effective_from<=@PeriodEnd
   AND (s2.effective_to IS NULL OR s2.effective_to>=@PeriodEnd)
   AND s2.record_status='Active'
 ORDER BY s2.effective_from DESC,s2.ID DESC LIMIT 1)
WHERE e.is_active=1
  AND em.start_date<=@PeriodEnd
  AND (em.end_date IS NULL OR em.end_date>=@PeriodStart)
  AND s.pay_frequency=@Frequency
  AND (@DepartmentId IS NULL OR em.department_id=@DepartmentId)
ORDER BY e.surname,e.first_name,e.ID;", cn))
                {
                    cmd.Parameters.AddWithValue("@PeriodStart", periodStart);
                    cmd.Parameters.AddWithValue("@PeriodEnd", periodEnd);
                    cmd.Parameters.AddWithValue("@Frequency", frequency);
                    cmd.Parameters.AddWithValue("@DepartmentId", (object?)departmentId ?? DBNull.Value);
                    await using var rd = await cmd.ExecuteReaderAsync(ct);
                    while (await rd.ReadAsync(ct))
                        employees.Add((rd.GetInt64(0), rd.GetString(1), rd.GetString(2), rd.IsDBNull(3) ? null : rd.GetDateTime(3), rd.GetDecimal(4)));
                }

                var calculated = new List<Dictionary<string, object?>>();
                decimal grossTotal = 0, knownDeductionTotal = 0, payeTotal = 0, uifEmployeeTotal = 0;
                decimal uifEmployerTotal = 0, sdlTotal = 0, otherEmployerTotal = 0, netTotal = 0;
                decimal annualSdlPayroll = 0;

                int AgeOn(DateTime? dob, DateTime onDate)
                {
                    if (!dob.HasValue) return -1;
                    var age = onDate.Year - dob.Value.Year;
                    if (dob.Value.Date > onDate.AddYears(-age).Date) age--;
                    return age;
                }

                decimal CalculateAnnualTax(decimal annualTaxable)
                {
                    var bracket = taxBrackets.LastOrDefault(x => annualTaxable >= x.From);
                    if (taxBrackets.Count == 0) return 0;
                    return Math.Max(0, bracket.BaseTax + Math.Max(0, annualTaxable - bracket.From) * bracket.Rate);
                }

                foreach (var employee in employees)
                {
                    var components = new List<(string Code, string Name, string Category, string Method, decimal Value, string? Basis, bool Statutory, bool Taxable, bool AffectsPaye, bool AffectsUif, bool AffectsSdl)>();
                    await using (var cmd = new MySqlCommand(@"
SELECT c.component_code,c.component_name,c.component_category,ec.calculation_method,
       ec.amount_or_rate,c.percentage_basis,c.is_statutory,c.is_taxable,
       c.affects_paye,c.affects_uif,c.affects_sdl
FROM tblbo_payroll_employee_components ec
JOIN tblbo_payroll_components c ON c.ID=ec.component_id
WHERE ec.employee_id=@EmployeeId AND ec.is_active=1 AND c.is_enabled=1
  AND ec.effective_from<=@PeriodEnd AND (ec.effective_to IS NULL OR ec.effective_to>=@PeriodEnd)
ORDER BY c.display_order,c.ID;", cn))
                    {
                        cmd.Parameters.AddWithValue("@EmployeeId", employee.Id);
                        cmd.Parameters.AddWithValue("@PeriodEnd", periodEnd.Date);
                        await using var rd = await cmd.ExecuteReaderAsync(ct);
                        while (await rd.ReadAsync(ct))
                            components.Add((rd.GetString(0), rd.GetString(1), rd.GetString(2), rd.GetString(3), rd.GetDecimal(4),
                                rd.IsDBNull(5) ? null : rd.GetString(5), rd.GetBoolean(6), rd.GetBoolean(7), rd.GetBoolean(8), rd.GetBoolean(9), rd.GetBoolean(10)));
                    }

                    var warnings = new List<string>();
                    var lines = new List<object>();
                    decimal gross = employee.Basic, knownDeductions = 0, otherEmployer = 0;
                    decimal payeTaxable = employee.Basic, uifBase = employee.Basic, sdlBase = employee.Basic;
                    lines.Add(new { code = "BASIC", name = "Basic Salary", category = "Earning", amount = employee.Basic });

                    foreach (var c in components.Where(x => x.Category == "Earning" && x.Method == "FixedAmount" && !x.Statutory))
                    {
                        var amount = Math.Round(c.Value, 2, MidpointRounding.AwayFromZero);
                        gross += amount;
                        lines.Add(new { code = c.Code, name = c.Name, category = "Earning", amount });
                        if (c.Taxable || c.AffectsPaye) payeTaxable += amount;
                        if (c.AffectsUif) uifBase += amount;
                        if (c.AffectsSdl) sdlBase += amount;
                    }
                    foreach (var c in components.Where(x => x.Category == "Earning" && x.Method == "Percentage" && x.Basis == "BasicSalary" && !x.Statutory))
                    {
                        var amount = Math.Round(employee.Basic * c.Value / 100m, 2, MidpointRounding.AwayFromZero);
                        gross += amount;
                        lines.Add(new { code = c.Code, name = c.Name, category = "Earning", amount });
                        if (c.Taxable || c.AffectsPaye) payeTaxable += amount;
                        if (c.AffectsUif) uifBase += amount;
                        if (c.AffectsSdl) sdlBase += amount;
                    }

                    foreach (var c in components)
                    {
                        if (c.Statutory || c.Method == "Statutory" || c.Method == "Manual")
                        {
                            warnings.Add($"{c.Name}: manual/statutory component requires separate configuration.");
                            continue;
                        }
                        if (c.Category == "Earning" && c.Method == "Percentage" && c.Basis != "BasicSalary")
                        {
                            warnings.Add($"{c.Name}: only Basic Salary percentage earnings are currently supported.");
                            continue;
                        }
                        if (c.Category == "Earning" && c.Method == "FixedAmount") continue;
                        if (c.Category == "Earning" && c.Method == "Percentage" && c.Basis == "BasicSalary") continue;

                        decimal amount = c.Method == "FixedAmount" ? c.Value :
                            c.Method == "Percentage" && c.Basis == "BasicSalary" ? employee.Basic * c.Value / 100m :
                            c.Method == "Percentage" && c.Basis == "GrossEarnings" ? gross * c.Value / 100m : 0;
                        amount = Math.Round(amount, 2, MidpointRounding.AwayFromZero);
                        if (c.Category == "Deduction") knownDeductions += amount;
                        else if (c.Category == "EmployerContribution") otherEmployer += amount;
                        else continue;
                        lines.Add(new { code = c.Code, name = c.Name, category = c.Category, amount });
                    }

                    decimal paye = 0, additionalPaye = 0, directivePaye = 0;
                    int periodsCompleted = 0, medicalMembers = 0, medicalDependants = 0;
                    decimal ytdTaxable = 0, ytdPaye = 0, retirementMonthly = 0, ytdRetirement = 0, ytdMedicalFees = 0;
                    string? taxNumber = null, directiveNumber = null;
                    bool hasYtd = false;
                    await using (var taxCmd = new MySqlCommand(@"
SELECT p.tax_number,p.tax_directive_number,p.tax_directive_paye_amount,p.additional_paye_per_period,
       p.medical_scheme_member_count,p.medical_scheme_dependant_count,p.retirement_fund_contribution_monthly,
       y.periods_completed,y.taxable_remuneration_ytd,y.paye_ytd,y.retirement_contributions_ytd,y.medical_scheme_fees_ytd
FROM (SELECT 1) seed
LEFT JOIN tblbo_payroll_employee_tax_profiles p ON p.employee_id=@EmployeeId
LEFT JOIN tblbo_payroll_employee_tax_ytd y ON y.employee_id=@EmployeeId AND y.tax_year=@TaxYear;", cn))
                    {
                        taxCmd.Parameters.AddWithValue("@EmployeeId", employee.Id); taxCmd.Parameters.AddWithValue("@TaxYear", taxYear);
                        await using var tr = await taxCmd.ExecuteReaderAsync(ct);
                        if (await tr.ReadAsync(ct))
                        {
                            taxNumber = tr.IsDBNull(0) ? null : tr.GetString(0); directiveNumber = tr.IsDBNull(1) ? null : tr.GetString(1);
                            directivePaye = tr.IsDBNull(2) ? 0 : tr.GetDecimal(2); additionalPaye = tr.IsDBNull(3) ? 0 : tr.GetDecimal(3);
                            medicalMembers = tr.IsDBNull(4) ? 0 : tr.GetInt32(4); medicalDependants = tr.IsDBNull(5) ? 0 : tr.GetInt32(5);
                            retirementMonthly = tr.IsDBNull(6) ? 0 : tr.GetDecimal(6); hasYtd = !tr.IsDBNull(7);
                            periodsCompleted = tr.IsDBNull(7) ? 0 : tr.GetInt32(7); ytdTaxable = tr.IsDBNull(8) ? 0 : tr.GetDecimal(8);
                            ytdPaye = tr.IsDBNull(9) ? 0 : tr.GetDecimal(9); ytdRetirement = tr.IsDBNull(10) ? 0 : tr.GetDecimal(10); ytdMedicalFees = tr.IsDBNull(11) ? 0 : tr.GetDecimal(11);
                        }
                    }
                    var age = AgeOn(employee.Dob, periodEnd);
                    if (string.IsNullOrWhiteSpace(taxNumber)) warnings.Add("Employee SARS tax number has not been captured in the tax profile.");
                    if (medicalMembers > 0 || medicalDependants > 0) warnings.Add("Medical scheme tax credits are captured but not applied until the applicable SARS credit calculation is implemented.");
                    if (retirementMonthly > 0 || ytdRetirement > 0) warnings.Add("Retirement contributions are captured but the allowable SARS deduction limit is not yet applied.");
                    if (!taxTableId.HasValue || taxBrackets.Count == 0 || age < 0)
                    {
                        warnings.Add(age < 0 ? "PAYE not calculated: employee date of birth is missing." : $"PAYE not calculated: SARS tax table {taxYear} is not configured.");
                    }
                    else
                    {
                        periodsCompleted = Math.Clamp(periodsCompleted, 0, periodsPerYear - 1);
                        var projectedAnnualTaxable = Math.Max(0, ((ytdTaxable + payeTaxable) / (periodsCompleted + 1)) * periodsPerYear);
                        var annualTax = CalculateAnnualTax(projectedAnnualTaxable);
                        var rebate = ageRebates.Where(x => age >= x.AgeFrom && (!x.AgeTo.HasValue || age <= x.AgeTo.Value))
                            .Select(x => x.Rebate).DefaultIfEmpty(0).First();
                        var annualLiability = Math.Max(0, annualTax - rebate);
                        if (directivePaye > 0)
                        {
                            paye = directivePaye;
                            warnings.Add($"PAYE uses the captured tax directive {directiveNumber ?? "(reference not supplied)"}; verify the directive amount and validity for this period.");
                        }
                        else
                        {
                            var remainingPeriods = Math.Max(1, periodsPerYear - periodsCompleted);
                            paye = Math.Round(Math.Max(0, annualLiability - ytdPaye) / remainingPeriods, 2, MidpointRounding.AwayFromZero);
                        }
                        paye = Math.Round(paye + additionalPaye, 2, MidpointRounding.AwayFromZero);
                        if (!hasYtd)
                        {
                            warnings.Add("No year-to-date opening balance exists. PAYE is provisionally annualised from this period; confirm whether the employee had earlier earnings in this tax year.");
                        }
                        else if (periodsCompleted > 0 || ytdTaxable > 0 || ytdPaye > 0)
                        {
                            // This is an informational audit note for imported YTD balances.
                            // A saved zero opening balance with zero completed periods is valid
                            // for an employee whose first pay in this tax year is this period.
                            warnings.Add($"PAYE uses confirmed year-to-date taxable remuneration R {ytdTaxable:N2} and PAYE R {ytdPaye:N2} across {periodsCompleted} completed periods.");
                        }
                        if (additionalPaye > 0) warnings.Add("Additional PAYE per period has been added from the employee tax profile.");
                    }

                    decimal uifEmployee = 0, uifEmployer = 0;
                    if (hasUifRate && uifMonthlyCeiling > 0)
                    {
                        var periodCeiling = Math.Round(uifMonthlyCeiling * 12m / periodsPerYear, 2, MidpointRounding.AwayFromZero);
                        var liable = Math.Min(Math.Max(0, uifBase), periodCeiling);
                        uifEmployee = Math.Round(liable * uifEmployeeRate, 2, MidpointRounding.AwayFromZero);
                        uifEmployer = Math.Round(liable * uifEmployerRate, 2, MidpointRounding.AwayFromZero);
                    }
                    else warnings.Add($"UIF not calculated: statutory rate/ceiling for tax year {taxYear} is missing.");

                    annualSdlPayroll += Math.Max(0, sdlBase) * periodsPerYear;
                    calculated.Add(new Dictionary<string, object?>
                    {
                        ["employeeId"] = employee.Id,
                        ["employeeNumber"] = employee.Number,
                        ["employeeName"] = employee.Name,
                        ["age"] = age < 0 ? (int?)null : age,
                        ["taxNumberCaptured"] = !string.IsNullOrWhiteSpace(taxNumber),
                        ["periodsCompletedYtd"] = periodsCompleted,
                        ["taxableRemunerationYtd"] = ytdTaxable,
                        ["payeYtd"] = ytdPaye,
                        ["medicalSchemeMemberCount"] = medicalMembers,
                        ["medicalSchemeDependantCount"] = medicalDependants,
                        ["retirementFundContributionMonthly"] = retirementMonthly,
                        ["basicSalary"] = employee.Basic,
                        ["grossEarnings"] = gross,
                        ["knownDeductions"] = knownDeductions,
                        ["paye"] = paye,
                        ["uifEmployee"] = uifEmployee,
                        ["uifEmployer"] = uifEmployer,
                        ["sdlEmployer"] = 0m,
                        ["otherEmployerContributions"] = otherEmployer,
                        ["netPay"] = Math.Max(0, gross - knownDeductions - paye - uifEmployee),
                        ["taxableRemuneration"] = payeTaxable,
                        ["uifRemuneration"] = uifBase,
                        ["sdlRemuneration"] = sdlBase,
                        ["readyForApproval"] = false,
                        ["warnings"] = warnings,
                        ["lines"] = lines
                    });
                    grossTotal += gross; knownDeductionTotal += knownDeductions; payeTotal += paye;
                    uifEmployeeTotal += uifEmployee; uifEmployerTotal += uifEmployer; otherEmployerTotal += otherEmployer;
                    netTotal += Math.Max(0, gross - knownDeductions - paye - uifEmployee);
                }

                bool sdlThresholdMet = hasSdlRate && sdlAnnualThreshold > 0 && annualSdlPayroll >= sdlAnnualThreshold;
                if (hasSdlRate && sdlThresholdMet)
                {
                    foreach (var row in calculated)
                    {
                        decimal baseAmount = Convert.ToDecimal(row["sdlRemuneration"]);
                        decimal sdl = Math.Round(baseAmount * sdlEmployerRate, 2, MidpointRounding.AwayFromZero);
                        row["sdlEmployer"] = sdl;
                        sdlTotal += sdl;
                    }
                }
                else if (!hasSdlRate)
                {
                    foreach (var row in calculated)
                        ((List<string>)row["warnings"]!).Add($"SDL not calculated: statutory rate for tax year {taxYear} is missing.");
                }
                else
                {
                    foreach (var row in calculated)
                        ((List<string>)row["warnings"]!).Add("SDL not charged because annualised remuneration is below the R500,000 threshold. Confirm the employer's SDL registration/exemption status.");
                }


                // Add statutory items to the employee-level immutable line snapshot.
                foreach (var row in calculated)
                {
                    var rowLines = (List<object>)row["lines"]!;
                    var payeAmount = Convert.ToDecimal(row["paye"]);
                    var uifEeAmount = Convert.ToDecimal(row["uifEmployee"]);
                    var uifErAmount = Convert.ToDecimal(row["uifEmployer"]);
                    var sdlAmount = Convert.ToDecimal(row["sdlEmployer"]);
                    if (payeAmount > 0) rowLines.Add(new { code = "PAYE", name = "PAYE", category = "Deduction", amount = payeAmount });
                    if (uifEeAmount > 0) rowLines.Add(new { code = "UIF-EE", name = "UIF Employee", category = "Deduction", amount = uifEeAmount });
                    if (uifErAmount > 0) rowLines.Add(new { code = "UIF-ER", name = "UIF Employer", category = "EmployerContribution", amount = uifErAmount });
                    if (sdlAmount > 0) rowLines.Add(new { code = "SDL", name = "Skills Development Levy", category = "EmployerContribution", amount = sdlAmount });
                }

                decimal employerTotal = uifEmployerTotal + sdlTotal + otherEmployerTotal;
                decimal totalDeductions = knownDeductionTotal + payeTotal + uifEmployeeTotal;
                bool allEmployeesHaveDob = employees.All(x => x.Dob.HasValue);
                bool payeConfigured = taxTableId.HasValue && taxBrackets.Count > 0 && allEmployeesHaveDob;
                bool statutoryConfigured = payeConfigured && hasUifRate && hasSdlRate;
                int blocked = calculated.Count;

                return Ok(new
                {
                    success = true,
                    data = new
                    {
                        runId,
                        runNumber,
                        periodEnd = periodEnd.ToString("yyyy-MM-dd"),
                        taxYear,
                        employeeCount = calculated.Count,
                        grossTotal,
                        knownDeductionsTotal = knownDeductionTotal,
                        payeTotal,
                        uifEmployeeTotal,
                        uifEmployerTotal,
                        sdlTotal,
                        employerContributionsTotal = employerTotal,
                        totalDeductions,
                        netTotal,
                        annualisedSdlPayroll = annualSdlPayroll,
                        sdlThresholdMet,
                        payeCalculated = payeConfigured,
                        uifCalculated = hasUifRate,
                        sdlCalculated = hasSdlRate,
                        statutoryCalculated = statutoryConfigured,
                        blockedEmployees = blocked,
                        canApprove = false,
                        calculationNote = "Provisional statutory estimate using employee tax profiles and supplied year-to-date balances. Medical credits, retirement deduction limits, directive validation and SDL employer exemption confirmation remain outstanding.",
                        employees = calculated
                    }
                });
            }
            catch (Exception ex) { return ServerError(ex, "preview payroll run"); }
        }

        // GET api/payroll/runs
        [HttpGet("runs")]
        [CompanyOperation("GET", "payroll-management", "status", "search")]
        public async Task<IActionResult> Runs(
            [FromQuery] string status = "",
            [FromQuery] string search = "",
            CancellationToken ct = default)
        {
            const string sql = @"
SELECT r.ID AS id,r.run_number AS runNumber,r.run_description AS runDescription,
       r.run_status AS runStatus,r.employee_count AS employeeCount,
       r.gross_total AS grossTotal,r.employee_deductions_total AS deductionsTotal,
       r.employer_contributions_total AS employerContributionsTotal,
       r.net_total AS netTotal,r.journal_reference AS journalReference,r.created_at AS createdAt,
       p.period_code AS periodCode,p.period_name AS periodName,
       p.pay_frequency AS payFrequency,p.period_start AS periodStart,
       p.period_end AS periodEnd,p.pay_date AS payDate
FROM tblbo_payroll_runs r
INNER JOIN tblbo_payroll_periods p ON p.ID=r.period_id
WHERE (@Status='' OR r.run_status=@Status)
  AND (@Search='' OR r.run_number LIKE @LikeSearch OR p.period_name LIKE @LikeSearch
       OR p.period_code LIKE @LikeSearch)
ORDER BY r.ID DESC;";

            try
            {
                await using var cn = await OpenConnectionAsync(ct);
                await using var cmd = new MySqlCommand(sql, cn);
                cmd.Parameters.AddWithValue("@Status", status.Trim());
                cmd.Parameters.AddWithValue("@Search", search.Trim());
                cmd.Parameters.AddWithValue("@LikeSearch", "%" + search.Trim() + "%");
                var data = new List<object>();
                await using var r = await cmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                {
                    data.Add(new
                    {
                        id = Convert.ToInt64(r["id"]),
                        runNumber = r["runNumber"].ToString(),
                        runDescription = r["runDescription"] == DBNull.Value ? null : r["runDescription"].ToString(),
                        runStatus = r["runStatus"].ToString(),
                        employeeCount = Convert.ToInt32(r["employeeCount"]),
                        grossTotal = Convert.ToDecimal(r["grossTotal"]),
                        deductionsTotal = Convert.ToDecimal(r["deductionsTotal"]),
                        employerContributionsTotal = Convert.ToDecimal(r["employerContributionsTotal"]),
                        netTotal = Convert.ToDecimal(r["netTotal"]),
                        journalReference = r["journalReference"] == DBNull.Value ? null : r["journalReference"].ToString(),
                        createdAt = Convert.ToDateTime(r["createdAt"]).ToString("yyyy-MM-dd HH:mm:ss"),
                        periodCode = r["periodCode"].ToString(),
                        periodName = r["periodName"].ToString(),
                        payFrequency = r["payFrequency"].ToString(),
                        periodStart = Convert.ToDateTime(r["periodStart"]).ToString("yyyy-MM-dd"),
                        periodEnd = Convert.ToDateTime(r["periodEnd"]).ToString("yyyy-MM-dd"),
                        payDate = Convert.ToDateTime(r["payDate"]).ToString("yyyy-MM-dd")
                    });
                }
                return Ok(new { success = true, data });
            }
            catch (Exception ex) { return ServerError(ex, "load payroll runs"); }
        }

        // POST api/payroll/runs - creates a Draft only. It does not calculate or approve payroll.
        [HttpPost("runs")]
        [CompanyOperation("POST", "payroll-management", MaxBodyBytes = 262144)]
        public async Task<IActionResult> CreateRun(
            [FromBody] CreateRunRequest request, CancellationToken ct)
        {
            if (request == null || request.PeriodId <= 0)
                return BadRequest(new { success = false, message = "Select a valid payroll period." });

            await using var cn = await OpenConnectionAsync(ct);

            const string periodSql = @"
SELECT period_code,period_name,period_status
FROM tblbo_payroll_periods WHERE ID=@Id;";

            try
            {
                string periodCode;
                string periodName;
                string periodStatus;
                await using (var periodCmd = new MySqlCommand(periodSql, cn))
                {
                    periodCmd.Parameters.AddWithValue("@Id", request.PeriodId);
                    await using var r = await periodCmd.ExecuteReaderAsync(ct);
                    if (!await r.ReadAsync(ct))
                        return NotFound(new { success = false, message = "Payroll period was not found." });
                    periodCode = r["period_code"].ToString()!;
                    periodName = r["period_name"].ToString()!;
                    periodStatus = r["period_status"].ToString()!;
                }

                if (periodStatus == "Closed")
                    return BadRequest(new { success = false, message = "This payroll period is closed." });

                string runNumber = $"PR-{DateTime.UtcNow:yyyyMMddHHmmss}-{Guid.NewGuid().ToString("N")[..4].ToUpperInvariant()}";

                const string insertSql = @"
INSERT INTO tblbo_payroll_runs
(run_number,period_id,run_description,run_status,created_by)
VALUES (@Number,@PeriodId,@Description,'Draft',@CreatedBy);";

                await using var cmd = new MySqlCommand(insertSql, cn);
                cmd.Parameters.AddWithValue("@Number", runNumber);
                cmd.Parameters.AddWithValue("@PeriodId", request.PeriodId);
                cmd.Parameters.AddWithValue("@Description", (object?)request.RunDescription ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@CreatedBy", CurrentUser);
                await cmd.ExecuteNonQueryAsync(ct);

                return Ok(new
                {
                    success = true,
                    message = "Draft payroll run created. Payroll has not yet been calculated.",
                    data = new { id = cmd.LastInsertedId, runNumber, periodCode, periodName, runStatus = "Draft" }
                });
            }
            catch (Exception ex) { return ServerError(ex, "create payroll run"); }
        }

        // GET api/payroll/settings
        [HttpGet("settings")]
        [CompanyOperation("GET", "payroll-management")]
        public async Task<IActionResult> GetSettings(CancellationToken ct)
        {
            const string sql = @"
SELECT ID AS id,default_pay_frequency AS defaultPayFrequency,
       payroll_clearing_account AS payrollClearingAccount,
       salaries_expense_account AS salariesExpenseAccount,
       paye_liability_account AS payeLiabilityAccount,
       uif_employee_liability_account AS uifEmployeeLiabilityAccount,
       uif_employer_liability_account AS uifEmployerLiabilityAccount,
       sdl_liability_account AS sdlLiabilityAccount,
       default_pay_day AS defaultPayDay,is_active AS isActive
FROM tblbo_payroll_settings
ORDER BY ID LIMIT 1;";

            try
            {
                await using var cn = await OpenConnectionAsync(ct);
                await using var cmd = new MySqlCommand(sql, cn);
                await using var r = await cmd.ExecuteReaderAsync(ct);
                if (!await r.ReadAsync(ct))
                    return Ok(new { success = true, data = (object?)null });

                return Ok(new
                {
                    success = true,
                    data = new
                    {
                        id = Convert.ToInt64(r["id"]),
                        defaultPayFrequency = r["defaultPayFrequency"].ToString(),
                        payrollClearingAccount = r["payrollClearingAccount"] == DBNull.Value ? null : r["payrollClearingAccount"].ToString(),
                        salariesExpenseAccount = r["salariesExpenseAccount"] == DBNull.Value ? null : r["salariesExpenseAccount"].ToString(),
                        payeLiabilityAccount = r["payeLiabilityAccount"] == DBNull.Value ? null : r["payeLiabilityAccount"].ToString(),
                        uifEmployeeLiabilityAccount = r["uifEmployeeLiabilityAccount"] == DBNull.Value ? null : r["uifEmployeeLiabilityAccount"].ToString(),
                        uifEmployerLiabilityAccount = r["uifEmployerLiabilityAccount"] == DBNull.Value ? null : r["uifEmployerLiabilityAccount"].ToString(),
                        sdlLiabilityAccount = r["sdlLiabilityAccount"] == DBNull.Value ? null : r["sdlLiabilityAccount"].ToString(),
                        defaultPayDay = r["defaultPayDay"] == DBNull.Value ? null : (int?)Convert.ToInt32(r["defaultPayDay"]),
                        isActive = Convert.ToBoolean(r["isActive"])
                    }
                });
            }
            catch (Exception ex) { return ServerError(ex, "load payroll settings"); }
        }

        // PUT api/payroll/settings
        [HttpPut("settings")]
        public async Task<IActionResult> SaveSettings(
            [FromBody] PayrollSettingsRequest request, CancellationToken ct)
        {
            return await Task.FromResult<IActionResult>(StatusCode(403, new { success = false, message = "Payroll operation requires further validation before it can be enabled." }));
        }

        private async Task<IActionResult> SaveSettingsCore(
            [FromBody] PayrollSettingsRequest request, CancellationToken ct)
        {
            if (request == null ||
                !new[] { "Monthly", "Fortnightly", "Weekly" }.Contains(request.DefaultPayFrequency) ||
                (request.DefaultPayDay.HasValue &&
                 (request.DefaultPayDay.Value < 1 || request.DefaultPayDay.Value > 31)))
            {
                return BadRequest(new { success = false, message = "Enter valid payroll defaults." });
            }

            // Validate every configured General Ledger account against store 001
            // before persisting the payroll account mapping.
            var accountMappings = new (string Name, string? Code)[]
            {
                ("Payroll Clearing Account", request.PayrollClearingAccount),
                ("Salaries Expense Account", request.SalariesExpenseAccount),
                ("PAYE Liability Account", request.PayeLiabilityAccount),
                ("UIF Employee Liability Account", request.UifEmployeeLiabilityAccount),
                ("UIF Employer Liability Account", request.UifEmployerLiabilityAccount),
                ("SDL Liability Account", request.SdlLiabilityAccount)
            };

            try
            {
                await using var cn = await OpenConnectionAsync(ct);

                foreach (var mapping in accountMappings)
                {
                    var code = mapping.Code?.Trim();
                    if (string.IsNullOrWhiteSpace(code))
                        continue;

                    const string validateSql = @"
SELECT COUNT(*)
FROM tblledger
WHERE Number=@AccountCode
  AND Store='001'
  AND COALESCE(Blocked,0)=0;";

                    await using var validateCmd = new MySqlCommand(validateSql, cn);
                    validateCmd.Parameters.AddWithValue("@AccountCode", code);
                    var exists = Convert.ToInt32(await validateCmd.ExecuteScalarAsync(ct));
                    if (exists == 0)
                    {
                        return BadRequest(new
                        {
                            success = false,
                            message = $"{mapping.Name}: account '{code}' was not found or is blocked in store 001. Please search and select a valid account."
                        });
                    }
                }

                const string sql = @"
INSERT INTO tblbo_payroll_settings
(ID,default_pay_frequency,payroll_clearing_account,salaries_expense_account,
 paye_liability_account,uif_employee_liability_account,uif_employer_liability_account,
 sdl_liability_account,default_pay_day,is_active)
VALUES
(1,@Frequency,@Clearing,@Salaries,@Paye,@UifEmployee,@UifEmployer,@Sdl,@PayDay,1)
ON DUPLICATE KEY UPDATE
 default_pay_frequency=VALUES(default_pay_frequency),
 payroll_clearing_account=VALUES(payroll_clearing_account),
 salaries_expense_account=VALUES(salaries_expense_account),
 paye_liability_account=VALUES(paye_liability_account),
 uif_employee_liability_account=VALUES(uif_employee_liability_account),
 uif_employer_liability_account=VALUES(uif_employer_liability_account),
 sdl_liability_account=VALUES(sdl_liability_account),
 default_pay_day=VALUES(default_pay_day),
 is_active=1;";

                await using var cmd = new MySqlCommand(sql, cn);
                cmd.Parameters.AddWithValue("@Frequency", request.DefaultPayFrequency);
                cmd.Parameters.AddWithValue("@Clearing", (object?)(request.PayrollClearingAccount?.Trim()) ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@Salaries", (object?)(request.SalariesExpenseAccount?.Trim()) ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@Paye", (object?)(request.PayeLiabilityAccount?.Trim()) ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@UifEmployee", (object?)(request.UifEmployeeLiabilityAccount?.Trim()) ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@UifEmployer", (object?)(request.UifEmployerLiabilityAccount?.Trim()) ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@Sdl", (object?)(request.SdlLiabilityAccount?.Trim()) ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@PayDay", (object?)request.DefaultPayDay ?? DBNull.Value);
                await cmd.ExecuteNonQueryAsync(ct);
                return Ok(new { success = true, message = "Payroll settings saved." });
            }
            catch (Exception ex) { return ServerError(ex, "save payroll settings"); }
        }

        // GET api/payroll/employees/{employeeId}/components
        [HttpGet("employees/{employeeId:long}/components")]
        [CompanyOperation("GET", "payroll-management")]
        public async Task<IActionResult> EmployeeComponents(long employeeId, CancellationToken ct)
        {
            const string sql = @"
SELECT ec.ID AS id, ec.employee_id AS employeeId, ec.component_id AS componentId,
       c.component_code AS componentCode, c.component_name AS componentName,
       c.component_category AS componentCategory, ec.calculation_method AS calculationMethod,
       ec.amount_or_rate AS amountOrRate, ec.effective_from AS effectiveFrom,
       ec.effective_to AS effectiveTo, ec.is_active AS isActive, ec.notes AS notes
FROM tblbo_payroll_employee_components ec
INNER JOIN tblbo_payroll_components c ON c.ID=ec.component_id
WHERE ec.employee_id=@EmployeeId
ORDER BY ec.effective_from DESC, c.display_order, c.component_name;";
            try
            {
                await using var cn = await OpenConnectionAsync(ct);
                await using var cmd = new MySqlCommand(sql, cn);
                cmd.Parameters.AddWithValue("@EmployeeId", employeeId);
                var rows = new List<object>();
                await using var r = await cmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                {
                    rows.Add(new
                    {
                        id = Convert.ToInt64(r["id"]),
                        employeeId = Convert.ToInt64(r["employeeId"]),
                        componentId = Convert.ToInt64(r["componentId"]),
                        componentCode = r["componentCode"].ToString(),
                        componentName = r["componentName"].ToString(),
                        componentCategory = r["componentCategory"].ToString(),
                        calculationMethod = r["calculationMethod"].ToString(),
                        amountOrRate = Convert.ToDecimal(r["amountOrRate"]),
                        effectiveFrom = Convert.ToDateTime(r["effectiveFrom"]).ToString("yyyy-MM-dd"),
                        effectiveTo = r["effectiveTo"] == DBNull.Value ? null : Convert.ToDateTime(r["effectiveTo"]).ToString("yyyy-MM-dd"),
                        isActive = Convert.ToBoolean(r["isActive"]),
                        notes = r["notes"] == DBNull.Value ? null : r["notes"].ToString()
                    });
                }
                return Ok(new { success = true, data = rows });
            }
            catch (Exception ex) { return ServerError(ex, "load employee payroll components"); }
        }

        // POST api/payroll/employees/{employeeId}/components
        [HttpPost("employees/{employeeId:long}/components")]
        [CompanyOperation("POST", "payroll-management", MaxBodyBytes = 262144)]
        public async Task<IActionResult> SaveEmployeeComponent(long employeeId,
            [FromBody] SaveEmployeeComponentRequest request, CancellationToken ct)
        {
            var methods = new[] { "FixedAmount", "Percentage", "Manual", "Statutory" };
            if (request == null || request.ComponentId <= 0 || !methods.Contains(request.CalculationMethod) ||
                request.AmountOrRate < 0 || request.EffectiveFrom == default)
                return BadRequest(new { success = false, message = "Enter a component, valid calculation method, non-negative amount/rate and effective date." });

            await using var cn = await OpenConnectionAsync(ct);
            await using var tx = await cn.BeginTransactionAsync(ct);
            try
            {
                await using (var checkEmployee = new MySqlCommand("SELECT COUNT(*) FROM tblbo_hr_employees WHERE ID=@Id", cn, tx))
                {
                    checkEmployee.Parameters.AddWithValue("@Id", employeeId);
                    if (Convert.ToInt32(await checkEmployee.ExecuteScalarAsync(ct)) == 0)
                        return NotFound(new { success = false, message = "Employee was not found." });
                }
                await using (var checkComponent = new MySqlCommand("SELECT COUNT(*) FROM tblbo_payroll_components WHERE ID=@Id AND is_enabled=1", cn, tx))
                {
                    checkComponent.Parameters.AddWithValue("@Id", request.ComponentId);
                    if (Convert.ToInt32(await checkComponent.ExecuteScalarAsync(ct)) == 0)
                        return BadRequest(new { success = false, message = "The selected payroll component is not enabled or does not exist." });
                }

                const string closeSql = @"
UPDATE tblbo_payroll_employee_components
SET effective_to=DATE_SUB(@EffectiveFrom, INTERVAL 1 DAY), is_active=0
WHERE employee_id=@EmployeeId AND component_id=@ComponentId AND is_active=1
  AND effective_from<@EffectiveFrom AND (effective_to IS NULL OR effective_to>=@EffectiveFrom);";
                await using (var close = new MySqlCommand(closeSql, cn, tx))
                {
                    close.Parameters.AddWithValue("@EffectiveFrom", request.EffectiveFrom.Date);
                    close.Parameters.AddWithValue("@EmployeeId", employeeId);
                    close.Parameters.AddWithValue("@ComponentId", request.ComponentId);
                    await close.ExecuteNonQueryAsync(ct);
                }
                const string futureSql = @"
UPDATE tblbo_payroll_employee_components
SET is_active=0
WHERE employee_id=@EmployeeId AND component_id=@ComponentId AND is_active=1
  AND effective_from>@EffectiveFrom;";
                await using (var future = new MySqlCommand(futureSql, cn, tx))
                {
                    future.Parameters.AddWithValue("@EffectiveFrom", request.EffectiveFrom.Date);
                    future.Parameters.AddWithValue("@EmployeeId", employeeId);
                    future.Parameters.AddWithValue("@ComponentId", request.ComponentId);
                    await future.ExecuteNonQueryAsync(ct);
                }
                const string insertSql = @"
INSERT INTO tblbo_payroll_employee_components
(employee_id,component_id,calculation_method,amount_or_rate,effective_from,is_active,notes,created_by)
VALUES (@EmployeeId,@ComponentId,@Method,@Amount,@EffectiveFrom,1,@Notes,@CreatedBy)
ON DUPLICATE KEY UPDATE
 ID=LAST_INSERT_ID(ID),
 calculation_method=VALUES(calculation_method),
 amount_or_rate=VALUES(amount_or_rate),
 effective_to=NULL,
 is_active=1,
 notes=VALUES(notes),
 created_by=VALUES(created_by);";
                long id;
                await using (var insert = new MySqlCommand(insertSql, cn, tx))
                {
                    insert.Parameters.AddWithValue("@EmployeeId", employeeId);
                    insert.Parameters.AddWithValue("@ComponentId", request.ComponentId);
                    insert.Parameters.AddWithValue("@Method", request.CalculationMethod);
                    insert.Parameters.AddWithValue("@Amount", request.AmountOrRate);
                    insert.Parameters.AddWithValue("@EffectiveFrom", request.EffectiveFrom.Date);
                    insert.Parameters.AddWithValue("@Notes", (object?)request.Notes ?? DBNull.Value);
                    insert.Parameters.AddWithValue("@CreatedBy", CurrentUser);
                    await insert.ExecuteNonQueryAsync(ct);
                    id = insert.LastInsertedId;
                }
                await tx.CommitAsync(ct);
                return Ok(new { success = true, message = "Employee payroll component saved.", data = new { id } });
            }
            catch (Exception ex)
            {
                await tx.RollbackAsync(ct);
                if (ex is MySqlException mysql && mysql.Number == 1062)
                    return Conflict(new { success = false, message = "A record for this employee, component and effective date already exists." });
                return ServerError(ex, "save employee payroll component");
            }
        }

        // DELETE api/payroll/employees/{employeeId}/components/{assignmentId}
        [HttpDelete("employees/{employeeId:long}/components/{assignmentId:long}")]
        [CompanyOperation("DELETE", "payroll-management")]
        public async Task<IActionResult> DeactivateEmployeeComponent(long employeeId, long assignmentId, CancellationToken ct)
        {
            const string sql = @"
UPDATE tblbo_payroll_employee_components
SET is_active=0, effective_to=COALESCE(effective_to,CURDATE())
WHERE ID=@Id AND employee_id=@EmployeeId AND is_active=1;";
            try
            {
                await using var cn = await OpenConnectionAsync(ct);
                await using var cmd = new MySqlCommand(sql, cn);
                cmd.Parameters.AddWithValue("@Id", assignmentId);
                cmd.Parameters.AddWithValue("@EmployeeId", employeeId);
                var changed = await cmd.ExecuteNonQueryAsync(ct);
                if (changed == 0) return NotFound(new { success = false, message = "Active employee component record was not found." });
                return Ok(new { success = true, message = "Employee payroll component deactivated." });
            }
            catch (Exception ex) { return ServerError(ex, "deactivate employee payroll component"); }
        }

        // GET api/payroll/employees/{employeeId}/tax-profile
        [HttpGet("employees/{employeeId:long}/tax-profile")]
        [CompanyOperation("GET", "payroll-management")]
        public async Task<IActionResult> GetEmployeeTaxProfile(long employeeId, CancellationToken ct)
        {
            try
            {
                await using var cn = await OpenConnectionAsync(ct);
                const string sql = @"
SELECT e.ID,e.employee_number,
       p.tax_number,p.tax_directive_number,p.tax_directive_paye_amount,
       p.additional_paye_per_period,p.medical_scheme_member_count,
       p.medical_scheme_dependant_count,p.retirement_fund_contribution_monthly,
       p.notes,p.updated_at
FROM tblbo_hr_employees e
LEFT JOIN tblbo_payroll_employee_tax_profiles p ON p.employee_id=e.ID
WHERE e.ID=@EmployeeId;";
                await using var cmd = new MySqlCommand(sql, cn);
                cmd.Parameters.AddWithValue("@EmployeeId", employeeId);
                await using var rd = await cmd.ExecuteReaderAsync(ct);
                if (!await rd.ReadAsync(ct)) return NotFound(new { success = false, message = "Employee was not found." });
                return Ok(new
                {
                    success = true,
                    data = new
                    {
                        employeeId = rd.GetInt64(0),
                        employeeNumber = rd.GetString(1),
                        taxNumber = rd.IsDBNull(2) ? null : rd.GetString(2),
                        taxDirectiveNumber = rd.IsDBNull(3) ? null : rd.GetString(3),
                        taxDirectivePayeAmount = rd.IsDBNull(4) ? (decimal?)null : rd.GetDecimal(4),
                        additionalPayePerPeriod = rd.IsDBNull(5) ? 0m : rd.GetDecimal(5),
                        medicalSchemeMemberCount = rd.IsDBNull(6) ? 0 : rd.GetInt32(6),
                        medicalSchemeDependantCount = rd.IsDBNull(7) ? 0 : rd.GetInt32(7),
                        retirementFundContributionMonthly = rd.IsDBNull(8) ? 0m : rd.GetDecimal(8),
                        notes = rd.IsDBNull(9) ? null : rd.GetString(9),
                        updatedAt = rd.IsDBNull(10) ? null : rd.GetDateTime(10).ToString("yyyy-MM-dd HH:mm:ss")
                    }
                });
            }
            catch (Exception ex) { return ServerError(ex, "load employee tax profile"); }
        }

        // PUT api/payroll/employees/{employeeId}/tax-profile
        [HttpPut("employees/{employeeId:long}/tax-profile")]
        [CompanyOperation("PUT", "payroll-management", MaxBodyBytes = 262144)]
        public async Task<IActionResult> SaveEmployeeTaxProfile(long employeeId, [FromBody] EmployeeTaxProfileRequest request, CancellationToken ct)
        {
            if (request == null || request.AdditionalPayePerPeriod < 0 ||
               request.TaxDirectivePayeAmount < 0 || request.MedicalSchemeMemberCount < 0 ||
               request.MedicalSchemeDependantCount < 0 || request.RetirementFundContributionMonthly < 0)
                return BadRequest(new { success = false, message = "Enter valid non-negative tax profile values." });
            try
            {
                await using var cn = await OpenConnectionAsync(ct);
                await using (var check = new MySqlCommand("SELECT 1 FROM tblbo_hr_employees WHERE ID=@Id", cn))
                {
                    check.Parameters.AddWithValue("@Id", employeeId);
                    if (await check.ExecuteScalarAsync(ct) == null) return NotFound(new { success = false, message = "Employee was not found." });
                }
                const string sql = @"
INSERT INTO tblbo_payroll_employee_tax_profiles
(employee_id,tax_number,tax_directive_number,tax_directive_paye_amount,additional_paye_per_period,
 medical_scheme_member_count,medical_scheme_dependant_count,retirement_fund_contribution_monthly,notes,updated_by)
VALUES (@EmployeeId,@TaxNumber,@DirectiveNumber,@DirectiveAmount,@AdditionalPaye,
 @MedicalMembers,@MedicalDependants,@RetirementMonthly,@Notes,@UpdatedBy)
ON DUPLICATE KEY UPDATE
 tax_number=VALUES(tax_number),tax_directive_number=VALUES(tax_directive_number),
 tax_directive_paye_amount=VALUES(tax_directive_paye_amount),
 additional_paye_per_period=VALUES(additional_paye_per_period),
 medical_scheme_member_count=VALUES(medical_scheme_member_count),
 medical_scheme_dependant_count=VALUES(medical_scheme_dependant_count),
 retirement_fund_contribution_monthly=VALUES(retirement_fund_contribution_monthly),
 notes=VALUES(notes),updated_by=VALUES(updated_by),updated_at=CURRENT_TIMESTAMP;";
                await using var cmd = new MySqlCommand(sql, cn);
                cmd.Parameters.AddWithValue("@EmployeeId", employeeId);
                cmd.Parameters.AddWithValue("@TaxNumber", (object?)NullIfBlank(request.TaxNumber) ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@DirectiveNumber", (object?)NullIfBlank(request.TaxDirectiveNumber) ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@DirectiveAmount", (object?)request.TaxDirectivePayeAmount ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@AdditionalPaye", request.AdditionalPayePerPeriod);
                cmd.Parameters.AddWithValue("@MedicalMembers", request.MedicalSchemeMemberCount);
                cmd.Parameters.AddWithValue("@MedicalDependants", request.MedicalSchemeDependantCount);
                cmd.Parameters.AddWithValue("@RetirementMonthly", request.RetirementFundContributionMonthly);
                cmd.Parameters.AddWithValue("@Notes", (object?)NullIfBlank(request.Notes) ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@UpdatedBy", CurrentUser);
                await cmd.ExecuteNonQueryAsync(ct);
                return Ok(new { success = true, message = "Employee tax profile saved." });
            }
            catch (MySqlException ex) when (ex.Number == 1062) { return Conflict(new { success = false, message = "This tax number is already assigned to another employee." }); }
            catch (Exception ex) { return ServerError(ex, "save employee tax profile"); }
        }

        // GET api/payroll/employees/{employeeId}/ytd?taxYear=2027
        [HttpGet("employees/{employeeId:long}/ytd")]
        [CompanyOperation("GET", "payroll-management", "taxYear")]
        public async Task<IActionResult> GetEmployeeYtd(long employeeId, [FromQuery] string taxYear = "2027", CancellationToken ct = default)
        {
            try
            {
                await using var cn = await OpenConnectionAsync(ct);
                const string sql = @"
SELECT employee_id,tax_year,periods_completed,taxable_remuneration_ytd,paye_ytd,
       uif_employee_ytd,retirement_contributions_ytd,medical_scheme_fees_ytd,notes,updated_at
FROM tblbo_payroll_employee_tax_ytd WHERE employee_id=@EmployeeId AND tax_year=@TaxYear;";
                await using var cmd = new MySqlCommand(sql, cn); cmd.Parameters.AddWithValue("@EmployeeId", employeeId); cmd.Parameters.AddWithValue("@TaxYear", taxYear);
                await using var rd = await cmd.ExecuteReaderAsync(ct);
                if (!await rd.ReadAsync(ct)) return Ok(new { success = true, data = new { employeeId, taxYear, exists = false, periodsCompleted = 0, taxableRemunerationYtd = 0m, payeYtd = 0m, uifEmployeeYtd = 0m, retirementContributionsYtd = 0m, medicalSchemeFeesYtd = 0m, notes = (string?)null } });
                return Ok(new
                {
                    success = true,
                    data = new
                    {
                        employeeId = rd.GetInt64(0),
                        taxYear = rd.GetString(1),
                        exists = true,
                        periodsCompleted = rd.GetInt32(2),
                        taxableRemunerationYtd = rd.GetDecimal(3),
                        payeYtd = rd.GetDecimal(4),
                        uifEmployeeYtd = rd.GetDecimal(5),
                        retirementContributionsYtd = rd.GetDecimal(6),
                        medicalSchemeFeesYtd = rd.GetDecimal(7),
                        notes = rd.IsDBNull(8) ? null : rd.GetString(8),
                        updatedAt = rd.IsDBNull(9) ? null : rd.GetDateTime(9).ToString("yyyy-MM-dd HH:mm:ss")
                    }
                });
            }
            catch (Exception ex) { return ServerError(ex, "load employee year-to-date payroll balances"); }
        }

        // PUT api/payroll/employees/{employeeId}/ytd?taxYear=2027
        // Opening balances imported from payroll processed outside BackOffice ERP.
        [HttpPut("employees/{employeeId:long}/ytd")]
        [CompanyOperation("PUT", "payroll-management", "taxYear", MaxBodyBytes = 262144)]
        public async Task<IActionResult> SaveEmployeeYtd(long employeeId, [FromQuery] string taxYear = "2027", [FromBody] EmployeeYtdRequest request = null!, CancellationToken ct = default)
        {
            if (request == null || request.PeriodsCompleted < 0 || request.PeriodsCompleted > 51 ||
               request.TaxableRemunerationYtd < 0 || request.PayeYtd < 0 || request.UifEmployeeYtd < 0 ||
               request.RetirementContributionsYtd < 0 || request.MedicalSchemeFeesYtd < 0)
                return BadRequest(new { success = false, message = "Enter valid non-negative year-to-date balances and completed periods." });
            try
            {
                await using var cn = await OpenConnectionAsync(ct);
                const string sql = @"
INSERT INTO tblbo_payroll_employee_tax_ytd
(employee_id,tax_year,periods_completed,taxable_remuneration_ytd,paye_ytd,uif_employee_ytd,
 retirement_contributions_ytd,medical_scheme_fees_ytd,notes,updated_by)
VALUES (@EmployeeId,@TaxYear,@Periods,@Taxable,@Paye,@Uif,@Retirement,@Medical,@Notes,@UpdatedBy)
ON DUPLICATE KEY UPDATE periods_completed=VALUES(periods_completed),
 taxable_remuneration_ytd=VALUES(taxable_remuneration_ytd),paye_ytd=VALUES(paye_ytd),
 uif_employee_ytd=VALUES(uif_employee_ytd),retirement_contributions_ytd=VALUES(retirement_contributions_ytd),
 medical_scheme_fees_ytd=VALUES(medical_scheme_fees_ytd),notes=VALUES(notes),updated_by=VALUES(updated_by),updated_at=CURRENT_TIMESTAMP;";
                await using var cmd = new MySqlCommand(sql, cn);
                cmd.Parameters.AddWithValue("@EmployeeId", employeeId); cmd.Parameters.AddWithValue("@TaxYear", taxYear);
                cmd.Parameters.AddWithValue("@Periods", request.PeriodsCompleted); cmd.Parameters.AddWithValue("@Taxable", request.TaxableRemunerationYtd);
                cmd.Parameters.AddWithValue("@Paye", request.PayeYtd); cmd.Parameters.AddWithValue("@Uif", request.UifEmployeeYtd);
                cmd.Parameters.AddWithValue("@Retirement", request.RetirementContributionsYtd); cmd.Parameters.AddWithValue("@Medical", request.MedicalSchemeFeesYtd);
                cmd.Parameters.AddWithValue("@Notes", (object?)NullIfBlank(request.Notes) ?? DBNull.Value); cmd.Parameters.AddWithValue("@UpdatedBy", CurrentUser);
                await cmd.ExecuteNonQueryAsync(ct);
                return Ok(new { success = true, message = "Employee year-to-date balances saved." });
            }
            catch (MySqlException ex) when (ex.Number == 1452) { return NotFound(new { success = false, message = "Employee was not found." }); }
            catch (Exception ex) { return ServerError(ex, "save employee year-to-date payroll balances"); }
        }

        private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

        public sealed class EmployeeTaxProfileRequest
        {
            public string? TaxNumber { get; set; }
            public string? TaxDirectiveNumber { get; set; }
            public decimal? TaxDirectivePayeAmount { get; set; }
            public decimal AdditionalPayePerPeriod { get; set; }
            public int MedicalSchemeMemberCount { get; set; }
            public int MedicalSchemeDependantCount { get; set; }
            public decimal RetirementFundContributionMonthly { get; set; }
            public string? Notes { get; set; }
        }
        public sealed class EmployeeYtdRequest
        {
            public int PeriodsCompleted { get; set; }
            public decimal TaxableRemunerationYtd { get; set; }
            public decimal PayeYtd { get; set; }
            public decimal UifEmployeeYtd { get; set; }
            public decimal RetirementContributionsYtd { get; set; }
            public decimal MedicalSchemeFeesYtd { get; set; }
            public string? Notes { get; set; }
        }

        public sealed class SaveEmployeeComponentRequest
        {
            public long ComponentId { get; set; }
            public string CalculationMethod { get; set; } = "FixedAmount";
            public decimal AmountOrRate { get; set; }
            public DateTime EffectiveFrom { get; set; }
            public string? Notes { get; set; }
        }

        public sealed class SaveSalaryRequest
        {
            public string PayFrequency { get; set; } = "Monthly";
            public decimal BasicSalary { get; set; }
            public DateTime EffectiveFrom { get; set; }
            public string? Notes { get; set; }
        }

        public sealed class SaveComponentRequest
        {
            public string ComponentCode { get; set; } = "";
            public string ComponentName { get; set; } = "";
            public string ComponentCategory { get; set; } = "Earning";
            public string CalculationMethod { get; set; } = "Manual";
            public decimal? DefaultValue { get; set; }
            public string? PercentageBasis { get; set; }
            public bool IsTaxable { get; set; }
            public bool AffectsPaye { get; set; }
            public bool AffectsUif { get; set; }
            public bool AffectsSdl { get; set; }
            public bool IsStatutory { get; set; }
            public string? GlAccountCode { get; set; }
            public bool IsEnabled { get; set; } = true;
            public int DisplayOrder { get; set; }
        }

        public sealed class CreatePeriodRequest
        {
            public string PeriodCode { get; set; } = "";
            public string PeriodName { get; set; } = "";
            public string PayFrequency { get; set; } = "Monthly";
            public DateTime PeriodStart { get; set; }
            public DateTime PeriodEnd { get; set; }
            public DateTime PayDate { get; set; }
        }

        public sealed class CreateRunRequest
        {
            public long PeriodId { get; set; }
            public string? RunDescription { get; set; }
        }

        public sealed class PayrollSettingsRequest
        {
            public string DefaultPayFrequency { get; set; } = "Monthly";
            public string? PayrollClearingAccount { get; set; }
            public string? SalariesExpenseAccount { get; set; }
            public string? PayeLiabilityAccount { get; set; }
            public string? UifEmployeeLiabilityAccount { get; set; }
            public string? UifEmployerLiabilityAccount { get; set; }
            public string? SdlLiabilityAccount { get; set; }
            public int? DefaultPayDay { get; set; }
        }

        // POST api/payroll/runs/{runId}/calculate
        // Persists the current validated preview as immutable employee and component snapshots.
        [HttpPost("runs/{runId:long}/calculate")]
        public async Task<IActionResult> CalculateAndSaveRun(long runId, CancellationToken ct)
        {
            return await Task.FromResult<IActionResult>(StatusCode(403, new { success = false, message = "Payroll operation requires further validation before it can be enabled." }));
        }

        private async Task<IActionResult> CalculateAndSaveRunCore(long runId, CancellationToken ct)
        {
            try
            {
                var previewAction = await PreviewRun(runId, ct);
                if (previewAction is not OkObjectResult ok)
                    return previewAction;

                using var previewDoc = JsonDocument.Parse(JsonSerializer.Serialize(ok.Value));
                var root = previewDoc.RootElement;
                if (!root.TryGetProperty("data", out var data))
                    return BadRequest(new { success = false, message = "Payroll preview returned no calculation data." });

                var statutoryCalculated = data.TryGetProperty("statutoryCalculated", out var statutoryEl) && statutoryEl.GetBoolean();
                if (!statutoryCalculated)
                    return BadRequest(new { success = false, message = "Payroll cannot be saved for approval because one or more statutory calculations are not configured." });

                if (!data.TryGetProperty("employees", out var employeesEl) || employeesEl.ValueKind != JsonValueKind.Array || employeesEl.GetArrayLength() == 0)
                    return BadRequest(new { success = false, message = "No eligible employees were found for this payroll run." });

                var blockers = new List<string>();
                foreach (var employee in employeesEl.EnumerateArray())
                {
                    if (employee.TryGetProperty("warnings", out var warningsEl) && warningsEl.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var warning in warningsEl.EnumerateArray())
                        {
                            var warningText = warning.GetString();
                            if (string.IsNullOrWhiteSpace(warningText))
                                continue;

                            // A missing SARS tax number is a compliance warning, not a reason
                            // to stop payroll calculation or employee payment processing.
                            // Keep it in the preview response so HR can follow up.
                            if (warningText.StartsWith(
                                    "Employee SARS tax number has not been captured",
                                    StringComparison.OrdinalIgnoreCase) ||
                                warningText.StartsWith(
                                    "PAYE uses confirmed year-to-date taxable remuneration",
                                    StringComparison.OrdinalIgnoreCase))
                                continue;

                            blockers.Add($"{employee.GetProperty("employeeNumber").GetString()}: {warningText}");
                        }
                    }
                }
                if (blockers.Count > 0)
                {
                    return Conflict(new
                    {
                        success = false,
                        message = "Payroll calculation has outstanding validation items. Resolve them before saving the calculation for approval.",
                        blockers
                    });
                }

                await using var cn = await OpenConnectionAsync(ct);
                await using var tx = await cn.BeginTransactionAsync(ct);

                string runStatus;
                await using (var lockCmd = new MySqlCommand(
                    "SELECT run_status FROM tblbo_payroll_runs WHERE ID=@Id FOR UPDATE", cn, tx))
                {
                    lockCmd.Parameters.AddWithValue("@Id", runId);
                    var value = await lockCmd.ExecuteScalarAsync(ct);
                    if (value == null) return NotFound(new { success = false, message = "Payroll run was not found." });
                    runStatus = Convert.ToString(value) ?? "";
                }
                if (runStatus != "Draft")
                    return Conflict(new { success = false, message = "Only Draft payroll runs can be recalculated." });

                // Remove an earlier Draft snapshot before replacing it.
                await using (var deleteLines = new MySqlCommand(@"
DELETE l FROM tblbo_payroll_run_lines l
INNER JOIN tblbo_payroll_run_employees e ON e.ID=l.run_employee_id
WHERE e.payroll_run_id=@RunId;", cn, tx))
                {
                    deleteLines.Parameters.AddWithValue("@RunId", runId);
                    await deleteLines.ExecuteNonQueryAsync(ct);
                }
                await using (var deleteEmployees = new MySqlCommand(
                    "DELETE FROM tblbo_payroll_run_employees WHERE payroll_run_id=@RunId", cn, tx))
                {
                    deleteEmployees.Parameters.AddWithValue("@RunId", runId);
                    await deleteEmployees.ExecuteNonQueryAsync(ct);
                }

                foreach (var employee in employeesEl.EnumerateArray())
                {
                    long employeeId = employee.GetProperty("employeeId").GetInt64();
                    string employeeNumber = employee.GetProperty("employeeNumber").GetString() ?? "";
                    string employeeName = employee.GetProperty("employeeName").GetString() ?? "";
                    decimal basic = employee.GetProperty("basicSalary").GetDecimal();
                    decimal gross = employee.GetProperty("grossEarnings").GetDecimal();
                    decimal deductions = employee.GetProperty("knownDeductions").GetDecimal()
                        + employee.GetProperty("paye").GetDecimal()
                        + employee.GetProperty("uifEmployee").GetDecimal();
                    decimal employer = employee.GetProperty("uifEmployer").GetDecimal()
                        + employee.GetProperty("sdlEmployer").GetDecimal()
                        + employee.GetProperty("otherEmployerContributions").GetDecimal();
                    decimal net = employee.GetProperty("netPay").GetDecimal();

                    await using var employeeCmd = new MySqlCommand(@"
INSERT INTO tblbo_payroll_run_employees
(payroll_run_id,employee_id,employee_number,employee_name,pay_frequency,basic_salary,
 gross_earnings,employee_deductions,employer_contributions,net_pay,calculation_status,calculation_message)
SELECT @RunId,@EmployeeId,@Number,@Name,p.pay_frequency,@Basic,@Gross,@Deductions,@Employer,@Net,'Calculated',NULL
FROM tblbo_payroll_runs r
JOIN tblbo_payroll_periods p ON p.ID=r.period_id
WHERE r.ID=@RunId;", cn, tx);
                    employeeCmd.Parameters.AddWithValue("@RunId", runId);
                    employeeCmd.Parameters.AddWithValue("@EmployeeId", employeeId);
                    employeeCmd.Parameters.AddWithValue("@Number", employeeNumber);
                    employeeCmd.Parameters.AddWithValue("@Name", employeeName);
                    employeeCmd.Parameters.AddWithValue("@Basic", basic);
                    employeeCmd.Parameters.AddWithValue("@Gross", gross);
                    employeeCmd.Parameters.AddWithValue("@Deductions", deductions);
                    employeeCmd.Parameters.AddWithValue("@Employer", employer);
                    employeeCmd.Parameters.AddWithValue("@Net", net);
                    await employeeCmd.ExecuteNonQueryAsync(ct);
                    long runEmployeeId = employeeCmd.LastInsertedId;

                    if (employee.TryGetProperty("lines", out var linesEl) && linesEl.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var line in linesEl.EnumerateArray())
                        {
                            string code = line.GetProperty("code").GetString() ?? "OTHER";
                            string name = line.GetProperty("name").GetString() ?? code;
                            string category = line.GetProperty("category").GetString() ?? "";
                            decimal amount = line.GetProperty("amount").GetDecimal();
                            if (amount < 0 || !new[] { "Earning", "Deduction", "EmployerContribution" }.Contains(category))
                                throw new InvalidOperationException($"Invalid payroll line for {employeeNumber}: {code}.");

                            await using var lineCmd = new MySqlCommand(@"
INSERT INTO tblbo_payroll_run_lines
(run_employee_id,component_id,component_code,component_name,component_category,
 calculation_method,line_amount,is_taxable,affects_paye,affects_uif,affects_sdl,line_notes)
VALUES (@EmployeeRunId,NULL,@Code,@Name,@Category,'Calculated',@Amount,0,0,0,0,NULL);", cn, tx);
                            lineCmd.Parameters.AddWithValue("@EmployeeRunId", runEmployeeId);
                            lineCmd.Parameters.AddWithValue("@Code", code);
                            lineCmd.Parameters.AddWithValue("@Name", name);
                            lineCmd.Parameters.AddWithValue("@Category", category);
                            lineCmd.Parameters.AddWithValue("@Amount", amount);
                            await lineCmd.ExecuteNonQueryAsync(ct);
                        }
                    }
                }

                decimal grossTotal = data.GetProperty("grossTotal").GetDecimal();
                decimal deductionsTotal = data.GetProperty("totalDeductions").GetDecimal();
                decimal employerTotal = data.GetProperty("employerContributionsTotal").GetDecimal();
                decimal netTotal = data.GetProperty("netTotal").GetDecimal();
                int employeeCount = employeesEl.GetArrayLength();

                await using (var update = new MySqlCommand(@"
UPDATE tblbo_payroll_runs
SET employee_count=@Count,gross_total=@Gross,employee_deductions_total=@Deductions,
    employer_contributions_total=@Employer,net_total=@Net,updated_at=CURRENT_TIMESTAMP
WHERE ID=@RunId AND run_status='Draft';", cn, tx))
                {
                    update.Parameters.AddWithValue("@Count", employeeCount);
                    update.Parameters.AddWithValue("@Gross", grossTotal);
                    update.Parameters.AddWithValue("@Deductions", deductionsTotal);
                    update.Parameters.AddWithValue("@Employer", employerTotal);
                    update.Parameters.AddWithValue("@Net", netTotal);
                    update.Parameters.AddWithValue("@RunId", runId);
                    if (await update.ExecuteNonQueryAsync(ct) != 1)
                        throw new InvalidOperationException("Payroll run changed while the calculation was being saved.");
                }

                await InsertRunAuditAsync(cn, tx, runId, "Calculated", "Draft", "Draft",
                    $"Saved {employeeCount} employee calculation snapshots.", ct);
                await tx.CommitAsync(ct);

                return Ok(new { success = true, message = "Payroll calculation saved. Review the saved figures before submitting for approval.", data = new { runId, employeeCount, grossTotal, deductionsTotal, employerTotal, netTotal } });
            }
            catch (Exception ex) { return ServerError(ex, "save payroll calculation"); }
        }

        // GET api/payroll/runs/{runId}/calculation
        [HttpGet("runs/{runId:long}/calculation")]
        [CompanyOperation("GET", "payroll-management")]
        public async Task<IActionResult> GetSavedRunCalculation(long runId, CancellationToken ct)
        {
            try
            {
                await using var cn = await OpenConnectionAsync(ct);
                var employees = new List<object>();
                await using (var cmd = new MySqlCommand(@"
SELECT ID,employee_id,employee_number,employee_name,pay_frequency,basic_salary,gross_earnings,
       employee_deductions,employer_contributions,net_pay,calculation_status,calculation_message
FROM tblbo_payroll_run_employees WHERE payroll_run_id=@RunId ORDER BY employee_name;", cn))
                {
                    cmd.Parameters.AddWithValue("@RunId", runId);
                    await using var rd = await cmd.ExecuteReaderAsync(ct);
                    while (await rd.ReadAsync(ct))
                    {
                        employees.Add(new
                        {
                            runEmployeeId = rd.GetInt64(0),
                            employeeId = rd.GetInt64(1),
                            employeeNumber = rd.GetString(2),
                            employeeName = rd.GetString(3),
                            payFrequency = rd.GetString(4),
                            basicSalary = rd.GetDecimal(5),
                            grossEarnings = rd.GetDecimal(6),
                            employeeDeductions = rd.GetDecimal(7),
                            employerContributions = rd.GetDecimal(8),
                            netPay = rd.GetDecimal(9),
                            calculationStatus = rd.GetString(10),
                            calculationMessage = rd.IsDBNull(11) ? null : rd.GetString(11)
                        });
                    }
                }
                var lines = new List<object>();
                await using (var cmd = new MySqlCommand(@"
SELECT e.employee_number,e.employee_name,l.component_code,l.component_name,
       l.component_category,l.calculation_method,l.line_amount
FROM tblbo_payroll_run_lines l
JOIN tblbo_payroll_run_employees e ON e.ID=l.run_employee_id
WHERE e.payroll_run_id=@RunId
ORDER BY e.employee_name,l.ID;", cn))
                {
                    cmd.Parameters.AddWithValue("@RunId", runId);
                    await using var rd = await cmd.ExecuteReaderAsync(ct);
                    while (await rd.ReadAsync(ct))
                        lines.Add(new
                        {
                            employeeNumber = rd.GetString(0),
                            employeeName = rd.GetString(1),
                            code = rd.GetString(2),
                            name = rd.GetString(3),
                            category = rd.GetString(4),
                            method = rd.IsDBNull(5) ? null : rd.GetString(5),
                            amount = rd.GetDecimal(6)
                        });
                }
                return Ok(new { success = true, data = new { runId, employees, lines } });
            }
            catch (Exception ex) { return ServerError(ex, "load saved payroll calculation"); }
        }

        // POST api/payroll/runs/{runId}/submit
        // Payroll submits to the central Approval Centre. No approval decisions are made here.
        [HttpPost("runs/{runId:long}/submit")]
        public async Task<IActionResult> SubmitRunForApproval(long runId, CancellationToken ct)
        {
            return await Task.FromResult<IActionResult>(StatusCode(403, new { success = false, message = "Payroll operation requires further validation before it can be enabled." }));
        }

        private async Task<IActionResult> SubmitRunForApprovalCore(long runId, CancellationToken ct)
        {
            const string store = "001";

            try
            {
                await using var cn = await OpenConnectionAsync(ct);
                await using var tx = await cn.BeginTransactionAsync(ct);

                string runStatus;
                string runNumber;
                string periodName;
                string departmentCode;
                DateTime payDate;
                int employeeCount;
                decimal grossTotal, deductionsTotal, employerTotal, netTotal;

                const string runSql = @"
SELECT r.run_status, r.run_number, p.period_name, d.department_code,
       p.pay_date, r.employee_count, r.gross_total,
       r.employee_deductions_total, r.employer_contributions_total, r.net_total
FROM tblbo_payroll_runs r
INNER JOIN tblbo_payroll_periods p ON p.ID=r.period_id
LEFT JOIN tblbo_hr_departments d ON d.ID=r.department_id
WHERE r.ID=@Id
FOR UPDATE;";

                await using (var cmd = new MySqlCommand(runSql, cn, tx))
                {
                    cmd.Parameters.AddWithValue("@Id", runId);
                    await using var rd = await cmd.ExecuteReaderAsync(ct);
                    if (!await rd.ReadAsync(ct))
                        return NotFound(new { success = false, message = "Payroll run was not found." });

                    runStatus = rd.GetString(rd.GetOrdinal("run_status"));
                    runNumber = rd.GetString(rd.GetOrdinal("run_number"));
                    periodName = rd.GetString(rd.GetOrdinal("period_name"));
                    departmentCode = rd.IsDBNull(rd.GetOrdinal("department_code")) ? "" : rd.GetString("department_code");
                    payDate = rd.GetDateTime(rd.GetOrdinal("pay_date"));
                    employeeCount = rd.GetInt32(rd.GetOrdinal("employee_count"));
                    grossTotal = rd.GetDecimal(rd.GetOrdinal("gross_total"));
                    deductionsTotal = rd.GetDecimal(rd.GetOrdinal("employee_deductions_total"));
                    employerTotal = rd.GetDecimal(rd.GetOrdinal("employer_contributions_total"));
                    netTotal = rd.GetDecimal(rd.GetOrdinal("net_total"));
                }

                if (runStatus != "Draft")
                    return Conflict(new { success = false, message = "Only Draft payroll runs can be submitted." });

                if (employeeCount <= 0)
                    return BadRequest(new { success = false, message = "Calculate and save the payroll run before submitting it." });

                int calculatedCount;
                await using (var cmd = new MySqlCommand(@"
SELECT COUNT(*) FROM tblbo_payroll_run_employees
WHERE payroll_run_id=@Id AND calculation_status='Calculated';", cn, tx))
                {
                    cmd.Parameters.AddWithValue("@Id", runId);
                    calculatedCount = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
                }

                if (calculatedCount != employeeCount)
                    return Conflict(new { success = false, message = "Not all employees have a successful saved calculation." });

                // Reuse the configured central approval matrix for the fixed head-office store 001.
                const string rulesSql = @"
SELECT StepNo, StepName, ApproverType, ApproverUserId,
       ApproverRole, RequiredApprovals
FROM tblapprovalrule
WHERE RequestType='PAYROLL_RUN'
  AND IsActive=1
  AND (Store IS NULL OR Store=@store)
  AND (DepartmentCode IS NULL OR DepartmentCode='' OR DepartmentCode=@departmentCode)
  AND (MinimumAmount IS NULL OR @amount>=MinimumAmount)
  AND (MaximumAmount IS NULL OR @amount<=MaximumAmount)
  AND (EffectiveFrom IS NULL OR EffectiveFrom<=@payDate)
  AND (EffectiveTo IS NULL OR EffectiveTo>=@payDate)
ORDER BY StepNo, ID;";

                var rules = new List<(int StepNo, string StepName, string ApproverType,
                    string ApproverUserId, string ApproverRole, int RequiredApprovals)>();

                await using (var cmd = new MySqlCommand(rulesSql, cn, tx))
                {
                    cmd.Parameters.AddWithValue("@store", store);
                    cmd.Parameters.AddWithValue("@departmentCode", departmentCode);
                    cmd.Parameters.AddWithValue("@amount", grossTotal);
                    cmd.Parameters.AddWithValue("@payDate", payDate.Date);

                    await using var rd = await cmd.ExecuteReaderAsync(ct);
                    while (await rd.ReadAsync(ct))
                    {
                        rules.Add((
                            Convert.ToInt32(rd["StepNo"]),
                            Convert.ToString(rd["StepName"]) ?? "Payroll approval",
                            Convert.ToString(rd["ApproverType"]) ?? "User",
                            Convert.ToString(rd["ApproverUserId"]) ?? "",
                            Convert.ToString(rd["ApproverRole"]) ?? "",
                            Math.Max(1, Convert.ToInt32(rd["RequiredApprovals"]))));
                    }
                }

                if (rules.Count == 0)
                    return BadRequest(new
                    {
                        success = false,
                        message = "No active PAYROLL_RUN approval rule is configured for store 001 and this payroll amount. Configure the approval route in Approval Centre before submitting."
                    });

                // The current Approval Centre decision endpoint resolves assigned users explicitly.
                // Do not create an un-actionable request from a role-only rule.
                if (rules.Any(x => string.IsNullOrWhiteSpace(x.ApproverUserId)))
                    return BadRequest(new
                    {
                        success = false,
                        message = "Every active PAYROLL_RUN approval step must have an explicitly assigned approver user. Role-only approval assignment is not supported by the current Approval Centre inbox."
                    });

                var firstRule = rules[0];
                string requestNumber = "APR-PAY-" + DateTime.UtcNow.ToString("yyyyMMddHHmmssfff")
                    + Guid.NewGuid().ToString("N")[..4];

                const string requestSql = @"
INSERT INTO tblapprovalrequest
(RequestNumber, RequestType, SourceModule, SourceTable, SourceRecordId,
 SourceDocumentNumber, Store, DepartmentCode, RequestedBy, RequestTitle,
 RequestDescription, BusinessReason, Amount, CurrencyCode, Priority, Status,
 CurrentStepNo, CurrentApproverUserId, CurrentApproverRole, SubmittedAt,
 CreatedBy, UpdatedBy)
VALUES
(@requestNumber, 'PAYROLL_RUN', 'Payroll', 'tblbo_payroll_runs', @runId,
 @runNumber, @store, @departmentCode, @username, @title,
 @description, @reason, @amount, 'ZAR', 'High', 'Pending',
 @stepNo, @approverUserId, @approverRole, NOW(), @username, @username);
SELECT LAST_INSERT_ID();";

                long approvalRequestId;
                await using (var cmd = new MySqlCommand(requestSql, cn, tx))
                {
                    cmd.Parameters.AddWithValue("@requestNumber", requestNumber);
                    cmd.Parameters.AddWithValue("@runId", runId);
                    cmd.Parameters.AddWithValue("@runNumber", runNumber);
                    cmd.Parameters.AddWithValue("@store", store);
                    cmd.Parameters.AddWithValue("@departmentCode",
                        string.IsNullOrWhiteSpace(departmentCode) ? (object)DBNull.Value : departmentCode);
                    cmd.Parameters.AddWithValue("@username", CurrentUser);
                    cmd.Parameters.AddWithValue("@title", $"Payroll run {runNumber} - {periodName}");
                    cmd.Parameters.AddWithValue("@description",
                        $"Payroll period: {periodName}. Pay date: {payDate:yyyy-MM-dd}. " +
                        $"Employees: {employeeCount}. Gross: R {grossTotal:N2}. " +
                        $"Employee deductions: R {deductionsTotal:N2}. " +
                        $"Employer contributions: R {employerTotal:N2}. Net pay: R {netTotal:N2}.");
                    cmd.Parameters.AddWithValue("@reason", "Payroll run submitted for central review and approval.");
                    cmd.Parameters.AddWithValue("@amount", grossTotal);
                    cmd.Parameters.AddWithValue("@stepNo", firstRule.StepNo);
                    cmd.Parameters.AddWithValue("@approverUserId", firstRule.ApproverUserId);
                    cmd.Parameters.AddWithValue("@approverRole",
                        string.IsNullOrWhiteSpace(firstRule.ApproverRole) ? (object)DBNull.Value : firstRule.ApproverRole);

                    approvalRequestId = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct));
                }

                const string stepSql = @"
INSERT INTO tblapprovalstep
(ApprovalRequestId, StepNo, StepName, ApproverType, ApproverUserId,
 ApproverRole, AssignedAt, Decision, IsMandatory, MinimumApprovals)
VALUES
(@requestId, @stepNo, @stepName, @approverType, @approverUserId,
 @approverRole, CASE WHEN @isFirst=1 THEN NOW() ELSE NULL END,
 @decision, 1, @minimumApprovals);";

                foreach (var rule in rules)
                {
                    await using var cmd = new MySqlCommand(stepSql, cn, tx);
                    cmd.Parameters.AddWithValue("@requestId", approvalRequestId);
                    cmd.Parameters.AddWithValue("@stepNo", rule.StepNo);
                    cmd.Parameters.AddWithValue("@stepName", rule.StepName);
                    cmd.Parameters.AddWithValue("@approverType", rule.ApproverType);
                    cmd.Parameters.AddWithValue("@approverUserId", rule.ApproverUserId);
                    cmd.Parameters.AddWithValue("@approverRole",
                        string.IsNullOrWhiteSpace(rule.ApproverRole) ? (object)DBNull.Value : rule.ApproverRole);
                    cmd.Parameters.AddWithValue("@isFirst", rule.StepNo == firstRule.StepNo ? 1 : 0);
                    cmd.Parameters.AddWithValue("@decision", rule.StepNo == firstRule.StepNo ? "Pending" : "Waiting");
                    cmd.Parameters.AddWithValue("@minimumApprovals", rule.RequiredApprovals);
                    await cmd.ExecuteNonQueryAsync(ct);
                }

                await using (var history = new MySqlCommand(@"
INSERT INTO tblapprovalhistory
(ApprovalRequestId, ActionType, FromStatus, ToStatus, ActionBy, Comment)
VALUES (@requestId, 'Submitted', 'Draft', 'Pending', @username, @comment);", cn, tx))
                {
                    history.Parameters.AddWithValue("@requestId", approvalRequestId);
                    history.Parameters.AddWithValue("@username", CurrentUser);
                    history.Parameters.AddWithValue("@comment",
                        $"Payroll run {runNumber} submitted for approval under store {store}.");
                    await history.ExecuteNonQueryAsync(ct);
                }

                await using (var update = new MySqlCommand(@"
UPDATE tblbo_payroll_runs
SET run_status='Pending Approval', updated_at=CURRENT_TIMESTAMP
WHERE ID=@Id AND run_status='Draft';", cn, tx))
                {
                    update.Parameters.AddWithValue("@Id", runId);
                    if (await update.ExecuteNonQueryAsync(ct) != 1)
                        throw new InvalidOperationException("Payroll run status changed while the approval request was being created.");
                }

                await InsertRunAuditAsync(cn, tx, runId, "SubmittedForApproval", "Draft", "Pending Approval",
                    $"Submitted to Approval Centre as {requestNumber}; store {store}.", ct);

                await tx.CommitAsync(ct);
                return Ok(new
                {
                    success = true,
                    message = $"Payroll run submitted to Approval Centre. Request {requestNumber}.",
                    data = new { approvalRequestId, requestNumber, store, approvalStatus = "Pending" }
                });
            }
            catch (Exception ex) { return ServerError(ex, "submit payroll run to Approval Centre"); }
        }

        // GET api/payroll/runs/{runId}/audit

        // POST api/payroll/runs/{runId}/process
        // Posts the approved payroll directly to the General Ledger in one transaction.
        // This is intentionally a dedicated payroll posting path: it never calls the
        // general PostAll endpoint, which could post unrelated journal batches.
        // GET api/payroll/runs/{runId}/bank-payments
        // Validates employee bank details and returns a masked payment summary.
        // Only approved or processed payroll runs may be reviewed for payment.
        [HttpGet("runs/{runId:long}/bank-payments")]
        [CompanyOperation("GET", "payroll-management")]
        public async Task<IActionResult> GetPayrollBankPayments(long runId, CancellationToken ct)
        {
            try
            {
                await using var cn = await OpenConnectionAsync(ct);

                string runNumber;
                string runStatus;
                string periodName;
                DateTime payDate;
                await using (var header = new MySqlCommand(@"
SELECT r.run_number,r.run_status,p.period_name,p.pay_date
FROM tblbo_payroll_runs r
INNER JOIN tblbo_payroll_periods p ON p.ID=r.period_id
WHERE r.ID=@RunId
LIMIT 1;", cn))
                {
                    header.Parameters.AddWithValue("@RunId", runId);
                    await using var rd = await header.ExecuteReaderAsync(ct);
                    if (!await rd.ReadAsync(ct))
                        return NotFound(new { success = false, message = "Payroll run was not found." });

                    runNumber = rd.IsDBNull(0) ? "" : rd.GetString(0);
                    runStatus = rd.IsDBNull(1) ? "" : rd.GetString(1);
                    periodName = rd.IsDBNull(2) ? "" : rd.GetString(2);
                    payDate = Convert.ToDateTime(rd.GetValue(3)).Date;
                }

                if (runStatus != "Approved" && runStatus != "Processed")
                    return Conflict(new
                    {
                        success = false,
                        message = "Bank payment details are available only after the payroll run has been fully approved."
                    });

                var rows = new List<object>();
                int readyCount = 0;
                int incompleteCount = 0;
                decimal totalNetPay = 0m;

                const string sql = @"
SELECT e.employee_id,e.employee_number,e.employee_name,e.net_pay,
       b.bank_name,b.account_holder,b.account_number,b.branch_code,b.account_type
FROM tblbo_payroll_run_employees e
LEFT JOIN tblbo_hr_employee_bank_details b ON b.employee_id=e.employee_id
WHERE e.payroll_run_id=@RunId
  AND e.calculation_status='Calculated'
ORDER BY e.employee_name,e.employee_number;";

                await using (var cmd = new MySqlCommand(sql, cn))
                {
                    cmd.Parameters.AddWithValue("@RunId", runId);
                    await using var rd = await cmd.ExecuteReaderAsync(ct);
                    while (await rd.ReadAsync(ct))
                    {
                        string bankName = rd.IsDBNull(4) ? "" : rd.GetString(4).Trim();
                        string accountHolder = rd.IsDBNull(5) ? "" : rd.GetString(5).Trim();
                        string accountNumber = rd.IsDBNull(6) ? "" : rd.GetString(6).Trim();
                        string branchCode = rd.IsDBNull(7) ? "" : rd.GetString(7).Trim();
                        string accountType = rd.IsDBNull(8) ? "" : rd.GetString(8).Trim();
                        decimal netPay = Convert.ToDecimal(rd.GetValue(3));

                        var missing = new List<string>();
                        if (string.IsNullOrWhiteSpace(bankName)) missing.Add("Bank Name");
                        if (string.IsNullOrWhiteSpace(accountHolder)) missing.Add("Account Holder");
                        if (string.IsNullOrWhiteSpace(accountNumber)) missing.Add("Account Number");
                        if (string.IsNullOrWhiteSpace(branchCode)) missing.Add("Branch Code");
                        if (string.IsNullOrWhiteSpace(accountType)) missing.Add("Account Type");

                        bool isReady = missing.Count == 0;
                        if (isReady) readyCount++; else incompleteCount++;
                        totalNetPay += netPay;

                        string maskedAccount = string.IsNullOrWhiteSpace(accountNumber)
                            ? ""
                            : accountNumber.Length <= 4
                                ? new string('•', accountNumber.Length)
                                : new string('•', accountNumber.Length - 4) + accountNumber.Substring(accountNumber.Length - 4);

                        rows.Add(new
                        {
                            employeeId = Convert.ToInt64(rd.GetValue(0)),
                            employeeNumber = rd.IsDBNull(1) ? "" : rd.GetString(1),
                            employeeName = rd.IsDBNull(2) ? "" : rd.GetString(2),
                            netPay,
                            bankName = string.IsNullOrWhiteSpace(bankName) ? null : bankName,
                            accountHolder = string.IsNullOrWhiteSpace(accountHolder) ? null : accountHolder,
                            accountNumberMasked = maskedAccount,
                            branchCode = string.IsNullOrWhiteSpace(branchCode) ? null : branchCode,
                            accountType = string.IsNullOrWhiteSpace(accountType) ? null : accountType,
                            isReady,
                            missingFields = missing
                        });
                    }
                }

                return Ok(new
                {
                    success = true,
                    data = new
                    {
                        runId,
                        runNumber,
                        runStatus,
                        periodName,
                        payDate = payDate.ToString("yyyy-MM-dd"),
                        employeeCount = rows.Count,
                        readyCount,
                        incompleteCount,
                        totalNetPay,
                        canCreatePaymentBatch = rows.Count > 0 && incompleteCount == 0,
                        employees = rows
                    }
                });
            }
            catch (Exception ex) { return ServerError(ex, "validate payroll bank details and load payment summary"); }
        }


        // POST api/payroll/runs/{runId}/payment-batches
        // Creates exactly one payment batch for a processed payroll run.
        // Payment is deliberately separate from payroll GL posting.
        [HttpPost("runs/{runId:long}/payment-batches")]
        public async Task<IActionResult> CreatePayrollPaymentBatch(long runId, [FromBody] JsonElement body, CancellationToken ct)
        {
            return await Task.FromResult<IActionResult>(StatusCode(403, new { success = false, message = "Payroll operation requires further validation before it can be enabled." }));
        }

        private async Task<IActionResult> CreatePayrollPaymentBatchCore(long runId, [FromBody] JsonElement body, CancellationToken ct)
        {
            string paymentMethod = body.TryGetProperty("paymentMethod", out var methodEl)
                ? (methodEl.GetString() ?? "").Trim()
                : "";

            if (paymentMethod != "BankFile" && paymentMethod != "ManualTransfer")
                return BadRequest(new { success = false, message = "Choose BankFile or ManualTransfer as the payment method." });

            await using var cn = await OpenConnectionAsync(ct);
            await using var tx = await cn.BeginTransactionAsync(ct);

            try
            {
                string runNumber;
                string runStatus;
                DateTime payDate;

                await using (var runCmd = new MySqlCommand(@"
SELECT r.run_number,r.run_status,p.pay_date
FROM tblbo_payroll_runs r
INNER JOIN tblbo_payroll_periods p ON p.ID=r.period_id
WHERE r.ID=@RunId
FOR UPDATE;", cn, tx))
                {
                    runCmd.Parameters.AddWithValue("@RunId", runId);
                    await using var rd = await runCmd.ExecuteReaderAsync(ct);
                    if (!await rd.ReadAsync(ct))
                        return NotFound(new { success = false, message = "Payroll run was not found." });
                    runNumber = rd.GetString(0);
                    runStatus = rd.GetString(1);
                    payDate = Convert.ToDateTime(rd.GetValue(2)).Date;
                }

                if (runStatus != "Processed")
                    return Conflict(new { success = false, message = "Process and post the payroll run to the General Ledger before creating its payment batch." });

                await using (var existing = new MySqlCommand(
                    "SELECT ID,payment_batch_number FROM tblbo_payroll_payment_batches WHERE payroll_run_id=@RunId LIMIT 1;",
                    cn, tx))
                {
                    existing.Parameters.AddWithValue("@RunId", runId);
                    await using var rd = await existing.ExecuteReaderAsync(ct);
                    if (await rd.ReadAsync(ct))
                        return Conflict(new
                        {
                            success = false,
                            message = "A payment batch already exists for this payroll run. Open the existing batch instead of creating another.",
                            data = new { batchId = rd.GetInt64(0), batchNumber = rd.GetString(1) }
                        });
                }

                var employees = new List<(long RunEmployeeId, long EmployeeId, string Number, string Name,
                    decimal NetPay, string Bank, string Holder, string Account, string Branch, string AccountType)>();

                await using (var employeesCmd = new MySqlCommand(@"
SELECT e.ID,e.employee_id,e.employee_number,e.employee_name,e.net_pay,
       b.bank_name,b.account_holder,b.account_number,b.branch_code,b.account_type
FROM tblbo_payroll_run_employees e
LEFT JOIN tblbo_hr_employee_bank_details b ON b.employee_id=e.employee_id
WHERE e.payroll_run_id=@RunId
  AND e.calculation_status='Calculated'
  AND e.net_pay > 0
ORDER BY e.employee_name,e.employee_number;", cn, tx))
                {
                    employeesCmd.Parameters.AddWithValue("@RunId", runId);
                    await using var rd = await employeesCmd.ExecuteReaderAsync(ct);
                    while (await rd.ReadAsync(ct))
                    {
                        string bank = rd.IsDBNull(5) ? "" : rd.GetString(5).Trim();
                        string holder = rd.IsDBNull(6) ? "" : rd.GetString(6).Trim();
                        string account = rd.IsDBNull(7) ? "" : rd.GetString(7).Trim();
                        string branch = rd.IsDBNull(8) ? "" : rd.GetString(8).Trim();
                        string accountType = rd.IsDBNull(9) ? "" : rd.GetString(9).Trim();

                        var missing = new List<string>();
                        if (string.IsNullOrWhiteSpace(bank)) missing.Add("Bank Name");
                        if (string.IsNullOrWhiteSpace(holder)) missing.Add("Account Holder");
                        if (string.IsNullOrWhiteSpace(account)) missing.Add("Account Number");
                        if (string.IsNullOrWhiteSpace(branch)) missing.Add("Branch Code");
                        if (string.IsNullOrWhiteSpace(accountType)) missing.Add("Account Type");

                        if (missing.Count > 0)
                            return Conflict(new
                            {
                                success = false,
                                message = $"Bank details are incomplete for {rd.GetString(3)} ({rd.GetString(2)}): {string.Join(", ", missing)}."
                            });

                        employees.Add((
                            rd.GetInt64(0), rd.GetInt64(1), rd.GetString(2), rd.GetString(3),
                            Convert.ToDecimal(rd.GetValue(4)), bank, holder, account, branch, accountType));
                    }
                }

                if (employees.Count == 0)
                    return Conflict(new { success = false, message = "There are no positive net-pay employee records in this payroll run." });

                string batchNumber = "PB-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss") + "-" +
                    Guid.NewGuid().ToString("N").Substring(0, 4).ToUpperInvariant();
                decimal total = employees.Sum(x => x.NetPay);
                string actor = CurrentUser;

                await using (var insertBatch = new MySqlCommand(@"
INSERT INTO tblbo_payroll_payment_batches
(payment_batch_number,payroll_run_id,payment_method,batch_status,currency_code,pay_date,
 employee_count,total_amount,paid_amount,created_by)
VALUES (@Number,@RunId,@Method,'Draft','ZAR',@PayDate,@Count,@Total,0,@CreatedBy);", cn, tx))
                {
                    insertBatch.Parameters.AddWithValue("@Number", batchNumber);
                    insertBatch.Parameters.AddWithValue("@RunId", runId);
                    insertBatch.Parameters.AddWithValue("@Method", paymentMethod);
                    insertBatch.Parameters.AddWithValue("@PayDate", payDate);
                    insertBatch.Parameters.AddWithValue("@Count", employees.Count);
                    insertBatch.Parameters.AddWithValue("@Total", total);
                    insertBatch.Parameters.AddWithValue("@CreatedBy", actor);
                    await insertBatch.ExecuteNonQueryAsync(ct);
                }

                long batchId = 0;
                await using (var idCmd = new MySqlCommand("SELECT LAST_INSERT_ID();", cn, tx))
                    batchId = Convert.ToInt64(await idCmd.ExecuteScalarAsync(ct));

                foreach (var e in employees)
                {
                    await using var lineCmd = new MySqlCommand(@"
INSERT INTO tblbo_payroll_payment_batch_lines
(payment_batch_id,run_employee_id,employee_id,employee_number,employee_name,bank_name,
 account_holder,account_number,branch_code,account_type,net_pay,payment_status)
VALUES (@BatchId,@RunEmployeeId,@EmployeeId,@Number,@Name,@Bank,@Holder,@Account,@Branch,@AccountType,@Net,'Pending');", cn, tx);
                    lineCmd.Parameters.AddWithValue("@BatchId", batchId);
                    lineCmd.Parameters.AddWithValue("@RunEmployeeId", e.RunEmployeeId);
                    lineCmd.Parameters.AddWithValue("@EmployeeId", e.EmployeeId);
                    lineCmd.Parameters.AddWithValue("@Number", e.Number);
                    lineCmd.Parameters.AddWithValue("@Name", e.Name);
                    lineCmd.Parameters.AddWithValue("@Bank", e.Bank);
                    lineCmd.Parameters.AddWithValue("@Holder", e.Holder);
                    lineCmd.Parameters.AddWithValue("@Account", e.Account);
                    lineCmd.Parameters.AddWithValue("@Branch", e.Branch);
                    lineCmd.Parameters.AddWithValue("@AccountType", e.AccountType);
                    lineCmd.Parameters.AddWithValue("@Net", e.NetPay);
                    await lineCmd.ExecuteNonQueryAsync(ct);
                }

                await using (var audit = new MySqlCommand(@"
INSERT INTO tblbo_payroll_payment_batch_audit
(payment_batch_id,action_code,action_by,comments)
VALUES (@BatchId,'Created',@Actor,@Comments);", cn, tx))
                {
                    audit.Parameters.AddWithValue("@BatchId", batchId);
                    audit.Parameters.AddWithValue("@Actor", actor);
                    audit.Parameters.AddWithValue("@Comments", $"Created {paymentMethod} payment batch for payroll run {runNumber}.");
                    await audit.ExecuteNonQueryAsync(ct);
                }

                await tx.CommitAsync(ct);
                return Ok(new
                {
                    success = true,
                    message = paymentMethod == "BankFile"
                        ? "Bank payment batch created. Download the payment file and upload it to your bank."
                        : "Manual transfer batch created. Record each employee payment as it is made.",
                    data = new { batchId, batchNumber, paymentMethod, batchStatus = "Draft", employeeCount = employees.Count, totalAmount = total }
                });
            }
            catch (MySqlException ex) when (ex.Number == 1062)
            {
                await tx.RollbackAsync(ct);
                return Conflict(new { success = false, message = "A payment batch already exists for this payroll run." });
            }
            catch (Exception ex)
            {
                await tx.RollbackAsync(ct);
                return ServerError(ex, "create payroll payment batch");
            }
        }

        // GET api/payroll/payment-batches/{batchId}
        // Full account numbers are returned only to authenticated Payroll API callers
        // because they are needed for manual bank transfers and bank-file creation.
        [HttpGet("payment-batches/{batchId:long}")]
        [CompanyOperation("GET", "payroll-management")]
        public async Task<IActionResult> GetPayrollPaymentBatch(long batchId, CancellationToken ct)
        {
            try
            {
                await using var cn = await OpenConnectionAsync(ct);

                object? header;
                string batchPaymentMethod;
                await using (var cmd = new MySqlCommand(@"
SELECT b.ID,b.payment_batch_number,b.payroll_run_id,r.run_number,b.payment_method,
       b.batch_status,b.currency_code,b.pay_date,b.employee_count,b.total_amount,
       b.paid_amount,b.created_at
FROM tblbo_payroll_payment_batches b
INNER JOIN tblbo_payroll_runs r ON r.ID=b.payroll_run_id
WHERE b.ID=@Id LIMIT 1;", cn))
                {
                    cmd.Parameters.AddWithValue("@Id", batchId);
                    await using var rd = await cmd.ExecuteReaderAsync(ct);
                    if (!await rd.ReadAsync(ct))
                        return NotFound(new { success = false, message = "Payment batch was not found." });
                    batchPaymentMethod = rd.GetString(4);
                    header = new
                    {
                        id = rd.GetInt64(0),
                        batchNumber = rd.GetString(1),
                        payrollRunId = rd.GetInt64(2),
                        runNumber = rd.GetString(3),
                        paymentMethod = batchPaymentMethod,
                        batchStatus = rd.GetString(5),
                        currencyCode = rd.GetString(6),
                        payDate = Convert.ToDateTime(rd.GetValue(7)).ToString("yyyy-MM-dd"),
                        employeeCount = rd.GetInt32(8),
                        totalAmount = Convert.ToDecimal(rd.GetValue(9)),
                        paidAmount = Convert.ToDecimal(rd.GetValue(10)),
                        createdAt = Convert.ToDateTime(rd.GetValue(11))
                    };
                }

                var lines = new List<object>();
                await using (var cmd = new MySqlCommand(@"
SELECT ID,employee_id,employee_number,employee_name,bank_name,account_holder,
       account_number,branch_code,account_type,net_pay,payment_status,
       payment_date,bank_reference,payment_notes
FROM tblbo_payroll_payment_batch_lines
WHERE payment_batch_id=@Id
ORDER BY employee_name,employee_number;", cn))
                {
                    cmd.Parameters.AddWithValue("@Id", batchId);
                    await using var rd = await cmd.ExecuteReaderAsync(ct);
                    while (await rd.ReadAsync(ct))
                    {
                        string account = rd.IsDBNull(6) ? "" : rd.GetString(6);
                        string methodForMasking = batchPaymentMethod;
                        string displayedAccount = methodForMasking == "ManualTransfer"
                            ? account
                            : (account.Length <= 4 ? new string('•', account.Length) : new string('•', account.Length - 4) + account.Substring(account.Length - 4));
                        lines.Add(new
                        {
                            id = rd.GetInt64(0),
                            employeeId = rd.GetInt64(1),
                            employeeNumber = rd.GetString(2),
                            employeeName = rd.GetString(3),
                            bankName = rd.GetString(4),
                            accountHolder = rd.GetString(5),
                            accountNumber = displayedAccount,
                            branchCode = rd.GetString(7),
                            accountType = rd.GetString(8),
                            netPay = Convert.ToDecimal(rd.GetValue(9)),
                            paymentStatus = rd.GetString(10),
                            paymentDate = rd.IsDBNull(11) ? null : Convert.ToDateTime(rd.GetValue(11)).ToString("yyyy-MM-dd"),
                            bankReference = rd.IsDBNull(12) ? null : rd.GetString(12),
                            paymentNotes = rd.IsDBNull(13) ? null : rd.GetString(13)
                        });
                    }
                }

                return Ok(new { success = true, data = new { batch = header, employees = lines } });
            }
            catch (Exception ex) { return ServerError(ex, "load payroll payment batch"); }
        }

        // GET api/payroll/payment-batches/{batchId}/bank-file
        // Produces a generic CSV template. A bank-specific export format can be added once the bank is confirmed.
        [HttpGet("payment-batches/{batchId:long}/bank-file")]
        public async Task<IActionResult> DownloadPayrollBankFile(long batchId, CancellationToken ct)
        {
            return await Task.FromResult<IActionResult>(StatusCode(403, new { success = false, message = "Payroll operation requires further validation before it can be enabled." }));
        }

        private async Task<IActionResult> DownloadPayrollBankFileCore(long batchId, CancellationToken ct)
        {
            try
            {
                await using var cn = await OpenConnectionAsync(ct);

                string batchNumber;
                string method;
                string status;
                var lines = new List<(string Number, string Name, string Bank, string Holder, string Account,
                    string Branch, string Type, decimal Amount)>();

                await using (var cmd = new MySqlCommand(@"
SELECT payment_batch_number,payment_method,batch_status
FROM tblbo_payroll_payment_batches WHERE ID=@Id LIMIT 1;", cn))
                {
                    cmd.Parameters.AddWithValue("@Id", batchId);
                    await using var rd = await cmd.ExecuteReaderAsync(ct);
                    if (!await rd.ReadAsync(ct))
                        return NotFound(new { success = false, message = "Payment batch was not found." });
                    batchNumber = rd.GetString(0);
                    method = rd.GetString(1);
                    status = rd.GetString(2);
                }

                if (method != "BankFile")
                    return Conflict(new { success = false, message = "This batch uses manual transfers and has no bank file." });
                if (status == "Paid" || status == "Cancelled")
                    return Conflict(new { success = false, message = "A paid or cancelled batch cannot generate a bank file." });

                await using (var cmd = new MySqlCommand(@"
SELECT employee_number,employee_name,bank_name,account_holder,account_number,
       branch_code,account_type,net_pay
FROM tblbo_payroll_payment_batch_lines
WHERE payment_batch_id=@Id AND payment_status IN ('Pending','Failed')
ORDER BY employee_name,employee_number;", cn))
                {
                    cmd.Parameters.AddWithValue("@Id", batchId);
                    await using var rd = await cmd.ExecuteReaderAsync(ct);
                    while (await rd.ReadAsync(ct))
                        lines.Add((rd.GetString(0), rd.GetString(1), rd.GetString(2), rd.GetString(3),
                            rd.GetString(4), rd.GetString(5), rd.GetString(6), Convert.ToDecimal(rd.GetValue(7))));
                }

                if (lines.Count == 0)
                    return Conflict(new { success = false, message = "There are no unpaid employee instructions to export." });

                var csv = new StringBuilder();
                csv.AppendLine("EmployeeNumber,EmployeeName,Bank,AccountHolder,AccountNumber,BranchCode,AccountType,Amount,Currency,PaymentReference");
                foreach (var line in lines)
                {
                    string[] fields = { line.Number,line.Name,line.Bank,line.Holder,line.Account,line.Branch,line.Type,
                        line.Amount.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture),"ZAR",batchNumber };
                    csv.AppendLine(string.Join(",", fields.Select(v => "\"" + (v ?? "").Replace("\"", "\"\"") + "\"")));
                }

                await using (var update = new MySqlCommand(@"
UPDATE tblbo_payroll_payment_batches
SET batch_status='FileGenerated',file_generated_at=COALESCE(file_generated_at,CURRENT_TIMESTAMP),
    updated_at=CURRENT_TIMESTAMP
WHERE ID=@Id AND batch_status IN ('Draft','FileGenerated','PartiallyPaid','SubmittedToBank');", cn))
                {
                    update.Parameters.AddWithValue("@Id", batchId);
                    await update.ExecuteNonQueryAsync(ct);
                }
                await using (var audit = new MySqlCommand(@"
INSERT INTO tblbo_payroll_payment_batch_audit(payment_batch_id,action_code,action_by,comments)
VALUES (@Id,'FileGenerated',@Actor,'Generic CSV payment instructions downloaded.');", cn))
                {
                    audit.Parameters.AddWithValue("@Id", batchId);
                    audit.Parameters.AddWithValue("@Actor", CurrentUser);
                    await audit.ExecuteNonQueryAsync(ct);
                }

                byte[] bytes = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes(csv.ToString())).ToArray();
                return File(bytes, "text/csv; charset=utf-8", batchNumber + ".csv");
            }
            catch (Exception ex) { return ServerError(ex, "generate payroll bank payment file"); }
        }

        // POST api/payroll/payment-batches/{batchId}/submit-to-bank
        [HttpPost("payment-batches/{batchId:long}/submit-to-bank")]
        public async Task<IActionResult> MarkPayrollBatchSubmittedToBank(long batchId, CancellationToken ct)
        {
            return await Task.FromResult<IActionResult>(StatusCode(403, new { success = false, message = "Payroll operation requires further validation before it can be enabled." }));
        }

        private async Task<IActionResult> MarkPayrollBatchSubmittedToBankCore(long batchId, CancellationToken ct)
        {
            try
            {
                await using var cn = await OpenConnectionAsync(ct);
                await using var tx = await cn.BeginTransactionAsync(ct);

                string method;
                string status;
                await using (var cmd = new MySqlCommand(
                    "SELECT payment_method,batch_status FROM tblbo_payroll_payment_batches WHERE ID=@Id FOR UPDATE;", cn, tx))
                {
                    cmd.Parameters.AddWithValue("@Id", batchId);
                    await using var rd = await cmd.ExecuteReaderAsync(ct);
                    if (!await rd.ReadAsync(ct)) return NotFound(new { success = false, message = "Payment batch was not found." });
                    method = rd.GetString(0); status = rd.GetString(1);
                }
                if (method != "BankFile" || status != "FileGenerated")
                    return Conflict(new { success = false, message = "Download the bank file before marking this batch as submitted to the bank." });

                await using (var update = new MySqlCommand(@"
UPDATE tblbo_payroll_payment_batches
SET batch_status='SubmittedToBank',submitted_to_bank_at=CURRENT_TIMESTAMP,updated_at=CURRENT_TIMESTAMP
WHERE ID=@Id;", cn, tx))
                {
                    update.Parameters.AddWithValue("@Id", batchId);
                    await update.ExecuteNonQueryAsync(ct);
                }
                await using (var audit = new MySqlCommand(@"
INSERT INTO tblbo_payroll_payment_batch_audit(payment_batch_id,action_code,action_by,comments)
VALUES (@Id,'SubmittedToBank',@Actor,'User confirmed the payment file was uploaded to the bank.');", cn, tx))
                {
                    audit.Parameters.AddWithValue("@Id", batchId);
                    audit.Parameters.AddWithValue("@Actor", CurrentUser);
                    await audit.ExecuteNonQueryAsync(ct);
                }
                await tx.CommitAsync(ct);
                return Ok(new { success = true, message = "Payment batch marked as submitted to the bank." });
            }
            catch (Exception ex) { return ServerError(ex, "mark payroll payment batch as submitted to bank"); }
        }

        // POST api/payroll/payment-batches/{batchId}/lines/{lineId}/mark-paid
        [HttpPost("payment-batches/{batchId:long}/lines/{lineId:long}/mark-paid")]
        public async Task<IActionResult> MarkPayrollPaymentPaid(long batchId, long lineId, [FromBody] JsonElement body, CancellationToken ct)
        {
            return await Task.FromResult<IActionResult>(StatusCode(403, new { success = false, message = "Payroll operation requires further validation before it can be enabled." }));
        }

        private async Task<IActionResult> MarkPayrollPaymentPaidCore(long batchId, long lineId, [FromBody] JsonElement body, CancellationToken ct)
        {
            string paymentDateText = body.TryGetProperty("paymentDate", out var dateEl) ? (dateEl.GetString() ?? "") : "";
            string bankReference = body.TryGetProperty("bankReference", out var refEl) ? (refEl.GetString() ?? "").Trim() : "";
            string notes = body.TryGetProperty("notes", out var notesEl) ? (notesEl.GetString() ?? "").Trim() : "";

            if (!DateTime.TryParse(paymentDateText, out var paymentDate))
                return BadRequest(new { success = false, message = "Enter a valid payment date." });
            if (string.IsNullOrWhiteSpace(bankReference))
                return BadRequest(new { success = false, message = "Enter the bank transfer reference." });
            if (bankReference.Length > 120 || notes.Length > 500)
                return BadRequest(new { success = false, message = "The bank reference or notes are too long." });

            try
            {
                await using var cn = await OpenConnectionAsync(ct);
                await using var tx = await cn.BeginTransactionAsync(ct);

                string lineStatus;
                string batchStatus;
                await using (var cmd = new MySqlCommand(@"
SELECT l.payment_status,b.batch_status
FROM tblbo_payroll_payment_batch_lines l
INNER JOIN tblbo_payroll_payment_batches b ON b.ID=l.payment_batch_id
WHERE l.ID=@LineId AND l.payment_batch_id=@BatchId
FOR UPDATE;", cn, tx))
                {
                    cmd.Parameters.AddWithValue("@LineId", lineId);
                    cmd.Parameters.AddWithValue("@BatchId", batchId);
                    await using var rd = await cmd.ExecuteReaderAsync(ct);
                    if (!await rd.ReadAsync(ct)) return NotFound(new { success = false, message = "Payment instruction was not found." });
                    lineStatus = rd.GetString(0); batchStatus = rd.GetString(1);
                }

                if (lineStatus == "Paid")
                    return Conflict(new { success = false, message = "This employee payment has already been marked as paid." });
                if (batchStatus == "Cancelled" || batchStatus == "Paid")
                    return Conflict(new { success = false, message = "This payment batch is closed." });

                await using (var updateLine = new MySqlCommand(@"
UPDATE tblbo_payroll_payment_batch_lines
SET payment_status='Paid',payment_date=@Date,bank_reference=@Reference,payment_notes=@Notes,
    paid_by=@Actor,paid_at=CURRENT_TIMESTAMP
WHERE ID=@LineId AND payment_batch_id=@BatchId;", cn, tx))
                {
                    updateLine.Parameters.AddWithValue("@Date", paymentDate.Date);
                    updateLine.Parameters.AddWithValue("@Reference", bankReference);
                    updateLine.Parameters.AddWithValue("@Notes", string.IsNullOrWhiteSpace(notes) ? (object)DBNull.Value : notes);
                    updateLine.Parameters.AddWithValue("@Actor", CurrentUser);
                    updateLine.Parameters.AddWithValue("@LineId", lineId);
                    updateLine.Parameters.AddWithValue("@BatchId", batchId);
                    await updateLine.ExecuteNonQueryAsync(ct);
                }

                int totalLines, paidLines, failedLines;
                decimal paidAmount;
                await using (var totals = new MySqlCommand(@"
SELECT COUNT(*),SUM(payment_status='Paid'),SUM(payment_status='Failed'),COALESCE(SUM(CASE WHEN payment_status='Paid' THEN net_pay ELSE 0 END),0)
FROM tblbo_payroll_payment_batch_lines WHERE payment_batch_id=@Id;", cn, tx))
                {
                    totals.Parameters.AddWithValue("@Id", batchId);
                    await using var rd = await totals.ExecuteReaderAsync(ct);
                    await rd.ReadAsync(ct);
                    totalLines = Convert.ToInt32(rd.GetValue(0));
                    paidLines = Convert.ToInt32(rd.GetValue(1));
                    failedLines = Convert.ToInt32(rd.GetValue(2));
                    paidAmount = Convert.ToDecimal(rd.GetValue(3));
                }

                string newStatus = paidLines == totalLines ? "Paid"
                    : paidLines > 0 ? "PartiallyPaid"
                    : failedLines == totalLines ? "Failed"
                    : batchStatus;

                await using (var updateBatch = new MySqlCommand(@"
UPDATE tblbo_payroll_payment_batches
SET batch_status=@Status,paid_amount=@Paid,updated_at=CURRENT_TIMESTAMP,
    completed_at=CASE WHEN @Status IN ('Paid','Failed') THEN CURRENT_TIMESTAMP ELSE completed_at END
WHERE ID=@Id;", cn, tx))
                {
                    updateBatch.Parameters.AddWithValue("@Status", newStatus);
                    updateBatch.Parameters.AddWithValue("@Paid", paidAmount);
                    updateBatch.Parameters.AddWithValue("@Id", batchId);
                    await updateBatch.ExecuteNonQueryAsync(ct);
                }
                await using (var audit = new MySqlCommand(@"
INSERT INTO tblbo_payroll_payment_batch_audit(payment_batch_id,action_code,action_by,comments)
VALUES (@Id,'EmployeeMarkedPaid',@Actor,@Comments);", cn, tx))
                {
                    audit.Parameters.AddWithValue("@Id", batchId);
                    audit.Parameters.AddWithValue("@Actor", CurrentUser);
                    audit.Parameters.AddWithValue("@Comments", $"Payment instruction {lineId} marked paid. Reference: {bankReference}.");
                    await audit.ExecuteNonQueryAsync(ct);
                }

                await tx.CommitAsync(ct);
                return Ok(new { success = true, message = "Employee payment recorded.", data = new { batchStatus = newStatus, paidAmount, totalLines, paidLines, failedLines } });
            }
            catch (Exception ex) { return ServerError(ex, "record employee payroll payment"); }
        }


        [HttpPost("runs/{runId:long}/process")]
        public async Task<IActionResult> ProcessPayrollRun(long runId, CancellationToken ct)
        {
            return await Task.FromResult<IActionResult>(StatusCode(403, new { success = false, message = "Payroll operation requires further validation before it can be enabled." }));
        }

        private async Task<IActionResult> ProcessPayrollRunCore(long runId, CancellationToken ct)
        {
            await using var cn = await OpenConnectionAsync(ct);
            await using var tx = await cn.BeginTransactionAsync(ct);

            try
            {
                string runNumber;
                string runStatus;
                int employeeCount;
                decimal headerGross;
                decimal headerDeductions;
                decimal headerEmployer;
                decimal headerNet;
                DateTime payDate;

                await using (var cmd = new MySqlCommand(@"
SELECT r.run_number,r.run_status,r.employee_count,r.gross_total,
       r.employee_deductions_total,r.employer_contributions_total,r.net_total,
       p.pay_date
FROM tblbo_payroll_runs r
INNER JOIN tblbo_payroll_periods p ON p.ID=r.period_id
WHERE r.ID=@RunId
FOR UPDATE;", cn, tx))
                {
                    cmd.Parameters.AddWithValue("@RunId", runId);
                    await using var rd = await cmd.ExecuteReaderAsync(ct);
                    if (!await rd.ReadAsync(ct))
                        return NotFound(new { success = false, message = "Payroll run was not found." });

                    runNumber = rd.GetString(0);
                    runStatus = rd.GetString(1);
                    employeeCount = Convert.ToInt32(rd.GetValue(2));
                    headerGross = Convert.ToDecimal(rd.GetValue(3));
                    headerDeductions = Convert.ToDecimal(rd.GetValue(4));
                    headerEmployer = Convert.ToDecimal(rd.GetValue(5));
                    headerNet = Convert.ToDecimal(rd.GetValue(6));
                    payDate = Convert.ToDateTime(rd.GetValue(7)).Date;
                }

                if (runStatus == "Processed")
                    return Conflict(new
                    {
                        success = false,
                        message = $"Payroll run {runNumber} has already been processed."
                    });

                if (runStatus != "Approved")
                    return Conflict(new
                    {
                        success = false,
                        message = "Only fully approved payroll runs can be processed."
                    });

                if (employeeCount <= 0)
                    return Conflict(new { success = false, message = "The payroll run has no employees." });

                // Verify that the linked central Approval Centre request is finally approved.
                await using (var approvalCheck = new MySqlCommand(@"
SELECT COUNT(*)
FROM tblapprovalrequest
WHERE RequestType='PAYROLL_RUN'
  AND SourceTable='tblbo_payroll_runs'
  AND SourceRecordId=@RunId
  AND Status='Approved';", cn, tx))
                {
                    approvalCheck.Parameters.AddWithValue("@RunId", runId);
                    if (Convert.ToInt32(await approvalCheck.ExecuteScalarAsync(ct)) < 1)
                        return Conflict(new
                        {
                            success = false,
                            message = "The linked Approval Centre request is not fully approved."
                        });
                }

                string actor = CurrentUser.Trim();
                if (string.IsNullOrWhiteSpace(actor) || actor == "system")
                    return Unauthorized(new { success = false, message = "Unable to identify the logged-in user for payroll posting." });
                if (actor.Length > 40)
                    return BadRequest(new { success = false, message = "The logged-in username exceeds the General Ledger UserID limit of 40 characters." });

                // Lock and load the configured payroll accounts.
                string clearingAccount;
                string salariesExpenseAccount;
                string payeAccount;
                string uifEmployeeAccount;
                string uifEmployerAccount;
                string sdlAccount;
                await using (var settingsCmd = new MySqlCommand(@"
SELECT payroll_clearing_account,salaries_expense_account,paye_liability_account,
       uif_employee_liability_account,uif_employer_liability_account,
       sdl_liability_account
FROM tblbo_payroll_settings
WHERE ID=1 AND is_active=1
LIMIT 1
FOR UPDATE;", cn, tx))
                {
                    await using var rd = await settingsCmd.ExecuteReaderAsync(ct);
                    if (!await rd.ReadAsync(ct))
                        return Conflict(new { success = false, message = "Active Payroll Setup settings were not found." });

                    clearingAccount = rd.IsDBNull(0) ? "" : rd.GetString(0).Trim();
                    salariesExpenseAccount = rd.IsDBNull(1) ? "" : rd.GetString(1).Trim();
                    payeAccount = rd.IsDBNull(2) ? "" : rd.GetString(2).Trim();
                    uifEmployeeAccount = rd.IsDBNull(3) ? "" : rd.GetString(3).Trim();
                    uifEmployerAccount = rd.IsDBNull(4) ? "" : rd.GetString(4).Trim();
                    sdlAccount = rd.IsDBNull(5) ? "" : rd.GetString(5).Trim();
                }

                if (string.IsNullOrWhiteSpace(clearingAccount) ||
                    string.IsNullOrWhiteSpace(salariesExpenseAccount))
                    return Conflict(new
                    {
                        success = false,
                        message = "Configure the Payroll Clearing Account and Salaries Expense Account in Payroll Setup before processing."
                    });

                // Reconcile employee snapshots against the approved run header.
                int calculatedEmployees;
                decimal employeeGross;
                decimal employeeDeductions;
                decimal employeeEmployer;
                decimal employeeNet;
                await using (var totalsCmd = new MySqlCommand(@"
SELECT COUNT(*),
       COALESCE(SUM(gross_earnings),0),
       COALESCE(SUM(employee_deductions),0),
       COALESCE(SUM(employer_contributions),0),
       COALESCE(SUM(net_pay),0)
FROM tblbo_payroll_run_employees
WHERE payroll_run_id=@RunId
  AND calculation_status='Calculated';", cn, tx))
                {
                    totalsCmd.Parameters.AddWithValue("@RunId", runId);
                    await using var rd = await totalsCmd.ExecuteReaderAsync(ct);
                    await rd.ReadAsync(ct);
                    calculatedEmployees = Convert.ToInt32(rd.GetValue(0));
                    employeeGross = Convert.ToDecimal(rd.GetValue(1));
                    employeeDeductions = Convert.ToDecimal(rd.GetValue(2));
                    employeeEmployer = Convert.ToDecimal(rd.GetValue(3));
                    employeeNet = Convert.ToDecimal(rd.GetValue(4));
                }

                if (calculatedEmployees != employeeCount)
                    return Conflict(new { success = false, message = "Not all employees have a successful saved calculation." });

                static bool AmountMatches(decimal a, decimal b) =>
                    Math.Abs(decimal.Round(a - b, 2, MidpointRounding.AwayFromZero)) <= 0.01m;

                if (!AmountMatches(employeeGross, headerGross) ||
                    !AmountMatches(employeeDeductions, headerDeductions) ||
                    !AmountMatches(employeeEmployer, headerEmployer) ||
                    !AmountMatches(employeeNet, headerNet))
                    return Conflict(new
                    {
                        success = false,
                        message = "The employee calculation totals do not match the approved payroll run totals. Reconcile the run before posting."
                    });

                // Load immutable run lines and resolve component account mappings.
                var runLines = new List<(string Code, string Name, string Category, decimal Amount, string ComponentAccount)>();
                await using (var linesCmd = new MySqlCommand(@"
SELECT l.component_code,l.component_name,l.component_category,l.line_amount,
       COALESCE(c.gl_account_code,'') AS gl_account_code
FROM tblbo_payroll_run_lines l
INNER JOIN tblbo_payroll_run_employees e ON e.ID=l.run_employee_id
LEFT JOIN tblbo_payroll_components c
       ON UPPER(c.component_code)=UPPER(l.component_code)
WHERE e.payroll_run_id=@RunId
ORDER BY l.ID;", cn, tx))
                {
                    linesCmd.Parameters.AddWithValue("@RunId", runId);
                    await using var rd = await linesCmd.ExecuteReaderAsync(ct);
                    while (await rd.ReadAsync(ct))
                    {
                        runLines.Add((
                            rd.IsDBNull(0) ? "" : rd.GetString(0).Trim().ToUpperInvariant(),
                            rd.IsDBNull(1) ? "" : rd.GetString(1).Trim(),
                            rd.IsDBNull(2) ? "" : rd.GetString(2).Trim(),
                            Convert.ToDecimal(rd.GetValue(3)),
                            rd.IsDBNull(4) ? "" : rd.GetString(4).Trim()
                        ));
                    }
                }

                if (runLines.Count == 0)
                    return Conflict(new { success = false, message = "No saved payroll calculation lines were found." });

                decimal lineGross = runLines.Where(x => x.Category == "Earning").Sum(x => x.Amount);
                decimal lineDeductions = runLines.Where(x => x.Category == "Deduction").Sum(x => x.Amount);
                decimal lineEmployer = runLines.Where(x => x.Category == "EmployerContribution").Sum(x => x.Amount);
                if (!AmountMatches(lineGross, headerGross) ||
                    !AmountMatches(lineDeductions, headerDeductions) ||
                    !AmountMatches(lineEmployer, headerEmployer))
                    return Conflict(new
                    {
                        success = false,
                        message = "The saved payroll component lines do not reconcile to the approved employee totals. No General Ledger entries were created."
                    });

                // Positive values are debits; negative values are credits.
                var accountMovements = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
                void AddMovement(string account, decimal amount)
                {
                    account = (account ?? "").Trim();
                    if (string.IsNullOrWhiteSpace(account))
                        throw new InvalidOperationException("A payroll General Ledger account mapping is missing.");
                    // Keep signed movements: positive amounts are debits and negative amounts are credits.
                    // Do not discard negative values; deductions, statutory liabilities and net pay
                    // must be included on the credit side of the payroll journal.
                    if (amount == 0m) return;
                    accountMovements[account] = accountMovements.TryGetValue(account, out var current)
                        ? current + amount : amount;
                }

                foreach (var line in runLines)
                {
                    if (line.Amount < 0m)
                        return Conflict(new { success = false, message = $"Payroll line {line.Code} has a negative amount." });
                    if (line.Amount == 0m) continue;

                    switch (line.Category)
                    {
                        case "Earning":
                            {
                                string expenseAccount;
                                if (line.Code == "BASIC")
                                    expenseAccount = salariesExpenseAccount;
                                else
                                    expenseAccount = line.ComponentAccount;

                                if (string.IsNullOrWhiteSpace(expenseAccount))
                                    return Conflict(new
                                    {
                                        success = false,
                                        message = $"Configure a GL expense account for payroll earning component '{line.Name}' ({line.Code})."
                                    });

                                AddMovement(expenseAccount, line.Amount);
                                break;
                            }
                        case "Deduction":
                            {
                                string liabilityAccount = line.Code switch
                                {
                                    "PAYE" => payeAccount,
                                    "UIF-EE" => uifEmployeeAccount,
                                    _ => line.ComponentAccount
                                };
                                if (string.IsNullOrWhiteSpace(liabilityAccount))
                                    return Conflict(new
                                    {
                                        success = false,
                                        message = $"Configure a GL liability account for payroll deduction '{line.Name}' ({line.Code})."
                                    });

                                AddMovement(liabilityAccount, -line.Amount);
                                break;
                            }
                        case "EmployerContribution":
                            {
                                string liabilityAccount = line.Code switch
                                {
                                    "UIF-ER" => uifEmployerAccount,
                                    "SDL" => sdlAccount,
                                    _ => line.ComponentAccount
                                };
                                if (string.IsNullOrWhiteSpace(liabilityAccount))
                                    return Conflict(new
                                    {
                                        success = false,
                                        message = $"Configure a GL liability account for employer contribution '{line.Name}' ({line.Code})."
                                    });

                                // Employer contributions are an additional employer expense.
                                AddMovement(salariesExpenseAccount, line.Amount);
                                AddMovement(liabilityAccount, -line.Amount);
                                break;
                            }
                        default:
                            return Conflict(new
                            {
                                success = false,
                                message = $"Unsupported payroll component category '{line.Category}' for {line.Code}."
                            });
                    }
                }

                // Net salary is payable through the configured payroll clearing account.
                AddMovement(clearingAccount, -headerNet);

                decimal totalDebits = accountMovements.Values.Where(x => x > 0m).Sum();
                decimal totalCredits = -accountMovements.Values.Where(x => x < 0m).Sum();
                if (totalDebits <= 0m || !AmountMatches(totalDebits, totalCredits))
                    return Conflict(new
                    {
                        success = false,
                        message = $"Payroll journal is not balanced. Debits: {totalDebits:N2}; credits: {totalCredits:N2}. Check payroll account mappings and saved totals."
                    });

                var debits = accountMovements.Where(x => x.Value > 0m)
                    .Select(x => (Account: x.Key, Remaining: decimal.Round(x.Value, 2, MidpointRounding.AwayFromZero)))
                    .Where(x => x.Remaining > 0m).ToList();
                var credits = accountMovements.Where(x => x.Value < 0m)
                    .Select(x => (Account: x.Key, Remaining: decimal.Round(-x.Value, 2, MidpointRounding.AwayFromZero)))
                    .Where(x => x.Remaining > 0m).ToList();

                // Resolve the pay date to one of the 13 current/last-year GL periods.
                var periodRanges = new List<(DateTime Start, DateTime End, string Period, bool Last)>();
                await using (var periodCmd = new MySqlCommand(
                    "SELECT * FROM tblledgerparameters LIMIT 1;", cn, tx))
                await using (var rd = await periodCmd.ExecuteReaderAsync(ct))
                {
                    if (!await rd.ReadAsync(ct))
                        return Conflict(new { success = false, message = "General Ledger periods are not configured." });

                    for (int i = 1; i <= 13; i++)
                    {
                        string n = i.ToString("D2", System.Globalization.CultureInfo.InvariantCulture);
                        foreach (bool last in new[] { false, true })
                        {
                            string suffix = last ? "Last" : "This";
                            string startColumn = "PeriodStart" + n + suffix;
                            string endColumn = "PeriodEnd" + n + suffix;
                            int startOrdinal = rd.GetOrdinal(startColumn);
                            int endOrdinal = rd.GetOrdinal(endColumn);
                            if (!rd.IsDBNull(startOrdinal) && !rd.IsDBNull(endOrdinal))
                            {
                                periodRanges.Add((
                                    Convert.ToDateTime(rd.GetValue(startOrdinal)).Date,
                                    Convert.ToDateTime(rd.GetValue(endOrdinal)).Date,
                                    n,
                                    last
                                ));
                            }
                        }
                    }
                }

                var matchingPeriod = periodRanges.FirstOrDefault(x =>
                    payDate >= x.Start && payDate <= x.End);
                if (matchingPeriod == default)
                    return Conflict(new
                    {
                        success = false,
                        message = $"Payroll pay date {payDate:yyyy-MM-dd} is outside the configured General Ledger periods."
                    });

                string balanceColumn = (matchingPeriod.Last ? "BalanceLast" : "BalanceThis") + matchingPeriod.Period;
                string journalReference = "PAYROLL-" + runNumber;

                // Do not post if a matching payroll reference already exists in the ledger.
                await using (var duplicateCmd = new MySqlCommand(@"
SELECT COUNT(*)
FROM tblledgertrn
WHERE Type='JPAY' AND Reference=@Reference AND Store='001';", cn, tx))
                {
                    duplicateCmd.Parameters.AddWithValue("@Reference", journalReference);
                    if (Convert.ToInt32(await duplicateCmd.ExecuteScalarAsync(ct)) > 0)
                        return Conflict(new
                        {
                            success = false,
                            message = "A General Ledger payroll journal already exists for this run. The payroll run was not posted again."
                        });
                }

                // Every mapped account must exist, be active and belong to payroll store 001.
                foreach (string account in accountMovements.Keys)
                {
                    await using var accountCmd = new MySqlCommand(@"
SELECT COUNT(*)
FROM tblledger
WHERE Number=@Account AND Store='001' AND COALESCE(Blocked,0)=0;", cn, tx);
                    accountCmd.Parameters.AddWithValue("@Account", account);
                    if (Convert.ToInt32(await accountCmd.ExecuteScalarAsync(ct)) == 0)
                        return Conflict(new
                        {
                            success = false,
                            message = $"GL account {account} does not exist, is blocked, or is not configured for store 001."
                        });
                }

                int postedRows = 0;
                int debitIndex = 0;
                int creditIndex = 0;
                while (debitIndex < debits.Count && creditIndex < credits.Count)
                {
                    var debit = debits[debitIndex];
                    var credit = credits[creditIndex];
                    decimal amount = Math.Min(debit.Remaining, credit.Remaining);
                    if (amount <= 0m)
                        throw new InvalidOperationException("Unable to allocate balanced payroll journal lines.");

                    await InsertPayrollLedgerTransactionAsync(
                        cn, tx, debit.Account, credit.Account, matchingPeriod.Period,
                        payDate, journalReference, runNumber, actor, "D", amount, ct);
                    await UpdatePayrollLedgerBalanceAsync(
                        cn, tx, balanceColumn, debit.Account, "001", amount, ct);

                    await InsertPayrollLedgerTransactionAsync(
                        cn, tx, credit.Account, debit.Account, matchingPeriod.Period,
                        payDate, journalReference, runNumber, actor, "C", -amount, ct);
                    await UpdatePayrollLedgerBalanceAsync(
                        cn, tx, balanceColumn, credit.Account, "001", -amount, ct);

                    postedRows += 2;
                    debits[debitIndex] = (debit.Account, decimal.Round(debit.Remaining - amount, 2, MidpointRounding.AwayFromZero));
                    credits[creditIndex] = (credit.Account, decimal.Round(credit.Remaining - amount, 2, MidpointRounding.AwayFromZero));

                    if (debits[debitIndex].Remaining <= 0m) debitIndex++;
                    if (credits[creditIndex].Remaining <= 0m) creditIndex++;
                }

                if (debitIndex != debits.Count || creditIndex != credits.Count)
                    throw new InvalidOperationException("The payroll journal allocation did not finish with balanced debit and credit totals.");

                await using (var updateRun = new MySqlCommand(@"
UPDATE tblbo_payroll_runs
SET run_status='Processed',
    processed_by=@User,
    processed_at=CURRENT_TIMESTAMP,
    journal_reference=@JournalReference,
    updated_at=CURRENT_TIMESTAMP
WHERE ID=@RunId AND run_status='Approved';", cn, tx))
                {
                    updateRun.Parameters.AddWithValue("@User", actor);
                    updateRun.Parameters.AddWithValue("@JournalReference", journalReference);
                    updateRun.Parameters.AddWithValue("@RunId", runId);
                    if (await updateRun.ExecuteNonQueryAsync(ct) != 1)
                        throw new InvalidOperationException("Payroll run status changed before processing could be completed.");
                }

                await InsertRunAuditAsync(cn, tx, runId, "Processed", "Approved", "Processed",
                    $"Posted {postedRows} General Ledger rows as {journalReference}. Debits {totalDebits:N2}; credits {totalCredits:N2}.",
                    ct);

                await tx.CommitAsync(ct);
                return Ok(new
                {
                    success = true,
                    message = $"Payroll run {runNumber} processed and posted to the General Ledger.",
                    data = new
                    {
                        runId,
                        runNumber,
                        status = "Processed",
                        journalReference,
                        store = "001",
                        payDate = payDate.ToString("yyyy-MM-dd"),
                        postedLedgerRows = postedRows,
                        totalDebits,
                        totalCredits
                    }
                });
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                await tx.RollbackAsync(CancellationToken.None);
                return StatusCode(499);
            }
            catch (Exception ex)
            {
                await tx.RollbackAsync(CancellationToken.None);
                return ServerError(ex, "process approved payroll and post the General Ledger journal");
            }
        }

        // GET api/payroll/runs/{runId}/journal
        [HttpGet("runs/{runId:long}/journal")]
        [CompanyOperation("GET", "payroll-management")]
        public async Task<IActionResult> GetPayrollJournal(long runId, CancellationToken ct)
        {
            try
            {
                await using var cn = await OpenConnectionAsync(ct);
                const string sql = @"
SELECT r.run_number,r.run_status,r.journal_reference,p.pay_date,
       t.ID,t.GDC,t.Acc,t.Per,t.Date,t.Type,t.Reference,t.Amount,
       t.Description,t.UserID,t.LinkAcc,t.Store
FROM tblbo_payroll_runs r
INNER JOIN tblbo_payroll_periods p ON p.ID=r.period_id
LEFT JOIN tblledgertrn t
       -- Keep this comparison collation-safe across payroll and ledger tables.
       ON t.Type='JPAY'
       AND t.Reference COLLATE utf8mb4_unicode_ci =
           r.journal_reference COLLATE utf8mb4_unicode_ci
       AND t.Store='001'
WHERE r.ID=@RunId
ORDER BY t.ID;";
                await using var cmd = new MySqlCommand(sql, cn);
                cmd.Parameters.AddWithValue("@RunId", runId);
                await using var rd = await cmd.ExecuteReaderAsync(ct);

                var rows = new List<object>();
                string runNumber = "";
                string status = "";
                string? journalReference = null;
                string payDate = "";
                bool found = false;
                decimal debits = 0m;
                decimal credits = 0m;

                while (await rd.ReadAsync(ct))
                {
                    found = true;
                    runNumber = rd.GetString(0);
                    status = rd.GetString(1);
                    journalReference = rd.IsDBNull(2) ? null : rd.GetString(2);
                    payDate = Convert.ToDateTime(rd.GetValue(3)).ToString("yyyy-MM-dd");

                    if (!rd.IsDBNull(4))
                    {
                        decimal amount = Convert.ToDecimal(rd.GetValue(11));
                        if (amount >= 0m) debits += amount;
                        else credits += -amount;
                        rows.Add(new
                        {
                            id = Convert.ToInt64(rd.GetValue(4)),
                            gdc = rd.IsDBNull(5) ? "" : rd.GetString(5),
                            account = rd.IsDBNull(6) ? "" : rd.GetString(6),
                            period = rd.IsDBNull(7) ? "" : rd.GetString(7),
                            date = rd.IsDBNull(8) ? null : Convert.ToDateTime(rd.GetValue(8)).ToString("yyyy-MM-dd"),
                            type = rd.IsDBNull(9) ? "" : rd.GetString(9),
                            reference = rd.IsDBNull(10) ? "" : rd.GetString(10),
                            amount,
                            description = rd.IsDBNull(12) ? "" : rd.GetString(12),
                            user = rd.IsDBNull(13) ? "" : rd.GetString(13),
                            contraAccount = rd.IsDBNull(14) ? "" : rd.GetString(14),
                            store = rd.IsDBNull(15) ? "" : rd.GetString(15)
                        });
                    }
                }

                if (!found)
                    return NotFound(new { success = false, message = "Payroll run was not found." });
                if (status != "Processed" || string.IsNullOrWhiteSpace(journalReference))
                    return Conflict(new { success = false, message = "This payroll run has not been posted to the General Ledger." });
                if (rows.Count == 0)
                    return Conflict(new { success = false, message = "The payroll run is marked Processed, but no matching JPAY ledger transactions were found." });

                return Ok(new
                {
                    success = true,
                    data = new
                    {
                        runNumber,
                        status,
                        journalReference,
                        payDate,
                        store = "001",
                        rows,
                        totalDebits = debits,
                        totalCredits = credits
                    }
                });
            }
            catch (Exception ex) { return ServerError(ex, "load payroll General Ledger journal"); }
        }

        private static async Task InsertPayrollLedgerTransactionAsync(
            MySqlConnection cn, MySqlTransaction tx,
            string account, string contraAccount, string period,
            DateTime postingDate, string journalReference, string runNumber,
            string user, string dc, decimal amount, CancellationToken ct)
        {
            const string sql = @"
INSERT INTO tblledgertrn
(GDC,Acc,Per,Date,Type,Reference,Amount,Tax,Description,UserID,
 LinkAcc,Store,POSReference,TaxReport,TaxReportType,TotalAmount)
VALUES
('G',@Account,@Period,@Date,'JPAY',@Reference,@Amount,0,
 @Description,@User,@Contra,'001',@PosReference,0,'',@TotalAmount);";
            await using var cmd = new MySqlCommand(sql, cn, tx);
            cmd.Parameters.AddWithValue("@Account", account);
            cmd.Parameters.AddWithValue("@Period", period);
            cmd.Parameters.AddWithValue("@Date", postingDate.Date);
            cmd.Parameters.AddWithValue("@Reference", journalReference);
            cmd.Parameters.AddWithValue("@Amount", amount);
            cmd.Parameters.AddWithValue("@Description", $"Payroll {runNumber} - {dc}");
            cmd.Parameters.AddWithValue("@User", user);
            cmd.Parameters.AddWithValue("@Contra", contraAccount);
            cmd.Parameters.AddWithValue("@PosReference", runNumber);
            cmd.Parameters.AddWithValue("@TotalAmount", Math.Abs(amount));
            await cmd.ExecuteNonQueryAsync(ct);
        }

        private static async Task UpdatePayrollLedgerBalanceAsync(
            MySqlConnection cn, MySqlTransaction tx, string balanceColumn,
            string account, string store, decimal amount, CancellationToken ct)
        {
            if (!System.Text.RegularExpressions.Regex.IsMatch(
                    balanceColumn ?? "", @"^(BalanceThis|BalanceLast)(0[1-9]|1[0-3])$"))
                throw new InvalidOperationException("Invalid General Ledger balance period column.");

            async Task UpdateOneAsync(string accountNumber)
            {
                await using var cmd = new MySqlCommand(
                    $"UPDATE tblledger SET `{balanceColumn}`=COALESCE(`{balanceColumn}`,0)+@Amount WHERE Number=@Account AND Store=@Store;",
                    cn, tx);
                cmd.Parameters.AddWithValue("@Amount", amount);
                cmd.Parameters.AddWithValue("@Account", accountNumber);
                cmd.Parameters.AddWithValue("@Store", store);
                await cmd.ExecuteNonQueryAsync(ct);
            }

            if (!string.IsNullOrWhiteSpace(account) &&
                account.Length >= 3 &&
                !account.EndsWith("000", StringComparison.Ordinal))
            {
                string parent = account.Length > 4 ? account.Substring(0, 4) + "000" : account;
                if (!string.Equals(parent, account, StringComparison.OrdinalIgnoreCase))
                    await UpdateOneAsync(parent);
            }

            await UpdateOneAsync(account);
        }

        [HttpGet("runs/{runId:long}/audit")]
        [CompanyOperation("GET", "payroll-management")]
        public async Task<IActionResult> GetRunAudit(long runId, CancellationToken ct)
        {
            try
            {
                await using var cn = await OpenConnectionAsync(ct);
                var items = new List<object>();
                await using var cmd = new MySqlCommand(@"
SELECT action_code,action_from_status,action_to_status,action_by,action_at,comments
FROM tblbo_payroll_run_audit WHERE payroll_run_id=@Id ORDER BY ID;", cn);
                cmd.Parameters.AddWithValue("@Id", runId);
                await using var rd = await cmd.ExecuteReaderAsync(ct);
                while (await rd.ReadAsync(ct))
                    items.Add(new
                    {
                        action = rd.GetString(0),
                        fromStatus = rd.IsDBNull(1) ? null : rd.GetString(1),
                        toStatus = rd.IsDBNull(2) ? null : rd.GetString(2),
                        user = rd.GetString(3),
                        actionAt = rd.GetDateTime(4).ToString("yyyy-MM-dd HH:mm:ss"),
                        comments = rd.IsDBNull(5) ? null : rd.GetString(5)
                    });
                return Ok(new { success = true, data = items });
            }
            catch (Exception ex) { return ServerError(ex, "load payroll run audit history"); }
        }

        // GET api/payroll/payslips?runId=123
        // Lists payslip records created from processed payroll snapshots.
        [HttpGet("payslips")]
        [CompanyOperation("GET", "payroll-management", "runId")]
        public async Task<IActionResult> GetPayslips([FromQuery] long? runId, CancellationToken ct)
        {
            try
            {
                await using var cn = await OpenConnectionAsync(ct);
                var items = new List<object>();
                const string sql = @"
SELECT p.ID,p.payslip_number,p.generated_at,
       e.employee_number,e.employee_name,
       r.ID AS payroll_run_id,r.run_number,
       pr.period_name,pr.pay_date,
       e.gross_earnings,e.employee_deductions,e.employer_contributions,e.net_pay
FROM tblbo_payroll_payslips p
INNER JOIN tblbo_payroll_run_employees e ON e.ID=p.run_employee_id
INNER JOIN tblbo_payroll_runs r ON r.ID=e.payroll_run_id
INNER JOIN tblbo_payroll_periods pr ON pr.ID=r.period_id
WHERE r.run_status='Processed'
  AND (@RunId IS NULL OR r.ID=@RunId)
ORDER BY pr.pay_date DESC,r.ID DESC,e.employee_name;";
                await using (var cmd = new MySqlCommand(sql, cn))
                {
                    cmd.Parameters.AddWithValue("@RunId", (object?)runId ?? DBNull.Value);
                    await using var rd = await cmd.ExecuteReaderAsync(ct);
                    while (await rd.ReadAsync(ct))
                    {
                        items.Add(new
                        {
                            id = rd.GetInt64(rd.GetOrdinal("ID")),
                            payslipNumber = rd.GetString(rd.GetOrdinal("payslip_number")),
                            generatedAt = Convert.ToDateTime(rd.GetValue(rd.GetOrdinal("generated_at"))).ToString("yyyy-MM-dd HH:mm:ss"),
                            employeeNumber = rd.GetString(rd.GetOrdinal("employee_number")),
                            employeeName = rd.GetString(rd.GetOrdinal("employee_name")),
                            runId = rd.GetInt64(rd.GetOrdinal("payroll_run_id")),
                            runNumber = rd.GetString(rd.GetOrdinal("run_number")),
                            periodName = rd.GetString(rd.GetOrdinal("period_name")),
                            payDate = Convert.ToDateTime(rd.GetValue(rd.GetOrdinal("pay_date"))).ToString("yyyy-MM-dd"),
                            grossEarnings = Convert.ToDecimal(rd.GetValue(rd.GetOrdinal("gross_earnings"))),
                            employeeDeductions = Convert.ToDecimal(rd.GetValue(rd.GetOrdinal("employee_deductions"))),
                            employerContributions = Convert.ToDecimal(rd.GetValue(rd.GetOrdinal("employer_contributions"))),
                            netPay = Convert.ToDecimal(rd.GetValue(rd.GetOrdinal("net_pay")))
                        });
                    }
                }
                return Ok(new { success = true, data = items });
            }
            catch (Exception ex) { return ServerError(ex, "load payroll payslips"); }
        }

        // POST api/payroll/runs/{runId}/payslips/generate
        // Creates one payslip record for each saved employee snapshot in a Processed run.
        // The unique run_employee_id key makes this operation safe to repeat.
        [HttpPost("runs/{runId:long}/payslips/generate")]
        public async Task<IActionResult> GeneratePayslips(long runId, CancellationToken ct)
        {
            return await Task.FromResult<IActionResult>(StatusCode(403, new { success = false, message = "Payroll operation requires further validation before it can be enabled." }));
        }

        private async Task<IActionResult> GeneratePayslipsCore(long runId, CancellationToken ct)
        {
            await using var cn = await OpenConnectionAsync(ct);
            await using var tx = await cn.BeginTransactionAsync(ct);
            try
            {
                string runNumber;
                string runStatus;
                await using (var runCmd = new MySqlCommand(@"
SELECT run_number,run_status
FROM tblbo_payroll_runs
WHERE ID=@RunId
FOR UPDATE;", cn, tx))
                {
                    runCmd.Parameters.AddWithValue("@RunId", runId);
                    await using var rd = await runCmd.ExecuteReaderAsync(ct);
                    if (!await rd.ReadAsync(ct))
                        return NotFound(new { success = false, message = "Payroll run was not found." });
                    runNumber = rd.GetString(0);
                    runStatus = rd.GetString(1);
                }

                if (!string.Equals(runStatus, "Processed", StringComparison.OrdinalIgnoreCase))
                    return Conflict(new { success = false, message = "Payslips can only be generated after the payroll run has been processed and posted to the General Ledger." });

                var employees = new List<(long Id, string EmployeeNumber)>();
                await using (var employeeCmd = new MySqlCommand(@"
SELECT ID,employee_number
FROM tblbo_payroll_run_employees
WHERE payroll_run_id=@RunId AND calculation_status='Calculated'
ORDER BY employee_name,ID;", cn, tx))
                {
                    employeeCmd.Parameters.AddWithValue("@RunId", runId);
                    await using var rd = await employeeCmd.ExecuteReaderAsync(ct);
                    while (await rd.ReadAsync(ct))
                        employees.Add((rd.GetInt64(0), rd.IsDBNull(1) ? "" : rd.GetString(1)));
                }

                if (employees.Count == 0)
                    return Conflict(new { success = false, message = "No successfully calculated employees were found for this payroll run." });

                string generatedBy = CurrentUser.Trim();
                if (generatedBy.Length > 120) generatedBy = generatedBy.Substring(0, 120);
                int inserted = 0;
                foreach (var employee in employees)
                {
                    string payslipNumber = $"PS-{runId}-{employee.Id}";
                    await using var insertCmd = new MySqlCommand(@"
INSERT IGNORE INTO tblbo_payroll_payslips
(run_employee_id,payslip_number,generated_by)
VALUES (@RunEmployeeId,@PayslipNumber,@GeneratedBy);", cn, tx);
                    insertCmd.Parameters.AddWithValue("@RunEmployeeId", employee.Id);
                    insertCmd.Parameters.AddWithValue("@PayslipNumber", payslipNumber);
                    insertCmd.Parameters.AddWithValue("@GeneratedBy", generatedBy);
                    inserted += await insertCmd.ExecuteNonQueryAsync(ct);
                }

                await tx.CommitAsync(ct);
                return Ok(new
                {
                    success = true,
                    message = inserted > 0
                        ? $"Generated {inserted} new payslip record(s) for payroll run {runNumber}."
                        : $"Payslips have already been generated for payroll run {runNumber}.",
                    data = new { runId, runNumber, employeeCount = employees.Count, newPayslips = inserted }
                });
            }
            catch (Exception ex)
            {
                await tx.RollbackAsync(ct);
                return ServerError(ex, "generate payroll payslips");
            }
        }

        // GET api/payroll/payslips/{payslipId}
        // Returns the immutable saved calculation snapshot used to print the payslip.
        [HttpGet("payslips/{payslipId:long}")]
        [CompanyOperation("GET", "payroll-management")]
        public async Task<IActionResult> GetPayslip(long payslipId, CancellationToken ct)
        {
            try
            {
                await using var cn = await OpenConnectionAsync(ct);
                object? payslip = null;
                long runEmployeeId = 0;
                await using (var cmd = new MySqlCommand(@"
SELECT p.ID,p.payslip_number,p.generated_at,
       e.ID AS run_employee_id,e.employee_id,e.employee_number,e.employee_name,
       e.department_name,e.position_title,e.pay_frequency,e.basic_salary,
       e.gross_earnings,e.employee_deductions,e.employer_contributions,e.net_pay,
       r.ID AS payroll_run_id,r.run_number,r.journal_reference,
       pr.period_name,pr.period_start,pr.period_end,pr.pay_date
FROM tblbo_payroll_payslips p
INNER JOIN tblbo_payroll_run_employees e ON e.ID=p.run_employee_id
INNER JOIN tblbo_payroll_runs r ON r.ID=e.payroll_run_id
INNER JOIN tblbo_payroll_periods pr ON pr.ID=r.period_id
WHERE p.ID=@PayslipId AND r.run_status='Processed'
LIMIT 1;", cn))
                {
                    cmd.Parameters.AddWithValue("@PayslipId", payslipId);
                    await using var rd = await cmd.ExecuteReaderAsync(ct);
                    if (!await rd.ReadAsync(ct))
                        return NotFound(new { success = false, message = "Payslip was not found or its payroll run has not been processed." });

                    runEmployeeId = rd.GetInt64(rd.GetOrdinal("run_employee_id"));
                    payslip = new
                    {
                        id = rd.GetInt64(rd.GetOrdinal("ID")),
                        payslipNumber = rd.GetString(rd.GetOrdinal("payslip_number")),
                        generatedAt = Convert.ToDateTime(rd.GetValue(rd.GetOrdinal("generated_at"))).ToString("yyyy-MM-dd HH:mm:ss"),
                        employeeId = rd.GetInt64(rd.GetOrdinal("employee_id")),
                        employeeNumber = rd.GetString(rd.GetOrdinal("employee_number")),
                        employeeName = rd.GetString(rd.GetOrdinal("employee_name")),
                        departmentName = rd.IsDBNull(rd.GetOrdinal("department_name")) ? null : rd.GetString(rd.GetOrdinal("department_name")),
                        positionTitle = rd.IsDBNull(rd.GetOrdinal("position_title")) ? null : rd.GetString(rd.GetOrdinal("position_title")),
                        payFrequency = rd.GetString(rd.GetOrdinal("pay_frequency")),
                        basicSalary = Convert.ToDecimal(rd.GetValue(rd.GetOrdinal("basic_salary"))),
                        grossEarnings = Convert.ToDecimal(rd.GetValue(rd.GetOrdinal("gross_earnings"))),
                        employeeDeductions = Convert.ToDecimal(rd.GetValue(rd.GetOrdinal("employee_deductions"))),
                        employerContributions = Convert.ToDecimal(rd.GetValue(rd.GetOrdinal("employer_contributions"))),
                        netPay = Convert.ToDecimal(rd.GetValue(rd.GetOrdinal("net_pay"))),
                        runId = rd.GetInt64(rd.GetOrdinal("payroll_run_id")),
                        runNumber = rd.GetString(rd.GetOrdinal("run_number")),
                        journalReference = rd.IsDBNull(rd.GetOrdinal("journal_reference")) ? null : rd.GetString(rd.GetOrdinal("journal_reference")),
                        periodName = rd.GetString(rd.GetOrdinal("period_name")),
                        periodStart = Convert.ToDateTime(rd.GetValue(rd.GetOrdinal("period_start"))).ToString("yyyy-MM-dd"),
                        periodEnd = Convert.ToDateTime(rd.GetValue(rd.GetOrdinal("period_end"))).ToString("yyyy-MM-dd"),
                        payDate = Convert.ToDateTime(rd.GetValue(rd.GetOrdinal("pay_date"))).ToString("yyyy-MM-dd")
                    };
                }

                var lines = new List<object>();
                await using (var lineCmd = new MySqlCommand(@"
SELECT component_code,component_name,component_category,calculation_method,line_amount
FROM tblbo_payroll_run_lines
WHERE run_employee_id=@RunEmployeeId
ORDER BY ID;", cn))
                {
                    lineCmd.Parameters.AddWithValue("@RunEmployeeId", runEmployeeId);
                    await using var rd = await lineCmd.ExecuteReaderAsync(ct);
                    while (await rd.ReadAsync(ct))
                    {
                        lines.Add(new
                        {
                            code = rd.GetString(rd.GetOrdinal("component_code")),
                            name = rd.GetString(rd.GetOrdinal("component_name")),
                            category = rd.GetString(rd.GetOrdinal("component_category")),
                            calculationMethod = rd.IsDBNull(rd.GetOrdinal("calculation_method")) ? null : rd.GetString(rd.GetOrdinal("calculation_method")),
                            amount = Convert.ToDecimal(rd.GetValue(rd.GetOrdinal("line_amount")))
                        });
                    }
                }

                return Ok(new { success = true, data = new { payslip, lines } });
            }
            catch (Exception ex) { return ServerError(ex, "load payroll payslip"); }
        }


        private async Task InsertRunAuditAsync(
            MySqlConnection cn, MySqlTransaction tx, long runId, string action,
            string? fromStatus, string? toStatus, string? comments, CancellationToken ct)
        {
            await using var cmd = new MySqlCommand(@"
INSERT INTO tblbo_payroll_run_audit
(payroll_run_id,action_code,action_from_status,action_to_status,action_by,comments)
VALUES (@RunId,@Action,@FromStatus,@ToStatus,@User,@Comments);", cn, tx);
            cmd.Parameters.AddWithValue("@RunId", runId);
            cmd.Parameters.AddWithValue("@Action", action);
            cmd.Parameters.AddWithValue("@FromStatus", (object?)fromStatus ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@ToStatus", (object?)toStatus ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@User", CurrentUser);
            cmd.Parameters.AddWithValue("@Comments", (object?)comments ?? DBNull.Value);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        // --------------------------------------------------
        // TAX YEAR MANAGEMENT
        // --------------------------------------------------

        [HttpGet("tax-tables/{taxYear}")]
        [CompanyOperation("GET", "payroll-management")]
        public async Task<IActionResult> GetTaxTable(string taxYear, CancellationToken ct)
        {
            try
            {
                await using var cn = await OpenConnectionAsync(ct);
                long id = 0; string? name = null, from = null, to = null, source = null, status = null;
                bool active = false;
                await using (var cmd = new MySqlCommand(@"SELECT ID,tax_table_name,effective_from,effective_to,is_active,source_reference,tax_status
FROM tblbo_payroll_tax_tables WHERE tax_year=@Year ORDER BY ID DESC LIMIT 1;", cn))
                {
                    cmd.Parameters.AddWithValue("@Year", taxYear);
                    await using var rd = await cmd.ExecuteReaderAsync(ct);
                    if (await rd.ReadAsync(ct))
                    {
                        id = rd.GetInt64(0); name = rd.GetString(1);
                        from = rd.GetDateTime(2).ToString("yyyy-MM-dd");
                        to = rd.IsDBNull(3) ? null : rd.GetDateTime(3).ToString("yyyy-MM-dd");
                        active = rd.GetBoolean(4); source = rd.IsDBNull(5) ? null : rd.GetString(5);
                        status = rd.IsDBNull(6) ? (active ? "Active" : "Draft") : rd.GetString(6);
                    }
                }
                if (id == 0) return Ok(new { success = true, data = new { taxYear, taxYearLabel = TaxYearLabel(taxYear), status = "Not Created", brackets = Array.Empty<object>(), rebates = Array.Empty<object>(), rates = Array.Empty<object>() } });
                var brackets = new List<object>();
                await using (var cmd = new MySqlCommand("SELECT bracket_order,income_from,income_to,base_tax,marginal_rate FROM tblbo_payroll_tax_brackets WHERE tax_table_id=@Id ORDER BY bracket_order;", cn))
                {
                    cmd.Parameters.AddWithValue("@Id", id); await using var rd = await cmd.ExecuteReaderAsync(ct);
                    while (await rd.ReadAsync(ct)) brackets.Add(new { order = rd.GetInt32(0), incomeFrom = rd.GetDecimal(1), incomeTo = rd.IsDBNull(2) ? (decimal?)null : rd.GetDecimal(2), baseTax = rd.GetDecimal(3), rate = rd.GetDecimal(4) });
                }
                var rebates = new List<object>();
                await using (var cmd = new MySqlCommand("SELECT age_from,age_to,rebate_amount FROM tblbo_payroll_tax_rebates WHERE tax_table_id=@Id ORDER BY age_from;", cn))
                {
                    cmd.Parameters.AddWithValue("@Id", id); await using var rd = await cmd.ExecuteReaderAsync(ct);
                    while (await rd.ReadAsync(ct)) rebates.Add(new { ageFrom = rd.GetInt32(0), ageTo = rd.IsDBNull(1) ? (int?)null : rd.GetInt32(1), rebate = rd.GetDecimal(2) });
                }
                var rates = new List<object>();
                await using (var cmd = new MySqlCommand("SELECT rate_code,rate_name,employee_rate,employer_rate,earnings_ceiling,fixed_amount,calculation_basis,effective_from,effective_to,source_reference FROM tblbo_payroll_statutory_rates WHERE tax_year=@Year ORDER BY rate_code;", cn))
                {
                    cmd.Parameters.AddWithValue("@Year", taxYear); await using var rd = await cmd.ExecuteReaderAsync(ct);
                    while (await rd.ReadAsync(ct)) rates.Add(new { rateCode = rd.GetString(0), rateName = rd.GetString(1), employeeRate = rd.IsDBNull(2) ? (decimal?)null : rd.GetDecimal(2), employerRate = rd.IsDBNull(3) ? (decimal?)null : rd.GetDecimal(3), earningsCeiling = rd.IsDBNull(4) ? (decimal?)null : rd.GetDecimal(4), fixedAmount = rd.IsDBNull(5) ? (decimal?)null : rd.GetDecimal(5), calculationBasis = rd.IsDBNull(6) ? null : rd.GetString(6), effectiveFrom = rd.GetDateTime(7).ToString("yyyy-MM-dd"), effectiveTo = rd.IsDBNull(8) ? null : rd.GetDateTime(8).ToString("yyyy-MM-dd"), sourceReference = rd.IsDBNull(9) ? null : rd.GetString(9) });
                }
                return Ok(new { success = true, data = new { id, taxYear, taxYearLabel = TaxYearLabel(taxYear), tableName = name, effectiveFrom = from, effectiveTo = to, isActive = active, status, source, brackets, rebates, rates } });
            }
            catch (Exception ex) { return ServerError(ex, "load payroll tax year"); }
        }

        [HttpPost("tax-tables/{taxYear}/copy-previous")]
        [CompanyOperation("POST", "payroll-management", MaxBodyBytes = 262144)]
        public async Task<IActionResult> CopyPreviousTaxYear(string taxYear, [FromBody] JsonElement body, CancellationToken ct)
        {
            if (!int.TryParse(taxYear, out var targetYear) || targetYear < 2000 || targetYear > 2200)
                return BadRequest(new { success = false, message = "A valid tax-year ending year is required." });
            var sourceYear = body.TryGetProperty("sourceTaxYear", out var sy) ? sy.GetString() : (targetYear - 1).ToString();
            if (!int.TryParse(sourceYear, out var sourceYearNumber) || sourceYearNumber != targetYear - 1)
                return BadRequest(new { success = false, message = "Only the immediately preceding tax year can be copied." });
            await using var cn = await OpenConnectionAsync(ct);
            await using var tx = await cn.BeginTransactionAsync(ct);
            try
            {
                long sourceId;
                DateTime sourceFrom, sourceTo;
                string sourceName;
                await using (var cmd = new MySqlCommand("SELECT ID,tax_table_name,effective_from,effective_to FROM tblbo_payroll_tax_tables WHERE tax_year=@Year ORDER BY is_active DESC,ID DESC LIMIT 1;", cn, (MySqlTransaction)tx))
                {
                    cmd.Parameters.AddWithValue("@Year", sourceYear);
                    await using var rd = await cmd.ExecuteReaderAsync(ct);
                    if (!await rd.ReadAsync(ct)) return NotFound(new { success = false, message = $"No tax table exists for {sourceYear}." });
                    sourceId = rd.GetInt64(0); sourceName = rd.GetString(1); sourceFrom = rd.GetDateTime(2); sourceTo = rd.IsDBNull(3) ? sourceFrom.AddYears(1).AddDays(-1) : rd.GetDateTime(3);
                }
                await using (var exists = new MySqlCommand("SELECT COUNT(*) FROM tblbo_payroll_tax_tables WHERE tax_year=@Year;", cn, (MySqlTransaction)tx))
                {
                    exists.Parameters.AddWithValue("@Year", taxYear);
                    if (Convert.ToInt32(await exists.ExecuteScalarAsync(ct)) > 0)
                        return Conflict(new { success = false, message = $"A tax table already exists for {taxYear}. Existing records have not been overwritten." });
                }
                var start = new DateTime(targetYear - 1, 3, 1); var end = new DateTime(targetYear, 2, DateTime.DaysInMonth(targetYear, 2));
                var draftName = $"SARS Individual Tax Table {targetYear - 1}/{targetYear} (Draft)";
                long newId;
                await using (var cmd = new MySqlCommand(@"INSERT INTO tblbo_payroll_tax_tables(tax_year,tax_table_name,effective_from,effective_to,is_active,source_reference,tax_status,created_by)
VALUES(@Year,@Name,@From,@To,0,@Source,'Draft',@User); SELECT LAST_INSERT_ID();", cn, (MySqlTransaction)tx))
                {
                    cmd.Parameters.AddWithValue("@Year", taxYear); cmd.Parameters.AddWithValue("@Name", draftName); cmd.Parameters.AddWithValue("@From", start); cmd.Parameters.AddWithValue("@To", end);
                    cmd.Parameters.AddWithValue("@Source", (object?)$"Copied from tax year {sourceYear}: {sourceName}" ?? DBNull.Value); cmd.Parameters.AddWithValue("@User", CurrentUser);
                    newId = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct));
                }
                await using (var cmd = new MySqlCommand("INSERT INTO tblbo_payroll_tax_brackets(tax_table_id,bracket_order,income_from,income_to,base_tax,marginal_rate,rebate_amount) SELECT @NewId,bracket_order,income_from,income_to,base_tax,marginal_rate,rebate_amount FROM tblbo_payroll_tax_brackets WHERE tax_table_id=@SourceId;", cn, (MySqlTransaction)tx))
                { cmd.Parameters.AddWithValue("@NewId", newId); cmd.Parameters.AddWithValue("@SourceId", sourceId); await cmd.ExecuteNonQueryAsync(ct); }
                await using (var cmd = new MySqlCommand("INSERT INTO tblbo_payroll_tax_rebates(tax_table_id,age_from,age_to,rebate_amount) SELECT @NewId,age_from,age_to,rebate_amount FROM tblbo_payroll_tax_rebates WHERE tax_table_id=@SourceId;", cn, (MySqlTransaction)tx))
                { cmd.Parameters.AddWithValue("@NewId", newId); cmd.Parameters.AddWithValue("@SourceId", sourceId); await cmd.ExecuteNonQueryAsync(ct); }
                await using (var cmd = new MySqlCommand(@"INSERT INTO tblbo_payroll_statutory_rates(rate_code,rate_name,tax_year,effective_from,effective_to,employee_rate,employer_rate,earnings_ceiling,fixed_amount,calculation_basis,is_enabled,source_reference)
SELECT rate_code,rate_name,@Year,@From,@To,employee_rate,employer_rate,earnings_ceiling,fixed_amount,calculation_basis,is_enabled,source_reference FROM tblbo_payroll_statutory_rates WHERE tax_year=@SourceYear;", cn, (MySqlTransaction)tx))
                { cmd.Parameters.AddWithValue("@Year", taxYear); cmd.Parameters.AddWithValue("@From", start); cmd.Parameters.AddWithValue("@To", end); cmd.Parameters.AddWithValue("@SourceYear", sourceYear); await cmd.ExecuteNonQueryAsync(ct); }
                await tx.CommitAsync(ct);
                return Ok(new { success = true, message = $"Tax year {TaxYearLabel(taxYear)} created as a draft by copying {TaxYearLabel(sourceYear)}. Review all SARS values before activation.", data = new { id = newId, taxYear, status = "Draft" } });
            }
            catch (Exception ex) { await tx.RollbackAsync(ct); return ServerError(ex, "copy previous payroll tax year"); }
        }


        [HttpPut("tax-tables/{taxYear}/brackets")]
        [CompanyOperation("PUT", "payroll-management", MaxBodyBytes = 262144)]
        public async Task<IActionResult> SaveTaxBrackets(string taxYear, [FromBody] JsonElement body, CancellationToken ct)
        {
            if (!body.TryGetProperty("brackets", out var items) || items.ValueKind != JsonValueKind.Array || items.GetArrayLength() == 0)
                return BadRequest(new { success = false, message = "At least one PAYE bracket is required." });
            try
            {
                await using var cn = await OpenConnectionAsync(ct);
                long tableId; bool active;
                await using (var cmd = new MySqlCommand("SELECT ID,is_active FROM tblbo_payroll_tax_tables WHERE tax_year=@Year ORDER BY ID DESC LIMIT 1;", cn))
                {
                    cmd.Parameters.AddWithValue("@Year", taxYear); await using var rd = await cmd.ExecuteReaderAsync(ct);
                    if (!await rd.ReadAsync(ct)) return NotFound(new { success = false, message = "Tax year not found. Copy the previous year first." });
                    tableId = rd.GetInt64(0); active = rd.GetBoolean(1);
                }
                if (active) return Conflict(new { success = false, message = "Active tax tables are locked. Create a new draft before editing rates." });
                var parsed = new List<(int Order, decimal From, decimal? To, decimal BaseTax, decimal Rate)>();
                foreach (var item in items.EnumerateArray())
                {
                    int order = item.GetProperty("order").GetInt32(); decimal incomeFrom = item.GetProperty("incomeFrom").GetDecimal();
                    decimal? incomeTo = item.TryGetProperty("incomeTo", out var upper) && upper.ValueKind != JsonValueKind.Null ? upper.GetDecimal() : null;
                    decimal baseTax = item.GetProperty("baseTax").GetDecimal(); decimal rate = item.GetProperty("rate").GetDecimal();
                    if (order < 1 || incomeFrom < 0 || (incomeTo.HasValue && incomeTo.Value < incomeFrom) || baseTax < 0 || rate < 0 || rate > 1)
                        return BadRequest(new { success = false, message = $"Bracket {order} contains invalid values. Rates must be between 0 and 1." });
                    parsed.Add((order, incomeFrom, incomeTo, baseTax, rate));
                }
                parsed = parsed.OrderBy(x => x.Order).ToList();
                if (parsed.Select(x => x.Order).Distinct().Count() != parsed.Count || parsed[^1].To is not null)
                    return BadRequest(new { success = false, message = "Bracket order must be unique and the final bracket must have no upper income limit." });
                for (int i = 1; i < parsed.Count; i++)
                    if (parsed[i].From < parsed[i - 1].From || (parsed[i - 1].To.HasValue && parsed[i].From != parsed[i - 1].To.Value))
                        return BadRequest(new { success = false, message = "Tax brackets must be in ascending order with continuous income thresholds." });
                await using var tx = await cn.BeginTransactionAsync(ct);
                await using (var del = new MySqlCommand("DELETE FROM tblbo_payroll_tax_brackets WHERE tax_table_id=@Id;", cn, tx))
                { del.Parameters.AddWithValue("@Id", tableId); await del.ExecuteNonQueryAsync(ct); }
                foreach (var b in parsed)
                {
                    await using var cmd = new MySqlCommand("INSERT INTO tblbo_payroll_tax_brackets(tax_table_id,bracket_order,income_from,income_to,base_tax,marginal_rate,rebate_amount) VALUES(@Id,@Order,@From,@To,@Base,@Rate,0);", cn, tx);
                    cmd.Parameters.AddWithValue("@Id", tableId); cmd.Parameters.AddWithValue("@Order", b.Order); cmd.Parameters.AddWithValue("@From", b.From); cmd.Parameters.AddWithValue("@To", (object?)b.To ?? DBNull.Value); cmd.Parameters.AddWithValue("@Base", b.BaseTax); cmd.Parameters.AddWithValue("@Rate", b.Rate); await cmd.ExecuteNonQueryAsync(ct);
                }
                await using (var status = new MySqlCommand("UPDATE tblbo_payroll_tax_tables SET tax_status='Draft',created_by=@User WHERE ID=@Id;", cn, tx))
                { status.Parameters.AddWithValue("@User", CurrentUser); status.Parameters.AddWithValue("@Id", tableId); await status.ExecuteNonQueryAsync(ct); }
                await tx.CommitAsync(ct);
                return Ok(new { success = true, message = "Draft PAYE brackets saved. Review the official SARS source before approving and activating." });
            }
            catch (Exception ex) { return ServerError(ex, "save draft PAYE brackets"); }
        }

        [HttpGet("tax-tables/{taxYear}/review")]
        [CompanyOperation("GET", "payroll-management")]
        public async Task<IActionResult> ReviewTaxYear(string taxYear, CancellationToken ct)
        {
            var result = await GetTaxTable(taxYear, ct);
            return result;
        }

        [HttpPost("tax-tables/{taxYear}/activate")]
        public async Task<IActionResult> ActivateTaxYear(string taxYear, [FromBody] JsonElement body, CancellationToken ct)
        {
            return await Task.FromResult<IActionResult>(StatusCode(403, new { success = false, message = "Payroll operation requires further validation before it can be enabled." }));
        }

        private async Task<IActionResult> ActivateTaxYearCore(string taxYear, [FromBody] JsonElement body, CancellationToken ct)
        {
            if (!body.TryGetProperty("confirmed", out var confirmed) || confirmed.ValueKind != JsonValueKind.True)
                return BadRequest(new { success = false, message = "Explicit confirmation is required before activation." });
            try
            {
                await using var cn = await OpenConnectionAsync(ct);
                long id; int bracketCount;
                await using (var cmd = new MySqlCommand("SELECT ID FROM tblbo_payroll_tax_tables WHERE tax_year=@Year ORDER BY ID DESC LIMIT 1;", cn))
                { cmd.Parameters.AddWithValue("@Year", taxYear); var value = await cmd.ExecuteScalarAsync(ct); if (value == null) return NotFound(new { success = false, message = "Tax year was not found. Copy or create it first." }); id = Convert.ToInt64(value); }
                await using (var cmd = new MySqlCommand("SELECT COUNT(*) FROM tblbo_payroll_tax_brackets WHERE tax_table_id=@Id;", cn))
                { cmd.Parameters.AddWithValue("@Id", id); bracketCount = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct)); }
                if (bracketCount == 0) return Conflict(new { success = false, message = "Cannot activate a tax table without PAYE brackets." });
                await using var tx = await cn.BeginTransactionAsync(ct);
                await using (var cmd = new MySqlCommand("UPDATE tblbo_payroll_tax_tables SET is_active=0,tax_status=IF(tax_status='Active','Superseded',tax_status) WHERE tax_year=@Year;", cn, tx))
                { cmd.Parameters.AddWithValue("@Year", taxYear); await cmd.ExecuteNonQueryAsync(ct); }
                await using (var cmd = new MySqlCommand("UPDATE tblbo_payroll_tax_tables SET is_active=1,tax_status='Active',approved_by=@User,approved_at=UTC_TIMESTAMP() WHERE ID=@Id;", cn, tx))
                { cmd.Parameters.AddWithValue("@User", CurrentUser); cmd.Parameters.AddWithValue("@Id", id); await cmd.ExecuteNonQueryAsync(ct); }
                await tx.CommitAsync(ct);
                return Ok(new { success = true, message = $"Tax table {TaxYearLabel(taxYear)} has been activated. Historical tax years remain stored." });
            }
            catch (Exception ex) { return ServerError(ex, "activate payroll tax year"); }
        }

        [HttpGet("tax-tables/automation")]
        [CompanyOperation("GET", "payroll-management")]
        public async Task<IActionResult> GetTaxAutomation(CancellationToken ct)
        {
            try
            {
                await using var cn = await OpenConnectionAsync(ct);
                await using var cmd = new MySqlCommand("SELECT is_enabled,frequency,notify_administrator,last_checked_at,next_check_at,last_result FROM tblbo_payroll_tax_automation WHERE ID=1;", cn);
                await using var rd = await cmd.ExecuteReaderAsync(ct);
                if (!await rd.ReadAsync(ct)) return Ok(new { success = true, data = new { enabled = false, frequency = "Weekly", notifyAdministrator = true } });
                return Ok(new { success = true, data = new { enabled = rd.GetBoolean(0), frequency = rd.GetString(1), notifyAdministrator = rd.GetBoolean(2), lastCheckedAt = rd.IsDBNull(3) ? null : rd.GetDateTime(3).ToString("yyyy-MM-dd HH:mm"), nextCheckAt = rd.IsDBNull(4) ? null : rd.GetDateTime(4).ToString("yyyy-MM-dd HH:mm"), lastResult = rd.IsDBNull(5) ? null : rd.GetString(5) } });
            }
            catch (Exception ex) { return ServerError(ex, "load SARS tax update settings"); }
        }

        [HttpPut("tax-tables/automation")]
        public async Task<IActionResult> SaveTaxAutomation([FromBody] JsonElement body, CancellationToken ct)
        {
            return await Task.FromResult<IActionResult>(StatusCode(403, new { success = false, message = "Payroll operation requires further validation before it can be enabled." }));
        }

        private async Task<IActionResult> SaveTaxAutomationCore([FromBody] JsonElement body, CancellationToken ct)
        {
            var enabled = body.TryGetProperty("enabled", out var en) && en.ValueKind == JsonValueKind.True;
            var frequency = body.TryGetProperty("frequency", out var fr) ? fr.GetString() : "Weekly";
            var notifyAdmin = !body.TryGetProperty("notifyAdministrator", out var na) || na.ValueKind != JsonValueKind.False;
            if (frequency is not ("Daily" or "Weekly" or "Monthly")) return BadRequest(new { success = false, message = "Frequency must be Daily, Weekly or Monthly." });
            try
            {
                await using var cn = await OpenConnectionAsync(ct);
                await using var cmd = new MySqlCommand(@"INSERT INTO tblbo_payroll_tax_automation(ID,is_enabled,frequency,notify_administrator,updated_by) VALUES(1,@Enabled,@Frequency,@Notify,@User)
ON DUPLICATE KEY UPDATE is_enabled=VALUES(is_enabled),frequency=VALUES(frequency),notify_administrator=VALUES(notify_administrator),updated_by=VALUES(updated_by);", cn);
                cmd.Parameters.AddWithValue("@Enabled", enabled); cmd.Parameters.AddWithValue("@Frequency", frequency); cmd.Parameters.AddWithValue("@Notify", notifyAdmin); cmd.Parameters.AddWithValue("@User", CurrentUser); await cmd.ExecuteNonQueryAsync(ct);
                return Ok(new { success = true, message = "SARS update-check settings saved." });
            }
            catch (Exception ex) { return ServerError(ex, "save SARS tax update settings"); }
        }

        [HttpPost("tax-tables/check-sars-updates")]
        public async Task<IActionResult> CheckSarsUpdates([FromBody] JsonElement body, [FromServices] LegendSystems.API.Services.SarsTaxUpdateService checker, CancellationToken ct)
        {
            return await Task.FromResult<IActionResult>(StatusCode(403, new { success = false, message = "Payroll operation requires further validation before it can be enabled." }));
        }

        private async Task<IActionResult> CheckSarsUpdatesCore([FromBody] JsonElement body, [FromServices] LegendSystems.API.Services.SarsTaxUpdateService checker, CancellationToken ct)
        {
            var taxYear = body.TryGetProperty("taxYear", out var year) ? year.GetString() ?? "2027" : "2027";
            try { var result = await checker.CheckAsync(taxYear, true, ct); return Ok(new { success = true, message = result.Message, data = new { status = result.Status, changed = result.Changed } }); }
            catch (Exception ex) { return ServerError(ex, "check SARS tax publications"); }
        }

        private static string TaxYearLabel(string year) => int.TryParse(year, out var y) ? $"{y - 1}/{y}" : year;

    }
}
