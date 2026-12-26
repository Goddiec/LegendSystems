
const { app, BrowserWindow, ipcMain, protocol } = require('electron');
const path = require('path');
const fs = require('fs');
protocol.registerSchemesAsPrivileged([{ scheme: 'legend-print', privileges: { standard: true, secure: true, supportFetchAPI: true, corsEnabled: true } }]);

// ======================================================
// APPLICATION CONFIGURATION
// ======================================================

app.setName('LegendSystemsPOS');
const localWebOrigin = (process.env.LEGEND_SYSTEMS_POS_WEB_ORIGIN || process.env.BACKOFFICE_POS_WEB_ORIGIN) === 'https://localhost:7115'
    ? 'https://localhost:7115' : null;

let mainWindow = null;

// ======================================================
// NATIVE SETTINGS STORAGE
// ======================================================

function settingsPath() {
    return path.join(app.getPath('userData'), 'settings.json');
}

function readSettings() {
    try {
        const file = settingsPath();

        if (!fs.existsSync(file)) {
            return {};
        }

        const content = fs.readFileSync(file, 'utf8');

        if (!content.trim()) {
            return {};
        }

        return JSON.parse(content);

    } catch (error) {
        console.error('Could not read POS settings:', error);
        return {};
    }
}

function writeSettings(settings) {
    const file = settingsPath();

    fs.mkdirSync(path.dirname(file), {
        recursive: true
    });

    const tempFile = file + '.tmp';

    fs.writeFileSync(
        tempFile,
        JSON.stringify(settings || {}, null, 2),
        'utf8'
    );

    fs.renameSync(tempFile, file);
}

// ======================================================
// SETTINGS IPC HANDLERS
// ======================================================

ipcMain.handle('pos-settings:load', () => {
    return readSettings();
});

ipcMain.handle('pos-settings:save', (_event, settings) => {

    if (
        !settings ||
        typeof settings !== 'object' ||
        Array.isArray(settings)
    ) {
        throw new Error('Invalid settings data.');
    }

    writeSettings(settings);

    return {
        success: true
    };
});

// ======================================================
// WINDOWS PRINTER DISCOVERY
// ======================================================

ipcMain.handle('pos-printer:get-list', async event => {

    const ownerWindow = BrowserWindow.fromWebContents(event.sender);

    if (!ownerWindow || ownerWindow.isDestroyed()) {
        throw new Error('POS window is unavailable.');
    }

    const printers = await ownerWindow.webContents.getPrintersAsync();

    return printers.map(printer => ({
        name: printer.name,
        displayName: printer.displayName || printer.name,
        isDefault: !!printer.isDefault,
        status: printer.status
    }));
});

// ======================================================
// RECEIPT HTML HELPERS
// ======================================================

function escapeHtml(value) {

    return String(value ?? '').replace(/[&<>"']/g, character => ({
        '&': '&amp;',
        '<': '&lt;',
        '>': '&gt;',
        '"': '&quot;',
        "'": '&#39;'
    })[character]);
}

function formatReceiptMoney(value) {

    const amount = Number(value || 0);

    return 'R ' + (Number.isFinite(amount) ? amount : 0).toFixed(2);
}

// ======================================================
// BUILD 80MM RECEIPT
// Printable content is kept to 68mm to provide a little extra clearance on an 80mm roll.
// ======================================================

