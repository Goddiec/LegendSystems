let tenderTotal = 0, selectedPaymentMethod = '', tenderCart = [], isCreditNote = false, splitPaymentEnabled = false;
let permissionRequestInProgress = false;
let permissionRequestSequence = 0;
const pendingPermissionRequests = new Map();

function fmt(n) { return 'R' + Number(n || 0).toFixed(2) }

function getPaymentPermission(method) {
    const value = String(method || '').trim().toLowerCase().replace(/[\s_-]+/g, '');
    if (value === 'cash') return 'POSCashSales';
    if (value === 'account' || value === 'onaccount' || value === 'credit') return 'POSAccountSales';
    // Card, EFT, Cheque and Voucher all use POSCardSales.
    return 'POSCardSales';
}

function requestParentPermission(permission, actionLabel) {
    return new Promise(resolve => {
        const requestId = `tender-permission-${Date.now()}-${++permissionRequestSequence}`;
        pendingPermissionRequests.set(requestId, resolve);
        parent.postMessage({
            type: 'BACKOFFICE_POS_PERMISSION_REQUEST',
            requestId,
            permission,
            actionLabel
        }, '*');

        // Fail closed if the parent does not answer.
        setTimeout(() => {
            const pending = pendingPermissionRequests.get(requestId);
            if (pending) {
                pendingPermissionRequests.delete(requestId);
                pending(false);
            }
        }, 120000);
    });
}

async function requirePaymentPermission(method) {
    if (permissionRequestInProgress) return false;
    permissionRequestInProgress = true;
    try {
        const permission = getPaymentPermission(method);
        return await requestParentPermission(permission, `Use ${String(method).toUpperCase()} payment`);
    } finally {
        permissionRequestInProgress = false;
    }
}

async function requireSplitPermissions() {
    if (permissionRequestInProgress) return false;

    permissionRequestInProgress = true;
    try {
        if (!(await requestParentPermission('POSSplitTender', 'Use split payment'))) return false;

        const methods = [...new Set(getSplitPayments().map(p => getPaymentPermission(p.method)))];
        for (const permission of methods) {
            if (!(await requestParentPermission(
                permission,
                `Use ${permission.replace('POS', '').replace('Sales', '')} payment`
            ))) {
                return false;
            }
        }

        return true;
    } finally {
        permissionRequestInProgress = false;
    }
}

function initTender(data) {
    tenderCart = data.cart || [];
    tenderTotal = Number(data.total) || 0;
    isCreditNote = tenderTotal < 0;
    const displayTotal = tenderTotal;
    const vat = displayTotal * 15 / 115;
    document.getElementById('tenderDueDisplay').textContent = fmt(displayTotal);
    document.getElementById('tenderSubtotal').textContent = fmt(displayTotal - vat);
    document.getElementById('tenderVat').textContent = fmt(vat);
    document.getElementById('tenderTotal').textContent = fmt(displayTotal);
    document.getElementById('tenderItemCount').textContent = tenderCart.reduce((s, p) => s + Math.abs(Number(p.qty) || 0), 0) + ' items';
    document.getElementById('tenderOrderList').innerHTML = tenderCart.map(p => `<div class="tenderOrderItem"><span>${p.qty} × ${p[0]}</span><strong>${fmt(p[2] * p.qty)}</strong></div>`).join('');
    selectedPaymentMethod = '';
    splitPaymentEnabled = false;
    document.getElementById('splitPaymentPanel').style.display = 'none';
    document.querySelector('.tenderBody').classList.remove('split-active');
    document.getElementById('splitPaymentToggle').textContent = '＋ Split Payment';
    document.querySelectorAll('.paymentMethod').forEach(b => b.classList.remove('active'));
    const receivedInput = document.getElementById('paymentReceived');
    receivedInput.value = isCreditNote ? '0.00' : tenderTotal.toFixed(2);
    receivedInput.disabled = isCreditNote;
    document.getElementById('splitPaymentToggle').disabled = isCreditNote;
    if (isCreditNote) {
        selectedPaymentMethod = 'creditnote';
        calculateTender();
    } else {
        const cashButton = document.querySelector('.paymentMethod[data-method="cash"]');
        void selectPaymentMethod('cash', cashButton);
    }
}

