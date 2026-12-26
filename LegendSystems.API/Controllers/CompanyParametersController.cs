using Microsoft.AspNetCore.DataProtection;
using LegendSystems.API.Authentication;
using Microsoft.AspNetCore.Authorization;
using LegendSystems.API.DTOs;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;
using System.Reflection;
using System.Text.RegularExpressions;

namespace LegendSystems.API.Controllers
{
    [ApiController]
    [Route("api/companyparameters")]
    [Authorize]
    public class CompanyParametersController : ControllerBase
    {
        private readonly ILogger<CompanyParametersController> _logger;

        public CompanyParametersController(
            ILogger<CompanyParametersController> logger)
        {
            _logger = logger;
        }

        private CompanyScope? Scope => HttpContext.Items[OperationalCompanySessions.ScopeItem] as CompanyScope;
        private bool CanManage
        {
            get
            {
                var scope = Scope;
                int permission = 0;
                bool found = scope != null && scope.Permissions.TryGetValue("ERPParameters", out permission);
                bool allowed = scope is { ErpAdministrator: true } && found && permission == 1;
                _logger.Log(allowed ? LogLevel.Information : LogLevel.Warning,
                    "Company settings authorization: Path={Path}, Database={Database}, User={User}, Group={Group}, Administrator={Administrator}, PermissionFound={PermissionFound}, ERPParameters={Permission}, Allowed={Allowed}, Trace={Trace}",
                    Request.Path, scope?.Company.Database, scope?.Username, scope?.Group,
                    scope?.ErpAdministrator, found, permission, allowed, HttpContext.TraceIdentifier);
                return allowed;
            }
        }

        private async Task<MySqlConnection> OpenCompanyAsync()
        {
            var connection = await CompanyOperationalConnection.OpenAsync(
                HttpContext, () => throw new InvalidOperationException("A central company session is required."),
                HttpContext.RequestAborted);
            _logger.LogInformation("Company settings database opened: Database={Database}, Trace={Trace}",
                connection.Database, HttpContext.TraceIdentifier);
            return connection;
        }

        public sealed class WhatsAppSettingsInput
        {
            public bool WhatsAppEnabled { get; set; }
            public string WhatsAppProvider { get; set; } = "WATI";
            public string ClientIdUrl { get; set; } = "";
            public string? AuthToken { get; set; }
            public string WhatsAppNumber { get; set; } = "";
            public string SmartdocBaseUrl { get; set; } = "";
            public string WhatsAppDefaultMessage { get; set; } = "";
        }

