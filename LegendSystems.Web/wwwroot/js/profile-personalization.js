(() => {
    'use strict';
    const panel = document.getElementById('celebrationPreferences');
    const status = document.getElementById('celebrationPreferenceStatus');
    const save = document.getElementById('saveCelebrationPreferences');
    const fields = [...panel.querySelectorAll('input[data-preference]')];
    const url = window.apiUrl('api/personalization/preferences');
    const tab = document.querySelector('[data-tab="preferences"]');
    let loaded = false;

    tab.addEventListener('click', async () => {
        if (loaded) return;
        try {
            const response = await window.backOfficeFetch(url);
            if (!response.ok) throw new Error();
            const preferences = await response.json();
            for (const field of fields) {
                if (field.type === 'checkbox') field.checked = preferences[field.dataset.preference] === true;
                else field.value = preferences[field.dataset.preference] ?? '';
                field.disabled = false;
            }
            loaded = true;
            save.disabled = false;
            status.textContent = '';
        } catch {
            status.textContent = 'Celebration preferences are unavailable for this company.';
        }
    });

    save.addEventListener('click', async () => {
        if (!loaded || save.disabled) return;
        const update = Object.fromEntries(fields.map(field => [
            field.dataset.preference, field.type === 'checkbox' ? field.checked : field.value || null
        ]));
        save.disabled = true;
        try {
            const response = await window.backOfficeFetch(url, {
                method: 'PUT', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(update)
            });
            if (!response.ok) {
                const error = await response.json().catch(() => ({}));
                throw new Error(error.message || 'Could not save celebration preferences.');
            }
            status.textContent = 'Celebration preferences saved.';
        } catch (error) {
            status.textContent = error.message;
        } finally {
            save.disabled = false;
        }
    });
})();