function closeTender() { parent.postMessage({ type: 'BACKOFFICE_POS_TENDER_CLOSE' }, '*') }

function selectPaymentMethod(method, button) {
    if (isCreditNote || permissionRequestInProgress || splitPaymentEnabled) return;

    // Selecting a method only updates the tender UI.
    // Manager authorisation is requested when Complete Sale is clicked.
    selectedPaymentMethod = method;
    document.querySelectorAll('.paymentMethod').forEach(b => b.classList.toggle('active', b === button));

    if (method === 'account') {
        document.getElementById('paymentReceived').value = '0.00';
    } else {
        document.getElementById('paymentReceived').value = tenderTotal.toFixed(2);
    }

    calculateTender();
}

function setReceivedAmount(value) {
    if (isCreditNote || splitPaymentEnabled) return;
    document.getElementById('paymentReceived').value = value === 'exact' ? tenderTotal.toFixed(2) : Number(value).toFixed(2);
    calculateTender();
}

function toggleSplitPayment() {
    if (isCreditNote || permissionRequestInProgress) return;

    // Enabling split tender does not request authorisation.
    // POSSplitTender and each payment method are checked at Complete Sale.
    splitPaymentEnabled = !splitPaymentEnabled;
    document.getElementById('splitPaymentPanel').style.display = splitPaymentEnabled ? 'block' : 'none';
    document.querySelector('.tenderBody').classList.toggle('split-active', splitPaymentEnabled);
    document.getElementById('splitPaymentToggle').textContent = splitPaymentEnabled ? '− Single Payment' : '＋ Split Payment';
    if (splitPaymentEnabled) {
        selectedPaymentMethod = '';
        document.querySelectorAll('.paymentMethod').forEach(b => b.classList.remove('active'));
        document.getElementById('paymentReceived').value = '0.00';
    } else {
        document.getElementById('paymentReceived').value = tenderTotal.toFixed(2);
        void selectPaymentMethod('cash', document.querySelector('.paymentMethod[data-method="cash"]'));
    }
    calculateTender();
}

function addSplitPaymentRow() {
    const row = document.createElement('div');
    row.className = 'splitPaymentRow';
    row.innerHTML = '<select class="splitMethod"><option value="cash">Cash</option><option value="card">Card</option><option value="eft">EFT</option><option value="cheque">Cheque</option><option value="voucher">Voucher</option><option value="account">Account</option></select><input class="splitAmount" type="number" min="0" step="0.01" placeholder="Amount" oninput="calculateTender()"><button type="button" class="removeSplitPayment" onclick="this.parentElement.remove();calculateTender()">×</button>';
    document.querySelector('.splitPaymentPanel').insertBefore(row, document.querySelector('.addSplitPayment'));
    calculateTender();
}

function getSplitPayments() {
    return [...document.querySelectorAll('.splitPaymentRow')].map(row => ({
        method: row.querySelector('.splitMethod').value.toUpperCase(),
        amount: Math.max(0, Number(row.querySelector('.splitAmount').value) || 0)
    })).filter(p => p.amount > 0);
}

