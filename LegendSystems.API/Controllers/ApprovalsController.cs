using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;
using System.Globalization;
using LegendSystems.API.Authentication;
using System.Threading.Tasks;
using LegendSystems.API.Services;

namespace LegendSystems.API.Controllers
{
    [ApiController]
    [Route("api/approvals")]
    [Authorize]
    public sealed class ApprovalsController : ControllerBase
    {
        private readonly ILogger<ApprovalsController> _logger;
        public ApprovalsController(ILogger<ApprovalsController> logger) => _logger = logger;

        private CompanyScope? CurrentScope => HttpContext.Items[OperationalCompanySessions.ScopeItem] as CompanyScope;
        private string Username => CurrentScope?.Username ?? throw new InvalidOperationException("A central company session is required.");
        private bool IsAdmin => CurrentScope?.ErpAdministrator == true;
        private Task<MySqlConnection> OpenCompanyAsync(CancellationToken ct) =>
            CompanyOperationalConnection.OpenAsync(HttpContext,
                () => throw new InvalidOperationException("A central company session is required."), ct);

        private bool HasStore(string store) => CurrentScope is { } scope &&
            scope.Stores.Contains(store.Trim(), StringComparer.Ordinal);

        private string StoreFilter(MySqlCommand cmd, string column)
        {
            var stores = CurrentScope?.Stores ?? Array.Empty<string>();
            var names = new List<string>();
            for (int i = 0; i < stores.Count; i++)
            {
                string name = "@allowedStore" + i;
                cmd.Parameters.AddWithValue(name, stores[i]);
                names.Add(name);
            }
            return names.Count == 0 ? "1=0" : $"TRIM({column}) IN ({string.Join(",", names)})";
        }

        private async Task<string> GetUserCodeAsync(MySqlConnection connection, CancellationToken ct)
        {
            const string sql = "SELECT code FROM tblusers WHERE username=@username AND IFNULL(blocked,0)=0 LIMIT 2";
            await using var cmd = new MySqlCommand(sql, connection);
            cmd.Parameters.AddWithValue("@username", Username);
            await using var rd = await cmd.ExecuteReaderAsync(ct);
            if (!await rd.ReadAsync(ct)) return "";
            string code = Convert.ToString(rd[0], CultureInfo.InvariantCulture) ?? "";
            return await rd.ReadAsync(ct) ? "" : code;
        }

        [HttpGet("requests")]
        [CompanyOperation("GET", "ERPApproveGL", "view", "search", "type", "status")]
        public async Task<IActionResult> GetRequests(
            [FromQuery] string view = "mine",
            [FromQuery] string search = "",
            [FromQuery] string type = "",
            [FromQuery] string status = "",
            CancellationToken ct = default)
        {
            try
            {
                await using var con = await OpenCompanyAsync(ct);
                string userCode = await GetUserCodeAsync(con, ct);
                if (string.IsNullOrWhiteSpace(userCode)) return Unauthorized(new { success = false, message = "Could not resolve the logged-in user." });

                string scope = view.ToLowerInvariant() switch
                {
                    "mine" => " AND r.Status IN ('Pending','In Review','Returned') AND (r.CurrentApproverUserId=@userCode OR EXISTS (SELECT 1 FROM tblapprovalstep sx WHERE sx.ApprovalRequestId=r.ID AND sx.ApproverUserId=@userCode AND sx.Decision='Pending')) ",
                    "submitted" => " AND r.RequestedBy=@username ",
                    "completed" => " AND r.Status IN ('Approved','Rejected','Cancelled','Withdrawn') AND (r.RequestedBy=@username OR EXISTS (SELECT 1 FROM tblapprovalstep sx WHERE sx.ApprovalRequestId=r.ID AND sx.ApproverUserId=@userCode)) ",
                    "all" when IsAdmin => "",
                    "all" => " AND (r.RequestedBy=@username OR r.CurrentApproverUserId=@userCode OR EXISTS (SELECT 1 FROM tblapprovalstep sx WHERE sx.ApprovalRequestId=r.ID AND sx.ApproverUserId=@userCode)) ",
                    _ => " AND r.CurrentApproverUserId=@userCode AND r.Status IN ('Pending','In Review','Returned') "
                };

                string sql = @"
SELECT r.ID, r.RequestNumber, r.RequestType, r.SourceModule, r.SourceTable,
       r.SourceRecordId, r.SourceDocumentNumber, r.Store, r.DepartmentCode,
       r.RequestedBy, r.RequestedDate, r.RequestTitle, r.RequestDescription,
       r.BusinessReason, r.Amount, r.CurrencyCode, r.Priority, r.Status,
       r.CurrentStepNo, r.CurrentApproverUserId, r.CurrentApproverRole,
       COALESCE(st.StepName, CONCAT('Step ', r.CurrentStepNo)) AS CurrentStepName,
       CASE WHEN r.RequestType='SUPPLIER_PAYMENT' THEN
          (SELECT ap.supplier_code FROM tblaccounttspayable ap WHERE ap.ID=r.SourceRecordId AND ap.Store=r.Store LIMIT 1)
          ELSE NULL END AS SupplierCode,
       CASE WHEN r.RequestType='SUPPLIER_PAYMENT' THEN
          (SELECT s.Description FROM tblaccounttspayable ap
             LEFT JOIN tblsuppliers s ON s.Code=ap.supplier_code AND s.Store=ap.Store
           WHERE ap.ID=r.SourceRecordId AND ap.Store=r.Store LIMIT 1)
          ELSE NULL END AS SupplierName
FROM tblapprovalrequest r
LEFT JOIN tblapprovalstep st ON st.ApprovalRequestId=r.ID AND st.StepNo=r.CurrentStepNo
WHERE 1=1 AND /*STORE_FILTER*/ " + scope + @"
  AND (@type='' OR r.RequestType=@type)
  AND (@status='' OR r.Status=@status)
  AND (@search='' OR r.RequestNumber LIKE @like OR r.RequestTitle LIKE @like
       OR r.SourceDocumentNumber LIKE @like OR r.RequestedBy LIKE @like
       OR r.RequestDescription LIKE @like)
ORDER BY CASE WHEN r.Status IN ('Pending','In Review','Returned') THEN 0 ELSE 1 END,
         r.RequestedDate DESC, r.ID DESC
LIMIT 500;";

                var rows = new List<object>();
                await using var cmd = new MySqlCommand(sql, con);
                cmd.CommandText = cmd.CommandText.Replace("/*STORE_FILTER*/", StoreFilter(cmd, "r.Store"));
                cmd.Parameters.AddWithValue("@userCode", userCode);
                cmd.Parameters.AddWithValue("@username", Username);
                cmd.Parameters.AddWithValue("@type", (type ?? "").Trim());
                cmd.Parameters.AddWithValue("@status", (status ?? "").Trim());
                cmd.Parameters.AddWithValue("@search", (search ?? "").Trim());
                cmd.Parameters.AddWithValue("@like", "%" + (search ?? "").Trim() + "%");
                await using var rd = await cmd.ExecuteReaderAsync(ct);
                while (await rd.ReadAsync(ct))
                {
                    var date = rd["RequestedDate"] == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(rd["RequestedDate"]);
                    rows.Add(new
                    {
                        id = Convert.ToInt64(rd["ID"]),
                        refNo = Convert.ToString(rd["RequestNumber"]),
                        requestType = Convert.ToString(rd["RequestType"]),
                        sourceModule = Convert.ToString(rd["SourceModule"]),
                        sourceRecordId = rd["SourceRecordId"] == DBNull.Value ? (long?)null : Convert.ToInt64(rd["SourceRecordId"]),
                        sourceDocumentNumber = Convert.ToString(rd["SourceDocumentNumber"]),
                        store = Convert.ToString(rd["Store"]),
                        department = Convert.ToString(rd["DepartmentCode"]),
                        requester = Convert.ToString(rd["RequestedBy"]),
                        requestedDate = date?.ToString("yyyy-MM-dd HH:mm"),
                        title = Convert.ToString(rd["RequestTitle"]),
                        description = Convert.ToString(rd["RequestDescription"]),
                        reason = Convert.ToString(rd["BusinessReason"]),
                        amount = rd["Amount"] == DBNull.Value ? (decimal?)null : Convert.ToDecimal(rd["Amount"]),
                        currencyCode = Convert.ToString(rd["CurrencyCode"]),
                        priority = Convert.ToString(rd["Priority"]),
                        status = Convert.ToString(rd["Status"]),
                        currentStep = Convert.ToString(rd["CurrentStepName"]),
                        currentApproverUserId = Convert.ToString(rd["CurrentApproverUserId"]),
                        supplierCode = Convert.ToString(rd["SupplierCode"]),
                        supplierName = Convert.ToString(rd["SupplierName"])
                    });
                }

                return Ok(new { success = true, data = rows, currentUser = Username });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load approval requests for {Username}", Username);
                return StatusCode(500, new { success = false, message = "Failed to load approval requests." });
            }
        }

