/* Legend flyout presentation and keyboard interaction.
 * Keep nodes in their original navigation tree so existing route and permission
 * delegation, active-route lookup and data-page/data-permission bindings survive.
 * Manual popovers use the browser top layer to escape sidebar clipping.
 */
(() => {
    'use strict';
    const sidebar = document.getElementById('sidebar');
    if (!sidebar) return;

    const EDGE = 8;
    const opened = new Set();
    const topLayer = typeof HTMLElement.prototype.showPopover === 'function';
    const parentButton = group => group.querySelector(':scope > .report-parent');
    const popupFor = group => group.querySelector(':scope > .report-submenu');
    const groupFor = button => button.closest('.report-group');
    const disabled = node => node.matches(':disabled, [aria-disabled="true"], .permission-disabled');
    const visible = node => node && node.isConnected && node.getClientRects().length > 0 &&
        getComputedStyle(node).visibility === 'visible';
    const buttons = panel => [...panel.querySelectorAll(':scope > .submenu-item, :scope > .report-link, :scope > a[data-page], :scope > .report-group > .report-parent')]
        .filter(node => visible(node) && !disabled(node));
    let nextId = 0;
    let scheduled = false;

    function prepare(group) {
        const trigger = parentButton(group);
        const popup = popupFor(group);
        if (!trigger || !popup) return;
        if (!popup.id) {
            let id;
            do { id = 'legend-flyout-' + (++nextId); } while (document.getElementById(id));
            popup.id = id;
        }
        trigger.setAttribute('aria-controls', popup.id);
        trigger.setAttribute('aria-expanded', String(opened.has(group)));
        if (topLayer) popup.setAttribute('popover', 'manual');
        return popup;
    }

    function close(group, restoreFocus = false) {
        // Reverse order so children close before their parent.
        [...opened].reverse().filter(child => child === group || group.contains(child)).forEach(child => {
            const popup = popupFor(child);
            if (popup && topLayer && popup.matches(':popover-open')) popup.hidePopover();
            child.classList.remove('open');
            const trigger = parentButton(child);
            if (trigger) {
                trigger.classList.remove('is-selected');
                trigger.setAttribute('aria-expanded', 'false');
                delete trigger.dataset.flyoutSide;
            }
            opened.delete(child);
        });
        if (restoreFocus && visible(parentButton(group))) parentButton(group).focus({ preventScroll: true });
    }

    function closeAll() {
        [...opened].reverse().forEach(group => close(group));
    }

    function position(group) {
        const trigger = parentButton(group);
        const popup = popupFor(group);
        const root = group.closest('.submenu');
        if (!visible(sidebar) || !visible(trigger) || !root?.classList.contains('open') || disabled(trigger)) {
            close(group);
            return;
        }
        const anchor = trigger.getBoundingClientRect();
        const clip = (group.parentElement.closest('.report-submenu') || sidebar.querySelector('.sidebar-menu')).getBoundingClientRect();
        if (anchor.bottom <= clip.top || anchor.top >= clip.bottom || anchor.right <= clip.left || anchor.left >= clip.right) {
            close(group);
            return;
        }
        const { width, height } = popup.getBoundingClientRect();
        const rightSpace = window.innerWidth - EDGE - anchor.right;
        const leftSpace = anchor.left - EDGE;
        const right = rightSpace >= width + EDGE || (leftSpace < width + EDGE && rightSpace >= leftSpace);
        const x = right ? anchor.right + EDGE : anchor.left - width - EDGE;
        popup.style.left = Math.max(EDGE, Math.min(x, window.innerWidth - width - EDGE)) + 'px';
        popup.style.top = Math.max(EDGE, Math.min(anchor.top, window.innerHeight - height - EDGE)) + 'px';
        trigger.dataset.flyoutSide = right ? 'right' : 'left';
    }

    function schedulePosition() {
        if (scheduled || !opened.size) return;
        scheduled = true;
        requestAnimationFrame(() => {
            scheduled = false;
            [...opened].forEach(position);
        });
    }

    function open(group, focusFirst = false) {
        const trigger = parentButton(group);
        if (!trigger || disabled(trigger) || !visible(trigger)) return;
        const popup = prepare(group);
        if (!popup) return;
        // Close unrelated branches but keep every ancestor open.
        [...opened].reverse().forEach(other => {
            if (other !== group && !other.contains(group)) close(other);
        });
        if (!opened.has(group)) {
            opened.add(group);
            group.classList.add('open');
            trigger.classList.add('is-selected');
            trigger.setAttribute('aria-expanded', 'true');
            if (topLayer) popup.showPopover();
            position(group);
        }
        if (focusFirst && opened.has(group)) buttons(popup)[0]?.focus();
    }

    sidebar.querySelectorAll('.report-group').forEach(prepare);

    // Capture outside clicks even if a legacy sidebar handler stops propagation.
    document.addEventListener('click', event => {
        const target = event.target;
        const parent = target.closest('.report-parent');
        if (parent && sidebar.contains(parent)) {
            event.preventDefault();
            event.stopPropagation();
            if (!disabled(parent)) {
                const group = groupFor(parent);
                if (opened.has(group)) close(group);
                else open(group, event.detail === 0);
            }
            return;
        }
        if (!opened.size) return;
        if (target.closest('.submenu-item[data-page], .report-link[data-page], .menu-toggle') ||
            ![...opened].some(group => group.contains(target))) closeAll();
        // Never intercept leaf navigation: app.js continues to own it.
    }, true);

    document.addEventListener('keydown', event => {
        const target = event.target;
        const parent = target.closest('.report-parent');
        const panel = target.closest('.report-submenu, .submenu');
        if (event.key === 'Escape' && opened.size) {
            event.preventDefault();
            event.stopPropagation();
            close([...opened].at(-1), true);
            return;
        }
        if (!panel || !sidebar.contains(panel) || !target.matches('button, a')) return;
        const items = buttons(panel);
        const index = items.indexOf(target);
        if (index < 0) return;
        switch (event.key) {
            case 'ArrowDown': items[(index + 1) % items.length]?.focus(); break;
            case 'ArrowUp': items[(index - 1 + items.length) % items.length]?.focus(); break;
            case 'Home': items[0]?.focus(); break;
            case 'End': items.at(-1)?.focus(); break;
            case 'ArrowRight':
                if (!parent) return;
                open(groupFor(parent), true);
                break;
            case 'ArrowLeft':
                if (!panel.matches('.report-submenu')) return;
                close(panel.closest('.report-group'), true);
                break;
            default: return;
        }
        event.preventDefault();
        event.stopPropagation();
    });

    // Most ERP modules are embedded frames. Their clicks cannot bubble to
    // the shell, but focusing a frame blurs this window.
    window.addEventListener('blur', () => {
        setTimeout(() => {
            if (document.activeElement instanceof HTMLIFrameElement) closeAll();
        }, 0);
    });
    window.addEventListener('resize', schedulePosition);
    window.addEventListener('scroll', schedulePosition, true);
    new MutationObserver(schedulePosition).observe(sidebar, {
        subtree: true, attributes: true, attributeFilter: ['class', 'hidden', 'aria-disabled', 'disabled']
    });
})();