        [HttpGet("whatsapp-settings")]
        [CompanyOperation("GET", "ERPParameters")]
        public async Task<IActionResult> LoadWhatsAppSettings()
        {
            if (!CanManage) return Forbid();
            await using var connection = await OpenCompanyAsync();
            await using var command = new MySqlCommand(@"SELECT whatsapp_enabled, whatsapp_provider,
                clientIdUrl, whatsapp_number, smartdoc_base_url, whatsapp_default_message,
                COALESCE(LENGTH(authToken),0)>0 FROM tbltwilioparameters WHERE ID=1", connection);
            await using var reader = await command.ExecuteReaderAsync(HttpContext.RequestAborted);
            if (!await reader.ReadAsync(HttpContext.RequestAborted))
                return Ok(new { exists = false, whatsappProvider = "WATI" });
            string Read(int i) => reader.IsDBNull(i) ? "" : reader.GetString(i);
            return Ok(new
            {
                exists = true,
                whatsappEnabled = reader.GetBoolean(0),
                whatsappProvider = string.IsNullOrWhiteSpace(Read(1)) ? "WATI" : Read(1),
                clientIdUrl = Read(2),
                whatsappNumber = Read(3),
                smartdocBaseUrl = Read(4),
                whatsappDefaultMessage = Read(5),
                hasToken = reader.GetBoolean(6)
            });
        }

        [HttpPut("whatsapp-settings")]
        [CompanyOperation("PUT", "ERPParameters", MaxBodyBytes = 65536)]
        public async Task<IActionResult> SaveWhatsAppSettings([FromBody] WhatsAppSettingsInput dto)
        {
            if (!CanManage) return Forbid();
            var url = (dto.ClientIdUrl ?? "").Trim();
            var smartdoc = (dto.SmartdocBaseUrl ?? "").Trim();
            var number = (dto.WhatsAppNumber ?? "").Trim();
            var message = dto.WhatsAppDefaultMessage ?? "";
            var token = string.IsNullOrWhiteSpace(dto.AuthToken) ? null : dto.AuthToken.Trim();
            bool Https(string value) => Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && string.IsNullOrEmpty(uri.UserInfo);
            if (dto.WhatsAppProvider != "WATI" || url.Length > 1000 || smartdoc.Length > 500 ||
                number.Length > 30 || message.Length > 12000 || (token?.Length ?? 0) > 1000 ||
                (url.Length > 0 && !Https(url)) || (smartdoc.Length > 0 && !Https(smartdoc)) ||
                (dto.WhatsAppEnabled && (!Https(url) || url.Contains("XXXXXXX"))))
                return BadRequest(new { message = "Check WATI settings and HTTPS URLs." });
            await using var connection = await OpenCompanyAsync();
            if (dto.WhatsAppEnabled && token == null)
            {
                await using var check = new MySqlCommand("SELECT COALESCE(LENGTH(authToken),0) FROM tbltwilioparameters WHERE ID=1", connection);
                if (Convert.ToInt64(await check.ExecuteScalarAsync(HttpContext.RequestAborted)) == 0)
                    return BadRequest(new { message = "Enter a WATI API token before enabling WhatsApp." });
            }
            await using var command = new MySqlCommand(@"INSERT INTO tbltwilioparameters
                (ID, whatsapp_enabled, whatsapp_provider, clientIdUrl, authToken, whatsapp_number, smartdoc_base_url, whatsapp_default_message)
                VALUES (1,@enabled,'WATI',@url,COALESCE(@token,''),@number,@smartdoc,@message)
                ON DUPLICATE KEY UPDATE whatsapp_enabled=@enabled, whatsapp_provider='WATI',
                clientIdUrl=@url, authToken=COALESCE(@token,authToken), whatsapp_number=@number,
                smartdoc_base_url=@smartdoc, whatsapp_default_message=@message", connection);
            command.Parameters.AddWithValue("@enabled", dto.WhatsAppEnabled);
            command.Parameters.AddWithValue("@url", url);
            command.Parameters.AddWithValue("@token", (object?)token ?? DBNull.Value);
            command.Parameters.AddWithValue("@number", number);
            command.Parameters.AddWithValue("@smartdoc", smartdoc);
            command.Parameters.AddWithValue("@message", message);
            await command.ExecuteNonQueryAsync(HttpContext.RequestAborted);
            return Ok(new { success = true, message = "WhatsApp settings saved successfully." });
        }

        public sealed class TestWhatsAppInput
        {
            public string Recipient { get; set; } = "";
        }

        [HttpPost("whatsapp-settings/test")]
        [CompanyOperation("POST", "ERPParameters", MaxBodyBytes = 4096)]
        public async Task<IActionResult> TestWhatsApp([FromBody] TestWhatsAppInput dto)
        {
            if (!CanManage) return Forbid();
            var number = (dto.Recipient ?? "").Trim().TrimStart('+');
            if (!Regex.IsMatch(number, @"^[1-9][0-9]{7,14}$"))
                return BadRequest(new { message = "Enter an international number, including country code." });
            try
            {
                await using var connection = await OpenCompanyAsync();
                await new LegendSystems.API.Services.WatiService().SendTestAsync(connection, number, HttpContext.RequestAborted);
                return Ok(new { success = true, message = "Test message accepted by WATI. Check the recipient's WhatsApp." });
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { message = ex.Message });
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !HttpContext.RequestAborted.IsCancellationRequested)
            {
                _logger.LogWarning("WATI test failed: {ErrorType}", ex.GetType().Name);
                return StatusCode(502, new { message = "WATI could not confirm the message. Check connectivity and WATI settings before retrying." });
            }
        }

        public sealed class EmailSettingsInput
        {
            public bool EmailEnabled { get; set; }
            public string SenderName { get; set; } = "";
            public string FromEmail { get; set; } = "";
            public string SmtpServer { get; set; } = "";
            public int SmtpPort { get; set; } = 587;
            public string SmtpUsername { get; set; } = "";
            public string? SmtpPassword { get; set; }
            public string SmtpEncryption { get; set; } = "STARTTLS";
            public string DefaultSubject { get; set; } = "";
            public string DefaultBody { get; set; } = "";
        }

        [HttpGet("email-settings")]
        [CompanyOperation("GET", "ERPParameters")]
        public async Task<IActionResult> LoadEmailSettings()
        {
            if (!CanManage) return Forbid();
            await using var connection = await OpenCompanyAsync();
            await using var command = new MySqlCommand(@"
                SELECT email_enabled, sender_name, from_email, smtp_server,
                       smtp_port, smtp_username, smtp_encryption, default_subject,
                       default_body, COALESCE(LENGTH(smtp_password),0)>0 AS has_password
                FROM tblemailsettings WHERE id=1", connection);
            await using var reader = await command.ExecuteReaderAsync(HttpContext.RequestAborted);
            if (!await reader.ReadAsync(HttpContext.RequestAborted))
                return Ok(new { exists = false, smtpPort = 587, smtpEncryption = "STARTTLS" });
            string Read(int i) => reader.IsDBNull(i) ? "" : reader.GetString(i);
            return Ok(new
            {
                exists = true,
                emailEnabled = reader.GetBoolean(0),
                senderName = Read(1),
                fromEmail = Read(2),
                smtpServer = Read(3),
                smtpPort = reader.GetInt32(4),
                smtpUsername = Read(5),
                smtpEncryption = Read(6),
                defaultSubject = Read(7),
                defaultBody = Read(8),
                hasPassword = reader.GetBoolean(9)
            });
        }

        [HttpPut("email-settings")]
        [CompanyOperation("PUT", "ERPParameters", MaxBodyBytes = 65536)]
        public async Task<IActionResult> SaveEmailSettings([FromBody] EmailSettingsInput dto,
            [FromServices] IDataProtectionProvider protection)
        {
            if (!CanManage) return Forbid();
            if (dto.SmtpPort < 1 || dto.SmtpPort > 65535 ||
                dto.SmtpEncryption is not ("STARTTLS" or "SSL"))
                return BadRequest(new { message = "Invalid SMTP port or encryption." });
            if (dto.EmailEnabled && (string.IsNullOrWhiteSpace(dto.SmtpServer) ||
                !System.Net.Mail.MailAddress.TryCreate(dto.FromEmail, out _)))
                return BadRequest(new { message = "Enter a valid sender email and SMTP server." });
            var password = string.IsNullOrEmpty(dto.SmtpPassword) ? null :
                protection.CreateProtector("BackOffice.EmailSettings.v1").Protect(dto.SmtpPassword);
            await using var connection = await OpenCompanyAsync();
            await using var command = new MySqlCommand(@"
                INSERT INTO tblemailsettings (id,email_enabled,sender_name,from_email,smtp_server,
                    smtp_port,smtp_username,smtp_password,smtp_encryption,default_subject,default_body,updated_by)
                VALUES (1,@enabled,@name,@email,@server,@port,@username,@password,@encryption,@subject,@body,@user)
                ON DUPLICATE KEY UPDATE email_enabled=@enabled,sender_name=@name,from_email=@email,
                    smtp_server=@server,smtp_port=@port,smtp_username=@username,
                    smtp_password=COALESCE(@password,smtp_password),smtp_encryption=@encryption,
                    default_subject=@subject,default_body=@body,updated_by=@user,updated_at=CURRENT_TIMESTAMP", connection);
            command.Parameters.AddWithValue("@enabled", dto.EmailEnabled);
            command.Parameters.AddWithValue("@name", dto.SenderName);
            command.Parameters.AddWithValue("@email", dto.FromEmail);
            command.Parameters.AddWithValue("@server", dto.SmtpServer);
            command.Parameters.AddWithValue("@port", dto.SmtpPort);
            command.Parameters.AddWithValue("@username", dto.SmtpUsername);
            command.Parameters.AddWithValue("@password", (object?)password ?? DBNull.Value);
            command.Parameters.AddWithValue("@encryption", dto.SmtpEncryption);
            command.Parameters.AddWithValue("@subject", dto.DefaultSubject);
            command.Parameters.AddWithValue("@body", dto.DefaultBody);
            command.Parameters.AddWithValue("@user", (User.Identity?.Name ?? "").Substring(0, Math.Min(100, (User.Identity?.Name ?? "").Length)));
            await command.ExecuteNonQueryAsync(HttpContext.RequestAborted);
            return Ok(new { success = true, message = "Email settings saved successfully." });
        }

        public sealed class TestEmailInput
        {
            public string Recipient { get; set; } = "";
        }

        [HttpPost("email-settings/test")]
        [CompanyOperation("POST", "ERPParameters", MaxBodyBytes = 4096)]
        public async Task<IActionResult> TestEmail([FromBody] TestEmailInput dto,
            [FromServices] IDataProtectionProvider protection)
        {
            if (!CanManage) return Forbid();
            if (!MimeKit.MailboxAddress.TryParse(dto.Recipient, out _))
                return BadRequest(new { message = "Enter a valid test email address." });
            try
            {
                await using var connection = await OpenCompanyAsync();
                var service = new LegendSystems.API.Services.EmailService(protection);
                await service.SendAsync(connection, dto.Recipient, "Legend Systems - Test Email",
                    "Your company SMTP settings are working. This is a test email from Legend Systems.", HttpContext.RequestAborted);
                return Ok(new { success = true, message = "Test email accepted by the SMTP server." });
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning("SMTP test failed: {ErrorType}", ex.GetType().Name);
                return BadRequest(new
                {
                    message = ex is MailKit.Security.AuthenticationException
                    ? "SMTP authentication failed. Check your username and app password."
                    : ex is System.Security.Cryptography.CryptographicException
                    ? "Saved password cannot be decrypted. Re-enter and save the SMTP password."
                    : ex is InvalidOperationException ? ex.Message
                    : "Email could not be sent. Check SMTP host, port, TLS and server connectivity."
                });
            }
        }

        [HttpGet("loadOld")]
        [CompanyOperation("GET", "ERPParameters")]
        public async Task<IActionResult> LoadOld()
        {
            if (!CanManage) return Forbid();
            var company = "validated company";

            var db = new RawDatabase(OpenCompanyAsync);


            try
            {
                var dto = new CompanyParametersDto();

                // tblparameters
                var parameters = await db.Database
                    .SqlQueryRaw<CompanyParametersDto>(
                    @"SELECT CashVariance, Store, InvoiceMsg1, InvoiceMsg2, InvoiceMsg3, CompanyName, Address1, Address2, Address3, Address4, Address5, Info1, Info2, Info3, Info4, Info5,QuoteValidFor, CashCustomer, CashAcc, VoucherAcc, CreditCardAcc, DebitCardAcc, ChequeAcc, CashupVarianceAcc, StockVarianceAcc, 
                        OrderCustomer, CashDropAcc, SupplierControlAcc, AccrualAcc, SalesAcc, AdjustementAcc, 
                        COSAcc, InventoryAcc, SupplierCBAcc, CustomerControlAcc, CustomerCBAcc, 
                        CustomerInterestAcc, TaxControlAcc, TaxProvisionAcc, AccuralAcc, DefSupervisorLogin, code1, code2, code3, 
                        code4, code5, code6, code7, code8, code9, code10, code11, OrderCust, AllowLaybye, AllowProfoma, 
                        AllowCancel, AllowPayoutIn, AllowAccountPayment, AllowSuspend, AllowResume, AllowReturn, AllowQuoteList, AllowDel, 
                        AllowCashup, AllowPLU, CreditCard, DebitCard, Cheque, Voucher, CurrencySymbol, DiscountTax, StatementComment, StatementMsg, 
                        DiscountAcc, POSEmail, AutoGenCusCodes, AutoGenInvCodes, AutoGenSupCodes, 
                        culture_info, zapper_acc, snapscan_acc, fnb_qr_acc, ubereats_acc, delivery_acc, save_inoives, 
                        negative_stock, emailsender, emailsubject, emailbody, cus_invoice_incl, 
                        sup_invoice_excl, SupPrefix, InvPrefix, CusPrefix, PayoutPrefix, max_windows, def_color, alt_color, 
                        store_first, NegStockMan, branch_store, cashup_type, 
                        defult_vat, approve_first, activate_back_orders, change_pop_up, show_item_code, PrintDeliveryNote, SyncPO, show_plu, 
                        other_pos, email_body, user_multicurrency, ho_trans, `4custaPath` AS custaPath, gross_salary, loan, medical_aid, 
                        iou, uniform, rental, `union`, tax, net_salary, cc_uif, cc_sdl, cc_meibc, misc, cellphone, subsistance, 
                        deduct_meibc, non_tax_income, backpay, bargaining_council, funeral_fund, 
                        incentive, incentive_payout, bonus, voids, cashup_shortages, promo_slips, breakages, balance, 
                        subsistance_deduct, funeral_fund_cc, enhanced_leave_pay, 
                        AddAttributes, otima_codes, payroll_contra, trading_date, default_remarks, print_supporting_doc, use_smart_invoice, use_grn_price, 
                        direct_smart, normal_statement, use_br, use_inclusive, update_db, 
                         show_cost_price_ibt, tender_sell, email_addresses, 
                        store_tpin, store_bhfId, user_smart_invoice, pending_payment, produc_recon, 
                        CASE WHEN pay_method_1 IS NULL THEN 'Card' ELSE pay_method_1 END AS pay_method_1, 
                        CASE WHEN pay_method_2 IS NULL THEN 'EFT' ELSE pay_method_2 END AS pay_method_2, 
                        CASE WHEN pay_method_3 IS NULL THEN 'Cheque' ELSE pay_method_3 END AS pay_method_3, 
                        CASE WHEN pay_method_4 IS NULL THEN 'Voucher' ELSE pay_method_4 END AS pay_method_4, 
                        CASE WHEN pay_method_5 IS NULL THEN 'Snap Scan' ELSE pay_method_5 END AS pay_method_5, 
                        CASE WHEN pay_method_6 IS NULL THEN 'Zapper' ELSE pay_method_6 END AS pay_method_6, 
                        CASE WHEN pay_method_7 IS NULL THEN 'Extra' ELSE pay_method_7 END AS pay_method_7, 
                        CASE WHEN pay_method_8 IS NULL THEN 'Offline Card' ELSE pay_method_8 END AS pay_method_8, 
                        CASE WHEN pay_method_9 IS NULL THEN 'FNB QR Code' ELSE pay_method_9 END AS pay_method_9, 
                        pending_batch, l.legendpeopleused, l.port
                    FROM tblparameters JOIN tblparameters2 JOIN tbllegendpeople l
                    LIMIT 1")
                    .FirstOrDefaultAsync();

                if (parameters != null)
                    dto = parameters;

                return Ok(dto);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "LOAD COMPANY PARAMETERS FAILED");

                return StatusCode(500, "Unable to complete company settings operation.");
            }
        }

        [HttpGet("load")]
        [CompanyOperation("GET", "ERPParameters")]
        public async Task<ActionResult<CompanyParametersLoadResponseDto>> Load()
        {
            if (!CanManage) return Forbid();
            var company = "validated company";
            var db = new RawDatabase(OpenCompanyAsync);

            try
            {
                _logger.LogInformation("Loading company parameters for {Company}", company);

                var parameters = await db.Database
                    .SqlQueryRaw<CompanyParametersDto>(@"
                SELECT 
                    CashVariance, 
                    Store, 
                    InvoiceMsg1, 
                    InvoiceMsg2, 
                    InvoiceMsg3, 
                    CompanyName, 
                    Address1, 
                    Address2, 
                    Address3, 
                    Address4, 
                    Address5, 
                    Info1, 
                    Info2, 
                    Info3, 
                    Info4, 
                    Info5, 
                    QuoteValidFor, 
                    CashCustomer, 
                    CashAcc, 
                    VoucherAcc, 
                    CreditCardAcc, 
                    DebitCardAcc, 
                    ChequeAcc, 
                    CashupVarianceAcc, 
                    StockVarianceAcc, 
                    OrderCustomer, 
                    CashDropAcc, 
                    SupplierControlAcc, 
                    AccrualAcc, 
                    SalesAcc, 
                    AdjustementAcc, 
                    COSAcc, 
                    InventoryAcc, 
                    SupplierCBAcc, 
                    CustomerControlAcc, 
                    CustomerCBAcc, 
                    CustomerInterestAcc, 
                    TaxControlAcc, 
                    TaxProvisionAcc, 
                    AccuralAcc, 
                    DefSupervisorLogin, 
                    code1, 
                    code2, 
                    code3, 
                    code4, 
                    code5, 
                    code6, 
                    code7, 
                    code8, 
                    code9, 
                    code10, 
                    code11, 
                    OrderCust, 
                    AllowLaybye, 
                    AllowProfoma, 
                    AllowCancel, 
                    AllowPayoutIn, 
                    AllowAccountPayment, 
                    AllowSuspend, 
                    AllowResume, 
                    AllowReturn, 
                    AllowQuoteList, 
                    AllowDel, 
                    AllowCashup, 
                    AllowPLU, 
                    CreditCard, 
                    DebitCard, 
                    Cheque, 
                    Voucher, 
                    CurrencySymbol, 
                    DiscountTax, 
                    StatementComment, 
                    StatementMsg, 
                    DiscountAcc, 
                    POSEmail, 
                    AutoGenCusCodes, 
                    AutoGenInvCodes, 
                    AutoGenSupCodes, 
                    culture_info, 
                    com_logo, 
                    zapper_acc, 
                    snapscan_acc, 
                    fnb_qr_acc, 
                    ubereats_acc, 
                    delivery_acc, 
                    save_inoives, 
                    negative_stock, 
                    emailsender, 
                    emailsubject, 
                    emailbody, 
                    cus_invoice_incl, 
                    sup_invoice_excl, 
                    SupPrefix, 
                    InvPrefix, 
                    CusPrefix, 
                    PayoutPrefix, 
                    max_windows, 
                    def_color, 
                    alt_color, 
                    store_first, 
                    NegStockMan, 
                    branch_store, 
                    cashup_type, 
                    defult_vat, 
                    approve_first, 
                    activate_back_orders, 
                    change_pop_up, 
                    show_item_code, 
                    PrintDeliveryNote, 
                    SyncPO, 
                    show_plu, 
                    other_pos, 
                    email_body, 
                    user_multicurrency, 
                    ho_trans, 
                    `4custaPath`, 
                    gross_salary, 
                    loan, 
                    medical_aid, 
                    iou, 
                    uniform, 
                    rental, 
                    union, 
                    tax, 
                    net_salary, 
                    cc_uif, 
                    cc_sdl, 
                    cc_meibc, 
                    misc, 
                    cellphone, 
                    subsistance, 
                    deduct_meibc, 
                    non_tax_income, 
                    backpay, 
                    bargaining_council, 
                    funeral_fund, 
                    incentive, 
                    incentive_payout, 
                    bonus, 
                    voids, 
                    cashup_shortages, 
                    promo_slips, 
                    breakages, 
                    balance, 
                    subsistance_deduct, 
                    funeral_fund_cc, 
                    enhanced_leave_pay, 
                    AddAttributes, 
                    otima_codes, 
                    payroll_contra, 
                    trading_date, 
                    default_remarks, 
                    print_supporting_doc, 
                    use_smart_invoice, 
                    use_grn_price, 
                    direct_smart, 
                    normal_statement, 
                    use_br, 
                    use_inclusive, 
                    update_db, 
                     
                    show_cost_price_ibt, 
                    tender_sell,
                    l.port,
                    CASE WHEN pay_method_1 IS NULL THEN 'Card' ELSE pay_method_1 END AS pay_method_1,
                    CASE WHEN pay_method_2 IS NULL THEN 'EFT' ELSE pay_method_2 END AS pay_method_2,
                    CASE WHEN pay_method_3 IS NULL THEN 'Cheque' ELSE pay_method_3 END AS pay_method_3,
                    CASE WHEN pay_method_4 IS NULL THEN 'Voucher' ELSE pay_method_4 END AS pay_method_4,
                    CASE WHEN pay_method_5 IS NULL THEN 'Snap Scan' ELSE pay_method_5 END AS pay_method_5,
                    CASE WHEN pay_method_6 IS NULL THEN 'Zapper' ELSE pay_method_6 END AS pay_method_6,
                    CASE WHEN pay_method_7 IS NULL THEN 'Extra' ELSE pay_method_7 END AS pay_method_7,
                    CASE WHEN pay_method_8 IS NULL THEN 'Offline Card' ELSE pay_method_8 END AS pay_method_8,
                    CASE WHEN pay_method_9 IS NULL THEN 'FNB QR Code' ELSE pay_method_9 END AS pay_method_9
                FROM tblparameters
                JOIN tblparameters2 ON 1=1
                JOIN tbllegendpeople l ON 1=1
                LIMIT 1
            ")
                    .FirstOrDefaultAsync();

                if (parameters == null)
                {
                    return Ok(new CompanyParametersLoadResponseDto
                    {
                        Success = false,
                        Message = "No parameters found."
                    });
                }

                var vatTypes = await db.Database
                    .SqlQueryRaw<TaxTypeDto>(@"
                SELECT 
                    tax_code AS TaxCode,
                    tax_description AS TaxDescription
                FROM tbltaxtypes
                WHERE tax_description <> ''
            ")
                    .ToListAsync();

                var response = new CompanyParametersLoadResponseDto
                {
                    Success = true,
                    Message = "Loaded successfully.",
                    Parameters = parameters,
                    VatTypes = vatTypes
                };

                if (!string.IsNullOrEmpty(parameters.defult_vat))
                {
                    var defaultVat = vatTypes
                        .FirstOrDefault(x => x.TaxCode == parameters.defult_vat);

                    if (defaultVat != null)
                    {
                        response.DefaultVatDisplay =
                            $"{defaultVat.TaxCode} - {defaultVat.TaxDescription}";
                    }
                }

                _logger.LogInformation("Company parameters loaded successfully for {Company}", company);

                return Ok(response);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "LOAD COMPANY PARAMETERS FAILED for {Company}", company);

                return StatusCode(500, new CompanyParametersLoadResponseDto
                {
                    Success = false,
                    Message = "Failed to load company parameters."
                });
            }
        }

        [HttpPut("update")]
        [CompanyOperation("PUT", "ERPParameters", MaxBodyBytes = 65536)]
        public async Task<ActionResult<ApiResponses<bool>>> UpdateParameters(
    [FromBody] CompanyParametersUpdateDto dto)
        {
            if (!CanManage) return Forbid();
            var company = "validated company";

            var db = new RawDatabase(OpenCompanyAsync);


            try
            {
                var rows = await db.Database.ExecuteSqlRawAsync(@"
                    UPDATE tblparameters SET CompanyName={0}, Address1={1}, Address2={2}, Address3={3}, Address4={4}, Address5={5}, Info1={6}, Info2={7}, Info3={8}, Info4={9}, Info5={10}, QuoteValidFor={11}, CashAcc={12}, VoucherAcc={13}, CreditCardAcc={14}, DebitCardAcc={15}, ChequeAcc={16}, CashupVarianceAcc={17}, StockVarianceAcc={18}, CashCustomer={19}, OrderCustomer={20}, CashDropAcc={21}, DiscountAcc={22}, snapscan_acc={23}, zapper_acc={24}, fnb_qr_acc={25}, ubereats_acc={26}, delivery_acc={27}, SupplierControlAcc={28}, SupplierCBAcc={29}, CustomerControlAcc={30}, CustomerCBAcc={31}, CustomerInterestAcc={32}, SalesAcc={33}, AdjustementAcc={34}, COSAcc={35}, InventoryAcc={36}, InvoiceMsg1={37}, 
                    InvoiceMsg2={38}, InvoiceMsg3={39}, code1={40}, code2={41}, code3={42}, code4={43}, code5={44}, code6={45}, code7={46}, code8={47}, code9={48}, culture_info={49}, CurrencySymbol={50}, InvPrefix={51}, CusPrefix={52}, SupPrefix={53}, store_first={54}, change_pop_up={55}, show_item_code={56}, show_plu={57}, AutoGenInvCodes={58}, AutoGenSupCodes={59}, AutoGenCusCodes={60}, normal_statement={61}, show_cost_price_ibt={62}, use_inclusive={63}, max_windows={64}, negative_stock={65}, save_inoives={66}, NegStockMan={67}, branch_store={68}, update_db={69}, otima_codes={70}, tender_sell={71}, defult_vat={72}, approve_first={73}, 
                    PrintDeliveryNote={74}, SyncPO={75}, cus_invoice_incl={76}, user_multicurrency={77}, ho_trans={78}, print_supporting_doc={79}, use_smart_invoice={80}, direct_smart={81}, use_grn_price={82}, default_remarks={83} ;",

                dto.CompanyName,
                dto.Address1,
                dto.Address2,
                dto.Address3,
                dto.Address4,
                dto.Address5,
                dto.Info1,
                dto.Info2,
                dto.Info3,
                dto.Info4,
                dto.Info5,
                dto.QuoteValidFor,
                dto.txtCashAcc,
                dto.txtVoucherAcc,
                dto.txtCCAcc,
                dto.txtDCAcc,
                dto.txtChequeAcc,
                dto.txtCashupVAcc,
                dto.txtStockVAcc,
                dto.txtCashCus,
                dto.txtOrderCus,
                dto.txtCashDropAcc,
                dto.txtDiscountAcc,
                dto.txtSnapScan,
                dto.txtZapper,
                dto.txtFNBQR,
                dto.txtUbereats,
                dto.txtDeliveryPay,
                dto.txtSupControl,
                dto.txtSPCBDiscount,
                dto.txtCusControl,
                dto.txtCSCBDiscount,
                dto.txtInterestAcc,
                dto.txtSales,
                dto.txtInvenAdjust,
                dto.txtCOS,
                dto.txtInventory,
                dto.txtMsg1,
                dto.txtMsg2,
                dto.txtMsg3,
                dto.txtCode1,
                dto.txtCode2,
                dto.txtCode3,
                dto.txtCode4,
                dto.txtCode5,
                dto.txtCode6,
                dto.txtCode7,
                dto.txtCode8,
                dto.txtCode9,
                dto.txt_culture_info,
                dto.txtSymbol,
                dto.txtInvPrefix,
                dto.txtCusPrefix,
                dto.txtSupPrefix,
                dto.check_store_first,
                dto.change_pop_up,
                dto.show_item_code,
                dto.check_plu,
                dto.AutoGenInvCodes,
                dto.AutoGenSupCodes,
                dto.AutoGenCusCodes,
                dto.normal_statement,
                dto.show_cost_price_ibt,
                dto.use_inclusive,
                dto.max_windows,
                dto.negative_stock,
                dto.save_inoives,
                dto.NegStockMan,
                dto.branch_store,
                dto.update_db,
                dto.AllowCancel,
                dto.tender_sell,
                dto.defult_vat,

                dto.approve_first,
                dto.PrintDeliveryNote,
                dto.SyncPO,
                dto.cus_invoice_incl,
                dto.user_multicurrency,
                dto.ho_trans,
                dto.print_supporting_doc,
                dto.use_smart_invoice,
                dto.direct_smart,
                dto.use_grn_price,
                dto.default_remarks);

                return Ok(ApiResponses<bool>.Success(true, "Company parameters updated successfully"));
            }
            catch (Exception ex)
            {
                return StatusCode(500,
                    ApiResponses<bool>.Fail("Unable to complete company settings operation."));
            }
        }

        [HttpPut("updatedenom")]
        [CompanyOperation("PUT", "ERPParameters", MaxBodyBytes = 65536)]
        public async Task<ActionResult<ApiResponses<bool>>> UpdateDenominatior(
    [FromBody] DenominatorsUpdateDto dto)
        {
            if (!CanManage) return Forbid();
            var company = "validated company";

            var db = new RawDatabase(OpenCompanyAsync);


            try
            {
                var rows = await db.Database.ExecuteSqlRawAsync(@"
                    UPDATE tbldenominators SET num_500={0}, num_200={1}, num_100={2}, num_50={3}, num_20={4}, num_10={5}, num_5={6}, num_2={7}, num_1={8}, num_50c={9}, num_20c={10}, num_10c={11}, num_5c={12}, num_2c={13}, num_1c={14}, value_500={15}, value_200={16}, value_100={17}, value_50={18}, value_20={19}, value_10={20}, value_5={21}, value_2={22}, value_1={23}, value_50c={24}, value_20c={25}, value_10c={26}, value_5c={27}, value_2c={28}, value_1c={29};",

                   dto.deno_500,
                   dto.deno_200,
                   dto.deno_100,
                   dto.deno_50,
                   dto.deno_20,
                   dto.deno_10,
                   dto.deno_5,
                   dto.deno_2,
                   dto.deno_1,
                   dto.deno_50c,
                   dto.deno_20c,
                   dto.deno_10c,
                   dto.deno_5c,
                   dto.deno_2c,
                   dto.deno_1c,
                   dto.deno_v_500,
                   dto.deno_v_200,
                   dto.deno_v_100,
                   dto.deno_v_50,
                   dto.deno_v_20,
                   dto.deno_v_10,
                   dto.deno_v_5,
                   dto.deno_v_2,
                   dto.deno_v_1,
                   dto.deno_v_50c,
                   dto.deno_v_20c,
                   dto.deno_v_10c,
                   dto.deno_v_5c,
                   dto.deno_v_2c,
                   dto.deno_v_1c);

                return Ok(ApiResponses<bool>.Success(true, "Company parameters updated successfully"));
            }
            catch (Exception ex)
            {
                return StatusCode(500,
                    ApiResponses<bool>.Fail("Unable to complete company settings operation."));
            }
        }

        [HttpPut("updateparm2")]
        [CompanyOperation("PUT", "ERPParameters", MaxBodyBytes = 65536)]
        public async Task<ActionResult<ApiResponses<bool>>> UpdateParameters2(
    [FromBody] CompanyParameters2Dto dto)
        {
            if (!CanManage) return Forbid();
            var company = "validated company";

            var db = new RawDatabase(OpenCompanyAsync);


            try
            {
                var rows = await db.Database.ExecuteSqlRawAsync(@"
                    UPDATE tblparameters2 SET email_addresses={0}, 
                    user_smart_invoice={1}, 
                    store_bhfId={2}, 
                    store_tpin={3},
                    pending_payment={4},
                    pending_batch={5},
                    produc_recon={6},
                    pay_method_1={7},
                    pay_method_2={8},
                    pay_method_3={9},
                    pay_method_4={10},
                    pay_method_5={11},
                    pay_method_6={12},
                    pay_method_7={13},
                    pay_method_8={14},
                    pay_method_9={15},
                    bt_mode={16},
                    questionnaier={17}",
                   dto.email_addresses,
                   dto.user_smart_invoice,
                   dto.store_bhfId,
                   dto.store_tpin,
                   dto.pending_payment,
                   dto.pending_batch,
                   dto.produc_recon,
                   dto.pay_method_1,
                   dto.pay_method_2,
                   dto.pay_method_3,
                   dto.pay_method_4,
                   dto.pay_method_5,
                   dto.pay_method_6,
                   dto.pay_method_7,
                   dto.pay_method_8,
                   dto.pay_method_9,
                   dto.bt_mode,
                   dto.questionnaier);

                return Ok(ApiResponses<bool>.Success(true, "Company parameters updated successfully"));
            }
            catch (Exception ex)
            {
                return StatusCode(500,
                    ApiResponses<bool>.Fail("Unable to complete company settings operation."));
            }
        }

        [HttpGet("load-full")]
        [CompanyOperation("GET", "ERPParameters")]
        public async Task<ActionResult<CompanyParametersFullResponseDto>> LoadFull()
        {
            if (!CanManage) return Forbid();
            var company = "validated company";
            var db = new RawDatabase(OpenCompanyAsync);

            var stage = "initialization";
            try
            {
                // PARAMETERS (tblparameters)
                stage = "tblparameters";
                _logger.LogInformation("Loading {Stage}, Trace={Trace}", stage, HttpContext.TraceIdentifier);
                var parameters = await db.Database
                    .SqlQueryRaw<CompanyParametersDto>("SELECT * FROM tblparameters LIMIT 1")
                    .FirstOrDefaultAsync();

                stage = "tblparameters2";
                _logger.LogInformation("Loading {Stage}, Trace={Trace}", stage, HttpContext.TraceIdentifier);
                var parameters2 = await db.Database
                    .SqlQueryRaw<CompanyParameters2Dto>("SELECT * FROM tblparameters2 LIMIT 1")
                    .FirstOrDefaultAsync();

                stage = "tbldenominators";
                _logger.LogInformation("Loading {Stage}, Trace={Trace}", stage, HttpContext.TraceIdentifier);
                var denominators = await db.Database
                    .SqlQueryRaw<DenominatorsDto>("SELECT * FROM tbldenominators LIMIT 1")
                    .FirstOrDefaultAsync();

                // VAT TYPES
                stage = "tbltaxtypes";
                _logger.LogInformation("Loading {Stage}, Trace={Trace}", stage, HttpContext.TraceIdentifier);
                var vatTypes = await db.Database
                    .SqlQueryRaw<TaxTypeDto>(@"
                SELECT 
                    tax_code AS TaxCode,
                    tax_description AS TaxDescription
                FROM tbltaxtypes
                WHERE tax_description <> ''
            ")
                    .ToListAsync();

                string defaultVatDisplay = null;

                if (!string.IsNullOrEmpty(parameters?.defult_vat))
                {
                    var defaultVat = vatTypes
                        .FirstOrDefault(x => x.TaxCode == parameters.defult_vat);

                    if (defaultVat != null)
                    {
                        defaultVatDisplay =
                            $"{defaultVat.TaxCode} - {defaultVat.TaxDescription}";
                    }
                }

                // CUSTOMER CATEGORIES
                stage = "tblcustomercategories";
                _logger.LogInformation("Loading {Stage}, Trace={Trace}", stage, HttpContext.TraceIdentifier);
                var categories = await db.Database
                    .SqlQueryRaw<LegendSystems.API.DTOs.CustomerCategoryDto>(@"
                SELECT 
                    cust_cat_code AS Code,
                    cust_cat_description AS Description
                FROM tblcustomercategories
                WHERE cust_cat_description <> ''
            ")
                    .ToListAsync();

                // PRICE LISTS
                stage = "tblpricelist";
                _logger.LogInformation("Loading {Stage}, Trace={Trace}", stage, HttpContext.TraceIdentifier);
                var priceLists = await db.Database
                    .SqlQueryRaw<LegendSystems.API.DTOs.PriceListDto>(@"
                SELECT 
                    code AS Code,
                    description AS Description
                FROM tblpricelist
                WHERE description <> ''
            ")
                    .ToListAsync();

                return Ok(new CompanyParametersFullResponseDto
                {
                    Success = true,
                    Message = "Loaded successfully",
                    Denominators = denominators,
                    Parameters = parameters,
                    Parameters2 = parameters2,
                    VatTypes = vatTypes,
                    DefaultVatDisplay = defaultVatDisplay,
                    CustomerCategories = categories,
                    PriceLists = priceLists
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "LOAD FULL COMPANY PARAMETERS FAILED: Stage={Stage}, Database={Database}, Trace={Trace}", stage, Scope?.Company.Database, HttpContext.TraceIdentifier);

                return StatusCode(500, new CompanyParametersFullResponseDto
                {
                    Success = false,
                    Message = "Unable to complete company settings operation."
                });
            }
        }

        [HttpGet("logo")]
        [CompanyOperation("GET", "ERPParameters")]
        public async Task<IActionResult> GetLogo()
        {
            if (!CanManage) return Forbid();
            var company = "validated company";
            var db = new RawDatabase(OpenCompanyAsync);

            var logoBytes = await db.Database
                .SqlQueryRaw<byte[]>(
                    "SELECT com_logo, com_logo Value FROM tblparameters LIMIT 1")
                .FirstOrDefaultAsync();

            if (logoBytes == null || logoBytes.Length == 0)
                return NotFound();

            return File(logoBytes, "image/png"); // or image/jpeg
        }

        [HttpGet("ledger-description/{number}")]
        [CompanyOperation("GET", "ERPParameters")]
        public async Task<IActionResult> GetLedgerDescription(string number)
        {
            if (!CanManage) return Forbid();
            var company = "validated company";
            if (string.IsNullOrWhiteSpace(number))
                return BadRequest("Ledger number required.");

            var db = new RawDatabase(OpenCompanyAsync);

            try
            {
                var result = await db.Database
                    .SqlQueryRaw<LedgerDescriptionDto>(
                        @"SELECT Description 
                  FROM tblledger 
                  WHERE Number = {0} 
                  LIMIT 1", number)
                    .FirstOrDefaultAsync();

                return Ok(new
                {
                    success = true,
                    description = result?.Description ?? ""
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Ledger description failed for {Number}", number);

                return StatusCode(500, new
                {
                    success = false,
                    message = "Unable to complete company settings operation."   // TEMP: show real error
                });
            }
        }

        [HttpGet("customer-description/{code}")]
        [CompanyOperation("GET", "ERPParameters")]
        public async Task<IActionResult> GetCustomerDescription(string code)
        {
            if (!CanManage) return Forbid();
            var company = "validated company";
            if (string.IsNullOrWhiteSpace(code))
                return BadRequest("Customer code required.");

            var db = new RawDatabase(OpenCompanyAsync);

            try
            {
                var result = await db.Database
                    .SqlQueryRaw<CustomerDescriptionDto>(
                        @"SELECT Description
                  FROM tblcustomers
                  WHERE Code = {0}
                  LIMIT 1", code)
                    .FirstOrDefaultAsync();

                return Ok(new
                {
                    success = true,
                    description = result?.Description ?? ""
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "Customer description failed for {Code}", code);

                return StatusCode(500, new
                {
                    success = false,
                    message = "Unable to complete company settings operation."
                });
            }
        }

        [HttpGet("laybye")]
        [CompanyOperation("GET", "ERPParameters")]
        public async Task<IActionResult> GetLaybye()
        {
            if (!CanManage) return Forbid();
            var company = "validated company";
            var db = new RawDatabase(OpenCompanyAsync);

            try
            {
                var result = await db.Database
                    .SqlQueryRaw<LaybyeDto>(
                        @"SELECT 
                    Uselaybye,
                    CustCat,
                    DefDepPerc,
                    DefMonths,
                    ChargeFee,
                    FeeMethod,
                    FeeAmt,
                    FeePerc,
                    MinimumFee,
                    MaximumFee,
                    CustPref,
                    DueDateDay,
                    FeeAccount,
                    ForcePriceList,
                    LaybyePrefix
                  FROM tbllaybyeparms
                  LIMIT 1")
                    .FirstOrDefaultAsync();

                return Ok(new LaybyeResponseDto
                {
                    Success = true,
                    Data = result
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed loading laybye parameters");

                return StatusCode(500, new
                {
                    success = false,
                    message = "Unable to complete company settings operation."
                });
            }
        }

        [HttpPost("backup")]
        [CompanyOperation("POST", "ERPParameters", MaxBodyBytes = 65536)]
        public async Task<IActionResult> UpdateBackup([FromBody] BackupParametersDto dto)
        {
            if (!CanManage) return Forbid();
            if (dto == null)
            {
                return BadRequest(new ApiResponseDto
                {
                    Success = false,
                    Message = "Invalid backup settings."
                });
            }

            // DaysOld is received as a string because the existing DTO uses string.
            // The MySQL days_old column is an integer, so convert it before executing SQL.
            // An empty field means 0 days (do not delete backups based on age).
            var daysOld = 0;
            if (!string.IsNullOrWhiteSpace(dto.DaysOld))
            {
                if (!int.TryParse(dto.DaysOld.Trim(), out daysOld) || daysOld < 0)
                {
                    return BadRequest(new ApiResponseDto
                    {
                        Success = false,
                        Message = "Delete backup older (Days) must be a whole number greater than or equal to zero."
                    });
                }
            }

            var db = new RawDatabase(OpenCompanyAsync);

            try
            {
                await db.Database.ExecuteSqlRawAsync(
                    @"UPDATE tblbackupparameters
                      SET auto_backup = {0},
                          every_hour = {1},
                          days_values = {2},
                          days_old = {3},
                          on_success_email = {4},
                          on_fail_email = {5},
                          email = {6},
                          hourly = {7}",
                    dto.AutoBackup,
                    dto.EveryHour,
                    dto.DaysValues ?? string.Empty,
                    daysOld,
                    dto.OnSuccessEmail ?? string.Empty,
                    dto.OnFailEmail ?? string.Empty,
                    dto.Email,
                    dto.Hourly
                );

                return Ok(new ApiResponseDto
                {
                    Success = true,
                    Message = "Backup settings updated."
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "UpdateBackup failed");

                return StatusCode(500, new ApiResponseDto
                {
                    Success = false,
                    Message = "Unable to complete company settings operation."
                });
            }
        }

        [HttpPost("company-logo")]
        [CompanyOperation("POST", "ERPParameters", MaxBodyBytes = 8388608)]
        public async Task<IActionResult> SaveCompanyLogo([FromBody] CompanyLogoDto req)
        {
            if (!CanManage) return Forbid();
            if (req == null || req.ComLogo == null)
                return BadRequest(new { Success = false, Message = "Logo data is required." });

            try
            {
                var db = new RawDatabase(OpenCompanyAsync);
                await db.Database.ExecuteSqlRawAsync(
                    @"UPDATE tblparameters SET com_logo = {0} LIMIT 1",
                    req.ComLogo);

                return Ok(new { Success = true, Message = "Logo saved successfully." });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "SaveCompanyLogo failed");
                return StatusCode(500, new { Success = false, Message = "Unable to complete company settings operation." });
            }
        }

        [HttpPost("save-ai-settings")]
        [CompanyOperation("POST", "ERPParameters", MaxBodyBytes = 65536)]
        public async Task<IActionResult> SaveAiSettings([FromBody] SaveAiSettingsDto dto)
        {
            if (!CanManage) return Forbid();
            if (dto == null)
                return BadRequest(new { Success = false, Message = "Invalid data." });

            try
            {
                var db = new RawDatabase(OpenCompanyAsync);
                await db.Database.ExecuteSqlRawAsync(@"
                    UPDATE tbltwilioparameters
                    SET accountSid = {0},
                        authToken = COALESCE(NULLIF({1}, ''), authToken),
                        appUrl = {2},
                        marketingMsg = {3},
                        aiapikey = COALESCE(NULLIF({4}, ''), aiapikey),
                        grokapikey = COALESCE(NULLIF({5}, ''), grokapikey),
                        useopenai = {6},
                        usegrokai = {7}",
                    dto.AccountSid,
                    dto.AuthToken,
                    dto.AppUrl,
                    dto.MarketingMsg,
                    dto.AiApiKey,
                    dto.GrokApiKey,
                    dto.UseOpenAi ? 1 : 0,
                    dto.UseGrokAi ? 1 : 0);

                return Ok(new { Success = true, Message = "AI Settings saved successfully." });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "SaveAiSettings failed");
                return StatusCode(500, new { Success = false, Message = "Unable to complete company settings operation." });
            }
        }

        [HttpGet("ai-settings")]
        [CompanyOperation("GET", "ERPParameters")]
        public async Task<ActionResult<SaveAiSettingsDto>> GetAiSettings()
        {
            if (!CanManage) return Forbid();
            try
            {
                var db = new RawDatabase(OpenCompanyAsync);
                var result = await db.Database
                    .SqlQueryRaw<SaveAiSettingsDto>(@"
                        SELECT
                            accountSid AS AccountSid,
                            
                            appUrl AS AppUrl,
                            marketingMsg AS MarketingMsg,
                            
                            
                            useopenai AS UseOpenAi,
                            usegrokai AS UseGrokAi
                        FROM tbltwilioparameters
                        LIMIT 1")
                    .FirstOrDefaultAsync();

                if (result == null)
                    return NotFound();

                return Ok(result);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "GetAiSettings failed");
                return StatusCode(500, "Unable to complete company settings operation.");
            }
        }

        // Lightweight ADO.NET query facade. This avoids an Entity Framework dependency
        // while preserving the controller's existing query call structure.
        private sealed class RawDatabase
        {
            private readonly Func<Task<MySqlConnection>> _connectionFactory;

            public RawDatabase(Func<Task<MySqlConnection>> connectionFactory)
            {
                _connectionFactory = connectionFactory;
            }

            public RawDatabase Database => this;

            public RawQuery<T> SqlQueryRaw<T>(string sql, params object[] parameters)
                => new RawQuery<T>(_connectionFactory, sql, parameters);

            public async Task<int> ExecuteSqlRawAsync(string sql, params object[] parameters)
            {
                await using var connection = await _connectionFactory();

                var commandText = BindParameters(sql, parameters, out var values);
                await using var command = new MySqlCommand(commandText, connection);
                AddParameters(command, values);

                return await command.ExecuteNonQueryAsync();
            }
        }

        private sealed class RawQuery<T>
        {
            private readonly Func<Task<MySqlConnection>> _connectionFactory;
            private readonly string _sql;
            private readonly object[] _parameters;

            public RawQuery(Func<Task<MySqlConnection>> connectionFactory, string sql, object[] parameters)
            {
                _connectionFactory = connectionFactory;
                _sql = sql;
                _parameters = parameters ?? Array.Empty<object>();
            }

            public async Task<T> FirstOrDefaultAsync()
            {
                await using var connection = await _connectionFactory();

                var commandText = BindParameters(_sql, _parameters, out var values);
                await using var command = new MySqlCommand(commandText, connection);
                AddParameters(command, values);

                await using var reader = await command.ExecuteReaderAsync();
                if (!await reader.ReadAsync())
                    return default;

                return MapRow<T>(reader);
            }

            public async Task<List<T>> ToListAsync()
            {
                var results = new List<T>();

                await using var connection = await _connectionFactory();

                var commandText = BindParameters(_sql, _parameters, out var values);
                await using var command = new MySqlCommand(commandText, connection);
                AddParameters(command, values);

                await using var reader = await command.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                    results.Add(MapRow<T>(reader));

                return results;
            }
        }

        private static string BindParameters(string sql, object[] parameters, out object[] values)
        {
            // Do not capture the out parameter inside the Regex evaluator lambda.
            var parameterValues = parameters ?? Array.Empty<object>();
            values = parameterValues;

            return Regex.Replace(sql, @"\{(\d+)\}", match =>
            {
                var index = int.Parse(match.Groups[1].Value);
                if (index < 0 || index >= parameterValues.Length)
                    throw new ArgumentException($"SQL parameter index {{{index}}} has no supplied value.");

                return "@p" + index;
            });
        }

        private static void AddParameters(MySqlCommand command, object[] values)
        {
            for (var i = 0; i < values.Length; i++)
                command.Parameters.AddWithValue("@p" + i, values[i] ?? DBNull.Value);
        }

        private static T MapRow<T>(MySqlDataReader reader)
        {
            if (typeof(T) == typeof(byte[]))
            {
                if (reader.IsDBNull(0))
                    return default;

                return (T)(object)((byte[])reader.GetValue(0));
            }

            var instance = Activator.CreateInstance<T>();
            var properties = typeof(T).GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.CanWrite)
                .ToDictionary(p => p.Name, p => p, StringComparer.OrdinalIgnoreCase);

            for (var i = 0; i < reader.FieldCount; i++)
            {
                if (reader.IsDBNull(i))
                    continue;

                if (!properties.TryGetValue(reader.GetName(i), out var property))
                    continue;

                var targetType = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
                if (new[] { "password", "host", "database", "username", "exchange_rate_key", "AuthToken", "AiApiKey", "GrokApiKey", "DefSupervisorLogin" }.Contains(property.Name, StringComparer.OrdinalIgnoreCase))
                    continue;
                var rawValue = reader.GetValue(i);

                try
                {
                    object converted;
                    if (targetType == typeof(byte[]))
                        converted = (byte[])rawValue;
                    else if (targetType == typeof(bool))
                        converted = Convert.ToBoolean(rawValue);
                    else if (targetType.IsEnum)
                        converted = Enum.ToObject(targetType, rawValue);
                    else
                        converted = Convert.ChangeType(rawValue, targetType, System.Globalization.CultureInfo.InvariantCulture);

                    property.SetValue(instance, converted);
                }
                catch
                {
                    // Ignore values that cannot be mapped; leave the DTO property's default.
                }
            }

            return instance;
        }

    }
}