        [HttpGet("summary")]
        [CompanyOperation("GET", "ERPApproveGL")]
        public async Task<IActionResult> GetSummary(CancellationToken ct)
        {
            await using var con = await OpenCompanyAsync(ct);
            string userCode = await GetUserCodeAsync(con, ct);
            if (string.IsNullOrWhiteSpace(userCode)) return Unauthorized(new { success = false, message = "Could not resolve the logged-in user." });
            const string sql = @"
SELECT
 SUM(CASE WHEN Status IN ('Pending','In Review','Returned') AND CurrentApproverUserId=@code THEN 1 ELSE 0 END) AS pending,
 SUM(CASE WHEN Status IN ('Pending','In Review') AND CurrentApproverUserId<>@code THEN 1 ELSE 0 END) AS others,
 SUM(CASE WHEN Status='Approved' AND YEAR(CompletedAt)=YEAR(CURDATE()) AND MONTH(CompletedAt)=MONTH(CURDATE()) THEN 1 ELSE 0 END) AS approved,
 SUM(CASE WHEN Status='Rejected' AND YEAR(CompletedAt)=YEAR(CURDATE()) AND MONTH(CompletedAt)=MONTH(CURDATE()) THEN 1 ELSE 0 END) AS rejected,
 SUM(CASE WHEN Status IN ('Pending','In Review') AND DueAt IS NOT NULL AND DueAt<CURDATE() THEN 1 ELSE 0 END) AS overdue
FROM tblapprovalrequest WHERE /*STORE_FILTER*/ AND (RequestedBy=@username OR CurrentApproverUserId=@code OR EXISTS (SELECT 1 FROM tblapprovalstep sx WHERE sx.ApprovalRequestId=tblapprovalrequest.ID AND sx.ApproverUserId=@code));";
            await using var cmd = new MySqlCommand(sql, con);
            cmd.CommandText = cmd.CommandText.Replace("/*STORE_FILTER*/", StoreFilter(cmd, "Store"));
            cmd.Parameters.AddWithValue("@username", Username);
            cmd.Parameters.AddWithValue("@code", userCode);
            await using var rd = await cmd.ExecuteReaderAsync(ct);
            await rd.ReadAsync(ct);
            return Ok(new
            {
                success = true,
                data = new
                {
                    pending = rd["pending"] == DBNull.Value ? 0 : Convert.ToInt32(rd["pending"]),
                    others = rd["others"] == DBNull.Value ? 0 : Convert.ToInt32(rd["others"]),
                    approved = rd["approved"] == DBNull.Value ? 0 : Convert.ToInt32(rd["approved"]),
                    rejected = rd["rejected"] == DBNull.Value ? 0 : Convert.ToInt32(rd["rejected"]),
                    overdue = rd["overdue"] == DBNull.Value ? 0 : Convert.ToInt32(rd["overdue"])
                }
            });
        }

