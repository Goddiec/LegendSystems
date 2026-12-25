(() => {
    'use strict';
    const node = (tag, text, className) => {
        const item = document.createElement(tag);
        if (text) item.textContent = text;
        if (className) item.className = className;
        return item;
    };
    const action = (text, click) => {
        const result = node('button', text);
        result.type = 'button';
        result.addEventListener('click', click);
        return result;
    };
    const displayDate = value => value ? new Date(value).toLocaleString() : '—';
    const descriptions = {
        unlicensed: 'Company unlicensed', expired: 'Subscription expired', suspended: 'Subscription suspended',
        pending: 'Subscription pending activation', today: 'Licence expires today'
    };
    let current, company, previous, popup, shown;
    let badge, detailsButton;
    function remaining(licence) {
        const hours = licence.remainingHours;
        return hours == null ? '—' : hours < 24 ? hours + (hours === 1 ? ' hour' : ' hours')
            : Math.floor(hours / 24) + (hours < 48 ? ' day' : ' days');
    }
    function label(licence) {
        return descriptions[licence.warning] ||
            (licence.warning === 'grace' ? 'Grace period: ' + remaining(licence) + ' remaining' : 'Licence expires in ' + remaining(licence));
    }
    function show(renewal = false) {
        if (!current) return;
        popup?.close();
        const info = current;
        const box = node('dialog', '', 'licence-detail workspace-licence-dialog erp-modal erp-modal--compact');
        const heading = node('h2', renewal ? 'Renew subscription' : info.warning ? label(info) : 'Subscription information');
        heading.id = 'workspace-licence-heading';
        box.setAttribute('aria-labelledby', heading.id);
        const header = node('div', '', 'workspace-licence-header');
        const emblem = node('span', info.warning ? '!' : 'i', 'workspace-licence-icon');
        emblem.setAttribute('aria-hidden', 'true');
        const titles = node('div');
        titles.append(heading, node('p', 'Legend Systems ERP · Licence Management'));
        header.append(emblem, titles);
        const grid = node('dl', '', 'licence-fields');
        for (const [name, value] of [
            ['Company', company], ['Subscription package', info.package || (info.reference ? 'Existing licence' : 'None')],
            ['Registration reference', info.reference], ['Status', info.state], ['Activation date', displayDate(info.startsAt)],
            ['Expiry date', displayDate(info.expiry)], ['Time remaining', remaining(info)],
            ['Grace period ends', info.warning === 'grace' ? displayDate(info.graceEnd) : null],
            ['Maximum authorised users', info.maxUsers], ['Maximum stores', info.maxStores],
            ['Included modules', info.modules?.join(', ')], ['Renewal contact', info.renewalContact || 'Contact your platform administrator.'],
            ['Agreed prices', info.billing?.currency && info.billing.currency + ' ' + info.billing.monthly + ' monthly / ' + info.billing.annual + ' annual'],
            ['Payment instructions', info.billing?.paymentInstructions]
        ]) {
            if (value == null || value === '') continue;
            const field = node('div');
            field.append(node('dt', name), node('dd', String(value)));
            grid.append(field);
        }
        const note = info.restricted ? 'This company is in read-only mode. You can open authorised historical reports and export existing data.'
            : 'When the licence and any grace period end, access is restricted to authorised historical reports and data exports.';
        const controls = node('div', '', 'licence-actions');
        const dismiss = action(renewal ? 'Close' : 'Remind me later', () => box.close());
        dismiss.className = 'workspace-licence-secondary';
        controls.append(dismiss);
        if (!renewal) {
            const renew = action('Renew subscription', () => show(true));
            renew.className = 'workspace-licence-primary';
            controls.append(renew);
        }
        const content = node('div', '', 'workspace-licence-content');
        content.append(grid, node('p', note, 'workspace-licence-note'));
        box.append(header, content, controls);
        document.body.append(box);
        popup = box;
        box.addEventListener('close', () => { if (popup === box) popup = null; box.remove(); }, { once: true });
        box.showModal();
    }
    function update(name, licence) {
        company = name;
        current = licence;
        if (!badge) {
            badge = action('', () => show());
            badge.className = 'workspace-licence-badge';
            const anchor = document.querySelector('.app-header .header-theme-switch');
            const header = document.querySelector('.app-header .header-right');
            if (anchor) anchor.before(badge);
            else header?.prepend(badge);
            detailsButton = action('Subscription information', () => show());
            document.getElementById('profileDropdown')?.append(detailsButton);
        }
        detailsButton.hidden = !licence;
        badge.hidden = !licence?.warning;
        if (licence?.warning) {
            badge.textContent = label(licence);
            badge.title = label(licence) + ' — View subscription details';
            badge.setAttribute('aria-label', badge.title);
            badge.dataset.level = licence.warning;
        }
        const restored = previous?.expiry && licence?.expiry && Date.parse(licence.expiry) > Date.parse(previous.expiry) &&
            licence.state !== 'Expired' && licence.state !== 'Unlicensed';
        if (restored) {
            popup?.close();
            const message = node('div', 'Subscription renewed. Licence access has been updated.', 'workspace-licence-toast');
            message.setAttribute('role', 'status');
            document.body.append(message);
            setTimeout(() => message.remove(), 7500);
        }
        const notify = (type, key) => window.dispatchEvent(new CustomEvent('backoffice-licence-notice', {
            detail: { type, key, company, expiry: licence?.expiry }
        }));
        if (licence?.noticeKey && licence.noticeKey !== shown) {
            shown = licence.noticeKey;
            notify(licence.warning, licence.noticeKey);
            show();
        }
        if (restored) notify('renewed', 'renewed:' + licence.reference + ':' + licence.expiry);
        if (previous && previous.packageId !== licence?.packageId && licence?.packageId)
            notify('package-changed', 'package:' + licence.reference + ':' + licence.packageId + ':' + licence.revision);
        previous = licence;
    }
    window.BackOfficeLicenceNotice = Object.freeze({ update, show });
})();
