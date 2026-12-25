
(() => {
    "use strict";

    const root = document.getElementById("profilePage");

    if (!root || root.dataset.ready === "1") return;

    root.dataset.ready = "1";

    // Central API configuration (the parent page loads api-config.js).
    const API_HOST = window.parent && window.parent !== window
        ? window.parent
        : window;

    if (typeof API_HOST.apiUrl !== "function" ||
        typeof API_HOST.getApiHeaders !== "function") {
        throw new Error(
            "Central API configuration is unavailable. Ensure api-config.js is loaded before profile.js."
        );
    }

    const API_BASE_URL = API_HOST.apiUrl("api").replace(/\/+$/, "");

    const $ = id => document.getElementById(id);

    let savedProfile = null;
    let savedPreferences = null;

    // ==========================================
    // AUTHENTICATION
    // ==========================================

    function getAuthToken() {
        try {
            const parentAuth =
                window.parent !== window
                    ? window.parent.BackOfficeAuth
                    : null;

            return parentAuth?.token ||
                window.getBackOfficeSessionToken() ||
                null;

        } catch {
            return window.getBackOfficeSessionToken() ||
                null;
        }
    }

    // ==========================================
    // PAGE LOADING SCREEN
    // ==========================================

    let loadingRequestCount = 0;

    function showProfileLoading(message = "Loading your profile...") {
        const overlay = $("profileLoadingOverlay");
        const messageElement = $("profileLoadingMessage");

        if (messageElement) {
            messageElement.textContent = message;
        }

        if (overlay) {
            overlay.classList.add("active");
            overlay.setAttribute("aria-hidden", "false");
        }
    }

    function hideProfileLoading() {
        const overlay = $("profileLoadingOverlay");

        if (overlay) {
            overlay.classList.remove("active");
            overlay.setAttribute("aria-hidden", "true");
        }
    }

    // ==========================================
    // API REQUEST
    // ==========================================

    async function apiRequest(endpoint, method = "GET", data = null) {

        const token = getAuthToken();

        if (!token) {
            throw new Error(
                "Login token not found. Please sign in again."
            );
        }

        loadingRequestCount++;

        const action = method.toUpperCase();
        showProfileLoading(
            action === "GET"
                ? "Loading your profile information..."
                : "Saving your changes..."
        );

        try {
            let response;

            try {
                response = await window.backOfficeFetch(
                    `${API_BASE_URL}${endpoint}`,
                    {
                        method: method,

                        headers: API_HOST.getApiHeaders({
                            "Accept": "application/json",
                            "Content-Type": "application/json"
                        }),

                        body: data !== null
                            ? JSON.stringify(data)
                            : undefined
                    }
                );

            } catch (error) {
                throw new Error(
                    `Cannot connect to BackOffice API. ${error.message}`
                );
            }

            const raw = await response.text();
            let result = {};

            if (raw) {
                try {
                    result = JSON.parse(raw);
                } catch {
                    throw new Error(
                        `Invalid API response. HTTP ${response.status}`
                    );
                }
            }

            if (response.status === 401) {
                throw new Error(
                    "Your session has expired. Please sign in again."
                );
            }

            if (response.status === 403) {
                throw new Error(
                    "You are not authorised to perform this action."
                );
            }

            if (!response.ok) {
                throw new Error(
                    result.message ||
                    result.title ||
                    `API request failed. HTTP ${response.status}`
                );
            }

            if (result.success === false) {
                throw new Error(
                    result.message || "The operation was unsuccessful."
                );
            }

            return result;

        } finally {
            loadingRequestCount = Math.max(0, loadingRequestCount - 1);

            if (loadingRequestCount === 0) {
                hideProfileLoading();
            }
        }
    }

    // ==========================================
    // API RESPONSE DATA
    // ==========================================

    function getResponseData(result) {
        return result?.data ?? result;
    }

    // ==========================================
    // INLINE NOTIFICATIONS
    // ==========================================

    function showMessage(elementId, message, success = true) {

        const box = $(elementId);

        if (!box) {
            console.warn(`Message element not found: ${elementId}`);
            return;
        }

        box.textContent = message;

        box.style.background = success
            ? "#edf8f1"
            : "#fff0f0";

        box.style.border = success
            ? "1px solid #c8e8d3"
            : "1px solid #f0caca";

        box.style.color = success
            ? "#277345"
            : "#a83232";

        box.classList.add("show");
    }

    function hideMessage(elementId) {

        const box = $(elementId);

        if (box) {
            box.textContent = "";
            box.classList.remove("show");
        }
    }

    // ==========================================
    // SAFE ELEMENT VALUE
    // ==========================================

    function setValue(id, value) {

        const element = $(id);

        if (element) {
            element.value = value ?? "";
        }
    }

    function getValue(id) {

        const element = $(id);

        return element ? element.value.trim() : "";
    }

    // ==========================================
    // PROFILE SUMMARY
    // ==========================================

    function updateProfileSummary(profile) {

        const fullName =
            [
                profile.firstName,
                profile.lastName
            ]
                .filter(Boolean)
                .join(" ") ||
            profile.username ||
            "Current User";

        const initials = fullName
            .split(/\s+/)
            .filter(Boolean)
            .slice(0, 2)
            .map(x => x.charAt(0))
            .join("")
            .toUpperCase();

        if ($("profileInitials")) {
            $("profileInitials").textContent = initials;
        }

        if ($("sideFullName")) {
            $("sideFullName").textContent = fullName;
        }

        if ($("sideEmail")) {
            $("sideEmail").textContent =
                profile.email || "Signed-in account";
        }

        if ($("sideUsername")) {
            $("sideUsername").textContent =
                profile.username || "—";
        }

        if ($("sideRole")) {
            $("sideRole").textContent =
                profile.role || "USER";
        }
    }

    // ==========================================
    // PROFILE FORM DATA
    // ==========================================

    function getProfileFormData() {

        return {
            firstName: getValue("firstName"),
            lastName: getValue("lastName"),
            email: getValue("email"),
            phone: getValue("phone"),
            jobTitle: getValue("jobTitle"),
            department: getValue("department")
        };
    }

    function populateProfile(profile) {

        setValue("firstName", profile.firstName);
        setValue("lastName", profile.lastName);
        setValue("email", profile.email);
        setValue("phone", profile.phone);
        setValue("jobTitle", profile.jobTitle);
        setValue("department", profile.department);

        setValue("username", profile.username);
        setValue("role", profile.role);
        setValue("userId", profile.userId);

        setValue("language", profile.language || "en");
        setValue("dateFormat", profile.dateFormat || "yyyy-MM-dd");
        setValue("timeFormat", profile.timeFormat || "24");

        if ($("company")) {
            const company =
                sessionStorage.getItem("company_name") ||
                localStorage.getItem("company_name") ||
                "";

            $("company").value = company;
        }

        updateProfileSummary(profile);
    }

    // ==========================================
    // LOAD PROFILE
    // ==========================================

    async function loadProfile() {

        hideMessage("profileMessage");

        try {

            const result = await apiRequest("/profile/me");

            const profile = getResponseData(result);

            if (!profile || !profile.username) {
                throw new Error(
                    "The API did not return valid profile information."
                );
            }

            populateProfile(profile);

            savedProfile = getProfileFormData();

            savedPreferences = {
                language: profile.language || "en",
                dateFormat: profile.dateFormat || "yyyy-MM-dd",
                timeFormat: profile.timeFormat || "24"
            };

            console.log(
                "Profile successfully loaded from API:",
                profile
            );

        } catch (error) {

            console.error("Profile loading failed:", error);

            showMessage(
                "profileMessage",
                error.message,
                false
            );
        }
    }

    // ==========================================
    // SAVE PROFILE
    // ==========================================

    async function saveProfile(event) {

        event.preventDefault();

        const form = $("profileForm");

        const button = form?.querySelector(
            'button[type="submit"]'
        );

        if (!button) return;

        button.disabled = true;
        button.textContent = "Saving...";

        hideMessage("profileMessage");

        const data = getProfileFormData();

        try {

            const result = await apiRequest(
                "/profile/me",
                "PUT",
                data
            );

            savedProfile = { ...data };

            updateProfileSummary(data);

            showMessage(
                "profileMessage",
                result.message || "Profile updated successfully.",
                true
            );

        } catch (error) {

            console.error("Profile update failed:", error);

            showMessage(
                "profileMessage",
                error.message,
                false
            );

        } finally {

            button.disabled = false;
            button.textContent = "Save profile";
        }
    }

    // ==========================================
    // DISCARD PROFILE CHANGES
    // ==========================================

    function discardProfileChanges() {

        if (!savedProfile) return;

        Object.entries(savedProfile).forEach(([key, value]) => {

            const elementMap = {
                firstName: "firstName",
                lastName: "lastName",
                email: "email",
                phone: "phone",
                jobTitle: "jobTitle",
                department: "department"
            };

            setValue(elementMap[key], value);
        });

        hideMessage("profileMessage");
    }

    // ==========================================
    // SAVE PREFERENCES
    // ==========================================

    async function savePreferences() {

        const button = $("savePreferences");

        if (!button) return;

        button.disabled = true;
        button.textContent = "Saving...";

        hideMessage("preferencesMessage");

        const data = {
            language: getValue("language"),
            dateFormat: getValue("dateFormat"),
            timeFormat: getValue("timeFormat")
        };

        try {

            const result = await apiRequest(
                "/profile/preferences",
                "PUT",
                data
            );

            savedPreferences = { ...data };

            showMessage(
                "preferencesMessage",
                result.message || "Preferences saved successfully.",
                true
            );

        } catch (error) {

            console.error("Preference update failed:", error);

            showMessage(
                "preferencesMessage",
                error.message,
                false
            );

        } finally {

            button.disabled = false;
            button.textContent = "Save preferences";
        }
    }

    // ==========================================
    // DISCARD PREFERENCE CHANGES
    // ==========================================

    function discardPreferenceChanges() {

        if (!savedPreferences) return;

        setValue("language", savedPreferences.language);
        setValue("dateFormat", savedPreferences.dateFormat);
        setValue("timeFormat", savedPreferences.timeFormat);

        hideMessage("preferencesMessage");
    }

    // ==========================================
    // TAB NAVIGATION
    // ==========================================

    function initializeTabs() {

        root.querySelectorAll(".pf-tab").forEach(tab => {

            tab.addEventListener("click", () => {

                root.querySelectorAll(".pf-tab").forEach(item => {

                    item.classList.toggle(
                        "active",
                        item === tab
                    );
                });

                root.querySelectorAll(".pf-panel").forEach(panel => {

                    panel.classList.toggle(
                        "active",
                        panel.id === `tab-${tab.dataset.tab}`
                    );
                });
            });
        });
    }

    // ==========================================
    // INITIALIZE PAGE
    // ==========================================

    function initializePage() {

        initializeTabs();

        if ($("profileForm")) {

            $("profileForm").addEventListener(
                "submit",
                saveProfile
            );
        }

        if ($("discardProfile")) {

            $("discardProfile").addEventListener(
                "click",
                discardProfileChanges
            );
        }

        if ($("savePreferences")) {

            $("savePreferences").addEventListener(
                "click",
                savePreferences
            );
        }

        if ($("discardPreferences")) {

            $("discardPreferences").addEventListener(
                "click",
                discardPreferenceChanges
            );
        }

        loadProfile();
    }

    initializePage();

})();