        [HttpGet("requests/{id:long}")]
        [CompanyOperation("GET", "ERPApproveGL")]
        public async Task<IActionResult> GetRequest(long id, CancellationToken ct)
        {
            await using var con = await OpenCompanyAsync(ct);
            string userCode = await GetUserCodeAsync(con, ct);
            if (string.IsNullOrWhiteSpace(userCode)) return Unauthorized(new { success = false, message = "Could not resolve the logged-in user." });
            const string requestSql = @"
SELECT r.*, s.StepName, s.ApproverUserId, s.Decision AS StepDecision,
       ap.supplier_code, ap.invoice_number, ap.reference AS supplierReference,
       ap.sales_date AS paymentDate, ap.admount_paid AS paymentAmount,
       j.CashbookAccount, j.Status AS CashbookStatus,
       ec.RequestNumber AS EmployeeChangeNumber,
       ec.SubmissionData AS EmployeeSubmissionData,
       ec.Status AS EmployeeChangeStatus,
       ec.HrComment AS EmployeeHrComment,
       lr.RequestNumber AS LeaveRequestNumber, lr.EmployeeNumber AS LeaveEmployeeNumber,
       lt.LeaveName AS LeaveTypeName, lr.StartDate AS LeaveStartDate, lr.EndDate AS LeaveEndDate,
       lr.ReturnToWorkDate AS LeaveReturnDate, lr.RequestedDays AS LeaveRequestedDays,
       lr.ContactNumber AS LeaveContactNumber, lr.HandoverTo AS LeaveHandoverTo,
       lr.Reason AS LeaveReason, lr.Status AS LeaveStatus, lr.HrComment AS LeaveHrComment,
       ex.RequestNumber AS ExpenseClaimNumber, ex.EmployeeNumber AS ExpenseEmployeeNumber,
       CONCAT_WS(' ', ee.first_name, NULLIF(ee.middle_name,''), ee.surname) AS ExpenseEmployeeName,
       ex.ClaimCategory AS ExpenseCategory, ex.ExpenseDate AS ExpenseDate,
       ex.Amount AS ExpenseAmount, ex.Merchant AS ExpenseMerchant,
       ex.PaymentMethod AS ExpensePaymentMethod, ex.CostCentre AS ExpenseCostCentre,
       ex.Description AS ExpenseDescription, ex.Status AS ExpenseStatus,
       ex.FinanceComment AS ExpenseFinanceComment,
       tr.RequestNumber AS TravelRequestNumber, tr.EmployeeNumber AS TravelEmployeeNumber,
       CONCAT_WS(' ', te.first_name, NULLIF(te.middle_name,''), te.surname) AS TravelEmployeeName,
       tr.Purpose AS TravelPurpose, tr.Destination AS TravelDestination,
       tr.DepartureDate AS TravelDepartureDate, tr.ReturnDate AS TravelReturnDate,
       tr.Transport AS TravelTransport, tr.AccommodationRequired AS TravelAccommodationRequired,
       tr.EstimatedCost AS TravelEstimatedCost, tr.CostCentre AS TravelCostCentre,
       tr.Details AS TravelDetails, tr.Status AS TravelStatus,
       jc.JobCardNumber AS JobCardNumber, jc.JobDate AS JobCardDate, jc.JobStatus AS JobCardStatus,
       jc.Priority AS JobCardPriority, jc.CustomerCode AS JobCardCustomerCode,
       jc.CustomerName AS JobCardCustomerName, jc.ContactPerson AS JobCardContactPerson,
       jc.ContactNumber AS JobCardContactNumber, jc.ItemCategory AS JobCardItemCategory,
       jc.ItemDescription AS JobCardItemDescription, jc.ItemBrand AS JobCardItemBrand,
       jc.ItemModel AS JobCardItemModel, jc.SerialNumber AS JobCardSerialNumber,
       jc.AccessoriesReceived AS JobCardAccessories, jc.ItemCondition AS JobCardItemCondition,
       jc.ExpectedCompletionDate AS JobCardExpectedDate, jc.Complaint AS JobCardComplaint,
       jc.WorkInstructions AS JobCardInstructions, jc.ServiceType AS JobCardServiceType,
       jc.QuoteAmount AS JobCardQuoteAmount, jc.AssignedTechnicianName AS JobCardTechnician
FROM tblapprovalrequest r
LEFT JOIN tblapprovalstep s ON s.ApprovalRequestId=r.ID AND s.StepNo=r.CurrentStepNo
LEFT JOIN tblaccounttspayable ap ON r.RequestType='SUPPLIER_PAYMENT' AND ap.ID=r.SourceRecordId AND ap.Store=r.Store
LEFT JOIN tbljournals j ON r.RequestType='SUPPLIER_PAYMENT' AND j.DocNumber=r.SourceDocumentNumber AND j.Store=r.Store
LEFT JOIN tblbo_hr_employeechanges ec ON r.RequestType='HR_EMPLOYEE_DETAILS_UPDATE' AND ec.ID=r.SourceRecordId
LEFT JOIN tblbo_hr_leaverequests lr ON r.RequestType='LEAVE_REQUEST' AND lr.ID=r.SourceRecordId
LEFT JOIN tblbo_hr_leavetypes lt ON lt.ID=lr.LeaveTypeId
LEFT JOIN tblbo_hr_expenseclaims ex ON r.RequestType='EXPENSE_CLAIM' AND ex.ID=r.SourceRecordId
LEFT JOIN tblbo_hr_employees ee ON ee.ID=ex.EmployeeId
LEFT JOIN tblbo_hr_travelrequests tr ON r.RequestType='TRAVEL_REQUEST' AND tr.ID=r.SourceRecordId
LEFT JOIN tblbo_hr_employees te ON te.ID=tr.EmployeeId
LEFT JOIN tblbo_jobcards jc ON r.RequestType='JOB_CARD' AND jc.ID=r.SourceRecordId
WHERE r.ID=@id
LIMIT 1;";
            object? request;
            await using (var cmd = new MySqlCommand(requestSql, con))
            {
                cmd.Parameters.AddWithValue("@id", id);
                await using var rd = await cmd.ExecuteReaderAsync(ct);
                if (!await rd.ReadAsync(ct)) return NotFound(new { success = false, message = "Approval request not found." });
                string requestedBy = Convert.ToString(rd["RequestedBy"]) ?? "";
                string assignedTo = Convert.ToString(rd["ApproverUserId"]) ?? "";
                if (!HasStore(Convert.ToString(rd["Store"]) ?? "")) return Forbid();
                if (!IsAdmin && requestedBy != Username && assignedTo != userCode)
                    return Forbid();
                request = new
                {
                    id = Convert.ToInt64(rd["ID"]),
                    refNo = Convert.ToString(rd["RequestNumber"]),
                    requestType = Convert.ToString(rd["RequestType"]),
                    sourceDocumentNumber = Convert.ToString(rd["SourceDocumentNumber"]),
                    store = Convert.ToString(rd["Store"]),
                    requester = requestedBy,
                    requestedDate = Convert.ToDateTime(rd["RequestedDate"]).ToString("yyyy-MM-dd HH:mm"),
                    title = Convert.ToString(rd["RequestTitle"]),
                    description = Convert.ToString(rd["RequestDescription"]),
                    reason = Convert.ToString(rd["BusinessReason"]),
                    amount = rd["Amount"] == DBNull.Value ? (decimal?)null : Convert.ToDecimal(rd["Amount"]),
                    currencyCode = Convert.ToString(rd["CurrencyCode"]),
                    priority = Convert.ToString(rd["Priority"]),
                    status = Convert.ToString(rd["Status"]),
                    currentStep = Convert.ToString(rd["StepName"]),
                    supplierCode = Convert.ToString(rd["supplier_code"]),
                    invoiceNumber = Convert.ToString(rd["invoice_number"]),
                    supplierReference = Convert.ToString(rd["supplierReference"]),
                    paymentDate = rd["paymentDate"] == DBNull.Value ? null : Convert.ToDateTime(rd["paymentDate"]).ToString("yyyy-MM-dd"),
                    paymentAmount = rd["paymentAmount"] == DBNull.Value ? (decimal?)null : Convert.ToDecimal(rd["paymentAmount"]),
                    cashbookAccount = Convert.ToString(rd["CashbookAccount"]),
                    cashbookStatus = rd["CashbookStatus"] == DBNull.Value ? (int?)null : Convert.ToInt32(rd["CashbookStatus"]),
                    employeeChangeNumber = rd["EmployeeChangeNumber"] == DBNull.Value ? null : Convert.ToString(rd["EmployeeChangeNumber"]),
                    employeeSubmissionData = rd["EmployeeSubmissionData"] == DBNull.Value ? null : Convert.ToString(rd["EmployeeSubmissionData"]),
                    employeeChangeStatus = rd["EmployeeChangeStatus"] == DBNull.Value ? null : Convert.ToString(rd["EmployeeChangeStatus"]),
                    employeeHrComment = rd["EmployeeHrComment"] == DBNull.Value ? null : Convert.ToString(rd["EmployeeHrComment"]),
                    leaveRequestNumber = rd["LeaveRequestNumber"] == DBNull.Value ? null : Convert.ToString(rd["LeaveRequestNumber"]),
                    leaveEmployeeNumber = rd["LeaveEmployeeNumber"] == DBNull.Value ? null : Convert.ToString(rd["LeaveEmployeeNumber"]),
                    leaveTypeName = rd["LeaveTypeName"] == DBNull.Value ? null : Convert.ToString(rd["LeaveTypeName"]),
                    leaveStartDate = rd["LeaveStartDate"] == DBNull.Value ? null : Convert.ToDateTime(rd["LeaveStartDate"]).ToString("yyyy-MM-dd"),
                    leaveEndDate = rd["LeaveEndDate"] == DBNull.Value ? null : Convert.ToDateTime(rd["LeaveEndDate"]).ToString("yyyy-MM-dd"),
                    leaveReturnDate = rd["LeaveReturnDate"] == DBNull.Value ? null : Convert.ToDateTime(rd["LeaveReturnDate"]).ToString("yyyy-MM-dd"),
                    leaveRequestedDays = rd["LeaveRequestedDays"] == DBNull.Value ? (decimal?)null : Convert.ToDecimal(rd["LeaveRequestedDays"]),
                    leaveContactNumber = rd["LeaveContactNumber"] == DBNull.Value ? null : Convert.ToString(rd["LeaveContactNumber"]),
                    leaveHandoverTo = rd["LeaveHandoverTo"] == DBNull.Value ? null : Convert.ToString(rd["LeaveHandoverTo"]),
                    leaveReason = rd["LeaveReason"] == DBNull.Value ? null : Convert.ToString(rd["LeaveReason"]),
                    leaveStatus = rd["LeaveStatus"] == DBNull.Value ? null : Convert.ToString(rd["LeaveStatus"]),
                    leaveHrComment = rd["LeaveHrComment"] == DBNull.Value ? null : Convert.ToString(rd["LeaveHrComment"]),
                    expenseClaimNumber = rd["ExpenseClaimNumber"] == DBNull.Value ? null : Convert.ToString(rd["ExpenseClaimNumber"]),
                    expenseEmployeeNumber = rd["ExpenseEmployeeNumber"] == DBNull.Value ? null : Convert.ToString(rd["ExpenseEmployeeNumber"]),
                    expenseEmployeeName = rd["ExpenseEmployeeName"] == DBNull.Value ? null : Convert.ToString(rd["ExpenseEmployeeName"]),
                    expenseCategory = rd["ExpenseCategory"] == DBNull.Value ? null : Convert.ToString(rd["ExpenseCategory"]),
                    expenseDate = rd["ExpenseDate"] == DBNull.Value ? null : Convert.ToDateTime(rd["ExpenseDate"]).ToString("yyyy-MM-dd"),
                    expenseAmount = rd["ExpenseAmount"] == DBNull.Value ? (decimal?)null : Convert.ToDecimal(rd["ExpenseAmount"]),
                    expenseMerchant = rd["ExpenseMerchant"] == DBNull.Value ? null : Convert.ToString(rd["ExpenseMerchant"]),
                    expensePaymentMethod = rd["ExpensePaymentMethod"] == DBNull.Value ? null : Convert.ToString(rd["ExpensePaymentMethod"]),
                    expenseCostCentre = rd["ExpenseCostCentre"] == DBNull.Value ? null : Convert.ToString(rd["ExpenseCostCentre"]),
                    expenseDescription = rd["ExpenseDescription"] == DBNull.Value ? null : Convert.ToString(rd["ExpenseDescription"]),
                    expenseStatus = rd["ExpenseStatus"] == DBNull.Value ? null : Convert.ToString(rd["ExpenseStatus"]),
                    expenseFinanceComment = rd["ExpenseFinanceComment"] == DBNull.Value ? null : Convert.ToString(rd["ExpenseFinanceComment"]),
                    travelRequestNumber = rd["TravelRequestNumber"] == DBNull.Value ? null : Convert.ToString(rd["TravelRequestNumber"]),
                    travelEmployeeNumber = rd["TravelEmployeeNumber"] == DBNull.Value ? null : Convert.ToString(rd["TravelEmployeeNumber"]),
                    travelEmployeeName = rd["TravelEmployeeName"] == DBNull.Value ? null : Convert.ToString(rd["TravelEmployeeName"]),
                    travelPurpose = rd["TravelPurpose"] == DBNull.Value ? null : Convert.ToString(rd["TravelPurpose"]),
                    travelDestination = rd["TravelDestination"] == DBNull.Value ? null : Convert.ToString(rd["TravelDestination"]),
                    travelDepartureDate = rd["TravelDepartureDate"] == DBNull.Value ? null : Convert.ToDateTime(rd["TravelDepartureDate"]).ToString("yyyy-MM-dd"),
                    travelReturnDate = rd["TravelReturnDate"] == DBNull.Value ? null : Convert.ToDateTime(rd["TravelReturnDate"]).ToString("yyyy-MM-dd"),
                    travelTransport = rd["TravelTransport"] == DBNull.Value ? null : Convert.ToString(rd["TravelTransport"]),
                    travelAccommodationRequired = rd["TravelAccommodationRequired"] == DBNull.Value ? (bool?)null : Convert.ToBoolean(rd["TravelAccommodationRequired"]),
                    travelEstimatedCost = rd["TravelEstimatedCost"] == DBNull.Value ? (decimal?)null : Convert.ToDecimal(rd["TravelEstimatedCost"]),
                    travelCostCentre = rd["TravelCostCentre"] == DBNull.Value ? null : Convert.ToString(rd["TravelCostCentre"]),
                    travelDetails = rd["TravelDetails"] == DBNull.Value ? null : Convert.ToString(rd["TravelDetails"]),
                    travelStatus = rd["TravelStatus"] == DBNull.Value ? null : Convert.ToString(rd["TravelStatus"]),
                    jobCardNumber = rd["JobCardNumber"] == DBNull.Value ? null : Convert.ToString(rd["JobCardNumber"]),
                    jobCardDate = rd["JobCardDate"] == DBNull.Value ? null : Convert.ToDateTime(rd["JobCardDate"]).ToString("yyyy-MM-dd"),
                    jobCardStatus = rd["JobCardStatus"] == DBNull.Value ? null : Convert.ToString(rd["JobCardStatus"]),
                    jobCardPriority = rd["JobCardPriority"] == DBNull.Value ? null : Convert.ToString(rd["JobCardPriority"]),
                    jobCardCustomerCode = rd["JobCardCustomerCode"] == DBNull.Value ? null : Convert.ToString(rd["JobCardCustomerCode"]),
                    jobCardCustomerName = rd["JobCardCustomerName"] == DBNull.Value ? null : Convert.ToString(rd["JobCardCustomerName"]),
                    jobCardContactPerson = rd["JobCardContactPerson"] == DBNull.Value ? null : Convert.ToString(rd["JobCardContactPerson"]),
                    jobCardContactNumber = rd["JobCardContactNumber"] == DBNull.Value ? null : Convert.ToString(rd["JobCardContactNumber"]),
                    jobCardItemCategory = rd["JobCardItemCategory"] == DBNull.Value ? null : Convert.ToString(rd["JobCardItemCategory"]),
                    jobCardItemDescription = rd["JobCardItemDescription"] == DBNull.Value ? null : Convert.ToString(rd["JobCardItemDescription"]),
                    jobCardItemBrand = rd["JobCardItemBrand"] == DBNull.Value ? null : Convert.ToString(rd["JobCardItemBrand"]),
                    jobCardItemModel = rd["JobCardItemModel"] == DBNull.Value ? null : Convert.ToString(rd["JobCardItemModel"]),
                    jobCardSerialNumber = rd["JobCardSerialNumber"] == DBNull.Value ? null : Convert.ToString(rd["JobCardSerialNumber"]),
                    jobCardAccessories = rd["JobCardAccessories"] == DBNull.Value ? null : Convert.ToString(rd["JobCardAccessories"]),
                    jobCardItemCondition = rd["JobCardItemCondition"] == DBNull.Value ? null : Convert.ToString(rd["JobCardItemCondition"]),
                    jobCardExpectedDate = rd["JobCardExpectedDate"] == DBNull.Value ? null : Convert.ToDateTime(rd["JobCardExpectedDate"]).ToString("yyyy-MM-dd"),
                    jobCardComplaint = rd["JobCardComplaint"] == DBNull.Value ? null : Convert.ToString(rd["JobCardComplaint"]),
                    jobCardInstructions = rd["JobCardInstructions"] == DBNull.Value ? null : Convert.ToString(rd["JobCardInstructions"]),
                    jobCardServiceType = rd["JobCardServiceType"] == DBNull.Value ? null : Convert.ToString(rd["JobCardServiceType"]),
                    jobCardQuoteAmount = rd["JobCardQuoteAmount"] == DBNull.Value ? (decimal?)null : Convert.ToDecimal(rd["JobCardQuoteAmount"]),
                    jobCardTechnician = rd["JobCardTechnician"] == DBNull.Value ? null : Convert.ToString(rd["JobCardTechnician"])
                };
            }

            var history = new List<object>();
            const string historySql = @"SELECT ActionType, ActionBy, ActionDate, Comment FROM tblapprovalhistory WHERE ApprovalRequestId=@id ORDER BY ActionDate, ID";
            await using (var cmd = new MySqlCommand(historySql, con))
            {
                cmd.Parameters.AddWithValue("@id", id);
                await using var rd = await cmd.ExecuteReaderAsync(ct);
                while (await rd.ReadAsync(ct))
                    history.Add(new
                    {
                        action = Convert.ToString(rd["ActionType"]),
                        by = Convert.ToString(rd["ActionBy"]),
                        date = Convert.ToDateTime(rd["ActionDate"]).ToString("yyyy-MM-dd HH:mm"),
                        comment = Convert.ToString(rd["Comment"])
                    });
            }
            var attachments = new List<object>();
            const string attachmentSql = @"SELECT ID, FileName, ContentType, FileSize, UploadedBy, UploadedAt
FROM tblapprovalattachment
WHERE ApprovalRequestId=@id AND IFNULL(IsDeleted,0)=0
ORDER BY UploadedAt, ID;";
            await using (var cmd = new MySqlCommand(attachmentSql, con))
            {
                cmd.Parameters.AddWithValue("@id", id);
                await using var rd = await cmd.ExecuteReaderAsync(ct);
                while (await rd.ReadAsync(ct))
                    attachments.Add(new
                    {
                        id = Convert.ToInt64(rd["ID"]),
                        fileName = Convert.ToString(rd["FileName"]),
                        contentType = rd["ContentType"] == DBNull.Value ? null : Convert.ToString(rd["ContentType"]),
                        fileSize = rd["FileSize"] == DBNull.Value ? 0L : Convert.ToInt64(rd["FileSize"]),
                        uploadedBy = Convert.ToString(rd["UploadedBy"]),
                        uploadedAt = rd["UploadedAt"] == DBNull.Value ? null : Convert.ToDateTime(rd["UploadedAt"]).ToString("yyyy-MM-dd HH:mm")
                    });
            }
            return Ok(new { success = true, data = request, history, attachments });
        }

