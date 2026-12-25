(() => {
    'use strict';
    const root = document.getElementById('intelPersonalization');
    const workspace = document.getElementById('intel');
    const request = (route, options) => window.backOfficeFetch(window.apiUrl('api/personalization/' + route), options);
    const element = (parent, tag, text, className) => {
        const node = document.createElement(tag);
        node.textContent = text;
        if (className) node.className = className;
        parent.append(node);
        return node;
    };
    const format = value => new Intl.DateTimeFormat(undefined, { dateStyle: 'medium', timeZone: 'UTC' }).format(new Date(value));
    const countdown = days => days === 0 ? 'Today' : days === 1 ? 'Tomorrow' : 'In ' + days + ' days';
    const label = event => ({
        colleagueBirthday: 'Birthday · ', workAnniversary: 'Work anniversary · ',
        publicHoliday: 'Public holiday · ', announcement: 'Announcement · ',
        companyEvent: 'Company event · ', observance: 'Observance · '
    })[event.type] || '';

    function render(data) {
        root.replaceChildren();
        const icon = { morning: '☀', afternoon: '◐', evening: '☾' }[data.timeOfDay] || '';
        const heading = element(root, 'h2', '');
        element(heading, 'span', icon + ' ').setAttribute('aria-hidden', 'true');
        heading.append(document.createTextNode(data.greeting));
        element(root, 'time', format(data.localDate)).dateTime = data.localDate;
        if (data.birthday) element(root, 'p', 'Happy Birthday, ' + data.displayName + '!', 'intel-birthday-note');
        if (data.anniversaryYears && data.birthday) element(root, 'p', 'Congratulations on ' + data.anniversaryYears +
            (data.anniversaryYears === 1 ? ' year' : ' years') + ' with the company!', 'intel-birthday-note');
        const events = Array.isArray(data.events) ? data.events : [];
        const today = events.filter(e => e.daysRemaining === 0);
        const future = events.filter(e => e.daysRemaining > 0).sort((a, b) => a.daysRemaining - b.daysRemaining);
        function eventList(parent, events) {
            const list = element(parent, 'ul', '');
            for (const event of events) {
                const item = element(list, 'li', '');
                element(item, 'strong', label(event) + event.title);
                element(item, 'span', format(event.date) + ' · ' + countdown(event.daysRemaining));
                if (event.daysRemaining === 0 && event.message) element(item, 'span', event.message);
            }
        }
        if (!data.birthday && dismissedBirthdayDate !== data.localDate) showFeatured(data, today, future);
        if (today.length) eventList(root, today);
        if (future.length) {
            const details = element(root, 'details', '');
            element(details, 'summary', 'Upcoming events');
            eventList(details, future);
        }
        root.hidden = false;
    }

    // Public media only: never cache authenticated API responses.
    const flagCacheName = 'backoffice-public-flags-v1';
    async function loadFlag(img, country) {
        const code = String(country || '').trim().toLowerCase();
        if (!/^[a-z]{2}$/.test(code)) return;
        const url = 'https://flagcdn.com/w320/' + code + '.png';
        let cache, response;
        try { if ('caches' in window) cache = await caches.open(flagCacheName); } catch { }
        try { response = await cache?.match(url); } catch { }
        if (!response) {
            try {
                const result = await fetch(url, { mode: 'cors', credentials: 'omit', referrerPolicy: 'no-referrer', signal: AbortSignal.timeout(8000) });
                if (!result.ok || !/^image\/png(?:;|$)/i.test(result.headers.get('content-type') || '')) throw new Error('Invalid flag');
                const blob = await result.blob();
                if (!blob.size || blob.size > 1024 * 1024) throw new Error('Invalid flag size');
                response = new Response(blob, { headers: { 'Content-Type': 'image/png' } });
                try { await cache?.put(url, response.clone()); } catch { }
            } catch { return; }
        }
        try {
            const blob = await response.blob();
            if (!img.isConnected) return;
            const objectUrl = URL.createObjectURL(blob);
            const release = () => URL.revokeObjectURL(objectUrl);
            img.addEventListener('load', () => { release(); img.hidden = false; img.nextElementSibling?.remove(); }, { once: true });
            img.addEventListener('error', release, { once: true });
            img.src = objectUrl;
        } catch { }
    }

    function showFeatured(data, today, future) {
        const event = today.find(e => e.type === 'publicHoliday') || today.find(e => e.type === 'observance') || today[0] || future[0];
        if (!data.anniversaryYears && !event) return;
        const anniversary = !!data.anniversaryYears;
        const name = anniversary ? 'Work anniversary' : event.title;
        const lower = name.toLowerCase();
        const theme = anniversary ? '🏆' : /christmas/.test(lower) ? '🎄' : /new year/.test(lower) ? '🎆' : /goodwill/.test(lower) ? '🎁' : /day of reconciliation|heritage day|freedom day|human rights day|youth day|national women.s day/.test(lower) && event.type === 'publicHoliday' ? '🇿🇦' : event.type === 'colleagueBirthday' ? '🎂' : event.type === 'announcement' ? '📣' : '📅';
        const card = element(root, 'aside', '', 'intel-featured-event celebration-centered-card');
        const art = element(card, 'div', '', 'featured-event-art');
        art.setAttribute('aria-hidden', 'true');
        const country = String(event?.countryCode || event?.country || data.countryCode || data.country || '').trim().toLowerCase();
        const useFlag = !anniversary && event.type === 'publicHoliday' && !/christmas|new year|goodwill/.test(lower) && /^[a-z]{2}$/.test(country);
        if (useFlag) {
            const flag = document.createElement('img');
            flag.className = 'featured-event-symbol featured-event-flag';
            flag.alt = 'Country flag (' + country.toUpperCase() + ')';
            flag.hidden = true;
            art.append(flag);
            element(art, 'span', '📅', 'featured-event-symbol');
            void loadFlag(flag, country);
        } else {
            element(art, 'span', theme === '🇿🇦' ? '📅' : theme, 'featured-event-symbol');
        }
        for (let i = 0; i < 12; i++) {
            const spark = element(art, 'i', '✦', 'featured-event-spark');
            spark.style.left = (5 + (i * 37) % 90) + '%';
            spark.style.top = (8 + (i * 23) % 75) + '%';
            spark.style.animationDelay = (-i * .31) + 's';
        }
        element(card, 'strong', anniversary ? 'Congratulations, ' + data.displayName + '!' : name);
        element(card, 'p', anniversary ? 'Celebrating ' + data.anniversaryYears + ' year(s) with the company.' : format(event.date) + ' · ' + countdown(event.daysRemaining), 'featured-event-date');
        if (!anniversary) element(card, 'p', event.daysRemaining === 0 && event.message ? event.message : event.daysRemaining === 0 ? 'Today · ' + (label(event).replace(/ · $/, '') || 'Special event') : 'Coming up: ' + (label(event).replace(/ · $/, '') || 'Special event'));
    }

    let dismissedBirthdayDate = null;
    function showBirthday(data, signal) {
        if (!data.birthday || signal.aborted || document.hidden ||
            workspace.classList.contains('intel-conversation') ||
            dismissedBirthdayDate === data.localDate ||
            root.querySelector('.intel-birthday-card')) return;
        const card = element(root, 'aside', '', 'intel-birthday-card');
        card.setAttribute('role', 'status');
        const art = element(card, 'div', '', 'intel-birthday-art');
        art.setAttribute('aria-hidden', 'true');
        element(art, 'span', '🎈');
        const cake = document.createElement('img');
        cake.src = '/images/intelligence-birthday.svg';
        cake.alt = '';
        art.append(cake);
        element(art, 'span', '🎈');
        const confetti = element(card, 'div', '✦　•　✦　•　✦', 'intel-confetti');
        confetti.setAttribute('aria-hidden', 'true');
        element(card, 'strong', 'Happy Birthday, ' + data.displayName + '!');
        element(card, 'p', 'Wishing you a wonderful birthday.');
        const dismiss = element(card, 'button', 'Dismiss celebration');
        dismiss.type = 'button';
        dismiss.addEventListener('click', () => {
            dismissedBirthdayDate = data.localDate;
            card.remove();
            workspace.querySelector('textarea')?.focus({ preventScroll: true });
        });
    }

    let active;
    async function load() {
        if (document.hidden || workspace.classList.contains('intel-conversation')) return;
        active?.abort();
        active = new AbortController();
        const signal = active.signal;
        try {
            const response = await request('dashboard', { signal });
            if (!response.ok) return;
            const data = await response.json();
            if (signal.aborted) return;
            const existing = root.querySelector('.intel-birthday-card');
            if (existing && data.birthday && root.dataset.localDate === data.localDate) return;
            root.dataset.localDate = data.localDate;
            render(data);
            showBirthday(data, signal);
        } catch { /* Welcome and Intelligence remain usable if personalization is unavailable. */ }
    }

    // Returning from a conversation is a new visit to the welcome screen.
    let inConversation = workspace.classList.contains('intel-conversation');
    const observer = new MutationObserver(() => {
        const next = workspace.classList.contains('intel-conversation');
        if (next === inConversation) return;
        inConversation = next;
        if (!next) {
            dismissedBirthdayDate = null;
            load();
        }
    });
    observer.observe(workspace, { attributes: true, attributeFilter: ['class'] });
    const refresh = setInterval(load, 5 * 60 * 1000);
    window.addEventListener('pagehide', () => { active?.abort(); clearInterval(refresh); observer.disconnect(); }, { once: true });
    document.addEventListener('visibilitychange', () => { if (!document.hidden) load(); });
    load();
})();
