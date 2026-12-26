/* Reusable BackOffice POS dialogs and notifications */
(function () {
    const styles = `
    .pos-dialog-overlay{position:fixed;inset:0;z-index:99999;background:rgba(0,0,0,.58);display:flex;align-items:center;justify-content:center;padding:20px;opacity:0;visibility:hidden;transition:opacity .18s ease,visibility .18s ease}
    .pos-dialog-overlay.show{opacity:1;visibility:visible}
    .pos-dialog{width:min(440px,100%);background:var(--pos-dialog-bg,#242629);color:var(--pos-dialog-text,#f4f6f8);border:1px solid var(--pos-dialog-border,#3b3d40);border-radius:14px;box-shadow:0 24px 70px rgba(0,0,0,.45);overflow:hidden;transform:translateY(8px);transition:transform .18s ease;font-family:inherit}
    .pos-dialog-overlay.show .pos-dialog{transform:translateY(0)}
    .pos-dialog-header{display:flex;align-items:center;gap:14px;padding:22px 22px 14px}
    .pos-dialog-icon{width:44px;height:44px;border-radius:12px;display:flex;align-items:center;justify-content:center;font-size:22px;flex-shrink:0;font-weight:700}
    .pos-dialog-icon.info{background:rgba(13,110,253,.15);color:#4da3ff}.pos-dialog-icon.success{background:rgba(25,135,84,.16);color:#35c985}.pos-dialog-icon.warning{background:rgba(255,193,7,.15);color:#ffc107}.pos-dialog-icon.error{background:rgba(220,53,69,.15);color:#ff6576}
    .pos-dialog-title{font-size:17px;font-weight:700;line-height:1.3}.pos-dialog-message{padding:0 22px 20px;color:var(--pos-dialog-muted,#b8bec6);font-size:14px;line-height:1.6;white-space:pre-line}
    .pos-dialog-footer{display:flex;justify-content:flex-end;gap:9px;padding:14px 22px 20px;border-top:1px solid var(--pos-dialog-border,#3b3d40)}
    .pos-dialog-btn{border:0;border-radius:8px;padding:10px 17px;font:inherit;font-size:13px;font-weight:600;cursor:pointer;transition:filter .15s,transform .15s}.pos-dialog-btn:hover{filter:brightness(1.1)}.pos-dialog-btn:active{transform:scale(.98)}
    .pos-dialog-btn.cancel{background:#414449;color:#fff}.pos-dialog-btn.primary{background:#0879cf;color:#fff}.pos-dialog-btn.danger{background:#dc3545;color:#fff}.pos-dialog-btn.success{background:#198754;color:#fff}
    .pos-toast-container{position:fixed;top:20px;right:20px;z-index:100000;display:flex;flex-direction:column;gap:10px;width:min(360px,calc(100vw - 40px))}
    .pos-toast{display:flex;align-items:flex-start;gap:12px;background:var(--pos-dialog-bg,#242629);color:var(--pos-dialog-text,#f4f6f8);border:1px solid var(--pos-dialog-border,#3b3d40);border-left:4px solid #0d6efd;border-radius:10px;padding:14px 16px;box-shadow:0 10px 30px rgba(0,0,0,.25);animation:posToastIn .2s ease;font-family:inherit}
    .pos-toast.success{border-left-color:#198754}.pos-toast.warning{border-left-color:#ffc107}.pos-toast.error{border-left-color:#dc3545}.pos-toast.info{border-left-color:#0d6efd}
    .pos-toast-icon{font-size:18px;font-weight:bold}.pos-toast-title{font-size:13px;font-weight:700;margin-bottom:3px}.pos-toast-message{font-size:12px;color:var(--pos-dialog-muted,#b8bec6);line-height:1.45}.pos-toast-close{margin-left:auto;background:none;border:0;color:inherit;opacity:.65;cursor:pointer;font-size:18px}
    @keyframes posToastIn{from{opacity:0;transform:translateX(12px)}to{opacity:1;transform:translateX(0)}}
    `;
    const style = document.createElement('style');
    style.textContent = styles;
    document.head.appendChild(style);

    const icons = { info: 'i', success: '✓', warning: '!', error: '×' };
    const overlay = document.createElement('div');
    overlay.className = 'pos-dialog-overlay';
    overlay.innerHTML = `<div class="pos-dialog" role="dialog" aria-modal="true"><div class="pos-dialog-header"><div class="pos-dialog-icon info"></div><div class="pos-dialog-title"></div></div><div class="pos-dialog-message"></div><div class="pos-dialog-footer"></div></div>`;
    document.body.appendChild(overlay);

    function close() { overlay.classList.remove('show'); }
    function dialog(options = {}) {
        const type = options.type || 'info';
        overlay.querySelector('.pos-dialog-icon').className = `pos-dialog-icon ${type}`;
        overlay.querySelector('.pos-dialog-icon').textContent = icons[type] || icons.info;
        overlay.querySelector('.pos-dialog-title').textContent = options.title || 'Notification';
        overlay.querySelector('.pos-dialog-message').textContent = options.message || '';
        const footer = overlay.querySelector('.pos-dialog-footer');
        footer.innerHTML = '';
        if (options.cancelText) {
            const cancel = document.createElement('button');
            cancel.className = 'pos-dialog-btn cancel';
            cancel.textContent = options.cancelText;
            cancel.onclick = () => { close(); if (options.onCancel) options.onCancel(); };
            footer.appendChild(cancel);
        }
        const confirm = document.createElement('button');
        confirm.className = `pos-dialog-btn ${options.confirmStyle || (type === 'error' ? 'danger' : type === 'success' ? 'success' : 'primary')}`;
        confirm.textContent = options.confirmText || 'OK';
        confirm.onclick = () => { close(); if (options.onConfirm) options.onConfirm(); };
        footer.appendChild(confirm);
        overlay.classList.add('show');
        confirm.focus();
    }
    overlay.addEventListener('click', e => { if (e.target === overlay && overlay.dataset.dismiss === 'true') close(); });
    document.addEventListener('keydown', e => { if (e.key === 'Escape' && overlay.classList.contains('show')) close(); });

    function toast(type, title, message, duration = 4500) {
        let container = document.querySelector('.pos-toast-container');
        if (!container) { container = document.createElement('div'); container.className = 'pos-toast-container'; document.body.appendChild(container); }
        const toastEl = document.createElement('div');
        toastEl.className = `pos-toast ${type}`;
        toastEl.innerHTML = `<div class="pos-toast-icon">${icons[type] || icons.info}</div><div><div class="pos-toast-title"></div><div class="pos-toast-message"></div></div><button class="pos-toast-close" aria-label="Close">×</button>`;
        toastEl.querySelector('.pos-toast-title').textContent = title || 'Notification';
        toastEl.querySelector('.pos-toast-message').textContent = message || '';
        toastEl.querySelector('.pos-toast-close').onclick = () => toastEl.remove();
        container.appendChild(toastEl);
        if (duration > 0) setTimeout(() => toastEl.remove(), duration);
    }

    window.PosDialog = {
        confirm: options => dialog({ type: options.type || 'warning', cancelText: options.cancelText || 'Cancel', confirmText: options.confirmText || 'Confirm', ...options }),
        alert: (title, message, type = 'info') => dialog({ title, message, type, confirmText: 'OK' }),
        success: (title, message) => toast('success', title, message),
        warning: (title, message) => toast('warning', title, message),
        error: (title, message) => toast('error', title, message),
        info: (title, message) => toast('info', title, message),
        close
    };
})();