        private static async Task<long> GetSourceRecordIdAsync(MySqlConnection con, MySqlTransaction tx, long approvalId, CancellationToken ct)
        {
            await using var cmd = new MySqlCommand("SELECT SourceRecordId FROM tblapprovalrequest WHERE ID=@id", con, tx);
            cmd.Parameters.AddWithValue("@id", approvalId);
            var value = await cmd.ExecuteScalarAsync(ct);
            return value == null || value == DBNull.Value ? 0 : Convert.ToInt64(value);
        }

        public sealed class DecisionDto { public string Action { get; set; } = ""; public string Comment { get; set; } = ""; }

        [HttpPost("requests/{id:long}/decision")]
        [CompanyOperation("POST", "ERPApproveGL")]
        public async Task<IActionResult> Decide(long id, [FromBody] DecisionDto dto, CancellationToken ct)
        {
            string action = (dto?.Action ?? "").Trim().ToLowerInvariant();
            string comment = (dto?.Comment ?? "").Trim();
            if (action is not ("approve" or "reject" or "return"))
                return BadRequest(new { success = false, message = "Action must be approve, reject or return." });
            if (action != "approve" && string.IsNullOrWhiteSpace(comment))
                return BadRequest(new { success = false, message = "A reason is required for rejection or return." });

            await using var con = await OpenCompanyAsync(ct);
            string userCode = await GetUserCodeAsync(con, ct);
            if (string.IsNullOrWhiteSpace(userCode)) return Unauthorized(new { success = false, message = "Could not resolve the logged-in user." });
            await using var tx = await con.BeginTransactionAsync(ct);
            try
            {
                const string lockSql = @"SELECT ID, RequestType, SourceDocumentNumber, Store, RequestedBy, Status, CurrentStepNo
FROM tblapprovalrequest WHERE ID=@id FOR UPDATE";
                string reqType, docNo, store, requester, status;
                int stepNo;
                await using (var cmd = new MySqlCommand(lockSql, con, tx))
                {
                    cmd.Parameters.AddWithValue("@id", id);
                    await using var rd = await cmd.ExecuteReaderAsync(ct);
                    if (!await rd.ReadAsync(ct)) return NotFound(new { success = false, message = "Approval request not found." });
                    reqType = Convert.ToString(rd["RequestType"]) ?? "";
                    docNo = Convert.ToString(rd["SourceDocumentNumber"]) ?? "";
                    store = Convert.ToString(rd["Store"]) ?? "";
                    requester = Convert.ToString(rd["RequestedBy"]) ?? "";
                    status = Convert.ToString(rd["Status"]) ?? "";
                    stepNo = Convert.ToInt32(rd["CurrentStepNo"]);
                }

                if (!HasStore(store)) return Forbid();
                if (status is not ("Pending" or "In Review"))
                    return Conflict(new { success = false, message = $"This request is {status} and cannot be actioned." });

                const string stepLockSql = @"SELECT ID, ApproverUserId, Decision FROM tblapprovalstep
WHERE ApprovalRequestId=@id AND StepNo=@stepNo FOR UPDATE";
                long stepId;
                string stepUser, stepDecision;
                await using (var cmd = new MySqlCommand(stepLockSql, con, tx))
                {
                    cmd.Parameters.AddWithValue("@id", id);
                    cmd.Parameters.AddWithValue("@stepNo", stepNo);
                    await using var rd = await cmd.ExecuteReaderAsync(ct);
                    if (!await rd.ReadAsync(ct)) return Conflict(new { success = false, message = "Current approval step was not found." });
                    stepId = Convert.ToInt64(rd["ID"]);
                    stepUser = Convert.ToString(rd["ApproverUserId"]) ?? "";
                    stepDecision = Convert.ToString(rd["Decision"]) ?? "";
                }
                if (stepUser != userCode)
                    return Forbid();
                if (stepDecision != "Pending")
                    return Conflict(new { success = false, message = "This approval step has already been actioned." });

                string decision = action switch { "approve" => "Approved", "reject" => "Rejected", _ => "Returned" };
                const string stepUpdate = @"UPDATE tblapprovalstep SET Decision=@decision, ActionedAt=NOW(), DecisionComment=@comment WHERE ID=@stepId AND Decision='Pending'";
                await using (var cmd = new MySqlCommand(stepUpdate, con, tx))
                {
                    cmd.Parameters.AddWithValue("@decision", decision);
                    cmd.Parameters.AddWithValue("@comment", string.IsNullOrEmpty(comment) ? DBNull.Value : comment);
                    cmd.Parameters.AddWithValue("@stepId", stepId);
                    if (await cmd.ExecuteNonQueryAsync(ct) != 1) return Conflict(new { success = false, message = "Approval step has already been actioned." });
                }

                string newStatus = decision;
                int nextStepNo = 0;
                string nextUser = "";
                string nextRole = "";
                if (action == "approve")
                {
                    const string nextSql = @"SELECT StepNo, ApproverUserId, ApproverRole
FROM tblapprovalstep
WHERE ApprovalRequestId=@id AND Decision='Waiting'
ORDER BY StepNo
LIMIT 1";

                    // Dispose the reader before issuing the UPDATE below.
                    // MySqlConnector does not allow another command on this
                    // connection while a data reader is still open.
                    await using (var cmd = new MySqlCommand(nextSql, con, tx))
                    {
                        cmd.Parameters.AddWithValue("@id", id);

                        await using (var rd = await cmd.ExecuteReaderAsync(ct))
                        {
                            if (await rd.ReadAsync(ct))
                            {
                                nextStepNo = Convert.ToInt32(rd["StepNo"]);
                                nextUser = Convert.ToString(rd["ApproverUserId"]) ?? "";
                                nextRole = Convert.ToString(rd["ApproverRole"]) ?? "";
                            }
                        }
                    }
                    if (nextStepNo > 0)
                    {
                        await using var activate = new MySqlCommand(@"UPDATE tblapprovalstep SET Decision='Pending', AssignedAt=NOW() WHERE ApprovalRequestId=@id AND StepNo=@stepNo AND Decision='Waiting'", con, tx);
                        activate.Parameters.AddWithValue("@id", id); activate.Parameters.AddWithValue("@stepNo", nextStepNo);
                        await activate.ExecuteNonQueryAsync(ct);
                        newStatus = "Pending";
                    }
                    else
                    {
                        newStatus = "Approved";
                        if (reqType == "SUPPLIER_PAYMENT")
                        {
                            await using var journal = new MySqlCommand(@"UPDATE tbljournals SET Status=0 WHERE DocNumber=@docNo AND Store=@store AND Status=50", con, tx);
                            journal.Parameters.AddWithValue("@docNo", docNo); journal.Parameters.AddWithValue("@store", store);
                            if (await journal.ExecuteNonQueryAsync(ct) != 1)
                                throw new InvalidOperationException("The linked Cashbook journal was not found at status 50. The approval was not completed.");

                            // The journal is now released to the existing Cashbook
                            // pending-processing workflow (Status = 0). Record that
                            // this approval has released the linked source transaction.
                            await using var markReleased = new MySqlCommand(@"
UPDATE tblapprovalrequest
SET IsPosted = 1,
    PostedAt = NOW(),
    PostedBy = @user
WHERE ID = @id;", con, tx);

                            markReleased.Parameters.AddWithValue("@user", Username);
                            markReleased.Parameters.AddWithValue("@id", id);
                            await markReleased.ExecuteNonQueryAsync(ct);
                        }
                    }
                }

                // Keep the HR employee-change request aligned with the generic approval workflow.
                // Only the final approval updates official personal employee fields.
                if (reqType == "HR_EMPLOYEE_DETAILS_UPDATE" && (newStatus is "Approved" or "Rejected" or "Returned"))
                {
                    if (newStatus == "Approved")
                    {
                        const string applyEmployeeSql = @"
UPDATE tblbo_hr_employees e
INNER JOIN tblbo_hr_employeechanges c ON c.EmployeeId=e.ID
SET e.first_name = COALESCE(NULLIF(JSON_UNQUOTE(JSON_EXTRACT(c.SubmissionData,'$.firstName')), ''), e.first_name),
    e.middle_name = NULLIF(JSON_UNQUOTE(JSON_EXTRACT(c.SubmissionData,'$.middleName')), ''),
    e.surname = COALESCE(NULLIF(JSON_UNQUOTE(JSON_EXTRACT(c.SubmissionData,'$.surname')), ''), e.surname),
    e.preferred_name = NULLIF(JSON_UNQUOTE(JSON_EXTRACT(c.SubmissionData,'$.preferredName')), ''),
    e.date_of_birth = CASE WHEN NULLIF(JSON_UNQUOTE(JSON_EXTRACT(c.SubmissionData,'$.dob')), '') IS NULL THEN e.date_of_birth ELSE STR_TO_DATE(JSON_UNQUOTE(JSON_EXTRACT(c.SubmissionData,'$.dob')), '%Y-%m-%d') END,
    e.gender = NULLIF(JSON_UNQUOTE(JSON_EXTRACT(c.SubmissionData,'$.gender')), ''),
    e.identity_number = NULLIF(JSON_UNQUOTE(JSON_EXTRACT(c.SubmissionData,'$.idNumber')), ''),
    e.nationality = NULLIF(JSON_UNQUOTE(JSON_EXTRACT(c.SubmissionData,'$.nationality')), ''),
    e.marital_status = NULLIF(JSON_UNQUOTE(JSON_EXTRACT(c.SubmissionData,'$.marital')), ''),
    e.mobile_number = NULLIF(JSON_UNQUOTE(JSON_EXTRACT(c.SubmissionData,'$.mobile')), ''),
    e.alternative_number = NULLIF(JSON_UNQUOTE(JSON_EXTRACT(c.SubmissionData,'$.altMobile')), ''),
    e.personal_email = NULLIF(JSON_UNQUOTE(JSON_EXTRACT(c.SubmissionData,'$.email')), ''),
    e.residential_address = NULLIF(JSON_UNQUOTE(JSON_EXTRACT(c.SubmissionData,'$.address')), ''),
    e.emergency_contact_name = NULLIF(JSON_UNQUOTE(JSON_EXTRACT(c.SubmissionData,'$.emergencyName')), ''),
    e.emergency_contact_number = NULLIF(JSON_UNQUOTE(JSON_EXTRACT(c.SubmissionData,'$.emergencyPhone')), ''),
    e.emergency_contact_relationship = NULLIF(JSON_UNQUOTE(JSON_EXTRACT(c.SubmissionData,'$.emergencyRelationship')), '')
WHERE c.ID=@sourceRecordId AND c.EmployeeNumber=e.employee_number;";
                        await using (var apply = new MySqlCommand(applyEmployeeSql, con, tx))
                        {
                            apply.Parameters.AddWithValue("@sourceRecordId", await GetSourceRecordIdAsync(con, tx, id, ct));
                            await apply.ExecuteNonQueryAsync(ct);
                        }
                    }

                    string employeeStatus = newStatus switch
                    {
                        "Approved" => "Approved",
                        "Rejected" => "Rejected",
                        _ => "More information"
                    };
                    const string updateEmployeeChange = @"
UPDATE tblbo_hr_employeechanges
SET Status=@status, HrComment=@comment, ReviewedBy=@reviewedBy, ReviewedAt=NOW()
WHERE ID=(SELECT SourceRecordId FROM tblapprovalrequest WHERE ID=@approvalId);";
                    await using (var employeeChangeCmd = new MySqlCommand(updateEmployeeChange, con, tx))
                    {
                        employeeChangeCmd.Parameters.AddWithValue("@status", employeeStatus);
                        employeeChangeCmd.Parameters.AddWithValue("@comment", string.IsNullOrWhiteSpace(comment) ? DBNull.Value : comment);
                        employeeChangeCmd.Parameters.AddWithValue("@reviewedBy", Username);
                        employeeChangeCmd.Parameters.AddWithValue("@approvalId", id);
                        await employeeChangeCmd.ExecuteNonQueryAsync(ct);
                    }
                }

                // Keep the employee expense claim aligned with the Approval Centre workflow.
                // Approval releases the claim for Finance processing; it does not mark it Paid.
                if (reqType == "EXPENSE_CLAIM" && (newStatus is "Approved" or "Rejected" or "Returned"))
                {
                    long claimId = await GetSourceRecordIdAsync(con, tx, id, ct);
                    string claimStatus = newStatus switch
                    {
                        "Approved" => "Approved",
                        "Rejected" => "Rejected",
                        _ => "More information"
                    };
                    const string updateClaimSql = @"UPDATE tblbo_hr_expenseclaims
SET Status=@status, FinanceComment=@comment, ReviewedBy=@reviewedBy, ReviewedAt=NOW()
WHERE ID=@claimId;";
                    await using (var updateClaim = new MySqlCommand(updateClaimSql, con, tx))
                    {
                        updateClaim.Parameters.AddWithValue("@status", claimStatus);
                        updateClaim.Parameters.AddWithValue("@comment", string.IsNullOrWhiteSpace(comment) ? DBNull.Value : comment);
                        updateClaim.Parameters.AddWithValue("@reviewedBy", Username);
                        updateClaim.Parameters.AddWithValue("@claimId", claimId);
                        if (await updateClaim.ExecuteNonQueryAsync(ct) != 1)
                            throw new InvalidOperationException("The linked employee expense claim could not be updated. Approval was not completed.");
                    }
                }

                // Keep the employee business travel request aligned with the generic approval workflow.
                // Only a final decision changes the source request status; intermediate approvals stay Pending.
                if (reqType == "TRAVEL_REQUEST" && (newStatus is "Approved" or "Rejected" or "Returned"))
                {
                    long travelId = await GetSourceRecordIdAsync(con, tx, id, ct);
                    string travelStatus = newStatus switch
                    {
                        "Approved" => "Approved",
                        "Rejected" => "Rejected",
                        _ => "More information"
                    };
                    const string updateTravelSql = @"UPDATE tblbo_hr_travelrequests
SET Status=@status, HrComment=@comment, ReviewedBy=@reviewedBy, ReviewedAt=NOW()
WHERE ID=@travelId;";
                    await using (var updateTravel = new MySqlCommand(updateTravelSql, con, tx))
                    {
                        updateTravel.Parameters.AddWithValue("@status", travelStatus);
                        updateTravel.Parameters.AddWithValue("@comment", string.IsNullOrWhiteSpace(comment) ? DBNull.Value : comment);
                        updateTravel.Parameters.AddWithValue("@reviewedBy", Username);
                        updateTravel.Parameters.AddWithValue("@travelId", travelId);
                        if (await updateTravel.ExecuteNonQueryAsync(ct) != 1)
                            throw new InvalidOperationException("The linked business travel request could not be updated. Approval was not completed.");
                    }
                }

                // A job card remains blocked until every configured approval step is completed.
                // Final approval releases it to Approved; Start Job is a separate action in JobCardsController.
                if (reqType == "JOB_CARD" && (newStatus is "Approved" or "Rejected" or "Returned"))
                {
                    long jobCardId = await GetSourceRecordIdAsync(con, tx, id, ct);
                    string jobStatus = newStatus switch
                    {
                        "Approved" => "Approved",
                        "Rejected" => "Rejected",
                        _ => "More information"
                    };
                    await using var jobCmd = new MySqlCommand(@"UPDATE tblbo_jobcards
SET JobStatus=@status, ApprovedAt=CASE WHEN @status='Approved' THEN NOW() ELSE ApprovedAt END, UpdatedBy=@by
WHERE ID=@jobId AND JobStatus='Pending Approval';", con, tx);
                    jobCmd.Parameters.AddWithValue("@status", jobStatus);
                    jobCmd.Parameters.AddWithValue("@by", Username);
                    jobCmd.Parameters.AddWithValue("@jobId", jobCardId);
                    if (await jobCmd.ExecuteNonQueryAsync(ct) != 1)
                        throw new InvalidOperationException("The linked job card is no longer awaiting approval. The approval decision was not completed.");
                    await using var jobHistory = new MySqlCommand(@"INSERT INTO tblbo_jobcardhistory
(JobCardId,ActivityType,Description,ChangedBy)
VALUES(@jobId,'ApprovalDecision',@description,@by);", con, tx);
                    jobHistory.Parameters.AddWithValue("@jobId", jobCardId);
                    jobHistory.Parameters.AddWithValue("@description", "Approval Centre final decision: " + jobStatus + (string.IsNullOrWhiteSpace(comment) ? "" : ". " + comment));
                    jobHistory.Parameters.AddWithValue("@by", Username);
                    await jobHistory.ExecuteNonQueryAsync(ct);
                }

                // Synchronise the HR leave request with the generic Approval Centre workflow.
                // Leave is deducted only after the final approval step, never on submission or intermediate approval.
                if (reqType == "LEAVE_REQUEST" && (newStatus is "Approved" or "Rejected" or "Returned"))
                {
                    long leaveId = await GetSourceRecordIdAsync(con, tx, id, ct);
                    long employeeId, leaveTypeId;
                    string leaveCode;
                    DateTime leaveStart, leaveEnd;
                    decimal requestedDays;
                    const string leaveLockSql = @"SELECT r.EmployeeId,r.LeaveTypeId,t.LeaveCode,r.StartDate,r.EndDate,r.RequestedDays
FROM tblbo_hr_leaverequests r INNER JOIN tblbo_hr_leavetypes t ON t.ID=r.LeaveTypeId
WHERE r.ID=@id FOR UPDATE";
                    await using (var leaveCmd = new MySqlCommand(leaveLockSql, con, tx))
                    {
                        leaveCmd.Parameters.AddWithValue("@id", leaveId);
                        await using var leaveReader = await leaveCmd.ExecuteReaderAsync(ct);
                        if (!await leaveReader.ReadAsync(ct)) throw new InvalidOperationException("The linked leave request could not be found.");
                        employeeId = Convert.ToInt64(leaveReader["EmployeeId"]);
                        leaveTypeId = Convert.ToInt64(leaveReader["LeaveTypeId"]);
                        leaveCode = Convert.ToString(leaveReader["LeaveCode"]) ?? "";
                        leaveStart = Convert.ToDateTime(leaveReader["StartDate"]);
                        leaveEnd = Convert.ToDateTime(leaveReader["EndDate"]);
                        requestedDays = Convert.ToDecimal(leaveReader["RequestedDays"]);
                    }

                    string leaveStatus = newStatus switch { "Approved" => "Approved", "Rejected" => "Rejected", _ => "More information" };
                    await using (var updateLeave = new MySqlCommand(@"UPDATE tblbo_hr_leaverequests SET Status=@status,HrComment=@comment,ReviewedBy=@reviewedBy,ReviewedAt=NOW() WHERE ID=@id", con, tx))
                    {
                        updateLeave.Parameters.AddWithValue("@status", leaveStatus);
                        updateLeave.Parameters.AddWithValue("@comment", string.IsNullOrWhiteSpace(comment) ? DBNull.Value : comment);
                        updateLeave.Parameters.AddWithValue("@reviewedBy", Username);
                        updateLeave.Parameters.AddWithValue("@id", leaveId);
                        await updateLeave.ExecuteNonQueryAsync(ct);
                    }

                    if (newStatus == "Approved" && !string.Equals(leaveCode, "ANNUAL", StringComparison.OrdinalIgnoreCase))
                    {
                        // Other leave types retain the existing calendar-year balance structure,
                        // but deductions now count only the employee's scheduled working days.
                        var employeeSchedule = await EmployeeLeaveAccrualService.GetWorkingDaysAsync(con, tx, employeeId, ct);
                        for (var year = leaveStart.Year; year <= leaveEnd.Year; year++)
                        {
                            var from = year == leaveStart.Year ? leaveStart.Date : new DateTime(year, 1, 1);
                            var to = year == leaveEnd.Year ? leaveEnd.Date : new DateTime(year, 12, 31);
                            var daysInYear = EmployeeLeaveAccrualService.CountWorkingDays(from, to, employeeSchedule);
                            if (daysInYear <= 0) continue;
                            await using var addBalance = new MySqlCommand(@"INSERT INTO tblbo_hr_leavebalances
(EmployeeId,LeaveTypeId,LeaveYear,EntitledDays,CarriedForwardDays,AdjustmentDays,UsedDays)
VALUES (@employee,@type,@year,0,0,0,@days)
ON DUPLICATE KEY UPDATE UsedDays=UsedDays+VALUES(UsedDays)", con, tx);
                            addBalance.Parameters.AddWithValue("@employee", employeeId);
                            addBalance.Parameters.AddWithValue("@type", leaveTypeId);
                            addBalance.Parameters.AddWithValue("@year", year);
                            addBalance.Parameters.AddWithValue("@days", daysInYear);
                            await addBalance.ExecuteNonQueryAsync(ct);
                        }
                    }
                    // Annual leave is not incremented in tblbo_hr_leavebalances.
                    // Its balance is calculated from the monthly accrual ledger minus approved
                    // leave requests, so the approval itself is the single source of truth.
                }

                string updateRequest = @"UPDATE tblapprovalrequest
SET Status=@status, CurrentStepNo=@stepNo,
    CurrentApproverUserId=@nextUser, CurrentApproverRole=@nextRole,
    CompletedAt=CASE WHEN @status IN ('Approved','Rejected') THEN NOW() ELSE NULL END,
    UpdatedBy=@username
WHERE ID=@id";
                await using (var cmd = new MySqlCommand(updateRequest, con, tx))
                {
                    cmd.Parameters.AddWithValue("@status", newStatus);
                    cmd.Parameters.AddWithValue("@stepNo", nextStepNo > 0 ? nextStepNo : stepNo);
                    cmd.Parameters.AddWithValue("@nextUser", string.IsNullOrWhiteSpace(nextUser) ? DBNull.Value : nextUser);
                    cmd.Parameters.AddWithValue("@nextRole", string.IsNullOrWhiteSpace(nextRole) ? DBNull.Value : nextRole);
                    cmd.Parameters.AddWithValue("@username", Username);
                    cmd.Parameters.AddWithValue("@id", id);
                    await cmd.ExecuteNonQueryAsync(ct);
                }

                await using (var hist = new MySqlCommand(@"INSERT INTO tblapprovalhistory
(ApprovalRequestId, ApprovalStepId, ActionType, FromStatus, ToStatus, ActionBy, Comment)
VALUES (@id,@stepId,@action,@from,@to,@by,@comment)", con, tx))
                {
                    hist.Parameters.AddWithValue("@id", id); hist.Parameters.AddWithValue("@stepId", stepId);
                    hist.Parameters.AddWithValue("@action", decision); hist.Parameters.AddWithValue("@from", status);
                    hist.Parameters.AddWithValue("@to", newStatus); hist.Parameters.AddWithValue("@by", Username);
                    hist.Parameters.AddWithValue("@comment", string.IsNullOrEmpty(comment) ? DBNull.Value : comment);
                    await hist.ExecuteNonQueryAsync(ct);
                }

                await LegendSystems.API.Services.AuditTrailService.RecordOperationAsync(con, tx, HttpContext, store,
                    id.ToString(System.Globalization.CultureInfo.InvariantCulture), "Approvals", decision,
                    "Approval request", "Approval decision recorded", ct);
                await tx.CommitAsync(ct);
                return Ok(new
                {
                    success = true,
                    message = $"Request {newStatus.ToLowerInvariant()}.",
                    status = newStatus,
                    cashbookStatus = reqType == "SUPPLIER_PAYMENT" && newStatus == "Approved" ? 0 : (int?)50
                });
            }
            catch (Exception ex)
            {
                await tx.RollbackAsync(CancellationToken.None);
                _logger.LogError(ex, "Approval decision failed for request {RequestId}", id);
                return StatusCode(500, new { success = false, message = "Could not complete approval decision." });
            }
        }

        // Approval route administration is checked against the active company database.
        // This avoids relying on stale admin claims in an older JWT.
        private async Task<bool> IsAdminFromDatabaseAsync(CancellationToken ct)
        {
            if (CurrentScope is null) return false;
            await using var con = await OpenCompanyAsync(ct);
            const string sql = "SELECT IFNULL(admin,0) FROM tblusers WHERE username=@username AND IFNULL(blocked,0)=0 LIMIT 2";
            await using var cmd = new MySqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@username", Username);
            await using var rd = await cmd.ExecuteReaderAsync(ct);
            if (!await rd.ReadAsync(ct)) return false;
            bool admin = Convert.ToInt32(rd[0]) == 1;
            return !await rd.ReadAsync(ct) && admin;

        }

        private IActionResult ApprovalSetupForbidden() => StatusCode(403, new
        {
            success = false,
            message = "You do not have administrator access to manage approval routes. Check that your user has admin = 1 and blocked = 0 in tblusers."
        });

        // Active users are readable by authenticated Approval Centre users.
        // The approver value is tblusers.code because approval steps store that code.
        [HttpGet("setup/users")]
        [CompanyOperation("GET", "ERPApproveGL")]
        public async Task<IActionResult> GetApprovalSetupUsers(CancellationToken ct)
        {
            if (!await IsAdminFromDatabaseAsync(ct)) return ApprovalSetupForbidden();
            try
            {
                await using var con = await OpenCompanyAsync(ct);
                const string sql = @"
SELECT idx, COALESCE(code,'') AS code, COALESCE(username,'') AS username
FROM tblusers
WHERE IFNULL(blocked,0)=0
  AND TRIM(IFNULL(username,''))<>''
ORDER BY username, idx;";
                var users = new List<object>();
                await using var cmd = new MySqlCommand(sql, con);
                await using var rd = await cmd.ExecuteReaderAsync(ct);
                while (await rd.ReadAsync(ct))
                {
                    users.Add(new
                    {
                        id = Convert.ToInt32(rd["idx"]),
                        code = Convert.ToString(rd["code"]) ?? "",
                        username = Convert.ToString(rd["username"]) ?? "",
                        firstName = "",
                        lastName = "",
                        description = Convert.ToString(rd["username"]) ?? "",
                        jobTitle = "",
                        department = ""
                    });
                }
                return Ok(new { success = true, count = users.Count, data = users });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not load active users for Approval Setup.");
                return StatusCode(500, new
                {
                    success = false,
                    message = "Could not load users from tblusers."
                });
            }
        }

        [HttpGet("setup/rules")]
        [CompanyOperation("GET", "ERPApproveGL")]
        public async Task<IActionResult> GetApprovalSetupRules(CancellationToken ct)
        {
            if (!await IsAdminFromDatabaseAsync(ct)) return ApprovalSetupForbidden();
            await using var con = await OpenCompanyAsync(ct);
            const string sql = @"
SELECT r.ID, r.RuleName, r.RequestType, r.Store, r.DepartmentCode,
       r.MinimumAmount, r.MaximumAmount, r.CurrencyCode, r.StepNo, r.StepName,
       r.ApproverType, r.ApproverUserId, r.ApproverRole, r.RequiredApprovals,
       r.IsActive, r.EffectiveFrom, r.EffectiveTo,
       COALESCE(NULLIF(u.username,''),r.ApproverUserId) AS ApproverName
FROM tblapprovalrule r
LEFT JOIN tblusers u ON u.code=r.ApproverUserId
ORDER BY r.RequestType, r.Store, r.RuleName, r.StepNo, r.ID;";
            var rows = new List<object>();
            await using var cmd = new MySqlCommand(sql, con);
            await using var rd = await cmd.ExecuteReaderAsync(ct);
            while (await rd.ReadAsync(ct))
            {
                rows.Add(new
                {
                    id = Convert.ToInt64(rd["ID"]),
                    ruleName = Convert.ToString(rd["RuleName"]),
                    requestType = Convert.ToString(rd["RequestType"]),
                    store = rd["Store"] == DBNull.Value ? "" : Convert.ToString(rd["Store"]),
                    departmentCode = rd["DepartmentCode"] == DBNull.Value ? "" : Convert.ToString(rd["DepartmentCode"]),
                    minimumAmount = rd["MinimumAmount"] == DBNull.Value ? (decimal?)null : Convert.ToDecimal(rd["MinimumAmount"]),
                    maximumAmount = rd["MaximumAmount"] == DBNull.Value ? (decimal?)null : Convert.ToDecimal(rd["MaximumAmount"]),
                    currencyCode = Convert.ToString(rd["CurrencyCode"]),
                    stepNo = Convert.ToInt32(rd["StepNo"]),
                    stepName = Convert.ToString(rd["StepName"]),
                    approverType = Convert.ToString(rd["ApproverType"]),
                    approverUserId = rd["ApproverUserId"] == DBNull.Value ? "" : Convert.ToString(rd["ApproverUserId"]),
                    approverName = Convert.ToString(rd["ApproverName"]),
                    approverRole = rd["ApproverRole"] == DBNull.Value ? "" : Convert.ToString(rd["ApproverRole"]),
                    requiredApprovals = Convert.ToInt32(rd["RequiredApprovals"]),
                    isActive = Convert.ToInt32(rd["IsActive"]) == 1,
                    effectiveFrom = rd["EffectiveFrom"] == DBNull.Value ? "" : Convert.ToDateTime(rd["EffectiveFrom"]).ToString("yyyy-MM-dd"),
                    effectiveTo = rd["EffectiveTo"] == DBNull.Value ? "" : Convert.ToDateTime(rd["EffectiveTo"]).ToString("yyyy-MM-dd")
                });
            }
            return Ok(new { success = true, data = rows });
        }

        public sealed class ApprovalRuleStepDto
        {
            public int StepNo { get; set; }
            public string StepName { get; set; } = "";
            public string ApproverType { get; set; } = "User";
            public string ApproverUserId { get; set; } = "";
            public string ApproverRole { get; set; } = "";
            public int RequiredApprovals { get; set; } = 1;
        }

        public sealed class SaveApprovalRouteDto
        {
            public string RuleName { get; set; } = "";
            public string RequestType { get; set; } = "";
            public string Store { get; set; } = "";
            public string DepartmentCode { get; set; } = "";
            public string CurrencyCode { get; set; } = "ZAR";
            public decimal? MinimumAmount { get; set; }
            public decimal? MaximumAmount { get; set; }
            public DateTime? EffectiveFrom { get; set; }
            public DateTime? EffectiveTo { get; set; }
            public List<long> ExistingRuleIds { get; set; } = new();
            public List<ApprovalRuleStepDto> Steps { get; set; } = new();
        }

        [HttpPost("setup/rules")]
        [CompanyOperation("POST", "ERPApproveGL")]
        public async Task<IActionResult> SaveApprovalRoute([FromBody] SaveApprovalRouteDto dto, CancellationToken ct)
        {
            if (!await IsAdminFromDatabaseAsync(ct)) return ApprovalSetupForbidden();
            if (dto == null || string.IsNullOrWhiteSpace(dto.RuleName) || string.IsNullOrWhiteSpace(dto.RequestType))
                return BadRequest(new { success = false, message = "Route name and request type are required." });
            if (dto.RuleName.Trim().Length > 150 || dto.RequestType.Trim().Length > 50)
                return BadRequest(new { success = false, message = "Route name or request type is too long." });
            if (dto.Store?.Trim().Length > 3)
                return BadRequest(new { success = false, message = "Store code cannot exceed 3 characters." });
            if (dto.MinimumAmount.HasValue && dto.MaximumAmount.HasValue && dto.MinimumAmount > dto.MaximumAmount)
                return BadRequest(new { success = false, message = "Minimum amount cannot exceed maximum amount." });
            if (dto.EffectiveFrom.HasValue && dto.EffectiveTo.HasValue && dto.EffectiveFrom > dto.EffectiveTo)
                return BadRequest(new { success = false, message = "Effective from cannot be after effective to." });
            if (dto.Steps == null || dto.Steps.Count == 0)
                return BadRequest(new { success = false, message = "At least one approval step is required." });
            if (dto.Steps.Any(x => string.IsNullOrWhiteSpace(x.ApproverUserId) || string.IsNullOrWhiteSpace(x.StepName)))
                return BadRequest(new { success = false, message = "Every approval step must have a name and an assigned user." });
            if (dto.Steps.Select(x => x.StepNo).Distinct().Count() != dto.Steps.Count || dto.Steps.Any(x => x.StepNo < 1))
                return BadRequest(new { success = false, message = "Approval step numbers must be unique and start from 1." });

            var orderedSteps = dto.Steps.OrderBy(x => x.StepNo).ToList();
            for (int i = 0; i < orderedSteps.Count; i++) orderedSteps[i].StepNo = i + 1;
            await using var con = await OpenCompanyAsync(ct);
            await using var tx = await con.BeginTransactionAsync(ct);
            try
            {
                // Verify every selected approver is a valid, unblocked BackOffice user.
                foreach (string code in orderedSteps.Select(x => x.ApproverUserId.Trim()).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    await using var userCmd = new MySqlCommand(@"SELECT COUNT(*) FROM tblusers WHERE code=@code AND IFNULL(blocked,0)=0", con, tx);
                    userCmd.Parameters.AddWithValue("@code", code);
                    if (Convert.ToInt32(await userCmd.ExecuteScalarAsync(ct)) != 1)
                        throw new InvalidOperationException($"Approver user '{code}' was not found or is blocked.");
                }

                // Existing IDs are supplied only when editing one route. Check they
                // all belong to one existing route before replacing its steps.
                if (dto.ExistingRuleIds != null && dto.ExistingRuleIds.Count > 0)
                {
                    var ids = dto.ExistingRuleIds.Distinct().ToList();
                    string idParams = string.Join(",", ids.Select((_, i) => "@id" + i));
                    string checkSql = $@"SELECT COUNT(DISTINCT CONCAT_WS('|',RuleName,RequestType,IFNULL(Store,''),IFNULL(DepartmentCode,''),IFNULL(MinimumAmount,''),IFNULL(MaximumAmount,''),CurrencyCode,IFNULL(EffectiveFrom,''),IFNULL(EffectiveTo,'')))
FROM tblapprovalrule WHERE ID IN ({idParams});";
                    await using (var check = new MySqlCommand(checkSql, con, tx))
                    {
                        for (int i = 0; i < ids.Count; i++) check.Parameters.AddWithValue("@id" + i, ids[i]);
                        int groups = Convert.ToInt32(await check.ExecuteScalarAsync(ct));
                        if (groups != 1) throw new InvalidOperationException("The selected approval route could not be verified. Refresh the setup screen and try again.");
                    }
                    string deleteSql = $"DELETE FROM tblapprovalrule WHERE ID IN ({idParams});";
                    await using var delete = new MySqlCommand(deleteSql, con, tx);
                    for (int i = 0; i < ids.Count; i++) delete.Parameters.AddWithValue("@id" + i, ids[i]);
                    await delete.ExecuteNonQueryAsync(ct);
                }

                const string insertSql = @"
INSERT INTO tblapprovalrule
(RuleName,RequestType,Store,DepartmentCode,MinimumAmount,MaximumAmount,CurrencyCode,
 StepNo,StepName,ApproverType,ApproverUserId,ApproverRole,RequiredApprovals,
 IsActive,EffectiveFrom,EffectiveTo,CreatedBy)
VALUES
(@ruleName,@requestType,@store,@department,@minimum,@maximum,@currency,
 @stepNo,@stepName,'User',@approverUser,NULL,@required,1,@fromDate,@toDate,@createdBy);";
                foreach (var step in orderedSteps)
                {
                    await using var insert = new MySqlCommand(insertSql, con, tx);
                    insert.Parameters.AddWithValue("@ruleName", dto.RuleName.Trim());
                    insert.Parameters.AddWithValue("@requestType", dto.RequestType.Trim().ToUpperInvariant());
                    insert.Parameters.AddWithValue("@store", string.IsNullOrWhiteSpace(dto.Store) ? (object)DBNull.Value : dto.Store.Trim());
                    insert.Parameters.AddWithValue("@department", string.IsNullOrWhiteSpace(dto.DepartmentCode) ? (object)DBNull.Value : dto.DepartmentCode.Trim());
                    insert.Parameters.AddWithValue("@minimum", dto.MinimumAmount.HasValue ? (object)dto.MinimumAmount.Value : DBNull.Value);
                    insert.Parameters.AddWithValue("@maximum", dto.MaximumAmount.HasValue ? (object)dto.MaximumAmount.Value : DBNull.Value);
                    insert.Parameters.AddWithValue("@currency", string.IsNullOrWhiteSpace(dto.CurrencyCode) ? "ZAR" : dto.CurrencyCode.Trim().ToUpperInvariant());
                    insert.Parameters.AddWithValue("@stepNo", step.StepNo);
                    insert.Parameters.AddWithValue("@stepName", step.StepName.Trim());
                    insert.Parameters.AddWithValue("@approverUser", step.ApproverUserId.Trim());
                    insert.Parameters.AddWithValue("@required", Math.Max(1, step.RequiredApprovals));
                    insert.Parameters.AddWithValue("@fromDate", dto.EffectiveFrom.HasValue ? (object)dto.EffectiveFrom.Value.Date : DBNull.Value);
                    insert.Parameters.AddWithValue("@toDate", dto.EffectiveTo.HasValue ? (object)dto.EffectiveTo.Value.Date : DBNull.Value);
                    insert.Parameters.AddWithValue("@createdBy", string.IsNullOrWhiteSpace(Username) ? "system" : Username);
                    await insert.ExecuteNonQueryAsync(ct);
                }
                await tx.CommitAsync(ct);
                return Ok(new { success = true, message = "Approval route saved successfully." });
            }
            catch (Exception ex)
            {
                await tx.RollbackAsync(CancellationToken.None);
                _logger.LogError(ex, "Could not save approval route {RuleName}", dto.RuleName);
                return BadRequest(new { success = false, message = "Could not save approval route." });
            }
        }

        public sealed class ApprovalRouteStatusDto
        {
            public List<long> RuleIds { get; set; } = new();
            public bool IsActive { get; set; }
        }

        [HttpPost("setup/rules/status")]
        [CompanyOperation("POST", "ERPApproveGL")]
        public async Task<IActionResult> SetApprovalRouteStatus([FromBody] ApprovalRouteStatusDto dto, CancellationToken ct)
        {
            if (!await IsAdminFromDatabaseAsync(ct)) return ApprovalSetupForbidden();
            if (dto?.RuleIds == null || dto.RuleIds.Count == 0)
                return BadRequest(new { success = false, message = "No approval route was selected." });
            var ids = dto.RuleIds.Distinct().ToList();
            string placeholders = string.Join(",", ids.Select((_, i) => "@id" + i));
            await using var con = await OpenCompanyAsync(ct);
            await using var cmd = new MySqlCommand($"UPDATE tblapprovalrule SET IsActive=@active WHERE ID IN ({placeholders})", con);
            cmd.Parameters.AddWithValue("@active", dto.IsActive ? 1 : 0);
            for (int i = 0; i < ids.Count; i++) cmd.Parameters.AddWithValue("@id" + i, ids[i]);
            int changed = await cmd.ExecuteNonQueryAsync(ct);
            return Ok(new { success = true, updated = changed, message = dto.IsActive ? "Approval route activated." : "Approval route deactivated." });
        }

    }
}
