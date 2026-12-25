document.addEventListener("DOMContentLoaded", () => {
    "use strict";

    const months = [
        "January", "February", "March", "April",
        "May", "June", "July", "August",
        "September", "October", "November", "December"
    ];

    const now = new Date();
    const currentYear = now.getFullYear();
    const currentMonth = now.getMonth();

    function populateYears(select) {
        if (!select) return;
        for (let year = currentYear - 5; year <= currentYear + 1; year++) {
            const option = document.createElement("option");
            option.value = String(year);
            option.textContent = String(year);
            select.appendChild(option);
        }
        select.value = String(currentYear);
    }

    function populateMonths(select) {
        if (!select) return;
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
            const start = new Date(Number(startYear.value), Number(startMonth.value), 1);
            const end = new Date(Number(endYear.value), Number(endMonth.value) + 1, 0);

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

            // This event is ready for the dashboard API integration.
            // Send these dates to the dashboard summary endpoint when implemented.
            console.log("Dashboard reporting period:", { startDate, endDate });
            alert(
                "Reporting period selected: " +
                `${months[Number(startMonth.value)]} ${startYear.value} to ` +
                `${months[Number(endMonth.value)]} ${endYear.value}`
            );
        });
    }
});