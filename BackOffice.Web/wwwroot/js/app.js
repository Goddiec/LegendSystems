document.addEventListener("DOMContentLoaded", async () => {
    "use strict";
    const central = window.BackOfficeWorkspace?.enabled ? window.BackOfficeWorkspace : null;
    const company = central ? await central.mount() : null;
    if (central && !company) return;
    let companyLicence = company?.licence;
    let licenceNavigationPage;
    const moduleByMenu = {
        dashboards: "reporting", crm: "customers", inventory: "inventory", customers: "customers", suppliers: "suppliers",
        ledger: "accounting", sales: "customers", purchases: "suppliers", finance: "accounting", reports: "reporting",
        users: "core", settings: "core", humanresources: "core"
    };
    const pageModules = {
        "Bank Feeds": "bankfeeds",
        Dashboard: "core", "Dashboard Management": "reporting", "Treasury Dashboard": "treasury",
        "Procurement Dashboard": "procurement", "Container Planner": "procurement",
        "Manufacturing Dashboard": "manufacturing", "Manufacturing Production": "manufacturing",
        "Quality Control Management": "manufacturing", MRP: "manufacturing", "Recipe Items": "manufacturing", "BOM Items": "manufacturing",
        "ProductsDashboard": "inventory", "Products Dashboard": "inventory", "Inventory Dashboard": "inventory",
        "Sales Dashboard": "customers", "Finance Dashboard": "accounting", "CRM Dashboard": "customers", "HR Dashboard": "core",
        "Stock Transfers": "stores", "Stock Transfers Report": "stores", Store: "stores", Stores: "stores", ExportImport: "stores",
        "Financial Statements": "accounting", "POS": "pos", "Point of Sale": "pos", "CRM": "customers",
        "Accounts Receivable": "customers", "Accounts Payable": "suppliers", YearEnd: "accounting",
        "Job Card": "core", "Work Space": "core", Booking: "core", "Smart Workflow Automation": "ai",
        "My Profile": "core", CompanySettings: "core", "Company Settings": "core",
        "System Users": "core", "User Account": "core", "Roles & Permissions": "core", "Audit Trail": "core",
        Backup: "core", Employee: "core", "Payroll Management": "accounting", "Leave Management": "core", Leave: "core", "Self Service": "core",
        "AI": "ai", "AI Assistant": "ai", "WhatsApp": "whatsapp"
    };
    // Normalize the legacy Supplier Document Analysis menu key before permission checks.
    document.querySelectorAll("[data-page]").forEach(link => {
        if (link.dataset.page.trim() === "Supplier Document Analysis") {
            link.dataset.page = "Supplier Document Analysis";
        }
    });

    const historicalPages = new Set(["Financial Statements", "Trial Balance"]);
    const moduleAllowed = module => !companyLicence?.enforced || module === "core" ||
        (typeof module === "string" && Array.isArray(companyLicence.modules) && companyLicence.modules.includes(module));
    function licenceAllowsPage(page) {
        if (!companyLicence?.enforced) return true;
        if (companyLicence.restricted) return historicalPages.has(page);
        const links = [...document.querySelectorAll(".sidebar [data-page]")].filter(item => item.dataset.page === page);
        if (Object.hasOwn(pageModules, page)) return moduleAllowed(pageModules[page]);
        return links.some(link => moduleAllowed(moduleByMenu[link.closest(".menu-group")?.querySelector("[data-menu]")?.dataset.menu]));
    }

    // ==========================================
    // JWT AUTHENTICATION GATE
    // ==========================================
    const AUTH_KEYS = {
        token: "legend_systems_token",
        user: "legend_systems_user",
        permissions: "legend_systems_permissions",
        companyParameters: "legend_systems_company_parameters",
        companyDatabase: "legend_systems_company_database"
    };

    function decodeJwtPayload(token) {
        try {
            const part = token.split(".")[1];
            if (!part) return null;
            const base64 = part.replace(/-/g, "+").replace(/_/g, "/");
            const padded = base64 + "=".repeat((4 - base64.length % 4) % 4);
            return JSON.parse(decodeURIComponent(Array.from(atob(padded))
                .map(ch => "%" + ch.charCodeAt(0).toString(16).padStart(2, "0")).join("")));
        } catch {
            return null;
        }
    }

    const authToken = sessionStorage.getItem(AUTH_KEYS.token);
    const authUser = company ? {
        id: company.erpUserId, username: company.username, groupName: company.permissionGroup,
        stores: company.stores || []
    } : JSON.parse(sessionStorage.getItem(AUTH_KEYS.user) || "null");
    const authPermissions = company ? (company.permissions || {}) : JSON.parse(sessionStorage.getItem(AUTH_KEYS.permissions) || "{}");

    // Company parameters are loaded during login and kept only for this session.
    let companyParameters = {};
    try {
        companyParameters = JSON.parse(sessionStorage.getItem(AUTH_KEYS.companyParameters) || "{}") || {};
    } catch (error) {
        console.error("Could not read the session company parameters:", error);
        companyParameters = {};
    }

    if (company) companyParameters = company.settings || {};

    const jwtPayload = authToken ? decodeJwtPayload(authToken) : null;
    const tokenValid = !!(jwtPayload && jwtPayload.exp && jwtPayload.exp * 1000 > Date.now());

    if (!company && (!authToken || !tokenValid || !authUser)) {
        Object.values(AUTH_KEYS).forEach(key => sessionStorage.removeItem(key));
        const loginUrl = new URL("login.html", window.location.href);
        const requestedPage = new URL(window.location.href).searchParams.get("page");
        if (requestedPage) loginUrl.searchParams.set("returnPage", requestedPage);
        window.location.replace(loginUrl.toString());
        return;
    }

    // Restore the database selected on the login page and expose it globally.
    const selectedCompanyDatabase = company?.database ||
        sessionStorage.getItem(AUTH_KEYS.companyDatabase) ||
        localStorage.getItem(AUTH_KEYS.companyDatabase) ||
        "";

    if (!selectedCompanyDatabase || !/^[A-Za-z0-9_]+$/.test(selectedCompanyDatabase)) {
        Object.values(AUTH_KEYS).forEach(key => sessionStorage.removeItem(key));
        window.location.replace("login.html");
        return;
    }

    if (!company && typeof window.setSelectedCompany === "function") {
        window.setSelectedCompany(selectedCompanyDatabase);
    }

    // Make the signed-in identity, selected company and permissions available to the ERP UI.
    window.BackOfficeAuth = {
        token: company ? null : authToken,
        centralUserId: company?.centralUserId,
        companyId: company?.companyId,
        companyCode: company?.companyCode,
        user: authUser,
        permissions: authPermissions,
        parameters: companyParameters,
        companyDatabase: selectedCompanyDatabase,
        hasPermission(permission) {
            if (!permission) return true;

            const requested = String(permission).trim().toLowerCase();
            const key = Object.keys(authPermissions).find(
                name => String(name).trim().toLowerCase() === requested
            );

            // Missing or invalid permission values are denied by default.
            return key !== undefined && Number(authPermissions[key]) === 1;
        },
        logout() {
            if (central) return central.signOut();
            Object.values(AUTH_KEYS).forEach(key => sessionStorage.removeItem(key));
            window.BackOfficeParameters = {};
            window.location.replace("login.html");
        }
    };

    // Global access for the ERP shell and its same-origin module iframes.
    // Example: window.BackOfficeParameters.tax_rate
    window.BackOfficeParameters = companyParameters;

    // Case-insensitive parameter lookup so database column casing is not significant.
    window.getCompanyParameter = function (name, defaultValue = null) {
        if (!name) return defaultValue;

        const key = Object.keys(window.BackOfficeParameters || {}).find(
            item => String(item).toLowerCase() === String(name).toLowerCase()
        );

        return key === undefined || window.BackOfficeParameters[key] == null
            ? defaultValue
            : window.BackOfficeParameters[key];
    };

    // ==========================================
    // LOAD LOGGED-IN USER PROFILE IN HEADER
    // ==========================================

    async function loadHeaderProfile() {

        const profileButton = document.getElementById("profileBtn");
        const profileName = document.getElementById("headerProfileName");
        const profileEmail = document.getElementById("headerProfileEmail");
        const userRoleElement = document.getElementById("userRole");

        function getInitials(firstName, lastName, username) {

            const first = (firstName || "").trim();
            const last = (lastName || "").trim();

            if (first && last) {
                return (
                    first.charAt(0) + last.charAt(0)
                ).toUpperCase();
            }

            if (first) {
                const parts = first.split(/\s+/);

                if (parts.length > 1) {
                    return (
                        parts[0].charAt(0) +
                        parts[parts.length - 1].charAt(0)
                    ).toUpperCase();
                }

                return first.substring(0, 2).toUpperCase();
            }

            return (username || "U").substring(0, 2).toUpperCase();
        }

        try {

            const response = await window.backOfficeFetch(
                window.apiUrl("api/profile/me"),
                {
                    method: "GET",
                    headers: window.getApiHeaders()
                }
            );

            if (!response.ok) {
                throw new Error(`Profile API returned HTTP ${response.status}`);
            }

            const result = await response.json();

            const profile = result.data ?? result;

            const firstName = profile.firstName || "";
            const lastName = profile.lastName || "";
            const username = profile.username || "";

            const fullName =
                [firstName, lastName]
                    .filter(Boolean)
                    .join(" ") || username || "User";

            const initials = getInitials(
                firstName,
                lastName,
                username
            );

            if (profileButton) {
                profileButton.textContent = initials;
                profileButton.setAttribute(
                    "aria-label",
                    `Signed in as ${fullName}`
                );
            }

            if (profileName) {
                profileName.textContent = fullName;
            }

            if (profileEmail) {
                profileEmail.textContent = profile.email || "";
            }

            if (userRoleElement && profile.role) {
                userRoleElement.textContent = profile.role;
            }

            console.log("Header profile loaded:", profile);

        } catch (error) {

            console.error("Could not load header profile:", error);

            // Fallback to the authenticated user information.
            const user = window.BackOfficeAuth.user || {};

            const firstName = user.firstName || "";
            const lastName = user.lastName || "";
            const username = user.username || user.userName || "";

            const fullName =
                [firstName, lastName]
                    .filter(Boolean)
                    .join(" ") || username || "User";

            if (profileButton) {
                profileButton.textContent = getInitials(
                    firstName,
                    lastName,
                    username
                );
            }

            if (profileName) {
                profileName.textContent = fullName;
            }

            if (profileEmail) {
                profileEmail.textContent = user.email || "";
            }
        }
    }

    if (company) {
        document.getElementById("companyName").textContent = company.company;
        document.getElementById("headerProfileName").textContent = company.username;
        document.getElementById("userRole").textContent = company.permissionGroup;
        document.getElementById("profileBtn").textContent = company.username.slice(0, 2).toUpperCase();
    } else {
        loadHeaderProfile();
    }

    // ==========================================
    // BACKOFFICE ERP - INITIALIZATION
    // ==========================================

    const sidebar = document.getElementById("sidebar");
    const sidebarToggle = document.getElementById("sidebarToggle");
    const dashboard = document.getElementById("dashboardPage");
    const modulePage = document.getElementById("modulePage");
    // Select the dashboard using the logged-in user's ERPFinancialDash permission.
    // Permission value 1 opens the financial dashboard; 0 or missing opens the normal dashboard.
    function getDashboardPageUrl() {
        const permissions = window.BackOfficeAuth?.permissions || {};
        const permissionKey = Object.keys(permissions).find(
            key => String(key).trim().toLowerCase() === "erpfinancialdash"
        );

        const hasFinancialDashboard =
            permissionKey !== undefined && Number(permissions[permissionKey]) === 1;

        return hasFinancialDashboard
            ? "dashboardnormal.html"
            : "dashboardnormal.html";
    }

    const STORE_PERFORMANCE_PAGE_URL = "store-performance.html";
    const MAIN_DASHBOARD_PAGE_URL = "dashboard.html";
    const PRODUCTS_DASHBOARD_PAGE_URL = "products-dashboard.html";
    const SALES_DASHBOARD_PAGE_URL = "store-performance.html";
    const STORE_PAGE_URL = "store.html";
    const PROCESS_CUSTOMER_PAGE_URL = "processcustomer.html";
    const PROCESS_SUPPLIER_PAGE_URL = "processsupplier.html";
    const PROCESS_CASHBOOK_PAGE_URL = "cashbook.html";
    const COMPANY_SETTINGS_PAGE_URL = "companysettings.html";
    const PROFILE_PAGE_URL = "profile.html";
    const USER_GROUP_PAGE_URL = "usergroups.html";
    const USER_ACCOUNT_PAGE_URL = "useraccount.html";
    const STOCK_ADJUST_PAGE_URL = "stockadjustment.html";
    const IBT_PAGE_URL = "ibt.html";
    const CUSTOMER_PRICE_PAGE_URL = "customerprice.html";
    const GENERAL_LEDGER_PAGE_URL = "generalledger.html";
    const BACKUP_PAGE_URL = "database_backup_restore.html";
    const FINANCIAL_STATEMENT_PAGE_URL = "financialstatements.html";
    const WAREHOUSE_PAGE_URL = "warehouses.html";
    const QUALITY_CONTROL_PAGE_URL = "qualitycontrol.html";
    const SMART_WORKFLOW_PAGE_URL = "smartworkflow.html";
    const CONTAINER_PLANNER_PAGE_URL = "containerplanner.html";
    const MRP_PAGE_URL = "mrp.html";
    const MANU_PAGE_URL = "manufacturingproductionplanning.html";
    const ACCOUNT_RECEIVABLE_PAGE_URL = "accountsreceivable.html";
    const CREATE_COMPANY_PAGE_URL = "create_company.html";
    const CRM_PAGE_URL = "crm.html";
    const YEAR_END_PAGE_URL = "yearend.html";
    const PAYROLL_PAGE_URL = "payroll.html?v=20261115-payroll-script-fix";
    const APPROVAL_CENTER_PAGE_URL = "approvalcenter.html";
    const EMP_MAN_PAGE_URL = "employeemanagement.html";
    const EMP_SELF_SERVICE_PAGE_URL = "employeeselfservice.html";
    const WORK_SPACE_PAGE_URL = "salesworkspace.html";
    const BOOKING_PAGE_URL = "booking.html";
    const LEAVE_PAGE_URL = "leavemanagement.html";
    // The customer maintenance page is a separate HTML file.
    // Keep it in the same folder as index.html.
    const CUSTOMER_PAGE_URL = "customer.html";
    const SUPPLIER_PAGE_URL = "supplier.html";
    const PRODUCT_PAGE_URL = "product.html";
    const DASHBOARD_MANAGEMENT_PAGE_URL = "dashboard-management.html";
    const LEDGER_PAGE_URL = "ledger.html";
    const SALESMAN_PAGE_URL = "salesman.html";
    const ITEMCAT_PAGE_URL = "inventorycategory.html";
    const ITEMCAT2_PAGE_URL = "inventorycategory2.html";
    const ITEMCAT3_PAGE_URL = "inventorycategory3.html";
    const ITEMCAT4_PAGE_URL = "inventorycategory4.html";
    const CUSCAT_PAGE_URL = "customercategory.html";
    const SUPCAT_PAGE_URL = "suppliercategory.html";
    const JOB_CARD_PAGE_URL = "jobcard_register.html";
    const JORNAL_ENRTY_PAGE_URL = "journalentry.html";
    const ACC_PAYABLE_PAGE_URL = "accountspayable.html";
    const REPORTS_PAGE_URL = "reports.html";
    const DATA_IMPORT_EXPORT_PAGE_URL = "data-import-export.html";

    const REPORT_CUSTOMER_DOCS_PAGE_URL = "reportSelect/customer_doc.html";
    const REPORT_SALES_JOURNALS_PAGE_URL = "reportSelect/sales_journals.html";
    const REPORT_SALES_BY_ITEM_PAGE_URL = "reportSelect/sales_by_item.html";
    const REPORT_TRIAL_BALANCE_PAGE_URL = "reportSelect/trial_balance.html";
    const REPORT_INCOME_STATEMENT_PAGE_URL = "reportSelect/income_statement.html";
    const REPORT_BALANCE_SHEET_PAGE_URL = "reportSelect/balance_sheet.html";
    const REPORT_CASH_MOVEMENT_PAGE_URL = "reportSelect/cash_movement.html";
    const REPORT_SALES_BY_CATEGORY_GP_PAGE_URL = "reportSelect/sales_by_category_gp.html";
    const REPORT_SALES_BY_SALES_REP_PAGE_URL = "reportSelect/sales_by_sales_rep.html";
    const REPORT_SALES_BY_CASHIER_PAGE_URL = "reportSelect/sales_by_cashier.html";
    const REPORT_SALES_BY_CUSTOMER_PAGE_URL = "reportSelect/sales_by_customer.html";
    const REPORT_DETAILED_LEDGER_BY_CUSTOMER_PAGE_URL = "reportSelect/detailed_ledger_by_customer.html";
    const REPORT_CUSTOMER_BALANCE_PAGE_URL = "reportSelect/customer_balance.html";
    const REPORT_QUOTE_SUMMARY_PAGE_URL = "reportSelect/quotation_summary.html";
    const REPORT_QUOTE_BY_ITEM_PAGE_URL = "reportSelect/quotation_byitem.html";
    const REPORT_CUSTOMER_STATEMENT_PAGE_URL = "reportSelect/customer_monthly_statement.html";
    const REPORT_CUSTOMER_AGE_PAGE_URL = "reportSelect/customer_age_analysis.html";
    const REPORT_SALES_BY_ITEM_SALES_REP_PAGE_URL = "reportSelect/sales_by_item_sales_rep.html";
    const REPORT_CUSTOMER_LISTING_REP_PAGE_URL = "reportSelect/customer_listing.html";
    const REPORT_CUSTOMER_CAT_LISTING_REP_PAGE_URL = "reportSelect/customer_listing_by_category.html";
    const REPORT_CUSTOMER_CREDIT_LIMIT_REP_PAGE_URL = "reportSelect/customer_credit_limit.html";
    const REPORT_DETAILED_LEDGER_PAGE_URL = "reportSelect/detailed_ledger.html";
    const REPORT_CASHBOOK_SELECT_PAGE_URL = "reportSelect/cashbookSelect.html";
    const REPORT_LEDGER_ACC_BAL_PAGE_URL = "reportSelect/ledger_account_balances.html";
    const REPORT_LEDGER_ACC_LIST_PAGE_URL = "reportSelect/account_listing.html";
    const REPORT_LEDGER_CAT_LIST_PAGE_URL = "reportSelect/ledger_category_list.html";
    const REPORT_TAX_REPORT_PAGE_URL = "reportSelect/tax_report_select.html";
    const REPORT_SUPPLIER_DOC_PAGE_URL = "reportSelect/supplier_doc.html";
    const REPORT_SUPPLIER_DOC_SUMMARY_PAGE_URL = "reportSelect/supplier_document_summary.html";
    const REPORT_SUPPLIER_PUR_JOURNAL_PAGE_URL = "reportSelect/supplier_purchases_journal.html";
    const REPORT_SUPPLIER_DETAILED_LEDGER_PAGE_URL = "reportSelect/supplier_detailed_ledger.html";
    const REPORT_SUPPLIER_BALANCES_PAGE_URL = "reportSelect/supplier_balances.html";
    const REPORT_SUPPLIER_REMITTENCE_PAGE_URL = "reportSelect/supplier_remittance.html";
    const REPORT_SUPPLIER_AGE_PAGE_URL = "reportSelect/supplier_age.html";
    const REPORT_SUPPLIER_LIST_PAGE_URL = "reportSelect/supplier_listing.html";
    const REPORT_SUPPLIER_CAT_LIST_PAGE_URL = "reportSelect/supplier_category_list.html";
    const REPORT_TRANS_SUMMARY_PAGE_URL = "reportSelect/transaction_summary.html";
    const REPORT_RETURNED_ITEMS_PAGE_URL = "reportSelect/returned_items.html";
    const REPORT_DAY_END_PAGE_URL = "reportSelect/day_end.html";
    const REPORT_TRANS_AUDIT_TRIAL_PAGE_URL = "reportSelect/transaction_audit_trial.html";
    const REPORT_TRANS_EXCLUSIVE_SALES_PAGE_URL = "reportSelect/exclusive_sale_after_discount.html";
    const REPORT_DAILY_TURNOVER_LISTING_PAGE_URL = "reportSelect/daily_turnover_listing.html";
    const REPORT_ACTIVITY_SUMMARY_PAGE_URL = "reportSelect/inv_activity_summary.html";
    const REPORT_INV_ITEM_ORDER_PAGE_URL = "reportSelect/inv_item_order.html";
    const REPORT_YTD_MONTHLY_TURNOVER_PAGE_URL = "reportSelect/selectYTDsales.html";
    const REPORT_YTD_DAILY_TURNOVER_PAGE_URL = "reportSelect/selectYTDTurnover.html";
    const REPORT_TRANS_SUMMARY_BY_CUSTOMER_PAGE_URL = "reportSelect/transaction_summary_by_customer_pos.html";
    const REPORT_LINE_DISCOUNT_PAGE_URL = "reportSelect/line_discount.html";
    const REPORT_DAILY_TURNOVER_MONTHLY_PAGE_URL = "reportSelect/monthly_turnover_listing.html";
    const REPORT_USER_LISTING_PAGE_URL = "reportSelect/user_listing.html";
    const REPORT_PAYOUT_SUMMARY_PAGE_URL = "reportSelect/payout_summary.html";
    const REPORT_CASHUP_SUMMARY_PAGE_URL = "reportSelect/cashup_summary.html";
    const REPORT_ITEM_SEQUENCE_PAGE_URL = "reportSelect/inv_item_squence.html";
    const REPORT_ITEM_CHRONOLOGY_PAGE_URL = "reportSelect/inv_item_chronology.html";
    const REPORT_ITEM_STOCK_ON_HAND_PAGE_URL = "reportSelect/inv_stock_on_hand.html";
    const REPORT_INVENTORY_VALUATION_PAGE_URL = "reportSelect/inv_inventoty_valuation.html";
    const REPORT_ITEM_LISTING_PAGE_URL = "reportSelect/inv_item_listing.html";
    const REPORT_IBT_PAGE_URL = "reportSelect/inv_inventory_ibt.html";
    const REPORT_STOCK_VARIANCE_PAGE_URL = "reportSelect/inv_stock_variance.html";
    const REPORT_SLOW_MOVING_PAGE_URL = "reportSelect/inv_slow_moving.html";

    // Map the sidebar report names to report definitions handled by the shared viewer page.
    const REPORT_DEFINITIONS = {
        "User Listing": "UsersReport"
    };

    const CUSTOMER_TRANSACTION_TYPES = {

        "Quotations": "Quotation",
        "Quotation": "Quotation",

        "SalesOrders": "Sales Order",
        "Sales Orders": "Sales Order",
        "SalesOrder": "Sales Order",
        "Sales Order": "Sales Order",

        "Invoices": "Tax Invoice",
        "TaxInvoices": "Tax Invoice",
        "Tax Invoice": "Tax Invoice",

        "CreditNotes": "Credit Note",
        "Credit Notes": "Credit Note",
        "CreditNote": "Credit Note",
        "Credit Note": "Credit Note"//,

        //"DeliveryNotes": "Delivery Note",
        //"Delivery Notes": "Delivery Note",
        //"DeliveryNote": "Delivery Note",
        //"Delivery Note": "Delivery Note"
    };

    const SUPPLIER_TRANSACTION_TYPES = {
        // Purchasing
        "Purchase Orders": "Purchase Order",
        "PurchaseOrders": "Purchase Order",
        "PurchaseOrder": "Purchase Order",
        "Purchase Order": "Purchase Order",

        // Goods received
        "Goods Received": "Goods Received Voucher",
        "GoodsReceived": "Goods Received Voucher",
        "Goods Received Voucher": "Goods Received Voucher",
        "GoodsReceivedVoucher": "Goods Received Voucher",
        "GRV": "Goods Received Voucher",

        //// Supplier quotations
        //"Quotations": "Quotation",
        //"Quotation": "Quotation",
        //"Supplier Quotations": "Quotation",
        //"Supplier Quotation": "Quotation",

        // Supplier invoices
        "Purchase Invoices": "Supplier Invoice",
        "PurchaseInvoices": "Supplier Invoice",
        "Invoices": "Supplier Invoice",
        "Supplier Invoices": "Supplier Invoice",
        "SupplierInvoices": "Supplier Invoice",
        "SupplierInvoice": "Supplier Invoice",
        "Supplier Invoice": "Supplier Invoice",

        // Purchase returns / supplier credit notes
        "Purchase Returns": "Supplier Credit Note",
        "PurchaseReturns": "Supplier Credit Note",
        "CreditNotes": "Supplier Credit Note",
        "Credit Notes": "Supplier Credit Note",
        "CreditNote": "Supplier Credit Note",
        "Credit Note": "Supplier Credit Note",
        "Supplier Credit Notes": "Supplier Credit Note",
        "SupplierCreditNotes": "Supplier Credit Note",
        "Supplier Credit Note": "Supplier Credit Note"
    };

    // ==========================================
    // MOBILE SIDEBAR
    // ==========================================

    if (sidebar && sidebarToggle) {
        sidebarToggle.addEventListener("click", () => {
            sidebar.classList.toggle("mobile-open");
        });
    }

    // ==========================================
    // SIDEBAR DROPDOWN MENUS
    // ==========================================

    function closeAllMenus(exceptGroup = null) {
        document.querySelectorAll(".menu-group").forEach(group => {
            if (group === exceptGroup) return;

            group.classList.remove("open");

            const button = group.querySelector(".menu-toggle");
            const submenu = group.querySelector(".submenu");

            if (button) {
                button.classList.remove("open");
                button.setAttribute("aria-expanded", "false");
            }

            if (submenu) submenu.classList.remove("open");
        });
    }

    // ERPFinancialDash controls whether the Dashboards menu can be expanded.
    // A missing permission is treated the same as permission value 0.
    function canExpandDashboards() {
        const permissions = window.BackOfficeAuth?.permissions || {};
        const key = Object.keys(permissions).find(
            name => String(name).trim().toLowerCase() === "erpfinancialdash"
        );
        return key !== undefined && Number(permissions[key]) === 1;
    }

    function applyDashboardMenuPermission() {
        const dashboardSubmenu = document.getElementById("dashboards");
        const dashboardGroup = dashboardSubmenu?.closest(".menu-group");
        const dashboardButton = dashboardGroup?.querySelector('.menu-toggle[data-menu="dashboards"]');
        const dashboardArrow = dashboardButton?.querySelector(".menu-arrow");

        if (!dashboardButton || !dashboardSubmenu) return;

        const allowed = canExpandDashboards();

        // Keep the Dashboard row visible for everyone. Users without
        // ERPFinancialDash get a direct link to the standard dashboard.
        dashboardGroup.hidden = false;
        dashboardGroup.style.removeProperty("display");

        dashboardButton.disabled = false;
        dashboardButton.removeAttribute("aria-disabled");
        dashboardButton.setAttribute("aria-expanded", "false");
        dashboardButton.title = allowed
            ? "Expand dashboards"
            : "Open standard dashboard";

        // Only users with ERPFinancialDash see the expand arrow/submenu.
        if (dashboardArrow) dashboardArrow.hidden = !allowed;

        dashboardGroup.classList.remove("open");
        dashboardButton.classList.remove("open");
        dashboardSubmenu.classList.remove("open");
        dashboardSubmenu.hidden = !allowed;
        dashboardSubmenu.style.removeProperty("display");
        dashboardButton.classList.remove("permission-disabled");
    }

    // Event delegation ensures all menu buttons work consistently.
    document.addEventListener("click", event => {
        const menuButton = event.target.closest(".menu-toggle");
        if (!menuButton) return;
        if (menuButton.disabled || menuButton.getAttribute("aria-disabled") === "true") {
            event.preventDefault();
            event.stopPropagation();
            return;
        }

        // Without ERPFinancialDash, clicking the Dashboards row opens the
        // standard dashboard instead of trying to expand a restricted submenu.
        if (menuButton.dataset.menu === "dashboards" && !canExpandDashboards()) {
            event.preventDefault();
            event.stopPropagation();

            // The Dashboard row behaves as a normal navigation link when
            // the user does not have permission to expand the dashboards.
            navigateToPage("Dashboard");
            applyDashboardMenuPermission();
            return;
        }

        event.preventDefault();
        event.stopPropagation();

        const group = menuButton.closest(".menu-group");
        const submenu = group?.querySelector(".submenu");

        if (!group || !submenu) {
            console.error("Menu group or submenu is missing.", menuButton);
            return;
        }

        const willOpen = !group.classList.contains("open");
        closeAllMenus(group);

        group.classList.toggle("open", willOpen);
        menuButton.classList.toggle("open", willOpen);
        submenu.classList.toggle("open", willOpen);
        menuButton.setAttribute("aria-expanded", String(willOpen));
    });

    // ==========================================
    // PAGE DISPLAY
    // ==========================================

    function showDashboard() {
        showModulePage(
            getDashboardPageUrl(),
            "dashboardPageFrame",
            "Executive Dashboard"
        );
    }

    // ==========================================
    // LOAD CUSTOMER / SUPPLIER HTML MODULES
    // ==========================================

    function showModulePage(pageUrl, frameId, pageTitle) {

        if (!modulePage) {
            console.error("The #modulePage element is missing from index.html.");
            return;
        }

        if (dashboard) {
            dashboard.hidden = true;
            dashboard.style.display = "none";
        }

        modulePage.hidden = false;

        Object.assign(modulePage.style, {
            display: "block",
            width: "100%",
            height: "calc(100vh - 170px)",
            minHeight: "0",
            padding: "0",
            margin: "0",
            overflow: "hidden"
        });

        let frame = modulePage.querySelector("iframe");

        if (!frame || frame.id !== frameId) {

            modulePage.innerHTML = "";

            frame = document.createElement("iframe");

            frame.id = frameId;
            frame.title = pageTitle;
            frame.loading = "eager";

            frame.setAttribute(
                "allow",
                "clipboard-read; clipboard-write"
            );

            Object.assign(frame.style, {
                display: "block",
                width: "100%",
                height: "100%",
                minHeight: "0",
                border: "0",
                borderRadius: "14px",
                background: "#eef0e9"
            });

            modulePage.appendChild(frame);
        }

        // Update the existing iframe when changing transaction type.
        if (frame.getAttribute("src") !== pageUrl) {
            frame.src = pageUrl;
        }

        frame.title = pageTitle;
    }

    // ==========================================
    // INVENTORY CATEGORY - MODAL (ShowDialog)
    // ==========================================
    const inventoryCategoryDialog = document.getElementById("inventoryCategoryDialog");
    const inventoryCategoryDialogFrame = document.getElementById("inventoryCategoryDialogFrame");
    const INVENTORY_CATEGORY_MODAL_URL = ITEMCAT_PAGE_URL;

    function showInventoryCategoryDialog() {
        if (!inventoryCategoryDialog || !inventoryCategoryDialogFrame) {
            console.error("Inventory Category dialog elements are missing from index.html.");
            alert("Unable to open Inventory Category. The dialog is missing from index.html.");
            return;
        }

        // Load the page only when needed or when its URL has changed.
        const currentSrc = inventoryCategoryDialogFrame.getAttribute("src");
        if (!currentSrc || currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !==
            new URL(INVENTORY_CATEGORY_MODAL_URL, window.location.href).pathname) {
            inventoryCategoryDialogFrame.src = INVENTORY_CATEGORY_MODAL_URL;
        }

        if (!inventoryCategoryDialog.open) {
            inventoryCategoryDialog.showModal();
        }
    }

    // Receive the close request from inventorycategory.html running in the iframe.
    window.addEventListener("message", event => {
        if (event.origin !== window.location.origin) return;

        const data = event.data;
        if (!data || data.type !== "BACKOFFICE_CLOSE_MODAL" ||
            data.modal !== "inventorycategory") return;

        if (inventoryCategoryDialog?.open) {
            inventoryCategoryDialog.close();
        }
    });

    // Clicking the backdrop closes the modal, like dismissing a dialog.
    if (inventoryCategoryDialog) {
        inventoryCategoryDialog.addEventListener("click", event => {
            if (event.target === inventoryCategoryDialog) {
                inventoryCategoryDialog.close();
            }
        });
    }

    const inventoryCategoryDialog2 = document.getElementById("inventoryCategoryDialog2");
    const inventoryCategoryDialogFrame2 = document.getElementById("inventoryCategoryDialogFrame2");
    const INVENTORY_CATEGORY2_MODAL_URL = ITEMCAT2_PAGE_URL;

    function showInventoryCategoryDialog2() {
        if (!inventoryCategoryDialog2 || !inventoryCategoryDialogFrame2) {
            console.error("Inventory Category dialog elements are missing from index.html.");
            alert("Unable to open Inventory Category. The dialog is missing from index.html.");
            return;
        }

        // Load the page only when needed or when its URL has changed.
        const currentSrc = inventoryCategoryDialogFrame2.getAttribute("src");
        if (!currentSrc || currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !==
            new URL(INVENTORY_CATEGORY2_MODAL_URL, window.location.href).pathname) {
            inventoryCategoryDialogFrame2.src = INVENTORY_CATEGORY2_MODAL_URL;
        }

        if (!inventoryCategoryDialog2.open) {
            inventoryCategoryDialog2.showModal();
        }
    }

    // Receive the close request from inventorycategory.html running in the iframe.
    window.addEventListener("message", event => {
        if (event.origin !== window.location.origin) return;

        const data = event.data;
        if (!data || data.type !== "BACKOFFICE_CLOSE_MODAL" ||
            data.modal !== "inventorycategory2") return;

        if (inventoryCategoryDialog2?.open) {
            inventoryCategoryDialog2.close();
        }
    });

    // Clicking the backdrop closes the modal, like dismissing a dialog.
    if (inventoryCategoryDialog2) {
        inventoryCategoryDialog2.addEventListener("click", event => {
            if (event.target === inventoryCategoryDialog2) {
                inventoryCategoryDialog2.close();
            }
        });
    }

    const inventoryCategoryDialog3 = document.getElementById("inventoryCategoryDialog3");
    const inventoryCategoryDialogFrame3 = document.getElementById("inventoryCategoryDialogFrame3");
    const INVENTORY_CATEGORY3_MODAL_URL = ITEMCAT3_PAGE_URL;

    function showInventoryCategoryDialog3() {
        if (!inventoryCategoryDialog3 || !inventoryCategoryDialogFrame3) {
            console.error("Inventory Category dialog elements are missing from index.html.");
            alert("Unable to open Inventory Category. The dialog is missing from index.html.");
            return;
        }

        // Load the page only when needed or when its URL has changed.
        const currentSrc = inventoryCategoryDialogFrame3.getAttribute("src");
        if (!currentSrc || currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !==
            new URL(INVENTORY_CATEGORY3_MODAL_URL, window.location.href).pathname) {
            inventoryCategoryDialogFrame3.src = INVENTORY_CATEGORY3_MODAL_URL;
        }

        if (!inventoryCategoryDialog3.open) {
            inventoryCategoryDialog3.showModal();
        }
    }

    // Receive the close request from inventorycategory.html running in the iframe.
    window.addEventListener("message", event => {
        if (event.origin !== window.location.origin) return;

        const data = event.data;
        if (!data || data.type !== "BACKOFFICE_CLOSE_MODAL" ||
            data.modal !== "inventorycategory3") return;

        if (inventoryCategoryDialog3?.open) {
            inventoryCategoryDialog3.close();
        }
    });

    // Clicking the backdrop closes the modal, like dismissing a dialog.
    if (inventoryCategoryDialog3) {
        inventoryCategoryDialog3.addEventListener("click", event => {
            if (event.target === inventoryCategoryDialog3) {
                inventoryCategoryDialog3.close();
            }
        });
    }

    const inventoryCategoryDialog4 = document.getElementById("inventoryCategoryDialog4");
    const inventoryCategoryDialogFrame4 = document.getElementById("inventoryCategoryDialogFrame4");
    const INVENTORY_CATEGORY4_MODAL_URL = ITEMCAT4_PAGE_URL;

    function showInventoryCategoryDialog4() {
        if (!inventoryCategoryDialog4 || !inventoryCategoryDialogFrame4) {
            console.error("Inventory Category dialog elements are missing from index.html.");
            alert("Unable to open Inventory Category. The dialog is missing from index.html.");
            return;
        }

        // Load the page only when needed or when its URL has changed.
        const currentSrc = inventoryCategoryDialogFrame4.getAttribute("src");
        if (!currentSrc || currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !==
            new URL(INVENTORY_CATEGORY4_MODAL_URL, window.location.href).pathname) {
            inventoryCategoryDialogFrame4.src = INVENTORY_CATEGORY4_MODAL_URL;
        }

        if (!inventoryCategoryDialog4.open) {
            inventoryCategoryDialog4.showModal();
        }
    }

    // Receive the close request from inventorycategory.html running in the iframe.
    window.addEventListener("message", event => {
        if (event.origin !== window.location.origin) return;

        const data = event.data;
        if (!data || data.type !== "BACKOFFICE_CLOSE_MODAL" ||
            data.modal !== "inventorycategory4") return;

        if (inventoryCategoryDialog4?.open) {
            inventoryCategoryDialog4.close();
        }
    });

    // Clicking the backdrop closes the modal, like dismissing a dialog.
    if (inventoryCategoryDialog4) {
        inventoryCategoryDialog4.addEventListener("click", event => {
            if (event.target === inventoryCategoryDialog4) {
                inventoryCategoryDialog4.close();
            }
        });
    }

    // ==========================================
    // CUSTOMER DOCUMENTS - MODAL
    // ==========================================
    const customerDocumentsDialog = document.getElementById("customerDocumentsDialog");
    const customerDocumentsDialogFrame = document.getElementById("customerDocumentsDialogFrame");

    // Sales Journals uses its own dialog and iframe.
    const salesJournalsDialog = document.getElementById("salesJournalsDialog");
    const salesJournalsDialogFrame = document.getElementById("salesJournalsDialogFrame");

    // Sales by item.
    const salesByItemDialog = document.getElementById("salesByItemDialog");
    const salesByItemDialogFrame = document.getElementById("salesByItemDialogFrame");

    // Trial balance.
    const trialBalanceDialog = document.getElementById("trialBalanceDialog");
    const trialBalanceDialogFrame = document.getElementById("trialBalanceDialogFrame");

    // Income Statement.
    const incomeStatementDialog = document.getElementById("incomeStatementDialog");
    const incomeStatementDialogFrame = document.getElementById("incomeStatementDialogFrame");

    // Balance Sheet.
    const balanceSheetDialog = document.getElementById("balanceSheetDialog");
    const balanceSheetDialogFrame = document.getElementById("balanceSheetDialogFrame");

    // Balance Sheet.
    const cashMovementDialog = document.getElementById("cashMovementDialog");
    const cashMovementDialogFrame = document.getElementById("cashMovementDialogFrame");

    // Sales By Category GP.
    const salesByCategoryGPDialog = document.getElementById("salesByCategoryGPDialog");
    const salesByCategoryGPDialogFrame = document.getElementById("salesByCategoryGPDialogFrame");

    // Sales By Cashier
    const salesByCashierDialog = document.getElementById("salesByCashierDialog");
    const salesByCashierDialogFrame = document.getElementById("salesByCashierDialogFrame");

    // Detailed ledger by customer
    const detailedLedgerByCustomerDialog = document.getElementById("detailedLedgerByCustomerDialog");
    const detailedLedgerByCustomerDialogFrame = document.getElementById("detailedLedgerByCustomerDialogFrame");

    // customer balances
    const customerBalanceDialog = document.getElementById("customerBalanceDialog");
    const customerBalanceDialogFrame = document.getElementById("customerBalanceDialogFrame");

    // customer balances
    const quoteSummaryDialog = document.getElementById("quoteSummaryDialog");
    const quoteSummaryDialogFrame = document.getElementById("quoteSummaryDialogFrame");

    // customer balances
    const quoteByItemDialog = document.getElementById("quoteByItemDialog");
    const quoteByItemDialogFrame = document.getElementById("quoteByItemDialogFrame");

    // customer balances
    const customerMonthlyStatementDialog = document.getElementById("customerMonthlyStatementDialog");
    const customerMonthlyStatementDialogFrame = document.getElementById("customerMonthlyStatementDialogFrame");

    // customer balances
    const customerAgeAnalysisDialog = document.getElementById("customerAgeAnalysisDialog");
    const customerAgeAnalysisDialogFrame = document.getElementById("customerAgeAnalysisDialogFrame");

    // Sales By Item Sales Rep
    const salesByItemSalesRepDialog = document.getElementById("salesByItemSalesRepDialog");
    const salesByItemSalesRepDialogFrame = document.getElementById("salesByItemSalesRepDialogFrame");

    // Sales By Item Sales Rep
    const customerListingDialog = document.getElementById("customerListingDialog");
    const customerListingDialogFrame = document.getElementById("customerListingDialogFrame");

    // customer category list
    const customerCategoryListDialog = document.getElementById("customerCategoryListDialog");
    const customerCategoryListDialogFrame = document.getElementById("customerCategoryListDialogFrame");

    // customer category list
    const customerCreditLimitDialog = document.getElementById("customerCreditLimitDialog");
    const customerCreditLimitDialogFrame = document.getElementById("customerCreditLimitDialogFrame");

    // detailed ledger by customer
    const detailedLedgerDialog = document.getElementById("detailedLedgerDialog");
    const detailedLedgerDialogFrame = document.getElementById("detailedLedgerDialogFrame");

    // detailed ledger by customer
    const cashBookSelectDialog = document.getElementById("cashBookSelectDialog");
    const cashBookSelectDialogFrame = document.getElementById("cashBookSelectDialogFrame");

    // ledger account balances
    const ledgerAccountBalanceDialog = document.getElementById("ledgerAccountBalanceDialog");
    const ledgerAccountBalanceDialogFrame = document.getElementById("ledgerAccountBalanceDialogFrame");

    // ledger account listing
    const ledgerAccountListingDialog = document.getElementById("ledgerAccountListingDialog");
    const ledgerAccountListingDialogFrame = document.getElementById("ledgerAccountListingDialogFrame");

    // ledger account category
    const ledgerCatListingDialog = document.getElementById("ledgerCatListingDialog");
    const ledgerCatListingDialogFrame = document.getElementById("ledgerCatListingDialogFrame");

    // tax report
    const taxReportDialog = document.getElementById("taxReportDialog");
    const taxReportDialogFrame = document.getElementById("taxReportDialogFrame");

    // supplier documents
    const supplierDocumentDialog = document.getElementById("supplierDocumentDialog");
    const supplierDocumentDialogFrame = document.getElementById("supplierDocumentDialogFrame");

    // supplier documents list
    const supplierDocumentSummaryDialog = document.getElementById("supplierDocumentSummaryDialog");
    const supplierDocumentSummaryDialogFrame = document.getElementById("supplierDocumentSummaryDialogFrame");

    // supplier purchases journal
    const supplierPurchasesJournalDialog = document.getElementById("supplierPurchasesJournalDialog");
    const supplierPurchasesJournalDialogFrame = document.getElementById("supplierPurchasesJournalDialogFrame");

    // supplier detailed ledger
    const supplierDetailedLedgerDialog = document.getElementById("supplierDetailedLedgerDialog");
    const supplierDetailedLedgerDialogFrame = document.getElementById("supplierDetailedLedgerDialogFrame");

    // supplier balances
    const supplierBalancesDialog = document.getElementById("supplierBalancesDialog");
    const supplierBalancesDialogFrame = document.getElementById("supplierBalancesDialogFrame");

    // supplier remittance
    const supplierRemittanceDialog = document.getElementById("supplierRemittanceDialog");
    const supplierRemittanceDialogFrame = document.getElementById("supplierRemittanceDialogFrame");

    // supplier age
    const supplierAgeDialog = document.getElementById("supplierAgeDialog");
    const supplierAgeDialogFrame = document.getElementById("supplierAgeDialogFrame");

    // supplier list accounts
    const supplierListDialog = document.getElementById("supplierListDialog");
    const supplierListDialogFrame = document.getElementById("supplierListDialogFrame");

    // supplier category list
    const supplierCatListDialog = document.getElementById("supplierCatListDialog");
    const supplierCatListDialogFrame = document.getElementById("supplierCatListDialogFrame");

    // transaction summary
    const transactionSummaryDialog = document.getElementById("transactionSummaryDialog");
    const transactionSummaryDialogFrame = document.getElementById("transactionSummaryDialogFrame");

    // returned items
    const returnedItemsDialog = document.getElementById("returnedItemsDialog");
    const returnedItemsDialogFrame = document.getElementById("returnedItemsDialogFrame");

    // day end
    const dayEndDialog = document.getElementById("dayEndDialog");
    const dayEndDialogFrame = document.getElementById("dayEndDialogFrame");

    // trans audit trial
    const transAuditTrialDialog = document.getElementById("transAuditTrialDialog");
    const transAuditTrialDialogFrame = document.getElementById("transAuditTrialDialogFrame");

    // exclusive sales
    const exclusiveSalesDialog = document.getElementById("exclusiveSalesDialog");
    const exclusiveSalesDialogFrame = document.getElementById("exclusiveSalesDialogFrame");

    // daily turnover listing
    const dailyTurnoverListingDialog = document.getElementById("dailyTurnoverListingDialog");
    const dailyTurnoverListingDialogFrame = document.getElementById("dailyTurnoverListingDialogFrame");

    // daily turnover listing
    const ItemSequenceDialog = document.getElementById("ItemSequenceDialog");
    const ItemSequenceDialogFrame = document.getElementById("ItemSequenceDialogFrame");

    // daily turnover listing
    const ItemChronologyDialog = document.getElementById("ItemChronologyDialog");
    const ItemChronologyDialogFrame = document.getElementById("ItemChronologyDialogFrame");

    // daily turnover listing
    const ItemStockOnHandDialog = document.getElementById("ItemStockOnHandDialog");
    const ItemStockOnHandDialogFrame = document.getElementById("ItemStockOnHandDialogFrame");

    // exclusive sales
    const invItemOrderDialog = document.getElementById("invItemOrderDialog");
    const invItemOrderDialogFrame = document.getElementById("invItemOrderDialogFrame");

    // exclusive sales
    const InventoryValuationDialog = document.getElementById("InventoryValuationDialog");
    const InventoryValuationDialogFrame = document.getElementById("InventoryValuationDialogFrame");

    // exclusive sales
    const SlowMovingDialog = document.getElementById("SlowMovingDialog");
    const SlowMovingDialogFrame = document.getElementById("SlowMovingDialogFrame");

    // exclusive sales
    const invActivitySummaryDialog = document.getElementById("invActivitySummaryDialog");
    const invActivitySummaryDialogFrame = document.getElementById("invActivitySummaryDialogFrame");


    // YTD turnover listing
    const YTDTurnoverListingDialog = document.getElementById("YTDTurnoverListingDialog");
    const YTDTurnoverListingDialogFrame = document.getElementById("YTDTurnoverListingDialogFrame");

    // YTD turnover listing
    const ItemListingDialog = document.getElementById("ItemListingDialog");
    const ItemListingDialogFrame = document.getElementById("ItemListingDialogFrame");

    // trans summary by customer
    const transSummaryByCustomerDialog = document.getElementById("transSummaryByCustomerDialog");
    const transSummaryByCustomerDialogFrame = document.getElementById("transSummaryByCustomerDialogFrame");

    // line discount report
    const lineDiscountDialog = document.getElementById("lineDiscountDialog");
    const lineDiscountDialogFrame = document.getElementById("lineDiscountDialogFrame");

    // line discount report
    const dailyTurnoverMonthlyDialog = document.getElementById("dailyTurnoverMonthlyDialog");
    const dailyTurnoverMonthlyDialogFrame = document.getElementById("dailyTurnoverMonthlyDialogFrame");

    // user listing
    const userListingDialog = document.getElementById("userListingDialog");
    const userListingDialogFrame = document.getElementById("userListingDialogFrame");

    // payout summary
    const payoutSummaryDialog = document.getElementById("payoutSummaryDialog");
    const payoutSummaryDialogFrame = document.getElementById("payoutSummaryDialogFrame");

    // cashup summary
    const cashupSummaryDialog = document.getElementById("cashupSummaryDialog");
    const cashupSummaryDialogFrame = document.getElementById("cashupSummaryDialogFrame");

    // cashup summary
    const ibtDialog = document.getElementById("ibtDialog");
    const ibtDialogFrame = document.getElementById("ibtDialogFrame");

    const StockVarianceDialog = document.getElementById("StockVarianceDialog");
    const StockVarianceDialogFrame = document.getElementById("StockVarianceDialogFrame");

    function showCashupSummaryDialog() {
        if (!cashupSummaryDialog || !cashupSummaryDialogFrame) {
            console.error("Cash Movement dialog elements are missing from index.html.");
            alert("Unable to open Cash Movement. The dialog is missing from index.html.");
            return;
        }

        const expectedUrl = new URL(
            REPORT_CASHUP_SUMMARY_PAGE_URL,
            window.location.href
        );

        const currentSrc = cashupSummaryDialogFrame.getAttribute("src");

        if (
            !currentSrc ||
            currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !== expectedUrl.pathname
        ) {
            cashupSummaryDialogFrame.src = REPORT_CASHUP_SUMMARY_PAGE_URL;
        }

        // Apply compact modal dimensions.
        cashupSummaryDialog.style.setProperty("box-sizing", "border-box", "important");
        cashupSummaryDialog.style.setProperty("padding", "0", "important");
        cashupSummaryDialog.style.setProperty("overflow", "hidden", "important");

        // Open the dialog.
        if (!cashupSummaryDialog.open) {
            cashupSummaryDialog.showModal();
        }
    }

    function showPayoutSummaryDialog() {
        if (!payoutSummaryDialog || !payoutSummaryDialogFrame) {
            console.error("Cash Movement dialog elements are missing from index.html.");
            alert("Unable to open Cash Movement. The dialog is missing from index.html.");
            return;
        }

        const expectedUrl = new URL(
            REPORT_PAYOUT_SUMMARY_PAGE_URL,
            window.location.href
        );

        const currentSrc = payoutSummaryDialogFrame.getAttribute("src");

        if (
            !currentSrc ||
            currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !== expectedUrl.pathname
        ) {
            payoutSummaryDialogFrame.src = REPORT_PAYOUT_SUMMARY_PAGE_URL;
        }

        // Apply compact modal dimensions.
        payoutSummaryDialog.style.setProperty("box-sizing", "border-box", "important");
        payoutSummaryDialog.style.setProperty("padding", "0", "important");
        payoutSummaryDialog.style.setProperty("overflow", "hidden", "important");

        // Open the dialog.
        if (!payoutSummaryDialog.open) {
            payoutSummaryDialog.showModal();
        }
    }

    function showUserListingDialog() {
        if (!userListingDialog || !userListingDialogFrame) {
            console.error("Cash Movement dialog elements are missing from index.html.");
            alert("Unable to open Cash Movement. The dialog is missing from index.html.");
            return;
        }

        const expectedUrl = new URL(
            REPORT_USER_LISTING_PAGE_URL,
            window.location.href
        );

        const currentSrc = userListingDialogFrame.getAttribute("src");

        if (
            !currentSrc ||
            currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !== expectedUrl.pathname
        ) {
            userListingDialogFrame.src = REPORT_USER_LISTING_PAGE_URL;
        }

        // Apply compact modal dimensions.
        userListingDialog.style.setProperty("box-sizing", "border-box", "important");
        userListingDialog.style.setProperty("padding", "0", "important");
        userListingDialog.style.setProperty("overflow", "hidden", "important");

        // Open the dialog.
        if (!userListingDialog.open) {
            userListingDialog.showModal();
        }
    }

    function showDailyTurnoverMonthlyDialog() {
        if (!dailyTurnoverMonthlyDialog || !dailyTurnoverMonthlyDialogFrame) {
            console.error("Cash Movement dialog elements are missing from index.html.");
            alert("Unable to open Cash Movement. The dialog is missing from index.html.");
            return;
        }

        const expectedUrl = new URL(
            REPORT_DAILY_TURNOVER_MONTHLY_PAGE_URL,
            window.location.href
        );

        const currentSrc = dailyTurnoverMonthlyDialogFrame.getAttribute("src");

        if (
            !currentSrc ||
            currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !== expectedUrl.pathname
        ) {
            dailyTurnoverMonthlyDialogFrame.src = REPORT_DAILY_TURNOVER_MONTHLY_PAGE_URL;
        }

        // Apply compact modal dimensions.
        dailyTurnoverMonthlyDialog.style.setProperty("box-sizing", "border-box", "important");
        dailyTurnoverMonthlyDialog.style.setProperty("padding", "0", "important");
        dailyTurnoverMonthlyDialog.style.setProperty("overflow", "hidden", "important");

        // Open the dialog.
        if (!dailyTurnoverMonthlyDialog.open) {
            dailyTurnoverMonthlyDialog.showModal();
        }
    }

    function showLineDiscountDialog() {
        if (!lineDiscountDialog || !lineDiscountDialogFrame) {
            console.error("Cash Movement dialog elements are missing from index.html.");
            alert("Unable to open Cash Movement. The dialog is missing from index.html.");
            return;
        }

        const expectedUrl = new URL(
            REPORT_LINE_DISCOUNT_PAGE_URL,
            window.location.href
        );

        const currentSrc = lineDiscountDialogFrame.getAttribute("src");

        if (
            !currentSrc ||
            currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !== expectedUrl.pathname
        ) {
            lineDiscountDialogFrame.src = REPORT_LINE_DISCOUNT_PAGE_URL;
        }

        // Apply compact modal dimensions.
        lineDiscountDialog.style.setProperty("box-sizing", "border-box", "important");
        lineDiscountDialog.style.setProperty("padding", "0", "important");
        lineDiscountDialog.style.setProperty("overflow", "hidden", "important");

        // Open the dialog.
        if (!lineDiscountDialog.open) {
            lineDiscountDialog.showModal();
        }
    }

    function showTransSummarybyCustomersDialog() {
        if (!transSummaryByCustomerDialog || !transSummaryByCustomerDialogFrame) {
            console.error("Cash Movement dialog elements are missing from index.html.");
            alert("Unable to open Cash Movement. The dialog is missing from index.html.");
            return;
        }

        const expectedUrl = new URL(
            REPORT_TRANS_SUMMARY_BY_CUSTOMER_PAGE_URL,
            window.location.href
        );

        const currentSrc = transSummaryByCustomerDialogFrame.getAttribute("src");

        if (
            !currentSrc ||
            currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !== expectedUrl.pathname
        ) {
            transSummaryByCustomerDialogFrame.src = REPORT_TRANS_SUMMARY_BY_CUSTOMER_PAGE_URL;
        }

        // Apply compact modal dimensions.
        transSummaryByCustomerDialog.style.setProperty("box-sizing", "border-box", "important");
        transSummaryByCustomerDialog.style.setProperty("padding", "0", "important");
        transSummaryByCustomerDialog.style.setProperty("overflow", "hidden", "important");

        // Open the dialog.
        if (!transSummaryByCustomerDialog.open) {
            transSummaryByCustomerDialog.showModal();
        }
    }

    function showInvItemOrderDialog() {
        if (!InvItemOrderDialog || !InvItemOrderDialogFrame) {
            console.error("Cash Movement dialog elements are missing from index.html.");
            alert("Unable to open Cash Movement. The dialog is missing from index.html.");
            return;
        }

        const expectedUrl = new URL(
            REPORT_INV_ITEM_ORDER_PAGE_URL,
            window.location.href
        );

        const currentSrc = InvItemOrderDialogFrame.getAttribute("src");

        if (
            !currentSrc ||
            currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !== expectedUrl.pathname
        ) {
            InvItemOrderDialogFrame.src = REPORT_INV_ITEM_ORDER_PAGE_URL;
        }

        // Apply compact modal dimensions.
        InvItemOrderDialog.style.setProperty("box-sizing", "border-box", "important");
        InvItemOrderDialog.style.setProperty("padding", "0", "important");
        InvItemOrderDialog.style.setProperty("overflow", "hidden", "important");

        // Open the dialog.
        if (!InvItemOrderDialog.open) {
            InvItemOrderDialog.showModal();
        }
    }

    function showDailyTurnoverListingDialog() {
        if (!dailyTurnoverListingDialog || !dailyTurnoverListingDialogFrame) {
            console.error("Cash Movement dialog elements are missing from index.html.");
            alert("Unable to open Cash Movement. The dialog is missing from index.html.");
            return;
        }

        const expectedUrl = new URL(
            REPORT_DAILY_TURNOVER_LISTING_PAGE_URL,
            window.location.href
        );

        const currentSrc = dailyTurnoverListingDialogFrame.getAttribute("src");

        if (
            !currentSrc ||
            currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !== expectedUrl.pathname
        ) {
            dailyTurnoverListingDialogFrame.src = REPORT_DAILY_TURNOVER_LISTING_PAGE_URL;
        }

        // Apply compact modal dimensions.
        dailyTurnoverListingDialog.style.setProperty("box-sizing", "border-box", "important");
        dailyTurnoverListingDialog.style.setProperty("padding", "0", "important");
        dailyTurnoverListingDialog.style.setProperty("overflow", "hidden", "important");

        // Open the dialog.
        if (!dailyTurnoverListingDialog.open) {
            dailyTurnoverListingDialog.showModal();
        }
    }

    function showActivitySummaryDialog() {
        if (!ActivitySummaryDialog || !ActivitySummaryDialogFrame) {
            console.error("Cash Movement dialog elements are missing from index.html.");
            alert("Unable to open Cash Movement. The dialog is missing from index.html.");
            return;
        }

        const expectedUrl = new URL(
            REPORT_ACTIVITY_SUMMARY_PAGE_URL,
            window.location.href
        );

        const currentSrc = ActivitySummaryDialogFrame.getAttribute("src");

        if (
            !currentSrc ||
            currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !== expectedUrl.pathname
        ) {
            ActivitySummaryDialogFrame.src = REPORT_ACTIVITY_SUMMARY_PAGE_URL;
        }

        // Apply compact modal dimensions.
        ActivitySummaryDialog.style.setProperty("box-sizing", "border-box", "important");
        ActivitySummaryDialog.style.setProperty("padding", "0", "important");
        ActivitySummaryDialog.style.setProperty("overflow", "hidden", "important");

        // Open the dialog.
        if (!ActivitySummaryDialog.open) {
            ActivitySummaryDialog.showModal();
        }
    }

    function showItemStockOnHandDialog() {
        if (!ItemStockOnHandDialog || !ItemStockOnHandDialogFrame) {
            console.error("Cash Movement dialog elements are missing from index.html.");
            alert("Unable to open Cash Movement. The dialog is missing from index.html.");
            return;
        }

        const expectedUrl = new URL(
            REPORT_ITEM_STOCK_ON_HAND_PAGE_URL,
            window.location.href
        );

        const currentSrc = ItemStockOnHandDialogFrame.getAttribute("src");

        if (
            !currentSrc ||
            currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !== expectedUrl.pathname
        ) {
            ItemStockOnHandDialogFrame.src = REPORT_ITEM_STOCK_ON_HAND_PAGE_URL;
        }

        // Apply compact modal dimensions.
        ItemStockOnHandDialog.style.setProperty("box-sizing", "border-box", "important");
        ItemStockOnHandDialog.style.setProperty("padding", "0", "important");
        ItemStockOnHandDialog.style.setProperty("overflow", "hidden", "important");

        // Open the dialog.
        if (!ItemStockOnHandDialog.open) {
            ItemStockOnHandDialog.showModal();
        }
    }

    function showItemListingDialog() {
        if (!ItemListingDialog || !ItemListingDialogFrame) {
            console.error("Cash Movement dialog elements are missing from index.html.");
            alert("Unable to open Cash Movement. The dialog is missing from index.html.");
            return;
        }

        const expectedUrl = new URL(
            REPORT_ITEM_LISTING_PAGE_URL,
            window.location.href
        );

        const currentSrc = ItemListingDialogFrame.getAttribute("src");

        if (
            !currentSrc ||
            currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !== expectedUrl.pathname
        ) {
            ItemListingDialogFrame.src = REPORT_ITEM_LISTING_PAGE_URL;
        }

        // Apply compact modal dimensions.
        ItemListingDialog.style.setProperty("box-sizing", "border-box", "important");
        ItemListingDialog.style.setProperty("padding", "0", "important");
        ItemListingDialog.style.setProperty("overflow", "hidden", "important");

        // Open the dialog.
        if (!ItemListingDialog.open) {
            ItemListingDialog.showModal();
        }
    }

    function showibtDialog() {
        if (!ibtDialog || !ibtDialogFrame) {
            console.error("Cash Movement dialog elements are missing from index.html.");
            alert("Unable to open Cash Movement. The dialog is missing from index.html.");
            return;
        }

        const expectedUrl = new URL(
            REPORT_IBT_PAGE_URL,
            window.location.href
        );

        const currentSrc = ibtDialogFrame.getAttribute("src");

        if (
            !currentSrc ||
            currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !== expectedUrl.pathname
        ) {
            ibtDialogFrame.src = REPORT_IBT_PAGE_URL;
        }

        // Apply compact modal dimensions.
        ibtDialog.style.setProperty("box-sizing", "border-box", "important");
        ibtDialog.style.setProperty("padding", "0", "important");
        ibtDialog.style.setProperty("overflow", "hidden", "important");

        // Open the dialog.
        if (!ibtDialog.open) {
            ibtDialog.showModal();
        }
    }

    function showStockVarianceDialog() {
        if (!StockVarianceDialog || !StockVarianceDialogFrame) {
            console.error("Cash Movement dialog elements are missing from index.html.");
            alert("Unable to open Cash Movement. The dialog is missing from index.html.");
            return;
        }

        const expectedUrl = new URL(
            REPORT_STOCK_VARIANCE_PAGE_URL,
            window.location.href
        );

        const currentSrc = StockVarianceDialogFrame.getAttribute("src");

        if (
            !currentSrc ||
            currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !== expectedUrl.pathname
        ) {
            StockVarianceDialogFrame.src = REPORT_STOCK_VARIANCE_PAGE_URL;
        }

        // Apply compact modal dimensions.
        StockVarianceDialog.style.setProperty("box-sizing", "border-box", "important");
        StockVarianceDialog.style.setProperty("padding", "0", "important");
        StockVarianceDialog.style.setProperty("overflow", "hidden", "important");

        // Open the dialog.
        if (!StockVarianceDialog.open) {
            StockVarianceDialog.showModal();
        }
    }

    function showSlowMovingDialog() {
        if (!SlowMovingDialog || !SlowMovingDialogFrame) {
            console.error("Cash Movement dialog elements are missing from index.html.");
            alert("Unable to open Cash Movement. The dialog is missing from index.html.");
            return;
        }

        const expectedUrl = new URL(
            REPORT_SLOW_MOVING_PAGE_URL,
            window.location.href
        );

        const currentSrc = SlowMovingDialogFrame.getAttribute("src");

        if (
            !currentSrc ||
            currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !== expectedUrl.pathname
        ) {
            SlowMovingDialogFrame.src = REPORT_SLOW_MOVING_PAGE_URL;
        }

        // Apply compact modal dimensions.
        SlowMovingDialog.style.setProperty("box-sizing", "border-box", "important");
        SlowMovingDialog.style.setProperty("padding", "0", "important");
        SlowMovingDialog.style.setProperty("overflow", "hidden", "important");

        // Open the dialog.
        if (!SlowMovingDialog.open) {
            SlowMovingDialog.showModal();
        }
    }


    function showInventoryValuationDialog() {
        if (!InventoryValuationDialog || !InventoryValuationDialogFrame) {
            console.error("Cash Movement dialog elements are missing from index.html.");
            alert("Unable to open Cash Movement. The dialog is missing from index.html.");
            return;
        }

        const expectedUrl = new URL(
            REPORT_INVENTORY_VALUATION_PAGE_URL,
            window.location.href
        );

        const currentSrc = InventoryValuationDialogFrame.getAttribute("src");

        if (
            !currentSrc ||
            currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !== expectedUrl.pathname
        ) {
            InventoryValuationDialogFrame.src = REPORT_INVENTORY_VALUATION_PAGE_URL;
        }

        // Apply compact modal dimensions.
        InventoryValuationDialog.style.setProperty("box-sizing", "border-box", "important");
        InventoryValuationDialog.style.setProperty("padding", "0", "important");
        InventoryValuationDialog.style.setProperty("overflow", "hidden", "important");

        // Open the dialog.
        if (!InventoryValuationDialog.open) {
            InventoryValuationDialog.showModal();
        }
    }

    function showItemSequenceDialog() {
        if (!ItemSequenceDialog || !ItemSequenceDialogFrame) {
            console.error("Cash Movement dialog elements are missing from index.html.");
            alert("Unable to open Cash Movement. The dialog is missing from index.html.");
            return;
        }

        const expectedUrl = new URL(
            REPORT_ITEM_SEQUENCE_PAGE_URL,
            window.location.href
        );

        const currentSrc = ItemSequenceDialogFrame.getAttribute("src");

        if (
            !currentSrc ||
            currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !== expectedUrl.pathname
        ) {
            ItemSequenceDialogFrame.src = REPORT_ITEM_SEQUENCE_PAGE_URL;
        }

        // Apply compact modal dimensions.
        ItemSequenceDialog.style.setProperty("box-sizing", "border-box", "important");
        ItemSequenceDialog.style.setProperty("padding", "0", "important");
        ItemSequenceDialog.style.setProperty("overflow", "hidden", "important");

        // Open the dialog.
        if (!ItemSequenceDialog.open) {
            ItemSequenceDialog.showModal();
        }
    }

    function showItemChronologyDialog() {
        if (!ItemChronologyDialog || !ItemChronologyDialogFrame) {
            console.error("Cash Movement dialog elements are missing from index.html.");
            alert("Unable to open Cash Movement. The dialog is missing from index.html.");
            return;
        }

        const expectedUrl = new URL(
            REPORT_ITEM_CHRONOLOGY_PAGE_URL,
            window.location.href
        );

        const currentSrc = ItemChronologyDialogFrame.getAttribute("src");

        if (
            !currentSrc ||
            currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !== expectedUrl.pathname
        ) {
            ItemChronologyDialogFrame.src = REPORT_ITEM_CHRONOLOGY_PAGE_URL;
        }

        // Apply compact modal dimensions.
        ItemChronologyDialog.style.setProperty("box-sizing", "border-box", "important");
        ItemChronologyDialog.style.setProperty("padding", "0", "important");
        ItemChronologyDialog.style.setProperty("overflow", "hidden", "important");

        // Open the dialog.
        if (!ItemChronologyDialog.open) {
            ItemChronologyDialog.showModal();
        }
    }

    function showYTDTurnoverMonthlyListingDialog() {
        if (!YTDTurnoverMonthlyListingDialog || !YTDTurnoverMonthlyListingDialogFrame) {
            console.error("Cash Movement dialog elements are missing from index.html.");
            alert("Unable to open Cash Movement. The dialog is missing from index.html.");
            return;
        }

        const expectedUrl = new URL(
            REPORT_YTD_MONTHLY_TURNOVER_PAGE_URL,
            window.location.href
        );

        const currentSrc = YTDTurnoverMonthlyListingDialogFrame.getAttribute("src");

        if (
            !currentSrc ||
            currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !== expectedUrl.pathname
        ) {
            YTDTurnoverMonthlyListingDialogFrame.src = REPORT_YTD_MONTHLY_TURNOVER_PAGE_URL;
        }

        // Apply compact modal dimensions.
        YTDTurnoverMonthlyListingDialog.style.setProperty("box-sizing", "border-box", "important");
        YTDTurnoverMonthlyListingDialog.style.setProperty("padding", "0", "important");
        YTDTurnoverMonthlyListingDialog.style.setProperty("overflow", "hidden", "important");

        // Open the dialog.
        if (!YTDTurnoverMonthlyListingDialog.open) {
            YTDTurnoverMonthlyListingDialog.showModal();
        }
    }

    function showYTDTurnoverListingDialog() {
        if (!YTDTurnoverListingDialog || !YTDTurnoverListingDialogFrame) {
            console.error("Cash Movement dialog elements are missing from index.html.");
            alert("Unable to open Cash Movement. The dialog is missing from index.html.");
            return;
        }

        const expectedUrl = new URL(
            REPORT_YTD_DAILY_TURNOVER_PAGE_URL,
            window.location.href
        );

        const currentSrc = YTDTurnoverListingDialogFrame.getAttribute("src");

        if (
            !currentSrc ||
            currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !== expectedUrl.pathname
        ) {
            YTDTurnoverListingDialogFrame.src = REPORT_YTD_DAILY_TURNOVER_PAGE_URL;
        }

        // Apply compact modal dimensions.
        YTDTurnoverListingDialog.style.setProperty("box-sizing", "border-box", "important");
        YTDTurnoverListingDialog.style.setProperty("padding", "0", "important");
        YTDTurnoverListingDialog.style.setProperty("overflow", "hidden", "important");

        // Open the dialog.
        if (!YTDTurnoverListingDialog.open) {
            YTDTurnoverListingDialog.showModal();
        }
    }

    function showExclusiveSalesTransDialog() {
        if (!exclusiveSalesDialog || !exclusiveSalesDialogFrame) {
            console.error("Cash Movement dialog elements are missing from index.html.");
            alert("Unable to open Cash Movement. The dialog is missing from index.html.");
            return;
        }

        const expectedUrl = new URL(
            REPORT_TRANS_EXCLUSIVE_SALES_PAGE_URL,
            window.location.href
        );

        const currentSrc = exclusiveSalesDialogFrame.getAttribute("src");

        if (
            !currentSrc ||
            currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !== expectedUrl.pathname
        ) {
            exclusiveSalesDialogFrame.src = REPORT_TRANS_EXCLUSIVE_SALES_PAGE_URL;
        }

        // Apply compact modal dimensions.
        exclusiveSalesDialog.style.setProperty("box-sizing", "border-box", "important");
        exclusiveSalesDialog.style.setProperty("padding", "0", "important");
        exclusiveSalesDialog.style.setProperty("overflow", "hidden", "important");

        // Open the dialog.
        if (!exclusiveSalesDialog.open) {
            exclusiveSalesDialog.showModal();
        }
    }

    function showtransAuditTrialDialog() {
        if (!transAuditTrialDialog || !transAuditTrialDialogFrame) {
            console.error("Cash Movement dialog elements are missing from index.html.");
            alert("Unable to open Cash Movement. The dialog is missing from index.html.");
            return;
        }

        const expectedUrl = new URL(
            REPORT_TRANS_AUDIT_TRIAL_PAGE_URL,
            window.location.href
        );

        const currentSrc = transAuditTrialDialogFrame.getAttribute("src");

        if (
            !currentSrc ||
            currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !== expectedUrl.pathname
        ) {
            transAuditTrialDialogFrame.src = REPORT_TRANS_AUDIT_TRIAL_PAGE_URL;
        }

        // Apply compact modal dimensions.
        transAuditTrialDialog.style.setProperty("box-sizing", "border-box", "important");
        transAuditTrialDialog.style.setProperty("padding", "0", "important");
        transAuditTrialDialog.style.setProperty("overflow", "hidden", "important");

        // Open the dialog.
        if (!transAuditTrialDialog.open) {
            transAuditTrialDialog.showModal();
        }
    }

    function showDayEndDialog() {
        if (!dayEndDialog || !dayEndDialogFrame) {
            console.error("Cash Movement dialog elements are missing from index.html.");
            alert("Unable to open Cash Movement. The dialog is missing from index.html.");
            return;
        }

        const expectedUrl = new URL(
            REPORT_DAY_END_PAGE_URL,
            window.location.href
        );

        const currentSrc = dayEndDialogFrame.getAttribute("src");

        if (
            !currentSrc ||
            currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !== expectedUrl.pathname
        ) {
            dayEndDialogFrame.src = REPORT_DAY_END_PAGE_URL;
        }

        // Apply compact modal dimensions.
        dayEndDialog.style.setProperty("box-sizing", "border-box", "important");
        dayEndDialog.style.setProperty("padding", "0", "important");
        dayEndDialog.style.setProperty("overflow", "hidden", "important");

        // Open the dialog.
        if (!dayEndDialog.open) {
            dayEndDialog.showModal();
        }
    }

    function showReturnedItemsDialog() {
        if (!returnedItemsDialog || !returnedItemsDialogFrame) {
            console.error("Cash Movement dialog elements are missing from index.html.");
            alert("Unable to open Cash Movement. The dialog is missing from index.html.");
            return;
        }

        const expectedUrl = new URL(
            REPORT_RETURNED_ITEMS_PAGE_URL,
            window.location.href
        );

        const currentSrc = returnedItemsDialogFrame.getAttribute("src");

        if (
            !currentSrc ||
            currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !== expectedUrl.pathname
        ) {
            returnedItemsDialogFrame.src = REPORT_RETURNED_ITEMS_PAGE_URL;
        }

        // Apply compact modal dimensions.
        returnedItemsDialog.style.setProperty("box-sizing", "border-box", "important");
        returnedItemsDialog.style.setProperty("padding", "0", "important");
        returnedItemsDialog.style.setProperty("overflow", "hidden", "important");

        // Open the dialog.
        if (!returnedItemsDialog.open) {
            returnedItemsDialog.showModal();
        }
    }

    function showTransactionSummaryDialog() {
        if (!transactionSummaryDialog || !transactionSummaryDialogFrame) {
            console.error("Cash Movement dialog elements are missing from index.html.");
            alert("Unable to open Cash Movement. The dialog is missing from index.html.");
            return;
        }

        const expectedUrl = new URL(
            REPORT_TRANS_SUMMARY_PAGE_URL,
            window.location.href
        );

        const currentSrc = transactionSummaryDialogFrame.getAttribute("src");

        if (
            !currentSrc ||
            currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !== expectedUrl.pathname
        ) {
            transactionSummaryDialogFrame.src = REPORT_TRANS_SUMMARY_PAGE_URL;
        }

        // Apply compact modal dimensions.
        transactionSummaryDialog.style.setProperty("box-sizing", "border-box", "important");
        transactionSummaryDialog.style.setProperty("padding", "0", "important");
        transactionSummaryDialog.style.setProperty("overflow", "hidden", "important");

        // Open the dialog.
        if (!transactionSummaryDialog.open) {
            transactionSummaryDialog.showModal();
        }
    }

    function showsupplierCatListDialog() {
        if (!supplierCatListDialog || !supplierCatListDialogFrame) {
            console.error("Cash Movement dialog elements are missing from index.html.");
            alert("Unable to open Cash Movement. The dialog is missing from index.html.");
            return;
        }

        const expectedUrl = new URL(
            REPORT_SUPPLIER_CAT_LIST_PAGE_URL,
            window.location.href
        );

        const currentSrc = supplierCatListDialogFrame.getAttribute("src");

        if (
            !currentSrc ||
            currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !== expectedUrl.pathname
        ) {
            supplierCatListDialogFrame.src = REPORT_SUPPLIER_CAT_LIST_PAGE_URL;
        }

        // Apply compact modal dimensions.
        supplierCatListDialog.style.setProperty("box-sizing", "border-box", "important");
        supplierCatListDialog.style.setProperty("padding", "0", "important");
        supplierCatListDialog.style.setProperty("overflow", "hidden", "important");

        // Open the dialog.
        if (!supplierCatListDialog.open) {
            supplierCatListDialog.showModal();
        }
    }

    function showsupplierListDialog() {
        if (!supplierListDialog || !supplierListDialogFrame) {
            console.error("Cash Movement dialog elements are missing from index.html.");
            alert("Unable to open Cash Movement. The dialog is missing from index.html.");
            return;
        }

        const expectedUrl = new URL(
            REPORT_SUPPLIER_LIST_PAGE_URL,
            window.location.href
        );

        const currentSrc = supplierListDialogFrame.getAttribute("src");

        if (
            !currentSrc ||
            currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !== expectedUrl.pathname
        ) {
            supplierListDialogFrame.src = REPORT_SUPPLIER_LIST_PAGE_URL;
        }

        // Apply compact modal dimensions.
        supplierListDialog.style.setProperty("box-sizing", "border-box", "important");
        supplierListDialog.style.setProperty("padding", "0", "important");
        supplierListDialog.style.setProperty("overflow", "hidden", "important");

        // Open the dialog.
        if (!supplierListDialog.open) {
            supplierListDialog.showModal();
        }
    }

    function showsupplierAgeDialog() {
        if (!supplierAgeDialog || !supplierAgeDialogFrame) {
            console.error("Cash Movement dialog elements are missing from index.html.");
            alert("Unable to open Cash Movement. The dialog is missing from index.html.");
            return;
        }

        const expectedUrl = new URL(
            REPORT_SUPPLIER_AGE_PAGE_URL,
            window.location.href
        );

        const currentSrc = supplierAgeDialogFrame.getAttribute("src");

        if (
            !currentSrc ||
            currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !== expectedUrl.pathname
        ) {
            supplierAgeDialogFrame.src = REPORT_SUPPLIER_AGE_PAGE_URL;
        }

        // Apply compact modal dimensions.
        supplierAgeDialog.style.setProperty("box-sizing", "border-box", "important");
        supplierAgeDialog.style.setProperty("padding", "0", "important");
        supplierAgeDialog.style.setProperty("overflow", "hidden", "important");

        // Open the dialog.
        if (!supplierAgeDialog.open) {
            supplierAgeDialog.showModal();
        }
    }

    function showsupplierRemittanceDialog() {
        if (!supplierRemittanceDialog || !supplierRemittanceDialogFrame) {
            console.error("Cash Movement dialog elements are missing from index.html.");
            alert("Unable to open Cash Movement. The dialog is missing from index.html.");
            return;
        }

        const expectedUrl = new URL(
            REPORT_SUPPLIER_REMITTENCE_PAGE_URL,
            window.location.href
        );

        const currentSrc = supplierRemittanceDialogFrame.getAttribute("src");

        if (
            !currentSrc ||
            currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !== expectedUrl.pathname
        ) {
            supplierRemittanceDialogFrame.src = REPORT_SUPPLIER_REMITTENCE_PAGE_URL;
        }

        // Apply compact modal dimensions.
        supplierRemittanceDialog.style.setProperty("box-sizing", "border-box", "important");
        supplierRemittanceDialog.style.setProperty("padding", "0", "important");
        supplierRemittanceDialog.style.setProperty("overflow", "hidden", "important");

        // Open the dialog.
        if (!supplierRemittanceDialog.open) {
            supplierRemittanceDialog.showModal();
        }
    }

    function showSupplierBalancesDialog() {
        if (!supplierBalancesDialog || !supplierBalancesDialogFrame) {
            console.error("Cash Movement dialog elements are missing from index.html.");
            alert("Unable to open Cash Movement. The dialog is missing from index.html.");
            return;
        }

        const expectedUrl = new URL(
            REPORT_SUPPLIER_BALANCES_PAGE_URL,
            window.location.href
        );

        const currentSrc = supplierBalancesDialogFrame.getAttribute("src");

        if (
            !currentSrc ||
            currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !== expectedUrl.pathname
        ) {
            supplierBalancesDialogFrame.src = REPORT_SUPPLIER_BALANCES_PAGE_URL;
        }

        // Apply compact modal dimensions.
        supplierBalancesDialog.style.setProperty("box-sizing", "border-box", "important");
        supplierBalancesDialog.style.setProperty("padding", "0", "important");
        supplierBalancesDialog.style.setProperty("overflow", "hidden", "important");

        // Open the dialog.
        if (!supplierBalancesDialog.open) {
            supplierBalancesDialog.showModal();
        }
    }

    function showSupplierDeltailedLedgerDialog() {
        if (!supplierDetailedLedgerDialog || !supplierDetailedLedgerDialogFrame) {
            console.error("Cash Movement dialog elements are missing from index.html.");
            alert("Unable to open Cash Movement. The dialog is missing from index.html.");
            return;
        }

        const expectedUrl = new URL(
            REPORT_SUPPLIER_DETAILED_LEDGER_PAGE_URL,
            window.location.href
        );

        const currentSrc = supplierDetailedLedgerDialogFrame.getAttribute("src");

        if (
            !currentSrc ||
            currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !== expectedUrl.pathname
        ) {
            supplierDetailedLedgerDialogFrame.src = REPORT_SUPPLIER_DETAILED_LEDGER_PAGE_URL;
        }

        // Apply compact modal dimensions.
        supplierDetailedLedgerDialog.style.setProperty("box-sizing", "border-box", "important");
        supplierDetailedLedgerDialog.style.setProperty("padding", "0", "important");
        supplierDetailedLedgerDialog.style.setProperty("overflow", "hidden", "important");

        // Open the dialog.
        if (!supplierDetailedLedgerDialog.open) {
            supplierDetailedLedgerDialog.showModal();
        }
    }

    function showSupplierPurchaseJournalDialog() {
        if (!supplierPurchasesJournalDialog || !supplierPurchasesJournalDialogFrame) {
            console.error("Supplier Purchases Journal dialog elements are missing from index.html.");
            alert("Unable to open Supplier Purchases Journal. The dialog is missing from index.html.");
            return;
        }

        const expectedUrl = new URL(
            REPORT_SUPPLIER_PUR_JOURNAL_PAGE_URL,
            window.location.href
        );

        const currentSrc = supplierPurchasesJournalDialogFrame.getAttribute("src");

        if (
            !currentSrc ||
            currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !== expectedUrl.pathname
        ) {
            supplierPurchasesJournalDialogFrame.src = REPORT_SUPPLIER_PUR_JOURNAL_PAGE_URL;
        }

        // Apply modal dimensions
        supplierPurchasesJournalDialog.style.setProperty(
            "box-sizing",
            "border-box",
            "important"
        );





        supplierPurchasesJournalDialog.style.setProperty(
            "padding",
            "0",
            "important"
        );

        supplierPurchasesJournalDialog.style.setProperty(
            "overflow",
            "hidden",
            "important"
        );

        // Ensure iframe fills the modal


        supplierPurchasesJournalDialogFrame.style.setProperty(
            "border",
            "0",
            "important"
        );

        // Open dialog
        if (!supplierPurchasesJournalDialog.open) {
            supplierPurchasesJournalDialog.showModal();
        }
    }

    function showSupplierDocumentsSummaryDialog() {
        if (!supplierDocumentSummaryDialog || !supplierDocumentSummaryDialogFrame) {
            console.error("Supplier Document Analysis dialog elements are missing from index.html.");
            alert("Unable to open Supplier Document Analysis. The dialog is missing from index.html.");
            return;
        }

        const expectedUrl = new URL(
            REPORT_SUPPLIER_DOC_SUMMARY_PAGE_URL,
            window.location.href
        );

        const currentSrc = supplierDocumentSummaryDialogFrame.getAttribute("src");

        if (
            !currentSrc ||
            currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !== expectedUrl.pathname
        ) {
            supplierDocumentSummaryDialogFrame.src = REPORT_SUPPLIER_DOC_SUMMARY_PAGE_URL;
        }

        // Apply compact modal dimensions.
        supplierDocumentSummaryDialog.style.setProperty("box-sizing", "border-box", "important");
        supplierDocumentSummaryDialog.style.setProperty("padding", "0", "important");
        supplierDocumentSummaryDialog.style.setProperty("overflow", "hidden", "important");

        // Open the dialog.
        if (!supplierDocumentSummaryDialog.open) {
            supplierDocumentSummaryDialog.showModal();
        }
    }

    function showSupplierDocumentsDialog() {
        if (!supplierDocumentDialog || !supplierDocumentDialogFrame) {
            console.error("Cash Movement dialog elements are missing from index.html.");
            alert("Unable to open Cash Movement. The dialog is missing from index.html.");
            return;
        }

        const expectedUrl = new URL(
            REPORT_SUPPLIER_DOC_PAGE_URL,
            window.location.href
        );

        const currentSrc = supplierDocumentDialogFrame.getAttribute("src");

        if (
            !currentSrc ||
            currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !== expectedUrl.pathname
        ) {
            supplierDocumentDialogFrame.src = REPORT_SUPPLIER_DOC_PAGE_URL;
        }

        // Apply compact modal dimensions.
        supplierDocumentDialog.style.setProperty("box-sizing", "border-box", "important");
        supplierDocumentDialog.style.setProperty("padding", "0", "important");
        supplierDocumentDialog.style.setProperty("overflow", "hidden", "important");

        // Open the dialog.
        if (!supplierDocumentDialog.open) {
            supplierDocumentDialog.showModal();
        }
    }

    function showTaxReportDialog() {
        if (!taxReportDialog || !taxReportDialogFrame) {
            console.error("Cash Movement dialog elements are missing from index.html.");
            alert("Unable to open Cash Movement. The dialog is missing from index.html.");
            return;
        }

        const expectedUrl = new URL(
            REPORT_TAX_REPORT_PAGE_URL,
            window.location.href
        );

        const currentSrc = taxReportDialogFrame.getAttribute("src");

        if (
            !currentSrc ||
            currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !== expectedUrl.pathname
        ) {
            taxReportDialogFrame.src = REPORT_TAX_REPORT_PAGE_URL;
        }

        // Apply compact modal dimensions.
        taxReportDialog.style.setProperty("box-sizing", "border-box", "important");
        taxReportDialog.style.setProperty("padding", "0", "important");
        taxReportDialog.style.setProperty("overflow", "hidden", "important");

        // Open the dialog.
        if (!taxReportDialog.open) {
            taxReportDialog.showModal();
        }
    }

    function showLedgerCatListingDialog() {
        if (!ledgerCatListingDialog || !ledgerCatListingDialogFrame) {
            console.error("Cash Movement dialog elements are missing from index.html.");
            alert("Unable to open Cash Movement. The dialog is missing from index.html.");
            return;
        }

        const expectedUrl = new URL(
            REPORT_LEDGER_CAT_LIST_PAGE_URL,
            window.location.href
        );

        const currentSrc = ledgerCatListingDialogFrame.getAttribute("src");

        if (
            !currentSrc ||
            currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !== expectedUrl.pathname
        ) {
            ledgerCatListingDialogFrame.src = REPORT_LEDGER_CAT_LIST_PAGE_URL;
        }

        // Apply compact modal dimensions.
        ledgerCatListingDialog.style.setProperty("box-sizing", "border-box", "important");
        ledgerCatListingDialog.style.setProperty("padding", "0", "important");
        ledgerCatListingDialog.style.setProperty("overflow", "hidden", "important");

        // Open the dialog.
        if (!ledgerCatListingDialog.open) {
            ledgerCatListingDialog.showModal();
        }
    }

    function showLedgerAccountListingDialog() {
        if (!ledgerAccountListingDialog || !ledgerAccountListingDialogFrame) {
            console.error("Cash Movement dialog elements are missing from index.html.");
            alert("Unable to open Cash Movement. The dialog is missing from index.html.");
            return;
        }

        const expectedUrl = new URL(
            REPORT_LEDGER_ACC_LIST_PAGE_URL,
            window.location.href
        );

        const currentSrc = ledgerAccountListingDialogFrame.getAttribute("src");

        if (
            !currentSrc ||
            currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !== expectedUrl.pathname
        ) {
            ledgerAccountListingDialogFrame.src = REPORT_LEDGER_ACC_LIST_PAGE_URL;
        }

        // Apply compact modal dimensions.
        ledgerAccountListingDialog.style.setProperty("box-sizing", "border-box", "important");
        ledgerAccountListingDialog.style.setProperty("padding", "0", "important");
        ledgerAccountBalanceDialog.style.setProperty("overflow", "hidden", "important");

        // Open the dialog.
        if (!ledgerAccountListingDialog.open) {
            ledgerAccountListingDialog.showModal();
        }
    }

    function showLedgerAccountBalanceDialog() {
        if (!ledgerAccountBalanceDialog || !ledgerAccountBalanceDialogFrame) {
            console.error("Cash Movement dialog elements are missing from index.html.");
            alert("Unable to open Cash Movement. The dialog is missing from index.html.");
            return;
        }

        const expectedUrl = new URL(
            REPORT_LEDGER_ACC_BAL_PAGE_URL,
            window.location.href
        );

        const currentSrc = ledgerAccountBalanceDialogFrame.getAttribute("src");

        if (
            !currentSrc ||
            currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !== expectedUrl.pathname
        ) {
            ledgerAccountBalanceDialogFrame.src = REPORT_LEDGER_ACC_BAL_PAGE_URL;
        }

        // Apply compact modal dimensions.
        ledgerAccountBalanceDialog.style.setProperty("box-sizing", "border-box", "important");
        ledgerAccountBalanceDialog.style.setProperty("padding", "0", "important");
        ledgerAccountBalanceDialog.style.setProperty("overflow", "hidden", "important");

        // Open the dialog.
        if (!ledgerAccountBalanceDialog.open) {
            ledgerAccountBalanceDialog.showModal();
        }
    }

    function showCashBookSelectDialog() {
        if (!cashBookSelectDialog || !cashBookSelectDialogFrame) {
            console.error("Cash Movement dialog elements are missing from index.html.");
            alert("Unable to open Cash Movement. The dialog is missing from index.html.");
            return;
        }

        const expectedUrl = new URL(
            REPORT_CASHBOOK_SELECT_PAGE_URL,
            window.location.href
        );

        const currentSrc = cashBookSelectDialogFrame.getAttribute("src");

        if (
            !currentSrc ||
            currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !== expectedUrl.pathname
        ) {
            cashBookSelectDialogFrame.src = REPORT_CASHBOOK_SELECT_PAGE_URL;
        }

        // Apply compact modal dimensions.
        cashBookSelectDialog.style.setProperty("box-sizing", "border-box", "important");
        cashBookSelectDialog.style.setProperty("padding", "0", "important");
        cashBookSelectDialog.style.setProperty("overflow", "hidden", "important");

        // Open the dialog.
        if (!cashBookSelectDialog.open) {
            cashBookSelectDialog.showModal();
        }
    }

    function showDetailedLedgerDialog() {
        if (!detailedLedgerDialog || !detailedLedgerDialogFrame) {
            console.error("Cash Movement dialog elements are missing from index.html.");
            alert("Unable to open Cash Movement. The dialog is missing from index.html.");
            return;
        }

        const expectedUrl = new URL(
            REPORT_DETAILED_LEDGER_PAGE_URL,
            window.location.href
        );

        const currentSrc = detailedLedgerDialogFrame.getAttribute("src");

        if (
            !currentSrc ||
            currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !== expectedUrl.pathname
        ) {
            detailedLedgerDialogFrame.src = REPORT_DETAILED_LEDGER_PAGE_URL;
        }

        // Apply compact modal dimensions.
        detailedLedgerDialog.style.setProperty("box-sizing", "border-box", "important");
        detailedLedgerDialog.style.setProperty("padding", "0", "important");
        detailedLedgerDialog.style.setProperty("overflow", "hidden", "important");

        // Open the dialog.
        if (!detailedLedgerDialog.open) {
            detailedLedgerDialog.showModal();
        }
    }

    function showCustomerCreditLimitDialog() {
        if (!customerCreditLimitDialog || !customerCreditLimitDialogFrame) {
            console.error("Cash Movement dialog elements are missing from index.html.");
            alert("Unable to open Cash Movement. The dialog is missing from index.html.");
            return;
        }

        const expectedUrl = new URL(
            REPORT_CUSTOMER_CREDIT_LIMIT_REP_PAGE_URL,
            window.location.href
        );

        const currentSrc = customerCreditLimitDialogFrame.getAttribute("src");

        if (
            !currentSrc ||
            currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !== expectedUrl.pathname
        ) {
            customerCreditLimitDialogFrame.src = REPORT_CUSTOMER_CREDIT_LIMIT_REP_PAGE_URL;
        }

        // Apply compact modal dimensions.
        customerCreditLimitDialog.style.setProperty("box-sizing", "border-box", "important");
        customerCreditLimitDialog.style.setProperty("padding", "0", "important");
        customerCreditLimitDialog.style.setProperty("overflow", "hidden", "important");

        // Open the dialog.
        if (!customerCreditLimitDialog.open) {
            customerCreditLimitDialog.showModal();
        }
    }

    function showCustomerCategoryListDialog() {
        if (!customerCategoryListDialog || !customerCategoryListDialogFrame) {
            console.error("Cash Movement dialog elements are missing from index.html.");
            alert("Unable to open Cash Movement. The dialog is missing from index.html.");
            return;
        }

        const expectedUrl = new URL(
            REPORT_CUSTOMER_CAT_LISTING_REP_PAGE_URL,
            window.location.href
        );

        const currentSrc = customerCategoryListDialogFrame.getAttribute("src");

        if (
            !currentSrc ||
            currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !== expectedUrl.pathname
        ) {
            customerCategoryListDialogFrame.src = REPORT_CUSTOMER_CAT_LISTING_REP_PAGE_URL;
        }

        // Apply compact modal dimensions.
        customerCategoryListDialog.style.setProperty("box-sizing", "border-box", "important");
        customerCategoryListDialog.style.setProperty("padding", "0", "important");
        customerCategoryListDialog.style.setProperty("overflow", "hidden", "important");

        // Open the dialog.
        if (!customerCategoryListDialog.open) {
            customerCategoryListDialog.showModal();
        }
    }

    function showCustomerListingDialog() {
        if (!customerListingDialog || !customerListingDialogFrame) {
            console.error("Cash Movement dialog elements are missing from index.html.");
            alert("Unable to open Cash Movement. The dialog is missing from index.html.");
            return;
        }

        const expectedUrl = new URL(
            REPORT_CUSTOMER_LISTING_REP_PAGE_URL,
            window.location.href
        );

        const currentSrc = customerListingDialogFrame.getAttribute("src");

        if (
            !currentSrc ||
            currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !== expectedUrl.pathname
        ) {
            customerListingDialogFrame.src = REPORT_CUSTOMER_LISTING_REP_PAGE_URL;
        }

        // Apply compact modal dimensions.
        customerListingDialog.style.setProperty("box-sizing", "border-box", "important");
        customerListingDialog.style.setProperty("padding", "0", "important");
        customerListingDialog.style.setProperty("overflow", "hidden", "important");

        // Open the dialog.
        if (!customerListingDialog.open) {
            customerListingDialog.showModal();
        }
    }

    function showSalesByItemSalesRepDialog() {
        if (!salesByItemSalesRepDialog || !salesByItemSalesRepDialogFrame) {
            console.error("Cash Movement dialog elements are missing from index.html.");
            alert("Unable to open Cash Movement. The dialog is missing from index.html.");
            return;
        }

        const expectedUrl = new URL(
            REPORT_SALES_BY_ITEM_SALES_REP_PAGE_URL,
            window.location.href
        );

        const currentSrc = salesByItemSalesRepDialogFrame.getAttribute("src");

        if (
            !currentSrc ||
            currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !== expectedUrl.pathname
        ) {
            salesByItemSalesRepDialogFrame.src = REPORT_SALES_BY_ITEM_SALES_REP_PAGE_URL;
        }

        // Apply compact modal dimensions.
        salesByItemSalesRepDialog.style.setProperty("box-sizing", "border-box", "important");
        salesByItemSalesRepDialog.style.setProperty("padding", "0", "important");
        salesByItemSalesRepDialog.style.setProperty("overflow", "hidden", "important");

        // Open the dialog.
        if (!salesByItemSalesRepDialog.open) {
            salesByItemSalesRepDialog.showModal();
        }
    }

    function showcustomerAgeAnalysisDialog() {
        if (!customerAgeAnalysisDialog || !customerAgeAnalysisDialogFrame) {
            console.error("Cash Movement dialog elements are missing from index.html.");
            alert("Unable to open Cash Movement. The dialog is missing from index.html.");
            return;
        }

        const expectedUrl = new URL(
            REPORT_CUSTOMER_AGE_PAGE_URL,
            window.location.href
        );

        const currentSrc = customerAgeAnalysisDialogFrame.getAttribute("src");

        if (
            !currentSrc ||
            currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !== expectedUrl.pathname
        ) {
            customerAgeAnalysisDialogFrame.src = REPORT_CUSTOMER_AGE_PAGE_URL;
        }

        // Apply compact modal dimensions.
        customerAgeAnalysisDialog.style.setProperty("box-sizing", "border-box", "important");
        customerAgeAnalysisDialog.style.setProperty("padding", "0", "important");
        customerAgeAnalysisDialog.style.setProperty("overflow", "hidden", "important");

        // Open the dialog.
        if (!customerAgeAnalysisDialog.open) {
            customerAgeAnalysisDialog.showModal();
        }
    }

    function showcustomerStatementDialog() {
        if (!customerMonthlyStatementDialog || !customerMonthlyStatementDialogFrame) {
            console.error("Cash Movement dialog elements are missing from index.html.");
            alert("Unable to open Cash Movement. The dialog is missing from index.html.");
            return;
        }

        const expectedUrl = new URL(
            REPORT_CUSTOMER_STATEMENT_PAGE_URL,
            window.location.href
        );

        const currentSrc = customerMonthlyStatementDialogFrame.getAttribute("src");

        if (
            !currentSrc ||
            currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !== expectedUrl.pathname
        ) {
            customerMonthlyStatementDialogFrame.src = REPORT_CUSTOMER_STATEMENT_PAGE_URL;
        }

        // Apply compact modal dimensions.
        customerMonthlyStatementDialog.style.setProperty("box-sizing", "border-box", "important");
        customerMonthlyStatementDialog.style.setProperty("padding", "0", "important");
        customerMonthlyStatementDialog.style.setProperty("overflow", "hidden", "important");

        // Open the dialog.
        if (!customerMonthlyStatementDialog.open) {
            customerMonthlyStatementDialog.showModal();
        }
    }

    function showQuoteByItemDialog() {
        if (!quoteByItemDialog || !quoteByItemDialogFrame) {
            console.error("Cash Movement dialog elements are missing from index.html.");
            alert("Unable to open Cash Movement. The dialog is missing from index.html.");
            return;
        }

        const expectedUrl = new URL(
            REPORT_QUOTE_BY_ITEM_PAGE_URL,
            window.location.href
        );

        const currentSrc = quoteByItemDialogFrame.getAttribute("src");

        if (
            !currentSrc ||
            currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !== expectedUrl.pathname
        ) {
            quoteByItemDialogFrame.src = REPORT_QUOTE_BY_ITEM_PAGE_URL;
        }

        // Apply compact modal dimensions.
        quoteByItemDialog.style.setProperty("box-sizing", "border-box", "important");
        quoteByItemDialog.style.setProperty("padding", "0", "important");
        quoteByItemDialog.style.setProperty("overflow", "hidden", "important");

        // Open the dialog.
        if (!quoteByItemDialog.open) {
            quoteByItemDialog.showModal();
        }
    }

    function showQuoteSummaryDialog() {
        if (!quoteSummaryDialog || !quoteSummaryDialogFrame) {
            console.error("Cash Movement dialog elements are missing from index.html.");
            alert("Unable to open Cash Movement. The dialog is missing from index.html.");
            return;
        }

        const expectedUrl = new URL(
            REPORT_QUOTE_SUMMARY_PAGE_URL,
            window.location.href
        );

        const currentSrc = quoteSummaryDialogFrame.getAttribute("src");

        if (
            !currentSrc ||
            currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !== expectedUrl.pathname
        ) {
            quoteSummaryDialogFrame.src = REPORT_QUOTE_SUMMARY_PAGE_URL;
        }

        // Apply compact modal dimensions.
        quoteSummaryDialog.style.setProperty("box-sizing", "border-box", "important");
        quoteSummaryDialog.style.setProperty("padding", "0", "important");
        quoteSummaryDialog.style.setProperty("overflow", "hidden", "important");

        // Open the dialog.
        if (!quoteSummaryDialog.open) {
            quoteSummaryDialog.showModal();
        }
    }

    function showCustomerBalanceDialog() {
        if (!customerBalanceDialog || !customerBalanceDialogFrame) {
            console.error("Cash Movement dialog elements are missing from index.html.");
            alert("Unable to open Cash Movement. The dialog is missing from index.html.");
            return;
        }

        const expectedUrl = new URL(
            REPORT_CUSTOMER_BALANCE_PAGE_URL,
            window.location.href
        );

        const currentSrc = customerBalanceDialogFrame.getAttribute("src");

        if (
            !currentSrc ||
            currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !== expectedUrl.pathname
        ) {
            customerBalanceDialogFrame.src = REPORT_CUSTOMER_BALANCE_PAGE_URL;
        }

        // Apply compact modal dimensions.
        customerBalanceDialog.style.setProperty("box-sizing", "border-box", "important");
        customerBalanceDialog.style.setProperty("padding", "0", "important");
        customerBalanceDialog.style.setProperty("overflow", "hidden", "important");

        // Open the dialog.
        if (!customerBalanceDialog.open) {
            customerBalanceDialog.showModal();
        }
    }

    function showCashMovementDialog() {
        if (!cashMovementDialog || !cashMovementDialogFrame) {
            console.error("Cash Movement dialog elements are missing from index.html.");
            alert("Unable to open Cash Movement. The dialog is missing from index.html.");
            return;
        }

        const expectedUrl = new URL(
            REPORT_CASH_MOVEMENT_PAGE_URL,
            window.location.href
        );

        const currentSrc = cashMovementDialogFrame.getAttribute("src");

        if (
            !currentSrc ||
            currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !== expectedUrl.pathname
        ) {
            cashMovementDialogFrame.src = REPORT_CASH_MOVEMENT_PAGE_URL;
        }

        // Apply compact modal dimensions.
        cashMovementDialog.style.setProperty("box-sizing", "border-box", "important");
        cashMovementDialog.style.setProperty("padding", "0", "important");
        cashMovementDialog.style.setProperty("overflow", "hidden", "important");

        // Open the dialog.
        if (!cashMovementDialog.open) {
            cashMovementDialog.showModal();
        }
    }

    function showBalanceSheetDialog() {
        if (!balanceSheetDialog || !balanceSheetDialogFrame) {
            console.error("Sales Journals dialog elements are missing from index.html.");
            alert("Unable to open Sales Journals. The dialog is missing from index.html.");
            return;
        }

        const expectedUrl = new URL(
            REPORT_BALANCE_SHEET_PAGE_URL,
            window.location.href
        );

        const currentSrc = balanceSheetDialogFrame.getAttribute("src");

        if (
            !currentSrc ||
            currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !== expectedUrl.pathname
        ) {
            balanceSheetDialogFrame.src = REPORT_BALANCE_SHEET_PAGE_URL;
        }

        // Apply compact modal dimensions.
        balanceSheetDialog.style.setProperty("box-sizing", "border-box", "important");
        balanceSheetDialog.style.setProperty("padding", "0", "important");
        balanceSheetDialog.style.setProperty("overflow", "hidden", "important");

        if (!balanceSheetDialog.open) {
            balanceSheetDialog.showModal();
        }
    }

    function showIncomeStatementDialog() {
        if (!incomeStatementDialog || !incomeStatementDialogFrame) {
            console.error("Income Statement dialog elements are missing from index.html.");
            alert("Unable to open Income Statement. The dialog is missing from index.html.");
            return;
        }

        const expectedUrl = new URL(
            REPORT_INCOME_STATEMENT_PAGE_URL,
            window.location.href
        );

        const currentSrc = incomeStatementDialogFrame.getAttribute("src");

        if (
            !currentSrc ||
            currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !== expectedUrl.pathname
        ) {
            incomeStatementDialogFrame.src = REPORT_INCOME_STATEMENT_PAGE_URL;
        }

        // Compact Income Statement dialog
        incomeStatementDialog.style.setProperty("box-sizing", "border-box", "important");

        // Reduce the unnecessary bottom whitespace

        incomeStatementDialog.style.setProperty("padding", "0", "important");
        incomeStatementDialog.style.setProperty("overflow", "hidden", "important");

        // Ensure the iframe fills the dialog
        incomeStatementDialogFrame.style.setProperty("border", "0", "important");
        incomeStatementDialogFrame.style.setProperty("display", "block", "important");

        if (!incomeStatementDialog.open) {
            incomeStatementDialog.showModal();
        }
    }

    function showtrialBalanceDialogDialog() {
        if (!trialBalanceDialog || !trialBalanceDialogFrame) {
            console.error("Customer Documents dialog elements are missing from index.html.");
            alert("Unable to open Customer Documents. The dialog is missing from index.html.");
            return;
        }

        const expectedUrl = new URL(REPORT_TRIAL_BALANCE_PAGE_URL, window.location.href);
        const currentSrc = trialBalanceDialogFrame.getAttribute("src");

        if (!currentSrc || currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !== expectedUrl.pathname) {
            trialBalanceDialogFrame.src = REPORT_TRIAL_BALANCE_PAGE_URL;
        }

        // Enforce the compact report-dialog dimensions at open time.
        trialBalanceDialog.style.setProperty("box-sizing", "border-box", "important");
        trialBalanceDialog.style.setProperty("padding", "0", "important");
        trialBalanceDialog.style.setProperty("overflow", "hidden", "important");

        if (!trialBalanceDialog.open) {
            trialBalanceDialog.showModal();
        }
    }

    function showsalesByItemDialogDialog() {
        if (!salesByItemDialog || !salesByItemDialogFrame) {
            console.error("Customer Documents dialog elements are missing from index.html.");
            alert("Unable to open Customer Documents. The dialog is missing from index.html.");
            return;
        }

        const expectedUrl = new URL(REPORT_SALES_BY_ITEM_PAGE_URL, window.location.href);
        const currentSrc = salesByItemDialogFrame.getAttribute("src");

        if (!currentSrc || currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !== expectedUrl.pathname) {
            salesByItemDialogFrame.src = REPORT_SALES_BY_ITEM_PAGE_URL;
        }

        // Enforce the compact report-dialog dimensions at open time.
        salesByItemDialog.style.setProperty("box-sizing", "border-box", "important");
        salesByItemDialog.style.setProperty("padding", "0", "important");
        salesByItemDialog.style.setProperty("overflow", "hidden", "important");

        if (!salesByItemDialog.open) {
            salesByItemDialog.showModal();
        }
    }

    function showsalesJournalDialogDialog() {
        if (!salesJournalsDialog || !salesJournalsDialogFrame) {
            console.error("Customer Documents dialog elements are missing from index.html.");
            alert("Unable to open Customer Documents. The dialog is missing from index.html.");
            return;
        }

        const expectedUrl = new URL(REPORT_SALES_JOURNALS_PAGE_URL, window.location.href);
        const currentSrc = salesJournalsDialogFrame.getAttribute("src");

        if (!currentSrc || currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !== expectedUrl.pathname) {
            salesJournalsDialogFrame.src = REPORT_SALES_JOURNALS_PAGE_URL;
        }

        // Enforce the compact report-dialog dimensions at open time.
        salesJournalsDialog.style.setProperty("box-sizing", "border-box", "important");
        salesJournalsDialog.style.setProperty("padding", "0", "important");
        salesJournalsDialog.style.setProperty("overflow", "hidden", "important");

        if (!salesJournalsDialog.open) {
            salesJournalsDialog.showModal();
        }
    }

    function showsalesByCashierDialogDialog() {
        if (!salesByCashierDialog || !salesByCashierDialogFrame) {
            console.error("Customer Documents dialog elements are missing from index.html.");
            alert("Unable to open Customer Documents. The dialog is missing from index.html.");
            return;
        }

        const expectedUrl = new URL(REPORT_SALES_BY_CASHIER_PAGE_URL, window.location.href);
        const currentSrc = salesByCashierDialogFrame.getAttribute("src");

        if (!currentSrc || currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !== expectedUrl.pathname) {
            salesByCashierDialogFrame.src = REPORT_SALES_BY_CASHIER_PAGE_URL;
        }

        // Enforce the compact report-dialog dimensions at open time.
        salesByCashierDialog.style.setProperty("box-sizing", "border-box", "important");
        salesByCashierDialog.style.setProperty("padding", "0", "important");
        salesByCashierDialog.style.setProperty("overflow", "hidden", "important");

        if (!salesByCashierDialog.open) {
            salesByCashierDialog.showModal();
        }
    }

    function showsalesBySalesRepDialogDialog() {
        if (!salesBySalesRepDialog || !salesBySalesRepDialogFrame) {
            console.error("Customer Documents dialog elements are missing from index.html.");
            alert("Unable to open Customer Documents. The dialog is missing from index.html.");
            return;
        }

        const expectedUrl = new URL(REPORT_SALES_BY_SALES_REP_PAGE_URL, window.location.href);
        const currentSrc = salesBySalesRepDialogFrame.getAttribute("src");

        if (!currentSrc || currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !== expectedUrl.pathname) {
            salesBySalesRepDialogFrame.src = REPORT_SALES_BY_SALES_REP_PAGE_URL;
        }

        // Enforce the compact report-dialog dimensions at open time.
        salesBySalesRepDialog.style.setProperty("box-sizing", "border-box", "important");
        salesBySalesRepDialog.style.setProperty("padding", "0", "important");
        salesBySalesRepDialog.style.setProperty("overflow", "hidden", "important");

        if (!salesBySalesRepDialog.open) {
            salesBySalesRepDialog.showModal();
        }
    }

    function showdetailedLedgerByCustomerDialogDialog() {
        if (!detailedLedgerByCustomerDialog || !detailedLedgerByCustomerDialogFrame) {
            console.error("Customer Documents dialog elements are missing from index.html.");
            alert("Unable to open Customer Documents. The dialog is missing from index.html.");
            return;
        }

        const expectedUrl = new URL(REPORT_DETAILED_LEDGER_BY_CUSTOMER_PAGE_URL, window.location.href);
        const currentSrc = detailedLedgerByCustomerDialogFrame.getAttribute("src");

        if (!currentSrc || currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !== expectedUrl.pathname) {
            detailedLedgerByCustomerDialogFrame.src = REPORT_DETAILED_LEDGER_BY_CUSTOMER_PAGE_URL;
        }

        // Enforce the compact report-dialog dimensions at open time.
        detailedLedgerByCustomerDialog.style.setProperty("box-sizing", "border-box", "important");
        detailedLedgerByCustomerDialog.style.setProperty("padding", "0", "important");
        detailedLedgerByCustomerDialog.style.setProperty("overflow", "hidden", "important");

        if (!detailedLedgerByCustomerDialog.open) {
            detailedLedgerByCustomerDialog.showModal();
        }
    }

    function showsalesBySalesCashierDialogDialog() {
        if (!salesBySalesCashierDialog || !salesBySalesCashierDialogFrame) {
            console.error("Customer Documents dialog elements are missing from index.html.");
            alert("Unable to open Customer Documents. The dialog is missing from index.html.");
            return;
        }

        const expectedUrl = new URL(REPORT_SALES_BY_CUSTOMER_PAGE_URL, window.location.href);
        const currentSrc = salesBySalesCashierDialogFrame.getAttribute("src");

        if (!currentSrc || currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !== expectedUrl.pathname) {
            salesBySalesCashierDialogFrame.src = REPORT_SALES_BY_CUSTOMER_PAGE_URL;
        }

        // Enforce the compact report-dialog dimensions at open time.
        salesBySalesCashierDialog.style.setProperty("box-sizing", "border-box", "important");
        salesBySalesCashierDialog.style.setProperty("padding", "0", "important");
        salesBySalesCashierDialog.style.setProperty("overflow", "hidden", "important");

        if (!salesBySalesCashierDialog.open) {
            salesBySalesCashierDialog.showModal();
        }
    }

    function showsalesByCategoryGPDialogDialog() {
        if (!salesByCategoryGPDialog || !salesByCategoryGPDialogFrame) {
            console.error("Customer Documents dialog elements are missing from index.html.");
            alert("Unable to open Customer Documents. The dialog is missing from index.html.");
            return;
        }

        const expectedUrl = new URL(REPORT_SALES_BY_CATEGORY_GP_PAGE_URL, window.location.href);
        const currentSrc = salesByCategoryGPDialogFrame.getAttribute("src");

        if (!currentSrc || currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !== expectedUrl.pathname) {
            salesByCategoryGPDialogFrame.src = REPORT_SALES_BY_CATEGORY_GP_PAGE_URL;
        }

        // Enforce the compact report-dialog dimensions at open time.
        salesByCategoryGPDialog.style.setProperty("box-sizing", "border-box", "important");
        salesByCategoryGPDialog.style.setProperty("padding", "0", "important");
        salesByCategoryGPDialog.style.setProperty("overflow", "hidden", "important");

        if (!salesByCategoryGPDialog.open) {
            salesByCategoryGPDialog.showModal();
        }
    }

    function showCustomerDocumentsDialog(selectedDocType = null) {
        if (!customerDocumentsDialog || !customerDocumentsDialogFrame) {
            console.error("Customer Documents dialog elements are missing from index.html.");
            alert("Unable to open Customer Documents. The dialog is missing from index.html.");
            return;
        }

        // The Reports menu determines the document type:
        // Tax Invoice = 1, Credit Note = 2, Quotation = 3, Sales Order = 4.
        const validDocTypes = new Set(["1", "2", "3", "4"]);
        const docType = selectedDocType == null ? null : String(selectedDocType);
        const expectedUrl = new URL(REPORT_CUSTOMER_DOCS_PAGE_URL, window.location.href);
        const currentSrc = customerDocumentsDialogFrame.getAttribute("src");

        if (!currentSrc || currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).pathname !== expectedUrl.pathname) {
            customerDocumentsDialogFrame.onload = () => {
                applyCustomerDocumentType(docType);
            };
            customerDocumentsDialogFrame.src = REPORT_CUSTOMER_DOCS_PAGE_URL;
        } else {
            // The criteria page may already be loaded. Apply the new menu selection
            // directly without reloading the iframe or changing the user's other filters.
            applyCustomerDocumentType(docType);
        }

        function applyCustomerDocumentType(type) {
            if (!type || !validDocTypes.has(type)) return;

            try {
                const docTypeSelect =
                    customerDocumentsDialogFrame.contentDocument?.getElementById("docType");

                if (docTypeSelect) {
                    docTypeSelect.value = type;
                    docTypeSelect.dispatchEvent(new Event("change", { bubbles: true }));
                }
            } catch (error) {
                console.error("Could not apply the selected customer document type:", error);
            }
        }

        // Enforce the compact report-dialog dimensions at open time.
        customerDocumentsDialog.style.setProperty("box-sizing", "border-box", "important");
        customerDocumentsDialog.style.setProperty("padding", "0", "important");
        customerDocumentsDialog.style.setProperty("overflow", "hidden", "important");

        if (!customerDocumentsDialog.open) {
            customerDocumentsDialog.showModal();
        }
    }

    window.addEventListener("message", event => {
        if (event.origin !== window.location.origin) return;

        const data = event.data;
        if (!data || data.type !== "BACKOFFICE_CLOSE_MODAL" ||
            data.modal !== "customerdocuments") return;

        if (customerDocumentsDialog?.open) {
            customerDocumentsDialog.close();
        }
    });

    if (customerDocumentsDialog) {
        customerDocumentsDialog.addEventListener("click", event => {
            if (event.target === customerDocumentsDialog) {
                customerDocumentsDialog.close();
            }
        });
    }

    // ==========================================
    // CUSTOMER CATEGORY - MODAL (ShowDialog)
    // ==========================================
    const customerCategoryDialog = document.getElementById("customerCategoryDialog");
    const customerCategoryDialogFrame = document.getElementById("customerCategoryDialogFrame");
    const CUSTOMER_CATEGORY_MODAL_URL = `${CUSCAT_PAGE_URL}?v=4`;

    function showCustomerCategoryDialog() {
        if (!customerCategoryDialog || !customerCategoryDialogFrame) {
            console.error("Customer Category dialog elements are missing from index.html.");
            alert("Unable to open Customer Category. The dialog is missing from index.html.");
            return;
        }

        const currentSrc = customerCategoryDialogFrame.getAttribute("src");
        if (!currentSrc || currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).href !==
            new URL(CUSTOMER_CATEGORY_MODAL_URL, window.location.href).href) {
            customerCategoryDialogFrame.src = CUSTOMER_CATEGORY_MODAL_URL;
        }

        if (!customerCategoryDialog.open) customerCategoryDialog.showModal();
    }

    window.addEventListener("message", event => {
        if (event.origin !== window.location.origin) return;
        const data = event.data;
        if (!data || data.type !== "BACKOFFICE_CLOSE_MODAL" || data.modal !== "customercategory") return;
        if (customerCategoryDialog?.open) customerCategoryDialog.close();
    });

    if (customerCategoryDialog) {
        customerCategoryDialog.addEventListener("click", event => {
            if (event.target === customerCategoryDialog) customerCategoryDialog.close();
        });
    }

    // ==========================================
    // CUSTOMER PRICES - MODAL (ShowDialog)
    // ==========================================
    const customerPriceDialog = document.getElementById("customerPriceDialog");
    const customerPriceDialogFrame = document.getElementById("customerPriceDialogFrame");
    const CUSTOMER_PRICE_MODAL_URL = `${CUSTOMER_PRICE_PAGE_URL}?embedded=1`;

    function showCustomerPriceDialog() {
        if (!customerPriceDialog || !customerPriceDialogFrame) {
            console.error("Customer Prices dialog elements are missing from index.html.");
            alert("Unable to open Customer Prices. The dialog is missing from index.html.");
            return;
        }

        const currentSrc = customerPriceDialogFrame.getAttribute("src");
        if (!currentSrc || currentSrc === "about:blank" ||
            new URL(currentSrc, window.location.href).href !==
            new URL(CUSTOMER_PRICE_MODAL_URL, window.location.href).href) {
            customerPriceDialogFrame.src = CUSTOMER_PRICE_MODAL_URL;
        }

        if (!customerPriceDialog.open) customerPriceDialog.showModal();
    }

    window.addEventListener("message", event => {
        if (event.origin !== window.location.origin) return;
        if (!customerPriceDialogFrame || event.source !== customerPriceDialogFrame.contentWindow) return;

        const data = event.data;
        if (!data || data.type !== "BACKOFFICE_CLOSE_MODAL" || data.modal !== "customerprices") return;

        if (customerPriceDialog?.open) {
            customerPriceDialog.close();
        }
    });

    if (customerPriceDialog) {
        customerPriceDialog.addEventListener("click", event => {
            if (event.target === customerPriceDialog) customerPriceDialog.close();
        });

        customerPriceDialog.addEventListener("close", () => {
            customerPriceDialogFrame.src = "about:blank";
        });
    }

    function showPlaceholder(pageName) {
        if (!modulePage) return;

        if (dashboard) {
            dashboard.hidden = true;
            dashboard.style.display = "none";
        }

        modulePage.hidden = false;
        modulePage.style.display = "flex";
        modulePage.style.minHeight = "350px";
        modulePage.style.padding = "24px";
        modulePage.style.margin = "0";
        modulePage.style.width = "100%";
        modulePage.style.overflow = "visible";

        const wrapper = document.createElement("div");
        wrapper.className = "module-placeholder";

        const icon = document.createElement("div");
        icon.className = "placeholder-icon";
        icon.textContent = "▣";

        const heading = document.createElement("h2");
        heading.textContent = pageName;

        const description = document.createElement("p");
        description.textContent = `The ${pageName} module is ready for implementation.`;

        wrapper.append(icon, heading, description);
        modulePage.replaceChildren(wrapper);
    }

    function updateActiveNavigation(pageName) {
        document.querySelectorAll(".nav-item").forEach(item => {
            item.classList.remove("active");
        });

        document.querySelectorAll(".submenu-item, .submenu a").forEach(item => {
            item.classList.toggle("active", item.dataset.page === pageName);
        });

        const selected = Array.from(document.querySelectorAll("[data-page]"))
            .find(item => item.dataset.page === pageName);

        if (selected) {
            if (selected.classList.contains("nav-item")) {
                selected.classList.add("active");
            } else {
                const group = selected.closest(".menu-group");
                const button = group?.querySelector(".menu-toggle");
                const submenu = group?.querySelector(".submenu");

                if (group && button && submenu) {
                    // Keep the Dashboards menu collapsed when the Welcome Page
                    // is the default landing page. It should expand only when
                    // the user clicks its menu toggle. Other dashboard pages
                    // still expand the group so the selected page is visible.
                    if (pageName === "Dashboard" ||
                        (submenu.id === "dashboards" && !canExpandDashboards())) {
                        group.classList.remove("open");
                        button.classList.remove("open");
                        button.setAttribute("aria-expanded", "false");
                        submenu.classList.remove("open");
                    } else {
                        group.classList.add("open");
                        button.classList.add("open");
                        button.setAttribute("aria-expanded", "true");
                        submenu.classList.add("open");
                    }
                }
            }
        }
    }

    function showProcessCustomer(documentType) {
        const url = `${PROCESS_CUSTOMER_PAGE_URL}?type=${encodeURIComponent(documentType)}`;

        showModulePage(
            url,
            "CustomerProcessingPageFrame",
            `${documentType} Processing`
        );
    }

    function showProcessSupplier(documentType) {
        const url = `${PROCESS_SUPPLIER_PAGE_URL}?type=${encodeURIComponent(documentType)}`;

        showModulePage(
            url,
            "SupplierProcessingPageFrame",
            `${documentType} Processing`
        );
    }

    // ==========================================
    // PERMISSION-BASED NAVIGATION
    // ==========================================
    const PAGE_PERMISSIONS = {
        "ERPProcessCashbook": "ERPProcessCashbook",
        "ERPEditItem": "ERPEditItem",
        "ERPInventoryJournal": "ERPInventoryJournal",
        "ERPJournalEntry": "ERPJournalEntry",
        "ERPStocktake": "ERPStocktake",
        "ERPShowQty": "ERPShowQty",
        "ERPEditCustomer": "ERPEditCustomer",
        "ERPCustomerCategory": "ERPCustomerCategory",
        "ERPTaxinvoice": "ERPTaxinvoice",
        "ERPCreditNote": "ERPCreditNote",
        "ERPQuotation": "ERPQuotation",
        "ERPSalesOrder": "ERPSalesOrder",
        "ERPCustomerDicount": "ERPCustomerDicount",
        "ERPCustomerLineDiscount": "ERPCustomerLineDiscount",
        "ERPEditSupplier": "ERPEditSupplier",
        "ERPSupplierCategory": "ERPSupplierCategory",
        "ERPPurchaseOrder": "ERPPurchaseOrder",
        "ERPSupplierInvoice": "ERPSupplierInvoice",
        "ERPGRN": "ERPGRN",
        "ERPReturnDebit": "ERPReturnDebit",
        "ERPSupplierDiscount": "ERPSupplierDiscount",
        "ERPSupplierLineDiscount": "ERPSupplierLineDiscount",
        "ERPEditGL": "ERPEditGL",
        "ERPBudget": "ERPBudget",
        "ERPApproveGL": "ERPApproveGL",
        "ERPItemCategory": "ERPItemCategory",
        "ERPPriceChange": "ERPPriceChange",
        "ERPReports": "ERPReports",
        "ERPZoomSupplier": "ERPZoomSupplier",
        "ERPZoomCustomer": "ERPZoomCustomer",
        "ERPZoomGL": "ERPZoomGL",
        "ERPZoomItem": "ERPZoomItem",
        "ERPParameters": "ERPParameters",
        "ERPUserAccount": "ERPUserAccount",
        "ERPUserGroups": "ERPUserGroups",
        "ERPRunYearEnd": "ERPRunYearEnd",
        "ERPImportPasteldb": "ERPImportPasteldb",
        "ERPCRM": "ERPCRM",
        "ERPMarketing": "ERPMarketing",
        "ERPAirTime": "ERPAirTime",
        "ERPKIP": "ERPKIP",
        "ERPOrderApp": "ERPOrderApp",
        "ERPLogistics": "ERPLogistics",
        "ERPSupport": "ERPSupport",
        "ERPProudction": "ERPProudction",
        "ERPAI": "ERPAI",
        "ERPPOS": "ERPPOS",
        "ERPRestoreBackup": "ERPRestoreBackup",
        "ERPEditStore": "ERPEditStore",
        "ERPEditProcessDates": "ERPEditProcessDates",
        "ERPEditSellingPrice": "ERPEditSellingPrice",
        "ERPAllTransactions": "ERPAllTransactions",
        "ERPProcurementManagement": "ERPProcurementManagement",
        "ERPRemoveOnHold": "ERPRemoveOnHold",
        "ERPBankRecon": "ERPBankRecon",
        "ERPBulkEdit": "ERPBulkEdit",
        "ERPProforma": "ERPProforma",
        "ERPAllCustomers": "ERPAllCustomers",
        "ERPGlobalDiscount": "ERPGlobalDiscount",
        "ERPLineDiscount": "ERPLineDiscount",
        "ERPFloat": "ERPFloat",
        "ERPCashup": "ERPCashup",
        "ERPBlindCashup": "ERPBlindCashup",
        "ERPReference": "ERPReference",
        "ERPMRP": "ERPMRP",
        "ERPCopyInvoice": "ERPCopyInvoice",
        "ERPHideCostPrice": "ERPHideCostPrice",
        "ERPCloseCashup": "ERPCloseCashup",
        "ERPProcessInventoryJournal": "ERPProcessInventoryJournal",
        "ERPProcessIBT": "ERPProcessIBT",
        "ERPReportsGeneralLedger": "ERPReportsGeneralLedger",
        "ERPReportsCustomers": "ERPReportsCustomers",
        "ERPReportsSuppliers": "ERPReportsSuppliers",
        "ERPReportsInventory": "ERPReportsInventory",
        "ERPReportsPOS": "ERPReportsPOS",
        "ERPReportsLaybye": "ERPReportsLaybye",
        "ERPReportsPayouts": "ERPReportsPayouts",
        "ERPReportsSystemAuditTrail": "ERPReportsSystemAuditTrail",
        "ERPReportsVoidItemListing": "ERPReportsVoidItemListing",
        "ERPReportsUserListing": "ERPReportsUserListing",
        "ERPReportsCashupSummary": "ERPReportsCashupSummary",
        "ERPGRNPriceChange": "ERPGRNPriceChange",
        "ERPChangeRep": "ERPChangeRep",
        "ERPSerialAddEdit": "ERPSerialAddEdit",
        "ERPEnableDisableCust": "ERPEnableDisableCust",
        "ERPCustomerDoc": "ERPCustomerDoc",
        "ERPCustomerAnalysis": "ERPCustomerAnalysis",
        "ERPCustomerDetailedLedger": "ERPCustomerDetailedLedger",
        "ERPCustomerBalance": "ERPCustomerBalance",
        "ERPOutstandingQuote": "ERPOutstandingQuote",
        "ERPCustomerMonthly": "ERPCustomerMonthly",
        "ERPCustomerList": "ERPCustomerList",
        "ERPCreditLimit": "ERPCreditLimit",
        "ERPEditTaxInvoice": "ERPEditTaxInvoice",
        "ERPUpSell": "ERPUpSell",
        "ERPCustomerEditOnly": "ERPCustomerEditOnly",
        "ERPDeleteDoc": "ERPDeleteDoc",
        "ERPAIChat": "ERPAIChat",
        "ERPAIInsight": "ERPAIInsight",
        "ERPBTMode": "ERPBTMode",
        "ERPFinancialDash": "ERPFinancialDash",
        "Dashboard Management": "ERPUserGroups"
    };

    function pagePermission(pageName) {
        const declared = Array.from(document.querySelectorAll("[data-page][data-permission]"))
            .filter(item => item.dataset.page === pageName)
            .map(item => item.dataset.permission);
        const item = Array.from(document.querySelectorAll("[data-page]"))
            .find(element => element.dataset.page === pageName);
        return PAGE_PERMISSIONS[pageName] || declared[0] ||
            (item?.closest("#reports") ? "ERPReports" :
                item?.closest("#crm") ? "ERPCRM" : null);
    }

    // ==========================================
    // CENTRAL PERMISSION SERVICE
    // Available to the main window and every same-origin
    // module iframe through window.parent.BackOfficePermissions.
    // ==========================================

    function resolvePermissionKey(permissionName) {
        if (!permissionName) return null;

        const requested = String(permissionName).trim();
        const mapped = PAGE_PERMISSIONS[requested] || requested;
        const permissions = window.BackOfficeAuth.permissions || {};
        const actualKey = Object.keys(permissions).find(
            key => key.toLowerCase() === String(mapped).toLowerCase()
        );

        return actualKey || null;
    }

    function permissionIsAllowed(permissionName) {
        const key = resolvePermissionKey(permissionName);
        if (!key) return false;

        return Number(window.BackOfficeAuth.permissions[key]) === 1;
    }

    function showPermissionDeniedDialog(permissionName) {
        const permissionLabel = String(permissionName || "this function");

        // Reuse the existing application access-denied dialog if present.
        const existingModal = document.getElementById("accessDeniedModal");
        if (existingModal) {
            const message = existingModal.querySelector(
                "[data-access-denied-message], .access-denied-message, p"
            );
            if (message) {
                message.textContent =
                    `You are not permitted to perform this function. Please contact your system administrator.`;
            }
            existingModal.classList.add("show");
            return Promise.resolve();
        }

        // Create a reusable custom dialog when the shell has no modal markup.
        let overlay = document.getElementById("backOfficePermissionDialog");
        if (!overlay) {
            overlay = document.createElement("div");
            overlay.id = "backOfficePermissionDialog";
            overlay.setAttribute("role", "presentation");
            overlay.innerHTML = `
                <div class="bo-permission-dialog erp-modal erp-modal--compact" role="alertdialog"
                     aria-modal="true" aria-labelledby="boPermissionTitle"
                     aria-describedby="boPermissionMessage">
                    <div class="bo-permission-icon" aria-hidden="true">!</div>
                    <h2 id="boPermissionTitle">Access Denied</h2>
                    <p id="boPermissionMessage"></p>
                    <div class="bo-permission-actions">
                        <button type="button" id="boPermissionClose">Close</button>
                    </div>
                </div>`;

            const style = document.createElement("style");
            style.textContent = `
                #backOfficePermissionDialog {
                    position: fixed; inset: 0; z-index: 2147483000;
                    display: flex; align-items: center; justify-content: center;
                    padding: 20px; background: rgba(10, 22, 42, .58);
                    backdrop-filter: blur(3px);
                }
                #backOfficePermissionDialog .bo-permission-dialog { padding: 28px;
                    border: 1px solid #dce3ed; border-radius: 14px;
                    background: #fff; color: #17243b;
                    box-shadow: 0 22px 65px rgba(0,0,0,.24);
                    font-family: "Segoe UI", Arial, sans-serif;
                    text-align: center;
                }
                #backOfficePermissionDialog .bo-permission-icon {
                    width: 42px; height: 42px; margin: 0 auto 12px;
                    display: grid; place-items: center; border-radius: 50%;
                    background: #fff2e8; color: #b45309;
                    font-size: 24px; font-weight: 800;
                }
                #backOfficePermissionDialog h2 {
                    margin: 0 0 10px; color: #18181B; font-size: 20px;
                }
                #backOfficePermissionDialog p {
                    margin: 0; color: #64748b; font-size: 13px; line-height: 1.65;
                }
                #backOfficePermissionDialog .bo-permission-actions {
                    display: flex; justify-content: center; margin-top: 22px;
                }
                #backOfficePermissionDialog button {
                    min-width: 100px; padding: 10px 20px; border: 0;
                    border-radius: 7px; background: #18181B; color: #fff;
                    font-weight: 700; cursor: pointer;
                }`;
            document.head.appendChild(style);
            document.body.appendChild(overlay);
        }

        const message = overlay.querySelector("#boPermissionMessage");
        if (message) {
            message.textContent =
                `You are not permitted to perform this function. Please contact your system administrator.`;
        }

        return new Promise(resolve => {
            const close = () => {
                overlay.remove();
                resolve();
            };
            overlay.querySelector("#boPermissionClose").onclick = close;
            overlay.onclick = event => {
                if (event.target === overlay) close();
            };
            const onKeyDown = event => {
                if (event.key === "Escape") {
                    document.removeEventListener("keydown", onKeyDown);
                    close();
                }
            };
            document.addEventListener("keydown", onKeyDown, { once: true });
            overlay.querySelector("#boPermissionClose").focus();
        });
    }

    window.BackOfficePermissions = {
        // Returns true only when the requested permission exists and equals 1.
        has: permissionIsAllowed,
        hasPermission: permissionIsAllowed,

        // Check permission and show the central custom dialog when denied.
        async require(permissionName) {
            if (central) {
                try { await central.refreshPermissions(); }
                catch (error) { await showPermissionDeniedDialog(permissionName); return false; }
            }
            if (permissionIsAllowed(permissionName)) return true;
            await showPermissionDeniedDialog(permissionName);
            return false;
        },

        // Useful when a page needs to enable/disable controls on load.
        applyToElement(elementOrSelector, permissionName) {
            const element = typeof elementOrSelector === "string"
                ? document.querySelector(elementOrSelector)
                : elementOrSelector;

            if (!element) return false;

            const allowed = permissionIsAllowed(permissionName);
            element.hidden = !allowed;
            element.disabled = !allowed;
            element.setAttribute("aria-disabled", String(!allowed));
            return allowed;
        },

        // Read-only snapshot of the current user's permission values.
        getAll() {
            return { ...(window.BackOfficeAuth.permissions || {}) };
        }
    };

    // Alias for simple page-level usage.
    window.requireBackOfficePermission = permissionName =>
        window.BackOfficePermissions.require(permissionName);

    function canOpenPage(pageName) {
        const permission = pagePermission(pageName);
        return licenceAllowsPage(pageName) && (!permission || window.BackOfficePermissions.has(permission));
    }

    window.BackOfficeLicenceNavigation = Object.freeze({ canOpen: canOpenPage });

    function applyNavigationPermissions() {
        // Keep navigation visible and clickable. Authorization is enforced by
        // navigateToPage/renderPage, which display the original security modal.
        // Preserve the existing special Welcome Page/dashboard behavior.
        applyDashboardMenuPermission();
        const readOnly = !!(companyLicence?.enforced && companyLicence.restricted);
        if (readOnly) closeAllMenus();
        for (const group of document.querySelectorAll(".sidebar .menu-group")) {
            const toggle = group.querySelector("[data-menu]");
            if (!toggle) continue;
            const links = [...group.querySelectorAll("[data-page]")];
            if (toggle.classList.contains("licence-disabled")) {
                toggle.disabled = false;
                toggle.removeAttribute("aria-disabled");
                toggle.removeAttribute("title");
                toggle.classList.remove("licence-disabled");
            }
            for (const link of links)
                link.classList.toggle("licence-hidden", !!companyLicence?.enforced && !canOpenPage(link.dataset.page));
            group.classList.toggle("licence-hidden", !readOnly && !!companyLicence?.enforced &&
                (links.length ? links.every(link => link.classList.contains("licence-hidden")) : !moduleAllowed(moduleByMenu[toggle.dataset.menu])));
            if (readOnly) {
                toggle.disabled = true;
                toggle.setAttribute("aria-disabled", "true");
                toggle.title = "Unavailable in read-only mode. Renew your subscription to restore access.";
                toggle.classList.add("licence-disabled");
            }
        }

        for (const link of document.querySelectorAll("[data-page]")) {
            if (link.closest(".sidebar")) continue;
            link.classList.toggle("licence-hidden", !!companyLicence?.enforced && !canOpenPage(link.dataset.page));
        }

        const user = window.BackOfficeAuth.user;
        const roleText = document.querySelector(".role-info strong");
        if (roleText && user.groupName) roleText.textContent = user.groupName;

        const userButton = document.querySelector(".user-profile");
        if (userButton) {
            const display = user.description || user.username || "User";
            userButton.textContent = display.trim().charAt(0).toUpperCase();
            userButton.title = `${display} (${user.username || ""})`;
        }
    }

    function renderPage(pageName) {
        if (!pageName) pageName = "Dashboard";
        if (companyLicence?.enforced && !licenceAllowsPage(pageName)) {
            showLicenceHome();
            return;
        }
        licenceNavigationPage = pageName;
        if (!canOpenPage(pageName)) {
            showAccessDeniedModal();
            pageName = "Dashboard";
            const url = new URL(window.location.href);
            url.searchParams.delete("page");
            window.history.replaceState({ page: "Dashboard" }, "", url);
        }

        updateActiveNavigation(pageName);

        if (pageName === "Dashboard") {
            showModulePage(
                getDashboardPageUrl(),
                "dashboardPageFrame",
                "Executive Dashboard"
            );

        } else if (pageName === "Treasury Dashboard") {
            showModulePage(
                "treasury-dashboard.html",
                "treasuryDashboardPageFrame",
                "Treasury Dashboard"
            );

        } else if (pageName === "Dashboard Management") {
            showModulePage(
                DASHBOARD_MANAGEMENT_PAGE_URL,
                "dashboardManagementPageFrame",
                "Dashboard Management"
            );

        } else if ([
            "Products Dashboard",
            "Inventory Dashboard",
            "Sales Dashboard",
            "Finance Dashboard",
            "Procurement Dashboard",
            "Manufacturing Dashboard",
            "HR Dashboard",
            "CRM Dashboard",
            "Dashboard Management"
        ].includes(pageName)) {
            // These dashboard modules will be connected as they are implemented.
            showPlaceholder(pageName);

        } else if (pageName === "Customers") {

            showModulePage(
                CUSTOMER_PAGE_URL,
                "customerPageFrame",
                "Customer Maintenance"
            );

        } else if (pageName === "Suppliers") {

            showModulePage(
                SUPPLIER_PAGE_URL,
                "supplierPageFrame",
                "Supplier Maintenance"
            );

        } else if (pageName === "Products") {

            showModulePage(
                PRODUCT_PAGE_URL,
                "productPageFrame",
                "Product Maintenance"
            );

        } else if (pageName === "LedgerAccounts") {

            showModulePage(
                LEDGER_PAGE_URL,
                "ledgerPageFrame",
                "General Ledger Maintenance"
            );

        } else if (pageName === "SalesReps") {

            showModulePage(
                SALESMAN_PAGE_URL,
                "salesmanPageFrame",
                "Sales Rep Maintenance"
            );
        } else if (pageName === "Stores") {

            showModulePage(
                STORE_PAGE_URL,
                "storePageFrame",
                "Stores Maintenance"
            );
        } else if (pageName === "DashboardMain") {

            showModulePage(
                SALES_DASHBOARD_PAGE_URL,
                "ManagementDashboardsPageFrame",
                "Management Dashboards"
            );
        }
            //if (pageName === "DashboardMain") {
            //    showModulePage(
            //        "store-performance.html",
            //        "storePerformancePageFrame",
            //        "Store Performance"
            //    );

            //}
        else if (pageName === "Category1") {

            // Open as a true modal dialog; leave the current workspace underneath.
            showInventoryCategoryDialog();
        } else if (pageName === "Category2") {

            // Open as a true modal dialog; leave the current workspace underneath.
            showInventoryCategoryDialog2();
        } else if (pageName === "Category3") {

            // Open as a true modal dialog; leave the current workspace underneath.
            showInventoryCategoryDialog3();
        } else if (pageName === "Category4") {

            // Open as a true modal dialog; leave the current workspace underneath.
            showInventoryCategoryDialog4();
        } else if (pageName === "CustomerCategory") {

            // Open Customer Category as a modal ShowDialog over the current workspace.
            showCustomerCategoryDialog();
        } else if (pageName === "SupplierCategory") {

            showModulePage(
                SUPCAT_PAGE_URL,
                "SupplierCatPageFrame",
                "Product Categories Maintenance"
            );
        } else if (pageName === "Bank Feeds") {
            showModulePage("bankfeeds.html", "BankFeedsPageFrame", "Bank Feeds");
        } else if (pageName === "CashBook") {

            showModulePage(
                PROCESS_CASHBOOK_PAGE_URL,
                "CashBookPageFrame",
                "Processing Cash Book"
            );
        } else if (pageName === "CompanySettings") {

            showModulePage(
                COMPANY_SETTINGS_PAGE_URL,
                "CompanySettingsPageFrame",
                "Company Parameters"
            );
        } else if (pageName === "Company Settings") {

            showModulePage(
                COMPANY_SETTINGS_PAGE_URL,
                "CompanySettingsPageFrame",
                "Company Parameters"
            );
        } else if (pageName === "My Profile") {

            showModulePage(
                PROFILE_PAGE_URL,
                "profilePageFrame",
                "My Profile"
            );

        } else if (pageName === "Job Card") {

            showModulePage(
                JOB_CARD_PAGE_URL,
                "jobCardPageFrame",
                "Inventory Job Card"
            );

        } else if (pageName === "Accounts Payable") {

            showModulePage(
                ACC_PAYABLE_PAGE_URL,
                "accountPayablePageFrame",
                "Account Payable"
            );

        } else if (pageName === "JournalEntries" || pageName === "Journal Entry") {

            showModulePage(
                JORNAL_ENRTY_PAGE_URL,
                "journalEntryPageFrame",
                "Journal Entry"
            );

        } else if (pageName === "Roles & Permissions") {

            showModulePage(
                USER_GROUP_PAGE_URL,
                "userGroupPageFrame",
                "User Group Maintenance"
            );

        } else if (pageName === "User Account" || pageName === "System Users") {

            showModulePage(
                USER_ACCOUNT_PAGE_URL,
                "userAccountPageFrame",
                "User Maintenance"
            );

        } else if (pageName === "Stock Adjustments") {

            showModulePage(
                STOCK_ADJUST_PAGE_URL,
                "StockAdjustmentsPageFrame",
                "Stock Adjustments"
            );

        } else if (pageName === "Stock Transfers") {

            showModulePage(
                IBT_PAGE_URL,
                "ibtPageFrame",
                "Stock Transfers"
            );

        } else if (pageName === "ProductsDashboard") {

            showModulePage(
                PRODUCTS_DASHBOARD_PAGE_URL,
                "ProductsDashboardPageFrame",
                "ProductsDashboard"
            );

        } else if (pageName === "StorePerformance") {

            showModulePage(
                STORE_PERFORMANCE_PAGE_URL,
                "StorePerformancePageFrame",
                "Store Performance"
            );

        } else if (pageName === "MainDashboard") {

            showModulePage(
                MAIN_DASHBOARD_PAGE_URL,
                "MainDashboardPageFrame",
                "Main Dashboard"
            );

        } else if (pageName === "Customer Prices") {

            // Open Customer Prices as a modal over the current workspace,
            // matching the Customer Category ShowDialog behaviour.
            showCustomerPriceDialog();

        } else if (pageName === "Financial Statements") {

            showModulePage(
                FINANCIAL_STATEMENT_PAGE_URL,
                "financialStatementsPageFrame",
                "Financial Statements"
            );

        } else if (pageName === "Warehouses") {

            showModulePage(
                WAREHOUSE_PAGE_URL,
                "WarehousesPageFrame",
                "Warehouse Management"
            );

        } else if (pageName === "Quality Control Management") {

            showModulePage(
                QUALITY_CONTROL_PAGE_URL,
                "QualityControlPageFrame",
                "Quality Control Management"
            );

        } else if (pageName === "Smart Workflow Automation") {

            showModulePage(
                SMART_WORKFLOW_PAGE_URL,
                "SmartWorkflowPageFrame",
                "Smart Workflow"
            );

        } else if (pageName === "Container Planner") {

            showModulePage(
                CONTAINER_PLANNER_PAGE_URL,
                "ContainerPlannerPageFrame",
                "Container Planner"
            );

        } else if (pageName === "MRP") {

            showModulePage(
                MRP_PAGE_URL,
                "MRPPageFrame",
                "MRP"
            );

        } else if (pageName === "ExportImport") {

            showModulePage(
                DATA_IMPORT_EXPORT_PAGE_URL,
                "ExportImportPageFrame",
                "ExportImport"
            );

        } else if (pageName === "Manufacturing Production") {

            showModulePage(
                MANU_PAGE_URL,
                "ManufacturingProductionPlanningPageFrame",
                "Manufacturing Production"
            );

        } else if (pageName === "Work Space") {

            showModulePage(
                WORK_SPACE_PAGE_URL,
                "WorkSpacePageFrame",
                "Work Space"
            );

        } else if (pageName === "Booking") {

            showModulePage(
                BOOKING_PAGE_URL,
                "BookingPageFrame",
                "Service Booking"
            );

        } else if (pageName === "Leave") {

            showModulePage(
                LEAVE_PAGE_URL,
                "LeavePageFrame",
                "Leave Management"
            );

        } else if (pageName === "Approval Centre") {

            showModulePage(
                APPROVAL_CENTER_PAGE_URL,
                "ApprovalCentrePageFrame",
                "Approval Centre"
            );

        } else if (pageName === "Self Service") {

            showModulePage(
                EMP_SELF_SERVICE_PAGE_URL,
                "employeeSelfServicePageFrame",
                "Employee Self Service"
            );

        } else if (pageName === "Payroll Management") {

            showModulePage(
                PAYROLL_PAGE_URL,
                "payrollPageFrame",
                "Payroll Management"
            );

        } else if (pageName === "Employee") {

            showModulePage(
                EMP_MAN_PAGE_URL,
                "employeeManagementPageFrame",
                "Employee Management"
            );

        } else if (pageName === "CRM") {

            showModulePage(
                CRM_PAGE_URL,
                "crmPageFrame",
                "CUSTOMER RELATIONSHIP MANAGEMENT"
            );

        } else if (pageName === "YearEnd") {

            showModulePage(
                YEAR_END_PAGE_URL,
                "YearEndPageFrame",
                "COMPANY YEAR END"
            );

        } else if (pageName === "Accounts Receivable") {

            showModulePage(
                ACCOUNT_RECEIVABLE_PAGE_URL,
                "AccountsReceivablePageFrame",
                "Accounts Receivable"
            );

        } else if (pageName === "CreateCompany") {

            showModulePage(
                CREATE_COMPANY_PAGE_URL,
                "CreateCompanyPageFrame",
                "Create Company"
            );

        } else if (pageName === "Tax Invoice Report" ||
            pageName === "Credit Note Report" ||
            pageName === "Quotation Report" ||
            pageName === "Sales Order Report" ||
            pageName === "Receipt Report") {

            // Preset the document type from the Reports menu selection.
            // Receipt Report retains the criteria page's existing default.
            const customerDocTypeByMenu = {
                "Tax Invoice Report": "1",
                "Credit Note Report": "2",
                "Quotation Report": "3",
                "Sales Order Report": "4"
            };

            showCustomerDocumentsDialog(
                customerDocTypeByMenu[pageName] ?? null
            );

        } else if (pageName === "Sales Journals") {

            // Open the Customer Documents criteria page as a modal over the current workspace.
            showsalesJournalDialogDialog();

        } else if (pageName === "Sales by Category Store/GP") {

            // Open the Customer Documents criteria page as a modal over the current workspace.
            showsalesByCategoryGPDialogDialog();

        } else if (pageName === "Sales by Sales Rep") {

            // Open the Customer Documents criteria page as a modal over the current workspace.
            showsalesBySalesRepDialogDialog();

        } else if (pageName === "Sales by Item") {
            //GODDIE
            // Open the Customer Documents criteria page as a modal over the current workspace.
            showsalesByItemDialogDialog();

        } else if (pageName === "Trial Balance") {

            // Open the Customer Documents criteria page as a modal over the current workspace.
            showtrialBalanceDialogDialog();

        } else if (pageName === "Income Statement") {

            // Open the Customer Documents criteria page as a modal over the current workspace.
            showIncomeStatementDialog();

        } else if (pageName === "Balance Sheet") {

            // Open the Customer Documents criteria page as a modal over the current workspace.
            showBalanceSheetDialog();

        } else if (pageName === "Cash Movement") {

            // Open the Customer Documents criteria page as a modal over the current workspace.
            showCashMovementDialog();

        } else if (pageName === "Sales by Cashier") {

            // Open the Customer Documents criteria page as a modal over the current workspace.
            showsalesByCashierDialogDialog();

        } else if (pageName === "Sales by Customer") {

            // Open the Customer Documents criteria page as a modal over the current workspace.
            showsalesBySalesCashierDialogDialog();

        } else if (pageName === "By Customer") {

            // Open the Customer Documents criteria page as a modal over the current workspace.
            showdetailedLedgerByCustomerDialogDialog();

        } else if (pageName === "Balances") {

            // Open the Customer Documents criteria page as a modal over the current workspace.
            showCustomerBalanceDialog();

        } else if (pageName === "Summary") {

            // Open the Customer Documents criteria page as a modal over the current workspace.
            showQuoteSummaryDialog();

        } else if (pageName === "Details by Item") {

            // Open the Customer Documents criteria page as a modal over the current workspace.
            showQuoteByItemDialog();

        } else if (pageName === "Monthly Statement") {

            // Open the Customer Documents criteria page as a modal over the current workspace.
            showcustomerStatementDialog();

        } else if (pageName === "Age Analysis") {

            // Open the Customer Documents criteria page as a modal over the current workspace.
            showcustomerAgeAnalysisDialog();

        } else if (pageName === "Sales Analysis Codes") {

            // Open the Customer Documents criteria page as a modal over the current workspace.
            showSalesByItemSalesRepDialog();

        } else if (pageName === "Accounts") {

            // Open the Customer Documents criteria page as a modal over the current workspace.
            showCustomerListingDialog();

        } else if (pageName === "Category") {

            // Open the Customer Documents criteria page as a modal over the current workspace.
            showCustomerCategoryListDialog();

        } else if (pageName === "Credit Limit Report") {

            // Open the Customer Documents criteria page as a modal over the current workspace.
            showCustomerCreditLimitDialog();

        } else if (pageName === "Detailed Ledger") {

            // Open the Customer Documents criteria page as a modal over the current workspace.
            showDetailedLedgerDialog();

        } else if (pageName === "Cashbook Details") {

            // Open the Customer Documents criteria page as a modal over the current workspace.
            showCashBookSelectDialog();

        } else if (pageName === "Account Balances") {

            // Open the Customer Documents criteria page as a modal over the current workspace.
            showLedgerAccountBalanceDialog();

        } else if (pageName === "LedgerAccountsList") {

            // Open the Customer Documents criteria page as a modal over the current workspace.
            showLedgerAccountListingDialog();

        } else if (pageName === "Inventory Category Listing") {
            const dialog = document.getElementById("inventoryCategoryListingDialog");
            const frame = document.getElementById("inventoryCategoryListingFrame");
            frame.src = "reportSelect/inventory_category_listing.html";
            if (!dialog.open) dialog.showModal();

        } else if (pageName === "LedgerCategory") {

            // Open the Customer Documents criteria page as a modal over the current workspace.
            showLedgerCatListingDialog();

        } else if (pageName === "TaxReport") {

            // Open the Customer Documents criteria page as a modal over the current workspace.
            showTaxReportDialog();

        } else if (pageName === "Supplier Invoice Doc" ||
            pageName === "Return & Debit Doc" ||
            pageName === "Purchase Order Doc" ||
            pageName === "Goods Received Note Doc") {

            // Open the Customer Documents criteria page as a modal over the current workspace.
            showSupplierDocumentsDialog();

        } else if (pageName === "Supplier Document Analysis") {

            // Open the Customer Documents criteria page as a modal over the current workspace.
            showSupplierDocumentsSummaryDialog();

        } else if (pageName === "Purchase Journals") {

            // Open the Customer Documents criteria page as a modal over the current workspace.
            showSupplierPurchaseJournalDialog();

        } else if (pageName === "By Supplier") {

            // Open the Customer Documents criteria page as a modal over the current workspace.
            showSupplierDeltailedLedgerDialog();

        } else if (pageName === "SupplierBalances") {

            // Open the Customer Documents criteria page as a modal over the current workspace.
            showSupplierBalancesDialog();

        } else if (pageName === "Remittance") {

            // Open the Customer Documents criteria page as a modal over the current workspace.
            showsupplierRemittanceDialog();

        } else if (pageName === "SupplierAgeAnalysis") {

            // Open the Customer Documents criteria page as a modal over the current workspace.
            showsupplierAgeDialog();

        } else if (pageName === "SupplierAccounts") {

            // Open the Customer Documents criteria page as a modal over the current workspace.
            showsupplierListDialog();

        } else if (pageName === "SupplierCategoryReport") {

            // Open the Customer Documents criteria page as a modal over the current workspace.
            showsupplierCatListDialog();

        } else if (pageName === "Transaction Summary") {

            // Open the Customer Documents criteria page as a modal over the current workspace.
            showTransactionSummaryDialog();

        } else if (pageName === "Returned Items") {

            // Open the Customer Documents criteria page as a modal over the current workspace.
            showReturnedItemsDialog();

        } else if (pageName === "Day End Report") {

            // Open the Customer Documents criteria page as a modal over the current workspace.
            showDayEndDialog();

        } else if (pageName === "Detailed Transactions Audit Trail") {

            // Open the Customer Documents criteria page as a modal over the current workspace.
            showtransAuditTrialDialog();

        } else if (pageName === "ExclusiveSalesAfterDiscountByRepStore") {

            // Open the Customer Documents criteria page as a modal over the current workspace.
            showExclusiveSalesTransDialog();

        } else if (pageName === "Daily Turnover Listing") {

            // Open the Customer Documents criteria page as a modal over the current workspace.
            showDailyTurnoverListingDialog();

        } else if (pageName === "Quantities") {

            // Open the Customer Documents criteria page as a modal over the current workspace.
            showItemStockOnHandDialog();

        } else if (pageName === "Chronological per Item") {

            // Open the Customer Documents criteria page as a modal over the current workspace.
            showItemChronologyDialog();

        } else if (pageName === "Reorder") {

            // Open the Customer Documents criteria page as a modal over the current workspace.
            showInvItemOrderDialog();

        } else if (pageName === "YTD Turnover Comparision(Daily)") {

            // Open the Customer Documents criteria page as a modal over the current workspace.
            showYTDTurnoverListingDialog();

        } else if (pageName === "Inventory Valuation") {

            // Open the Customer Documents criteria page as a modal over the current workspace.
            showInventoryValuationDialog();

        } else if (pageName === "Stock Variance") {

            // Open the Customer Documents criteria page as a modal over the current workspace.
            showStockVarianceDialog();

        } else if (pageName === "Item Sequence") {

            // Open the Customer Documents criteria page as a modal over the current workspace.
            showItemSequenceDialog();

        } else if (pageName === "Transaction Summary By Customer") {

            // Open the Customer Documents criteria page as a modal over the current workspace.
            showTransSummarybyCustomersDialog();

        } else if (pageName === "Stock Transfers Report") {

            // Open the Customer Documents criteria page as a modal over the current workspace.
            showibtDialog();

        } else if (pageName === "Line Discount, Item, Category") {

            // Open the Customer Documents criteria page as a modal over the current workspace.
            showLineDiscountDialog();

        } else if (pageName === "Date Method") {

            // Open the Customer Documents criteria page as a modal over the current workspace.
            showSlowMovingDialog();

        } else if (pageName === "Daily Turnover Monthly") {

            // Open the Customer Documents criteria page as a modal over the current workspace.
            showDailyTurnoverMonthlyDialog();

        } else if (pageName === "Activity Summary") {

            // Open the Customer Documents criteria page as a modal over the current workspace.
            showActivitySummaryDialog();

        } else if (pageName === "User Listing") {

            // Open the Customer Documents criteria page as a modal over the current workspace.
            showUserListingDialog();

        } else if (pageName === "Item") {

            // Open the Customer Documents criteria page as a modal over the current workspace.
            showItemListingDialog();

        } else if (pageName === "YTD Turnover Comparision") {

            // Open the Customer Documents criteria page as a modal over the current workspace.
            showYTDTurnoverMonthlyListingDialog();

        } else if (pageName === "Payout Summary Listing") {

            // Open the Customer Documents criteria page as a modal over the current workspace.
            showPayoutSummaryDialog();

        } else if (pageName === "Cashup Summary") {

            // Open the Customer Documents criteria page as a modal over the current workspace.
            showCashupSummaryDialog();

        } else if (REPORT_DEFINITIONS[pageName]) {

            const reportName = REPORT_DEFINITIONS[pageName];
            const reportUrl = `${REPORTS_PAGE_URL}?report=${encodeURIComponent(reportName)}`;

            showModulePage(
                reportUrl,
                "ReportsPageFrame",
                `${pageName} Report`
            );

        } else if (pageName === "GeneralLedger") {

            showModulePage(
                GENERAL_LEDGER_PAGE_URL,
                "generalLedgerPageFrame",
                "GeneralLedger"
            );

        } else if (pageName === "Audit Trail") {
            showModulePage("audit-trail.html", "AuditTrailPageFrame", "System Audit Trail");

        } else if (pageName === "Backup") {

            showModulePage(
                BACKUP_PAGE_URL,
                "BackupPageFrame",
                "Backup"
            );

        } else if (CUSTOMER_TRANSACTION_TYPES[pageName]) {
            showProcessCustomer(CUSTOMER_TRANSACTION_TYPES[pageName]);
        } else if (SUPPLIER_TRANSACTION_TYPES[pageName]) {

            showProcessSupplier(SUPPLIER_TRANSACTION_TYPES[pageName]);
        } else {

            showPlaceholder(pageName);

        }

        // Close the mobile sidebar after choosing a page.
        if (sidebar) sidebar.classList.remove("mobile-open");

        document.title = `Legend Systems ERP | ${pageName}`;
        console.log("BackOffice page opened:", pageName);
    }

    function showLicenceHome() {
        licenceNavigationPage = null;
        if (dashboard) dashboard.style.display = "none";
        if (!modulePage) return;
        modulePage.hidden = false;
        modulePage.style.display = "block";
        const panel = document.createElement("section");
        panel.className = "workspace-licence-home";
        const heading = document.createElement("h2");
        heading.textContent = companyLicence.restricted ? "Read-only workspace" : "Company workspace";
        panel.append(heading);
        const add = (text, click) => {
            const button = document.createElement("button");
            button.type = "button";
            button.textContent = text;
            button.addEventListener("click", click);
            panel.append(button);
        };
        add("Subscription information", () => window.BackOfficeLicenceNotice?.show());
        if (companyLicence.restricted) {
            const note = document.createElement("p");
            note.textContent = "Your subscription limits this workspace to authorised historical reports and data exports.";
            panel.append(note);
            if (canOpenPage("Financial Statements")) add("Financial statements", () => void navigateToPage("Financial Statements"));
            if (company?.erpAdministrator && permissionIsAllowed("ERPParameters")) for (const [label, type] of [
                ["Export inventory", "inventory"], ["Export selling prices", "selling-prices"], ["Export ledger accounts", "ledger-accounts"]
            ]) add(label, async () => {
                try {
                    const response = await central.request(window.apiUrl("api/data-transfer/export/" + type));
                    if (!response.ok) throw new Error("Export unavailable for this account.");
                    const url = URL.createObjectURL(await response.blob());
                    const link = document.createElement("a");
                    link.href = url;
                    link.download = type + ".csv";
                    link.click();
                    setTimeout(() => URL.revokeObjectURL(url), 1000);
                } catch (error) { note.textContent = error.message; }
            });
        }
        modulePage.replaceChildren(panel);
    }

    async function navigateToPage(pageName, updateHistory = true) {
        if (typeof pageName === "string" && pageName.trim() === "Supplier Document Analysis") {
            pageName = "Supplier Document Analysis";
        }
        if (!pageName) return;

        if (central && pagePermission(pageName)) {
            try { await central.refreshPermissions(); }
            catch (error) { showAccessDeniedModal(); return; }
        }
        if (companyLicence?.enforced && !licenceAllowsPage(pageName)) { showLicenceHome(); return; }
        if (!canOpenPage(pageName)) { showAccessDeniedModal(); return; }
        renderPage(pageName);

        if (updateHistory) {
            const url = new URL(window.location.href);

            if (pageName === "Dashboard") {
                url.searchParams.delete("page");
            } else {
                url.searchParams.set("page", pageName);
            }

            window.history.pushState({ page: pageName }, "", url);
        }
    }

    // ==========================================
    // NAVIGATION CLICK HANDLER
    // ==========================================

    document.addEventListener("click", event => {
        const link = event.target.closest(
            ".submenu-item, .submenu a, .nav-item[data-page]:not(.menu-toggle), .profile-dropdown [data-page]"
        );

        if (!link) return;

        event.preventDefault();

        const pageName = link.dataset.page;
        if (pageName) navigateToPage(pageName);
    });

    // Browser back/forward support.
    window.addEventListener("popstate", event => {
        const pageName =
            event.state?.page ||
            new URL(window.location.href).searchParams.get("page") ||
            "Dashboard";

        navigateToPage(pageName, false);
    });

    // ==========================================
    // PROFILE DROPDOWN
    // ==========================================

    const profileBtn = document.getElementById("profileBtn");
    const profileDropdown = document.getElementById("profileDropdown");

    if (profileBtn && profileDropdown) {
        profileBtn.addEventListener("click", event => {
            event.stopPropagation();
            const isOpen = profileDropdown.classList.toggle("open");
            profileBtn.setAttribute("aria-expanded", String(isOpen));
        });

        document.addEventListener("click", event => {
            if (!event.target.closest(".profile-container")) {
                profileDropdown.classList.remove("open");
                profileBtn.setAttribute("aria-expanded", "false");
            }
        });
    }

    // ==========================================
    // REPORTING PERIOD FILTER
    // ==========================================

    const months = [
        "January", "February", "March", "April",
        "May", "June", "July", "August",
        "September", "October", "November", "December"
    ];

    const now = new Date();
    const currentYear = now.getFullYear();
    const currentMonth = now.getMonth();

    function populateYears(select) {
        if (!select || select.options.length > 0) return;

        for (let year = currentYear - 5; year <= currentYear + 1; year++) {
            const option = document.createElement("option");
            option.value = String(year);
            option.textContent = String(year);
            select.appendChild(option);
        }

        select.value = String(currentYear);
    }

    function showAccessDeniedModal() {
        const modal = document.getElementById("accessDeniedModal");

        if (modal) {
            modal.classList.add("show");
        }
    }

    function closeAccessDeniedModal() {
        const modal = document.getElementById("accessDeniedModal");

        if (modal) {
            modal.classList.remove("show");
        }
    }

    function closeAccessDeniedModal() {
        const modal = document.getElementById("accessDeniedModal");

        if (modal) {
            modal.classList.remove("show");
        }
    }

    document.addEventListener("keydown", function (event) {
        if (event.key === "Escape") {
            closeAccessDeniedModal();
        }
    });

    document.addEventListener("click", function (event) {
        const modal = document.getElementById("accessDeniedModal");

        if (modal && event.target === modal) {
            closeAccessDeniedModal();
        }
    });

    function populateMonths(select) {
        if (!select || select.options.length > 0) return;

        months.forEach((month, index) => {
            const option = document.createElement("option");
            option.value = String(index);
            option.textContent = month;
            select.appendChild(option);
        });

        select.value = String(currentMonth);
    }

    const startYear = document.getElementById("startYear");
    const endYear = document.getElementById("endYear");
    const startMonth = document.getElementById("startMonth");
    const endMonth = document.getElementById("endMonth");

    populateYears(startYear);
    populateYears(endYear);
    populateMonths(startMonth);
    populateMonths(endMonth);

    const applyFilter = document.getElementById("applyFilter");

    if (applyFilter) {
        applyFilter.addEventListener("click", () => {
            if (!startYear || !endYear || !startMonth || !endMonth) return;

            const start = new Date(
                Number(startYear.value),
                Number(startMonth.value),
                1
            );

            const end = new Date(
                Number(endYear.value),
                Number(endMonth.value) + 1,
                0
            );

            if (start > end) {
                alert("The start date cannot be after the end date.");
                return;
            }

            const startDate = [
                start.getFullYear(),
                String(start.getMonth() + 1).padStart(2, "0"),
                "01"
            ].join("-");

            const endDate = [
                end.getFullYear(),
                String(end.getMonth() + 1).padStart(2, "0"),
                String(end.getDate()).padStart(2, "0")
            ].join("-");

            console.log("Reporting period selected:", { startDate, endDate });

            alert(
                "Reporting period selected: " +
                `${months[Number(startMonth.value)]} ${startYear.value} to ` +
                `${months[Number(endMonth.value)]} ${endYear.value}`
            );

            // TODO: Reload dashboard figures using startDate and endDate.
        });
    }

    // ==========================================
    // SIGN OUT
    // ==========================================
    const logoutBtn = document.getElementById("logoutBtn");
    if (logoutBtn) logoutBtn.addEventListener("click", () => window.BackOfficeAuth.logout());

    // If the existing profile button is present, offer a simple sign-out action.
    const profileButton = document.querySelector(".user-profile");
    if (profileButton && !logoutBtn) {
        profileButton.addEventListener("click", () => {
            if (confirm("Sign out of Legend Systems ERP?")) window.BackOfficeAuth.logout();
        });
    }

    window.addEventListener("backoffice-permissions-changed", event => {
        const next = event.detail || {};
        const normalize = value => JSON.stringify(Object.entries(value).sort(([a], [b]) => a.localeCompare(b)));
        if (normalize(authPermissions) === normalize(next)) return;
        for (const key of Object.keys(authPermissions)) delete authPermissions[key];
        Object.assign(authPermissions, next);
        applyNavigationPermissions();
        const page = new URL(location.href).searchParams.get("page") || "Dashboard";
        if (!canOpenPage(page)) renderPage("Dashboard");
    });
    window.addEventListener("backoffice-licence-changed", event => {
        const before = companyLicence;
        companyLicence = event.detail;
        window.BackOfficeLicenceNotice?.update(company?.company, companyLicence);
        applyNavigationPermissions();
        if (licenceNavigationPage && !licenceAllowsPage(licenceNavigationPage)) showLicenceHome();
        else if (before?.restricted && !companyLicence?.restricted) renderPage("Dashboard");
    });
    if (companyLicence) {
        window.BackOfficeLicenceNotice?.update(company?.company, companyLicence);
        setInterval(() => {
            if (!document.hidden) void central.refreshPermissions().catch(() => { });
        }, 45000);
    }
    applyNavigationPermissions();

    // ==========================================
    // INITIAL PAGE / DIRECT URL SUPPORT
    // ==========================================

    const initialPage =
        new URL(window.location.href).searchParams.get("page") ||
        "Dashboard";

    renderPage(initialPage);

    console.log("Legend Systems ERP initialized successfully.");
});
