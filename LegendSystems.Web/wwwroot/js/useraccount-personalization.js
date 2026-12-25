(() => {
    'use strict';
    const account = document.getElementById('userCode');
    const birthday = document.getElementById('managedBirthday');
    const employment = document.getElementById('managedEmploymentDate');
    const save = document.getElementById('saveManagedDates');
    const status = document.getElementById('managedDatesStatus');
    const panel = document.getElementById('accountPersonalization');
    let loadedCode;
    const reset = () => {
        loadedCode = null;
        birthday.value = employment.value = '';
        birthday.disabled = employment.disabled = save.disabled = true;
    };
    const url = code => window.apiUrl('api/personalization/user/' + encodeURIComponent(code) + '/dates');
    panel.addEventListener('toggle', () => { if (!panel.open) reset(); });
    document.addEventListener('click', event => {
        if (!panel.contains(event.target)) reset();
    }, { capture: true });
    document.getElementById('loadManagedDates').addEventListener('click', async () => {
        reset();
        const code = account.value.trim();
        if (!code) { status.textContent = 'Select an existing user first.'; return; }
        try {
            const response = await window.backOfficeFetch(url(code));
            if (!response.ok) throw new Error('Could not load dates for the selected user.');
            const data = await response.json();
            if (!panel.open || account.value.trim() !== code) return;
            loadedCode = code;
            birthday.value = data.dateOfBirth ?? '';
            employment.value = data.employmentDate ?? '';
            birthday.disabled = employment.disabled = save.disabled = false;
            status.textContent = '';
        } catch (error) { status.textContent = error.message; }
    });
    save.addEventListener('click', async () => {
        const code = account.value.trim();
        if (!loadedCode || code !== loadedCode) {
            reset();
            status.textContent = 'Load dates for the selected user before saving.';
            return;
        }
        save.disabled = true;
        try {
            const response = await window.backOfficeFetch(url(code), {
                method: 'PUT', headers: { 'Content-Type': 'application/json' },
                body: JSON.stringify({ dateOfBirth: birthday.value || null, employmentDate: employment.value || null })
            });
            if (!response.ok) {
                const error = await response.json().catch(() => ({}));
                throw new Error(error.message || 'Could not save dates.');
            }
            status.textContent = 'Dates saved.';
        } catch (error) { status.textContent = error.message; }
        finally { save.disabled = loadedCode !== account.value.trim(); }
    });
})();