function calculateTender() {
    const received = splitPaymentEnabled
        ? getSplitPayments().reduce((sum, p) => sum + Math.round(p.amount * 100), 0) / 100
        : Math.max(0, Number(document.getElementById('paymentReceived').value) || 0);
    const amountDue = Math.abs(tenderTotal);
    if (splitPaymentEnabled) document.getElementById('splitPaymentTotal').textContent = fmt(received);
    const receivedCents = Math.round(received * 100);
    const amountDueCents = Math.round(amountDue * 100);
    const balance = isCreditNote ? 0 : Math.max(0, (amountDueCents - receivedCents) / 100);
    const change = isCreditNote ? 0 : Math.max(0, (receivedCents - amountDueCents) / 100);
    document.getElementById('paymentBalance').textContent = fmt(balance);
    document.getElementById('changeDue').textContent = fmt(change);
    const msg = document.getElementById('tenderMessage'), btn = document.getElementById('completePaymentBtn');

    if (isCreditNote) {
        msg.textContent = 'Credit Note transaction. No payment is required. Ready to save.';
        msg.className = 'tenderMessage success';
        btn.disabled = false;
    } else if (splitPaymentEnabled) {
        const splitCount = getSplitPayments().length;
        if (splitCount < 2) { msg.textContent = 'Enter at least two payment amounts for split payment.'; msg.className = 'tenderMessage'; btn.disabled = true; }
        else if (receivedCents !== amountDueCents) { msg.textContent = receivedCents > amountDueCents ? 'Split payments exceed the amount due.' : 'Split payment balance: ' + fmt(balance); msg.className = 'tenderMessage'; btn.disabled = true; }
        else { msg.textContent = 'Split payment total matches the amount due. Ready to complete sale.'; msg.className = 'tenderMessage success'; btn.disabled = false; }
    } else if (!selectedPaymentMethod) {
        msg.textContent = 'Select a payment method to continue.';
        msg.className = 'tenderMessage';
        btn.disabled = true;
    } else if (selectedPaymentMethod === 'account') {
        msg.textContent = 'Sale will be charged to the customer account. Ready to complete sale.';
        msg.className = 'tenderMessage success';
        btn.disabled = false;
    } else if (receivedCents >= amountDueCents && amountDueCents > 0) {
        msg.textContent = change > 0 ? 'Payment received. Give the customer ' + fmt(change) + ' change.' : 'Exact payment received. Ready to complete sale.';
        msg.className = 'tenderMessage success';
        btn.disabled = false;
    } else {
        msg.textContent = 'Outstanding balance: ' + fmt(balance) + '. Enter the amount received.';
        msg.className = 'tenderMessage';
        btn.disabled = true;
    }
}

async function completePayment() {
    const btn = document.getElementById('completePaymentBtn');
    if (btn.disabled || permissionRequestInProgress) return;
    btn.disabled = true;

    const received = splitPaymentEnabled
        ? getSplitPayments().reduce((sum, p) => sum + Math.round(p.amount * 100), 0) / 100
        : (selectedPaymentMethod === 'account' ? 0 : Number(document.getElementById('paymentReceived').value) || 0);
    if (!isCreditNote && !splitPaymentEnabled && selectedPaymentMethod !== 'account' && Math.round(received * 100) < Math.round(Math.abs(tenderTotal) * 100)) { calculateTender(); return; }
    const splitPayments = splitPaymentEnabled ? getSplitPayments() : [];
    if (splitPaymentEnabled && (splitPayments.length < 2 || Math.round(received * 100) !== Math.round(Math.abs(tenderTotal) * 100))) { calculateTender(); return; }

    if (!isCreditNote) {
        const approved = splitPaymentEnabled
            ? await requireSplitPermissions()
            : await requirePaymentPermission(selectedPaymentMethod);
        if (!approved) {
            document.getElementById('tenderMessage').textContent = 'Payment authorisation was not granted. The sale has not been completed.';
            document.getElementById('tenderMessage').className = 'tenderMessage';
            calculateTender();
            return;
        }
    }

    parent.postMessage({
        type: 'BACKOFFICE_POS_TENDER_COMPLETE',
        method: splitPaymentEnabled ? 'SPLIT' : (isCreditNote ? 'CASH' : selectedPaymentMethod.toUpperCase()),
        total: tenderTotal,
        received,
        splitPayments,
        change: isCreditNote ? 0 : Math.max(0, received - Math.abs(tenderTotal))
    }, '*');
}

window.addEventListener('message', e => {
    if (e.data?.type === 'BACKOFFICE_POS_TENDER_INIT') initTender(e.data);
    if (e.data?.type === 'BACKOFFICE_POS_PERMISSION_RESULT') {
        const resolve = pendingPermissionRequests.get(e.data.requestId);
        if (resolve) {
            pendingPermissionRequests.delete(e.data.requestId);
            resolve(e.data.authorised === true);
        }
    }
});

document.addEventListener('keydown', e => { if (e.key === 'Escape') closeTender() });
