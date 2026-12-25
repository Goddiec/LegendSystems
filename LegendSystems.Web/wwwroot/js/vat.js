
/* ============================================================
   BACKOFFICE ERP - VAT LOADER

   TABLE: tbltaxtypes

   Dropdowns:
   #salesVat
   #purchaseVat

   Display:
   tax_code - tax_description

   Selected value:
   tax_code
   ============================================================ */

(function () {
    "use strict";

    // --------------------------------------------------------
    // CONFIGURATION
    // --------------------------------------------------------

    const API_HOST = window.parent && window.parent !== window
        ? window.parent
        : window;

    if (typeof API_HOST.apiUrl !== "function" ||
        typeof API_HOST.getApiHeaders !== "function") {
        throw new Error("Central API configuration is unavailable. Ensure api-config.js is loaded before this page.");
    }

    const API_BASE_URL = API_HOST.apiUrl("api").replace(/\/api$/i, "");
    const VAT_ENDPOINT = `${API_BASE_URL}/api/vat`;

    const SALES_VAT_ID = "salesVat";
    const PURCHASE_VAT_ID = "purchaseVat";

    // --------------------------------------------------------
    // HELPERS
    // --------------------------------------------------------

    function getDropdown(id) {
        return document.getElementById(id);
    }

    function setDropdownMessage(select, message) {
        if (!select) return;

        select.innerHTML = "";

        const option = document.createElement("option");
        option.value = "";
        option.textContent = message;

        select.appendChild(option);
        select.disabled = true;
    }

    function getTaxDisplayName(tax) {
        const code = String(tax.taxCode ?? "").trim();
        const description = String(tax.taxDescription ?? "").trim();

        if (code && description) {
            return `${code} - ${description}`;
        }

        return code || description || "Unnamed VAT";
    }

    // --------------------------------------------------------
    // POPULATE DROPDOWN
    // --------------------------------------------------------

    function populateVatDropdown(select, taxes) {
        if (!select) return;

        select.innerHTML = "";

        if (!taxes.length) {
            setDropdownMessage(select, "No VAT codes available");
            return;
        }

        taxes.forEach(function (tax) {
            const code = String(tax.taxCode ?? "").trim();

            if (!code) return;

            const option = document.createElement("option");

            option.value = code;
            option.textContent = getTaxDisplayName(tax);

            // Keep additional VAT information available
            option.dataset.taxDescription =
                tax.taxDescription ?? "";

            option.dataset.taxValue =
                tax.taxValue ?? 0;

            option.dataset.taxTypeCodes =
                tax.taxTypeCodes ?? "";

            select.appendChild(option);
        });

        if (select.options.length > 0) {
            select.selectedIndex = 0;
        }

        select.disabled = select.options.length === 0;
    }

    // --------------------------------------------------------
    // LOAD VAT TYPES
    // --------------------------------------------------------

    async function loadVat() {
        const salesVat = getDropdown(SALES_VAT_ID);
        const purchaseVat = getDropdown(PURCHASE_VAT_ID);

        if (!salesVat && !purchaseVat) {
            console.error(
                "VAT dropdowns not found. Expected #salesVat and #purchaseVat."
            );
            return;
        }

        if (salesVat) {
            setDropdownMessage(salesVat, "Loading VAT codes...");
        }

        if (purchaseVat) {
            setDropdownMessage(
                purchaseVat,
                "Loading VAT codes..."
            );
        }

        try {
            const response = await API_HOST.apiFetch(VAT_ENDPOINT, {
                method: "GET",
                headers: API_HOST.getApiHeaders({
                    "Accept": "application/json"
                }),
                cache: "no-store"
            });

            if (response.status === 401) {
                throw new Error(
                    "Authentication failed. Please log in again."
                );
            }

            if (response.status === 403) {
                throw new Error(
                    "You do not have permission to load VAT types."
                );
            }

            if (!response.ok) {
                const responseText = await response.text();

                throw new Error(
                    `API error ${response.status}: ${responseText}`
                );
            }

            const result = await response.json();

            if (!result || result.success !== true) {
                throw new Error(
                    result?.message || "Unable to retrieve VAT types."
                );
            }

            if (!Array.isArray(result.data)) {
                throw new Error(
                    "Invalid VAT response. Expected a data array."
                );
            }

            // Convert API records into a consistent structure.
            const taxes = result.data.map(function (tax) {
                return {
                    id: tax.id ?? tax.ID,
                    taxCode: tax.taxCode ?? tax.TaxCode ?? tax.tax_code ?? "",
                    taxDescription:
                        tax.taxDescription ??
                        tax.TaxDescription ??
                        tax.tax_description ??
                        "",
                    taxValue:
                        tax.taxValue ??
                        tax.TaxValue ??
                        tax.tax_value ??
                        0,
                    taxTypeCodes:
                        tax.taxTypeCodes ??
                        tax.TaxTypeCodes ??
                        tax.tax_type_codes ??
                        ""
                };
            });

            // Load both dropdowns from the same API response.
            populateVatDropdown(salesVat, taxes);
            populateVatDropdown(purchaseVat, taxes);

            console.info(
                `Successfully loaded ${taxes.length} VAT records.`
            );

            document.dispatchEvent(
                new CustomEvent("vatLoaded", {
                    detail: {
                        taxes: taxes
                    }
                })
            );

        } catch (error) {
            console.error("Failed to load VAT:", error);

            if (salesVat) {
                setDropdownMessage(
                    salesVat,
                    "Unable to load VAT codes"
                );
            }

            if (purchaseVat) {
                setDropdownMessage(
                    purchaseVat,
                    "Unable to load VAT codes"
                );
            }

            document.dispatchEvent(
                new CustomEvent("vatLoadError", {
                    detail: {
                        message: error.message
                    }
                })
            );
        }
    }

    // --------------------------------------------------------
    // VAT SELECTION EVENTS
    // --------------------------------------------------------

    function initialiseVatSelection() {
        const salesVat = getDropdown(SALES_VAT_ID);
        const purchaseVat = getDropdown(PURCHASE_VAT_ID);

        if (salesVat) {
            salesVat.addEventListener("change", function () {
                const selected = this.options[this.selectedIndex];

                document.dispatchEvent(
                    new CustomEvent("salesVatChanged", {
                        detail: {
                            taxCode: this.value,
                            description: selected?.dataset.taxDescription || "",
                            taxValue: selected?.dataset.taxValue || "0"
                        }
                    })
                );
            });
        }

        if (purchaseVat) {
            purchaseVat.addEventListener("change", function () {
                const selected = this.options[this.selectedIndex];

                document.dispatchEvent(
                    new CustomEvent("purchaseVatChanged", {
                        detail: {
                            taxCode: this.value,
                            description: selected?.dataset.taxDescription || "",
                            taxValue: selected?.dataset.taxValue || "0"
                        }
                    })
                );
            });
        }
    }

    // --------------------------------------------------------
    // INITIALISE
    // --------------------------------------------------------

    function initialiseVat() {
        initialiseVatSelection();
        loadVat();
    }

    // Public functions
    window.BackOfficeVat = {
        load: loadVat,

        getSalesVat: function () {
            return getDropdown(SALES_VAT_ID)?.value || "";
        },

        getPurchaseVat: function () {
            return getDropdown(PURCHASE_VAT_ID)?.value || "";
        }
    };

    if (document.readyState === "loading") {
        document.addEventListener(
            "DOMContentLoaded",
            initialiseVat,
            { once: true }
        );
    } else {
        initialiseVat();
    }

})();