function build80mmReceipt(receipt) {
    // Decode only supported raster image formats from the company parameters.
    let logoSrc = '';
    const encodedLogo = receipt.companyLogo;
    if (typeof encodedLogo === 'string' && encodedLogo.length <= 12 * 1024 * 1024 && /^[A-Za-z0-9+/]+={0,2}$/.test(encodedLogo)) {
        const bytes = Buffer.from(encodedLogo, 'base64');
        const mime = bytes.subarray(0, 8).equals(Buffer.from([137, 80, 78, 71, 13, 10, 26, 10])) ? 'image/png'
            : bytes[0] === 255 && bytes[1] === 216 && bytes[2] === 255 ? 'image/jpeg'
                : bytes.subarray(0, 3).toString() === 'GIF' ? 'image/gif'
                    : bytes.subarray(0, 2).toString() === 'BM' ? 'image/bmp'
                        : bytes.subarray(0, 4).toString() === 'RIFF' && bytes.subarray(8, 12).toString() === 'WEBP' ? 'image/webp' : '';
        if (mime) logoSrc = `data:${mime};base64,${bytes.toString('base64')}`;
    }
    const store = receipt.receiptStore || {};
    const field = name => store[name] ?? Object.entries(store).find(([key]) => key.toLowerCase() === name.toLowerCase())?.[1] ?? '';
    const esc = escapeHtml;
    const money = value => esc(String(field('CurrencySymbol') || 'R')) + Number(value ?? 0).toFixed(2);
    const pair = (label, value) => `<div class="pair"><span>${esc(label)}</span><span>${value}</span></div>`;
    const address = Array.from({ length: 8 }, (_, i) => String(field('address_' + (i + 1))).trim()).filter(Boolean);
    const items = Array.isArray(receipt.items) ? receipt.items : [];
    const rows = items.map((item, i) => `<tr><td>${i + 1}</td><td colspan="2">${esc(item.description || item.itemCode || '')}</td></tr><tr class="detail"><td></td><td>${esc(item.quantity)} @ ${money(item.price)}</td><td class="right">${money(item.lineTotal ?? Number(item.quantity) * Number(item.price))}</td></tr>`).join('');
    const payments = Array.isArray(receipt.splitPayments) ? receipt.splitPayments : [];
    return `<!DOCTYPE html><html><head><meta charset="UTF-8"><title>Receipt ${esc(receipt.documentNumber)}</title><style>
    @page { size: 80mm 297mm; margin: 0; }
    * { box-sizing: border-box; }
    html,body { width:68mm; max-width:68mm; margin:0 auto; padding:0; color:#000; background:#fff; overflow-wrap:anywhere; }
    body { font-family:Arial,Helvetica,sans-serif; font-size:10px; line-height:1.25; position:static; top:auto; }
    .center{text-align:center}.company-logo{display:block;max-width:58mm;max-height:25mm;width:auto;height:auto;margin:0 auto 3px;object-fit:contain}.brand{font-size:27px;font-weight:900;letter-spacing:1px;line-height:1.05}.tag{font-size:10px;font-weight:bold;letter-spacing:2px}.company{font-size:13px;font-weight:bold;margin-top:4px}.rule{border-top:1px solid #000;margin:5px 0}.heading{font-size:14px;font-weight:900;text-align:center;margin:4px 0}.pair{display:flex;justify-content:space-between;gap:5px;margin:2px 0}.pair span:last-child{text-align:right;min-width:0}.meta{display:grid;grid-template-columns:minmax(0,1fr) auto;gap:2px 6px}.meta div{min-width:0}.right{text-align:right;white-space:nowrap}table{width:100%;border-collapse:collapse;table-layout:fixed}th{text-align:left;border-bottom:1px solid #000;padding:2px 0}td{vertical-align:top;padding:2px 0}.detail td{padding-top:0;padding-bottom:4px}.total{font-size:17px;font-weight:900;border-top:1px solid #000;border-bottom:1px solid #000;padding:3px 0}.footer{white-space:pre-wrap;text-align:center;font-style:italic;margin:5px 0}.qr{width:24mm;height:24mm;image-rendering:pixelated;display:block;margin:5px auto}.powered{font-size:11px;font-weight:600;text-align:center}.powered b{font-weight:900}.website{text-align:center;font-size:10px}
    </style></head><body>
    <div class="center">${logoSrc ? `<img class="company-logo" alt="" src="${logoSrc}">` : ''}<div class="company">${esc(field('description') || receipt.companyName || 'Legend Systems POS')}</div>${address.length ? address.map(x => `<div>${esc(x)}</div>`).join('') : `<div>${esc(receipt.companyAddress || '')}</div>`}${field('tel') || receipt.companyPhone ? `<div>Tel: ${esc(field('tel') || receipt.companyPhone)}</div>` : ''}${receipt.vatRegistration ? `<div>VAT Reg No: ${esc(receipt.vatRegistration)}</div>` : ''}</div>
    <div class="rule"></div><div class="heading">${esc(String(receipt.documentType || 'DOCUMENT').trim().toUpperCase())}</div>${receipt.isReprint ? '<div class="center"><b>REPRINT COPY</b></div>' : ''}
    <div class="meta"><div>Doc No : ${esc(receipt.documentNumber)}</div><div>Till: ${esc(receipt.tillNumber || '')}</div><div>Date : ${esc(receipt.date || '')}</div><div>Store: ${esc(receipt.storeCode || '')}</div><div>Cashier : ${esc(receipt.cashier || '')}</div><div>${receipt.posNumber ? 'POS: ' + esc(receipt.posNumber) : ''}</div></div>${receipt.customer ? `<div>Customer: ${esc(receipt.customer)}</div>` : ''}
    <div class="rule"></div><table><colgroup><col style="width:7%"><col style="width:57%"><col style="width:36%"></colgroup><thead><tr><th>#</th><th>Description</th><th class="right">Amount</th></tr></thead><tbody>${rows}</tbody></table>${(receipt.exclusive != null && receipt.vat != null) || Number(receipt.discount || 0) ? '<div class="rule"></div>' : ''}
    ${receipt.exclusive != null && receipt.vat != null ? pair('Subtotal (Excl. VAT)', money(receipt.exclusive)) + pair('VAT', money(receipt.vat)) : ''}${Number(receipt.discount || 0) ? pair('Discount', money(receipt.discount)) : ''}<div class="total">${pair('TOTAL', money(receipt.total))}</div>
    <div>Payment Method : ${esc(receipt.paymentMethod || '')}</div>${payments.length > 1 ? payments.map(x => pair(x.method, money(x.amount))).join('') : ''}${pair('Amount Received', money(receipt.received))}${pair('Change', money(receipt.change))}<div class="rule"></div>
    <img class="qr" alt="Legend Systems website QR" src="data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAUoAAAFKAQAAAABTUiuoAAACDElEQVR4nO2bQYrjMBBFX40EvbQhB8hR7KvNkfoG1lFygAZrGbD5s5Dt7iQbJ+DYzVStIuUtPogqfVUlJlZG+rOWBEcdddRRRx3dErUpImY1QI5Ym+ftdnMBjj6DNpKkHmj60aytBoAgSdItuo0AR59B85JC+UOkejQAzCy+R4CjL6D6e76aOsKjsz+c1v8PjXdrg4g1lzi8SYCjL5xWJSCDYIxK5+mwfmbY7lodnU4rlWsqYM3nSXNuTZfXpgIcffq0vlNIcDWl89V0m1kH0OooxaM3Wu6pSqLpQd38qfj7bnetji4uI8iaDoxsKNUAjJFULym2u1ZHS25JGlBHkNQHqasGfiaY59Yx0Dm3co1RfZlgNDWXiGCIkBensbtWR+c+YR2kLkfMzgPWEmRt/ihp9QYBjq6Lb5dRKuJUDmHyG99f7K7VUea+bZC6ZbNcWUv7ye+tg6A3Dr4aKH5DfVBZdgR3GYdBH95b5WSqZdnjlfAw6NLLmKqepforlv3y/NpagKMveMJ5dkxziXMlzBGoJGs3F+DoqpjeW00HkE+Q6jAYYFDK4Ri9l3E0dJkdl8ZgDySzaYDcvkGAoyvifhpJqgMiA83n6WYkubtWR+9RSQPWAqTz4L/LOCZaaXodp5qlvztaqYnvEODoinicHV/iYBAwql6ks2Ybv7tWR83/teCoo4466ugvQv8BagMZ1DD00MYAAAAASUVORK5CYII=">${String(receipt.footer ?? '').trim() ? `<div class="footer">${esc(String(receipt.footer).trim())}</div>` : ''}<div class="powered">Powered by <b>LEGEND SYSTEMS</b></div><div class="website">www.legend.local</div></body></html>`;
}

// ======================================================
// SILENT 58MM RECEIPT PRINTING
// ======================================================

ipcMain.handle(
    'pos-printer:print-receipt',
    async (event, receipt, options = {}) => {
        const ownerWindow = BrowserWindow.fromWebContents(event.sender);

        if (!ownerWindow || ownerWindow.isDestroyed()) {
            throw new Error('POS window is unavailable.');
        }

        if (!receipt || !String(receipt.documentNumber || '').trim()) {
            throw new Error('Receipt document number is required.');
        }

        const printerName = String(options.printerName || '').trim();
        const copies = Math.min(5, Math.max(1, parseInt(options.copies, 10) || 1));
        let printWindow = null;

        try {
            console.log('[Receipt Print] Starting:', receipt.documentNumber);

            // Always enumerate printers from the live POS webContents.
            const printers = await ownerWindow.webContents.getPrintersAsync();
            const printerNames = printers.map(printer => printer.name);
            console.log('[Receipt Print] Windows printers:', printerNames);

            if (printerName && !printerNames.includes(printerName)) {
                throw new Error(
                    `Printer "${printerName}" is not available. Installed printers: ${printerNames.join(', ')}`
                );
            }

            // On some Windows/Electron combinations, Chromium does not start
            // the print pipeline for a never-shown hidden BrowserWindow. Keep
            // this helper window transparent and off the taskbar, but show it
            // inactive so its renderer/compositor is fully initialized.
            printWindow = new BrowserWindow({
                parent: ownerWindow,
                show: false,
                width: 420,
                height: 1100,
                useContentSize: true,
                autoHideMenuBar: true,
                skipTaskbar: true,
                focusable: false,
                opacity: 0.01,
                backgroundColor: '#ffffff',
                webPreferences: {
                    contextIsolation: true,
                    nodeIntegration: false,
                    sandbox: true,
                    backgroundThrottling: false
                }
            });

            printWindow.webContents.on('console-message', (_e, details) => {
                if (details.level >= 2) {
                    console.error('[Receipt Renderer]', details.message);
                }
            });

            printWindow.webContents.on('render-process-gone', (_e, details) => {
                console.error('[Receipt Print] Renderer process exited:', details);
            });

            const html = build80mmReceipt(receipt);
            console.log('[Receipt Print] Loading receipt document...');
            await printWindow.loadURL(
                'data:text/html;charset=utf-8,' + encodeURIComponent(html)
            );

            if (printWindow.isDestroyed()) {
                throw new Error('The receipt window was closed before printing.');
            }

            // Make the transparent helper window render without stealing focus.
            printWindow.showInactive();

            // Wait for fonts, layout and two compositor frames before printing.
            await printWindow.webContents.executeJavaScript(`
                (async () => {
                    if (document.fonts && document.fonts.ready) {
                        await document.fonts.ready;
                    }
                    await Promise.all(Array.from(document.images, img => img.decode().catch(() => {})));
                    await new Promise(resolve => requestAnimationFrame(() =>
                        requestAnimationFrame(resolve)
                    ));
                    return {
                        ready: document.readyState,
                        bodyHeight: document.body ? document.body.scrollHeight : 0
                    };
                })();
            `);

            console.log('[Receipt Print] Receipt rendered. Submitting to:', printerName || 'Windows default printer');
            console.log('[Receipt Print] Explicit paper size: 80000 x 297000 microns (80mm x 297mm); printable content width: 68mm.');

            for (let copy = 0; copy < copies; copy++) {
                await new Promise((resolve, reject) => {
                    let settled = false;
                    const timeoutMs = 60000;
                    const timeout = setTimeout(() => {
                        if (settled) return;
                        settled = true;
                        reject(new Error(
                            `Electron did not return a print result within ${timeoutMs / 1000} seconds. ` +
                            'No confirmation was received from the Windows print pipeline.'
                        ));
                    }, timeoutMs);

                    try {
                        printWindow.webContents.print(
                            {
                                silent: true,
                                printBackground: true,
                                deviceName: printerName || undefined,
                                copies: 1,

                                // Electron expects custom page dimensions in microns.
                                // 80mm paper width x 297mm Epson driver form height.
                                pageSize: {
                                    width: 80000,
                                    height: 297000
                                },

                                margins: { marginType: 'none' },
                                landscape: false,
                                scaleFactor: 100
                            },
                            (success, failureReason) => {
                                if (settled) return;
                                settled = true;
                                clearTimeout(timeout);

                                if (success) {
                                    console.log(`[Receipt Print] Copy ${copy + 1}/${copies} accepted by Electron.`);
                                    resolve();
                                } else {
                                    reject(new Error(
                                        failureReason || 'Electron/Windows rejected the print job.'
                                    ));
                                }
                            }
                        );
                    } catch (error) {
                        if (!settled) {
                            settled = true;
                            clearTimeout(timeout);
                            reject(error);
                        }
                    }
                });
            }

            console.log(`[Receipt Print] Completed submission for ${receipt.documentNumber}.`);

            return {
                success: true,
                documentNumber: String(receipt.documentNumber),
                printerName: printerName || 'Windows default printer',
                copies
            };
        } catch (error) {
            console.error('[Receipt Print] Failed:', error);
            throw error;
        } finally {
            if (printWindow && !printWindow.isDestroyed()) {
                printWindow.destroy();
            }
        }
    }
);

// ======================================================
// RENDERER ERROR LOGGING
// ======================================================

function configureDeveloperTools(win) {
    // Keep renderer diagnostics without opening Developer Tools in development
    // or production, and prevent the common keyboard shortcuts from opening it.
    win.webContents.on('before-input-event', (event, input) => {
        const key = String(input.key || '').toLowerCase();
        const isF12 = input.type === 'keyDown' && key === 'f12';
        const isDevToolsShortcut = input.type === 'keyDown' &&
            input.control && input.shift && key === 'i';

        if (isF12 || isDevToolsShortcut) {
            event.preventDefault();
        }
    });

    win.webContents.on('console-message', (_event, details) => {
        if (details.level >= 2) {
            console.error('[POS Renderer]', details.message);
        }
    });

    win.webContents.on('render-process-gone', (_event, details) => {
        console.error('POS renderer process stopped:', details);
    });
}

// ======================================================
// CREATE MAIN WINDOW
// ======================================================

function createWindow() {

    mainWindow = new BrowserWindow({

        width: 1400,
        height: 900,

        minWidth: 1000,
        minHeight: 700,

        show: false,

        title: 'Legend Systems POS',
        icon: path.join(__dirname, '..', '..', 'brand', 'legend-icon.svg'),

        autoHideMenuBar: true,

        webPreferences: {

            preload: path.join(__dirname, 'preload.js'),

            contextIsolation: true,

            nodeIntegration: false,

            sandbox: true
        }
    });

    // Remove Electron menu.
    mainWindow.removeMenu();

    mainWindow.setMenuBarVisibility(false);

    // Configure development tools.
    configureDeveloperTools(mainWindow);

    // Maximise and show the window when ready.
    mainWindow.once('ready-to-show', () => {

        if (!mainWindow || mainWindow.isDestroyed()) {
            return;
        }

        mainWindow.maximize();

        mainWindow.show();
    });

    if (localWebOrigin) {
        mainWindow.webContents.on('will-navigate', (event, url) => {
            if (new URL(url).origin !== localWebOrigin) event.preventDefault();
        });
        mainWindow.webContents.setWindowOpenHandler(() => ({ action: 'deny' }));
    }

    const loginPage = localWebOrigin
        ? mainWindow.loadURL(new URL('/login.html', localWebOrigin).href)
        : mainWindow.loadFile(path.join(__dirname, '..', '..', 'login.html'));
    loginPage.catch(error => console.error('Could not load POS login page:', error));

    mainWindow.on('closed', () => {
        mainWindow = null;
    });

    return mainWindow;
}

// ======================================================
// APPLICATION STARTUP
// ======================================================

// Isolated local PDF renderer; no remote scripts or POS credentials.
function registerA4Renderer() {
    protocol.handle('legend-print', async request => {
        const url = new URL(request.url);
        if (url.hostname !== 'local') return new Response('Not found', { status: 404 });
        const files = {
            '/index.html': 'a4-print.html',
            '/pdf.mjs': 'node_modules/pdfjs-dist/build/pdf.mjs',
            '/pdf.worker.mjs': 'node_modules/pdfjs-dist/build/pdf.worker.mjs'
        };
        const file = files[url.pathname];
        if (!file) return new Response('Not found', { status: 404 });
        try {
            const data = await fs.promises.readFile(path.join(__dirname, file));
            return new Response(data, { headers: { 'Content-Type': url.pathname.endsWith('.mjs') ? 'text/javascript; charset=utf-8' : 'text/html; charset=utf-8' } });
        } catch (error) {
            console.error('A4 renderer resource unavailable:', file, error.message);
            return new Response('A4 renderer resource unavailable', { status: 404 });
        }
    });
}

ipcMain.handle('pos-printer:print-a4', async (event, pdf, options = {}) => {
    if (!mainWindow || event.sender !== mainWindow.webContents) throw new Error('Invalid print sender.');
    const bytes = Buffer.from(pdf);
    if (bytes.length < 5 || bytes.length > 25 * 1024 * 1024 || bytes.subarray(0,5).toString() !== '%PDF-') throw new Error('Invalid or oversized PDF.');
    const printerName = String(options.printerName || '').trim();
    const copies = Math.max(1, Math.min(20, Math.trunc(Number(options.copies) || 1)));
    const printers = await event.sender.getPrintersAsync();
    if (printerName && !printers.some(p => p.name === printerName)) throw new Error('Selected A4 printer is unavailable.');
    for (const file of ['a4-print.html', 'node_modules/pdfjs-dist/build/pdf.mjs', 'node_modules/pdfjs-dist/build/pdf.worker.mjs']) {
        if (!fs.existsSync(path.join(__dirname, file))) throw new Error('Missing A4 renderer file: ' + file + '. Run npm install --save-exact pdfjs-dist@4.10.38 in the Electron folder.');
    }
    const win = new BrowserWindow({ show: false, width: 900, height: 1200, webPreferences: { sandbox: true, contextIsolation: true, nodeIntegration: false, backgroundThrottling: false } });
    win.webContents.setWindowOpenHandler(() => ({ action: 'deny' }));
    try {
        await win.loadURL('legend-print://local/index.html');
        win.webContents.on('will-navigate', e => e.preventDefault());
        const rendered = await win.webContents.executeJavaScript(`(async () => {
            try {
                if (typeof window.renderInvoice !== 'function') throw new Error('A4 renderer bootstrap missing.');
                return await window.renderInvoice(${JSON.stringify(bytes.toString('base64'))});
            } catch (error) { return { ok: false, error: String(error?.message || error) }; }
        })()`);
        if (!rendered?.ok) throw new Error('A4 PDF rendering failed: ' + (rendered?.error || 'Unknown renderer error'));
        win.showInactive();
        await win.webContents.executeJavaScript('new Promise(r => requestAnimationFrame(() => requestAnimationFrame(r)))');
        await new Promise((resolve, reject) => {
            const timeout = setTimeout(() => reject(new Error('A4 print confirmation timed out.')), 120000);
            win.webContents.print({ silent: true, deviceName: printerName || undefined, copies, pageSize: 'A4', margins: { marginType: 'none' }, printBackground: true, landscape: false, scaleFactor: 100 }, (ok, reason) => {
                clearTimeout(timeout);
                if (ok) resolve(); else reject(new Error(reason || 'A4 print failed.'));
            });
        });
        return { success: true, printerName: printerName || 'Windows default printer' };
    } finally { if (!win.isDestroyed()) win.destroy(); }
});

app.whenReady().then(() => {
    registerA4Renderer();

    createWindow();

    app.on('activate', () => {

        if (BrowserWindow.getAllWindows().length === 0) {
            createWindow();
        }

    });

}).catch(error => {

    console.error('Application startup failed:', error);

});

// ======================================================
// APPLICATION CLOSE
// ======================================================

app.on('window-all-closed', () => {

    if (process.platform !== 'darwin') {
        app.quit();
    }

});
