
const {
    app,
    BrowserWindow,
    ipcMain,
    shell,
    dialog
} = require('electron');

const path = require('path');
const fs = require('fs');
const http = require('http');

let mainWindow = null;
let closeConfirmationWindow = null;
let server = null;
let serverUrl = null;
let serverPromise = null;

let isQuitting = false;


// ==================================================
// PERSISTENT COMPANY SETTINGS
// Stored outside the app install/temp folder so they survive restarts and updates.
// ==================================================

app.setName('Legend Systems ERP');
app.setPath('userData', path.join(app.getPath('appData'), 'Legend Systems ERP'));
const COMPANY_SETTINGS_FILE = path.join(app.getPath('userData'), 'company-settings.json');

function readCompanySettings() {
    try {
        if (!fs.existsSync(COMPANY_SETTINGS_FILE)) {
            return { companies: [], lastCompany: '' };
        }

        const parsed = JSON.parse(fs.readFileSync(COMPANY_SETTINGS_FILE, 'utf8'));
        const companies = Array.isArray(parsed.companies)
            ? [...new Set(parsed.companies
                .map(value => String(value).trim())
                .filter(value => /^[A-Za-z0-9_]{1,64}$/.test(value)))]
            : [];

        const lastCompany = typeof parsed.lastCompany === 'string' &&
            /^[A-Za-z0-9_]{1,64}$/.test(parsed.lastCompany)
            ? parsed.lastCompany
            : '';

        return {
            companies,
            lastCompany: companies.includes(lastCompany) ? lastCompany : (companies[0] || '')
        };
    } catch (error) {
        console.error('Could not read company settings:', error);
        return { companies: [], lastCompany: '' };
    }
}

function writeCompanySettings(settings) {
    if (!settings || !Array.isArray(settings.companies)) {
        throw new Error('Invalid company settings.');
    }

    const companies = [...new Set(settings.companies
        .map(value => String(value).trim())
        .filter(value => /^[A-Za-z0-9_]{1,64}$/.test(value)))];

    if (companies.length === 0) {
        throw new Error('At least one company database must be saved.');
    }

    const requestedLast = String(settings.lastCompany || '').trim();
    const lastCompany = companies.includes(requestedLast) ? requestedLast : companies[0];

    const payload = JSON.stringify({ companies, lastCompany }, null, 2);
    const directory = path.dirname(COMPANY_SETTINGS_FILE);
    fs.mkdirSync(directory, { recursive: true });

    // Atomic replacement prevents a partially written settings file.
    const temporaryFile = `${COMPANY_SETTINGS_FILE}.tmp`;
    fs.writeFileSync(temporaryFile, payload, 'utf8');
    fs.renameSync(temporaryFile, COMPANY_SETTINGS_FILE);

    return { companies, lastCompany };
}

ipcMain.handle('backoffice:company-settings:load', async () => {
    return readCompanySettings();
});

ipcMain.handle('backoffice:company-settings:save', async (_event, settings) => {
    return writeCompanySettings(settings);
});


// ==================================================
// PRINTER DISCOVERY AND ISOLATED DOCUMENT PRINTING
// Additive handlers: existing application/window logic is unchanged.
// ==================================================

ipcMain.handle('backoffice:printers:list', async () => {
    if (!mainWindow || mainWindow.isDestroyed()) throw new Error('The application window is not available.');
    const printers = await mainWindow.webContents.getPrintersAsync();
    return printers.map(printer => ({
        name: printer.name,
        displayName: printer.displayName || printer.name,
        isDefault: !!printer.isDefault,
        status: printer.status
    }));
});

ipcMain.handle('backoffice:document:print-html', async (_event, request) => {
    if (!request || typeof request.html !== 'string' || request.html.length > 5_000_000)
        throw new Error('Invalid or oversized print document.');

    const copies = Math.min(99, Math.max(1, Number(request.copies) || 1));
    const printerName = String(request.printer || '').trim();
    const isMicrosoftPdf = /microsoft\s+print\s+to\s+pdf/i.test(printerName);

    const printWindow = new BrowserWindow({
        show: false,
        width: 900,
        height: 1100,
        autoHideMenuBar: true,
        webPreferences: {
            contextIsolation: true,
            nodeIntegration: false,
            sandbox: true
        }
    });

    let timeoutId;
    const withTimeout = (promise, milliseconds, message) => Promise.race([
        promise,
        new Promise((_, reject) => {
            timeoutId = setTimeout(() => reject(new Error(message)), milliseconds);
        })
    ]).finally(() => clearTimeout(timeoutId));

    try {
        await withTimeout(
            printWindow.loadURL('data:text/html;charset=utf-8,' + encodeURIComponent(request.html)),
            20000,
            'The document preview did not finish loading within 20 seconds.'
        );

        // Microsoft Print to PDF is a virtual printer that may display a native
        // Save As dialog. Silent printing cannot reliably complete that workflow.
        // Generate the PDF directly and let the user choose where to save it.
        if (isMicrosoftPdf) {
            const pdfBuffer = await withTimeout(
                printWindow.webContents.printToPDF({
                    printBackground: true,
                    preferCSSPageSize: true,
                    pageSize: 'A4'
                }),
                60000,
                'PDF generation did not complete within 60 seconds.'
            );

            const suggestedName = String(request.fileName || 'SalesDocument')
                .replace(/[<>:"/\\|?*\x00-\x1F]/g, '_')
                .trim() || 'SalesDocument';

            const saveResult = await dialog.showSaveDialog(mainWindow, {
                title: 'Save Sales Document as PDF',
                defaultPath: path.join(app.getPath('documents'), `${suggestedName}.pdf`),
                buttonLabel: 'Save PDF',
                filters: [{ name: 'PDF Documents', extensions: ['pdf'] }]
            });

            if (saveResult.canceled || !saveResult.filePath) {
                return { success: false, cancelled: true, message: 'PDF save was cancelled.' };
            }

            await fs.promises.writeFile(saveResult.filePath, pdfBuffer);
            return { success: true, pdfSaved: true, filePath: saveResult.filePath };
        }

        // Physical printers continue through Electron's normal silent print API.
        await withTimeout(new Promise((resolve, reject) => {
            printWindow.webContents.print({
                silent: true,
                printBackground: true,
                copies,
                ...(printerName && printerName !== 'default' ? { deviceName: printerName } : {})
            }, (success, failureReason) => {
                if (success) resolve();
                else reject(new Error(failureReason || 'The selected printer rejected the print job.'));
            });
        }), 60000, 'The printer did not respond within 60 seconds. Check the selected printer and Windows print queue.');

        return { success: true, printed: true };
    } catch (error) {
        console.error('BackOffice document print failed:', {
            printerName,
            isMicrosoftPdf,
            message: error?.message || String(error),
            stack: error?.stack
        });
        throw new Error(error?.message || 'The document could not be printed.');
    } finally {
        if (timeoutId) clearTimeout(timeoutId);
        if (!printWindow.isDestroyed()) printWindow.close();
    }
});

ipcMain.handle('backoffice:document:print-pdf', async (_event, request) => {
    if (!request || typeof request.pdfBase64 !== 'string' || request.pdfBase64.length > 40_000_000)
        throw new Error('The PDF data is missing or too large.');

    const pdfBuffer = Buffer.from(request.pdfBase64, 'base64');
    if (pdfBuffer.length < 5 || pdfBuffer.subarray(0, 5).toString('ascii') !== '%PDF-')
        throw new Error('The API did not return a valid PDF document.');

    const printerName = String(request.printer || '').trim();
    const copies = Math.min(99, Math.max(1, Number(request.copies) || 1));
    const isMicrosoftPdf = /microsoft\s+print\s+to\s+pdf/i.test(printerName);
    const safeName = String(request.fileName || 'SalesDocument')
        .replace(/[<>:"/\\|?*\x00-\x1F]/g, '_').trim() || 'SalesDocument';

    if (isMicrosoftPdf) {
        const saveResult = await dialog.showSaveDialog(mainWindow, {
            title: 'Save Sales Document as PDF',
            defaultPath: path.join(app.getPath('documents'), `${safeName}.pdf`),
            buttonLabel: 'Save PDF',
            filters: [{ name: 'PDF Documents', extensions: ['pdf'] }]
        });
        if (saveResult.canceled || !saveResult.filePath)
            return { success: false, cancelled: true, message: 'PDF save was cancelled.' };
        await fs.promises.writeFile(saveResult.filePath, pdfBuffer);
        return { success: true, pdfSaved: true, filePath: saveResult.filePath };
    }

    const tempPath = path.join(app.getPath('temp'), `backoffice-${Date.now()}-${safeName}.pdf`);
    await fs.promises.writeFile(tempPath, pdfBuffer);
    const printWindow = new BrowserWindow({
        show: false, width: 900, height: 1100, autoHideMenuBar: true,
        webPreferences: { contextIsolation: true, nodeIntegration: false, sandbox: true, plugins: true }
    });
    let timeoutId;
    try {
        await Promise.race([
            printWindow.loadURL(require('url').pathToFileURL(tempPath).toString()),
            new Promise((_, reject) => { timeoutId = setTimeout(() => reject(new Error('The PDF preview did not load within 30 seconds.')), 30000); })
        ]);
        clearTimeout(timeoutId);
        await new Promise((resolve, reject) => {
            printWindow.webContents.print({
                silent: true, printBackground: true, copies,
                ...(printerName && printerName !== 'default' ? { deviceName: printerName } : {})
            }, (success, failureReason) => success ? resolve() : reject(new Error(failureReason || 'The selected printer rejected the PDF.')));
        });
        return { success: true, printed: true };
    } finally {
        if (timeoutId) clearTimeout(timeoutId);
        if (!printWindow.isDestroyed()) printWindow.close();
        fs.promises.unlink(tempPath).catch(() => { });
    }
});

// ==================================================
// SECURE RENDERER REQUEST TO CLOSE THE APPLICATION
// ==================================================

ipcMain.handle('backoffice:close-app', async () => {

    // Route renderer close requests through the same confirmation as the
    // window's close button and Alt+F4.
    if (mainWindow && !mainWindow.isDestroyed()) {
        mainWindow.close();
    } else {
        app.quit();
    }

    return true;
});



// ==================================================
// START LOCAL WEB SERVER
// ==================================================

async function startLocalWebServer() {
    const express = require('express');

    // Return existing server.
    if (serverUrl && server && server.listening) {
        return serverUrl;
    }

    // Prevent duplicate server startup.
    if (serverPromise) {
        return serverPromise;
    }

    serverPromise = new Promise((resolve, reject) => {

        const web = express();

        const wwwroot = path.join(
            __dirname,
            '..',
            'wwwroot'
        );

        // Server configuration.
        web.disable('x-powered-by');

        // Serve LegendSystems.Web static files.
        web.use(express.static(wwwroot, {
            extensions: ['html'],
            index: false
        }));

        // Default page.
        web.get('/', (_req, res) => {

            res.redirect('/central-login.html');

        });

        // Handle missing pages.
        web.use((req, res) => {

            res.status(404).send(
                `Page not found: ${req.path}`
            );

        });

        server = http.createServer(web);

        server.once('error', error => {

            serverPromise = null;

            reject(error);

        });

        // Start on an available local port.
        server.listen(0, '127.0.0.1', () => {

            const address = server.address();

            serverUrl =
                `http://127.0.0.1:${address.port}`;

            console.log(
                'BackOffice local server started:',
                serverUrl
            );

            resolve(serverUrl);

        });

    });

    return serverPromise;
}


// ==================================================
// MAXIMIZE WINDOW
// ==================================================

function maximizeWindow() {

    if (!mainWindow || mainWindow.isDestroyed()) {
        return;
    }

    if (!mainWindow.isMaximized()) {
        mainWindow.maximize();
    }

    if (!mainWindow.isVisible()) {
        mainWindow.show();
    }

    mainWindow.focus();
}


// ==================================================
// CREATE ELECTRON WINDOW
// ==================================================

async function createWindow() {

    // Prevent duplicate windows.
    if (mainWindow && !mainWindow.isDestroyed()) {

        maximizeWindow();

        return;
    }

    const configuredCentralOrigin = process.env.LEGEND_SYSTEMS_WEB_CENTRAL_ORIGIN || process.env.BACKOFFICE_WEB_CENTRAL_ORIGIN;
    let baseUrl;
    if (configuredCentralOrigin) {
        const central = new URL(configuredCentralOrigin);
        if (central.protocol !== 'https:' || central.username || central.password ||
            central.pathname !== '/' || central.search || central.hash) {
            throw new Error('Central Web Electron requires an approved HTTPS origin.');
        }
        baseUrl = central.origin;
    } else {
        baseUrl = await startLocalWebServer();
    }

    const localOrigin = new URL(baseUrl).origin;

    mainWindow = new BrowserWindow({

        // Start hidden, then maximize.
        show: false,

        maximizable: true,
        resizable: true,
        fullscreen: false,

        autoHideMenuBar: true,

        backgroundColor: '#eef0e9',

        title: 'Legend Systems ERP',

        // Application window and taskbar icon.
        icon: path.join(__dirname, '..', 'wwwroot', 'brand', 'legend-icon.svg'),

        // Initial size before maximizing.
        width: 1440,
        height: 900,

        minWidth: 1024,
        minHeight: 680,

        webPreferences: {

            ...(configuredCentralOrigin
                ? { partition: 'persist:legend-systems-central-web' }
                : { preload: path.join(__dirname, 'preload.js') }),

            contextIsolation: true,

            nodeIntegration: false,

            sandbox: true

        }

    });


    // ==================================================
    // CONFIRM BEFORE CLOSING THE APPLICATION
    // ==================================================

    let closeCheckInProgress = false;

    mainWindow.on('close', async (event) => {

        if (isQuitting) {
            return;
        }

        // Intercept the close event while checking whether a user is signed in.
        event.preventDefault();

        if (closeCheckInProgress) {
            return;
        }

        closeCheckInProgress = true;

        let isLoggedIn = false;

        try {
            // The login page stores the authentication token in browser storage.
            // If the token is absent, the user is treated as logged out and the
            // application closes without showing the confirmation dialog.
            isLoggedIn = await mainWindow.webContents.executeJavaScript(`(() => {
                const tokenKeys = [
                    'legend_systems_pos_token',
                    'legend_systems_token',
                    'access_token',
                    'accessToken',
                    'jwtToken',
                    'token',
                    'authToken',
                    'jwt',
                    'idToken'
                ];

                const authObjectKeys = [
                    'legend_systems_pos_auth',
                    'legend_systems_auth',
                    'auth',
                    'loginData'
                ];

                const storages = [window.sessionStorage, window.localStorage];

                for (const storage of storages) {
                    for (const key of tokenKeys) {
                        const value = storage.getItem(key);
                        if (!value) continue;

                        try {
                            const parsed = JSON.parse(value);
                            if (typeof parsed === 'string' && parsed.trim()) return true;
                            if (parsed && typeof parsed === 'object' &&
                                (parsed.token || parsed.accessToken || parsed.access_token || parsed.jwt || parsed.idToken ||
                                 parsed.data?.token || parsed.data?.accessToken)) return true;
                        } catch {
                            if (value.trim()) return true;
                        }
                    }

                    for (const key of authObjectKeys) {
                        try {
                            const parsed = JSON.parse(storage.getItem(key) || 'null');
                            if (parsed && typeof parsed === 'object' &&
                                (parsed.token || parsed.accessToken || parsed.access_token || parsed.jwt || parsed.idToken ||
                                 parsed.data?.token || parsed.data?.accessToken)) return true;
                        } catch { }
                    }
                }

                const runtimeToken = window.BackOfficeAuth?.token ||
                    window.BackOfficeAuth?.accessToken ||
                    window.BackOfficeAuth?.access_token;

                return Boolean(runtimeToken);
            })()`);
        } catch (error) {
            console.error('Could not determine sign-in state before closing:', error);
        }

        if (!isLoggedIn) {
            // Logged-out users should be able to close immediately.
            isQuitting = true;
            closeCheckInProgress = false;

            if (mainWindow && !mainWindow.isDestroyed()) {
                mainWindow.close();
            } else {
                app.quit();
            }

            return;
        }

        closeCheckInProgress = false;

        // Only signed-in users receive the close confirmation.
        if (closeConfirmationWindow && !closeConfirmationWindow.isDestroyed()) {
            closeConfirmationWindow.focus();
            return;
        }

        const confirmationHtml = `<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>Close Legend Systems ERP</title>
<style>
*{box-sizing:border-box}
html,body{margin:0;width:100%;height:100%;font-family:Segoe UI,Arial,sans-serif;background:#192b38;color:#edf4fa}
body{display:flex;align-items:stretch;justify-content:stretch;padding:0}
.dialog{width:100%;height:100%;background:#1b2d3a;border:1px solid #3b5263;border-radius:10px;overflow:hidden;display:flex;flex-direction:column;box-shadow:0 12px 35px rgba(0,0,0,.35)}
.top{height:5px;flex:none;background:linear-gradient(90deg,#d5a13c 0%,#f0c66b 48%,#d5a13c 100%)}
.content{padding:25px 25px 20px;flex:1}
.heading{display:flex;align-items:center;gap:13px;margin-bottom:19px}
.icon{width:44px;height:44px;border-radius:10px;background:#344655;color:#f0c66b;display:flex;align-items:center;justify-content:center;flex:none;border:1px solid #4a6172}
h1{font-size:18px;line-height:1.3;margin:0;font-weight:700;color:#f4f7fa}
.message{font-size:13.5px;line-height:1.55;color:#e0e9f0;margin:0 0 7px}
.detail{font-size:12px;line-height:1.5;color:#9fb0bd;margin:0}
.actions{display:flex;justify-content:flex-end;gap:9px;padding:13px 20px 16px;background:#162633;border-top:1px solid #354b5b}
a{height:36px;padding:0 17px;border-radius:7px;display:inline-flex;align-items:center;justify-content:center;text-decoration:none;font-size:12.5px;font-weight:650;transition:background .15s,border-color .15s;color:#eaf1f6}
.cancel{background:#2b4050;border:1px solid #496071;color:#e3ebf1}
.cancel:hover{background:#354d5f;border-color:#60798b}
.confirm{background:#087fbd;border:1px solid #087fbd;color:#fff}
.confirm:hover{background:#0793d7;border-color:#0793d7}
a:focus-visible{outline:2px solid #f0c66b;outline-offset:2px}
</style></head>
<body>
<main class="dialog">
<div class="top"></div>
<section class="content">
<div class="heading">
<div class="icon">
<svg width="23" height="23" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><path d="M10 17l5-5-5-5M15 12H3"/><path d="M12 3h6a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2h-6"/></svg>
</div>
<h1>Close Legend Systems ERP?</h1>
</div>
<p class="message">Are you sure you want to exit the system?</p>
<p class="detail">Please ensure all your work has been saved before closing.</p>
</section>
<footer class="actions">
<a class="cancel" href="backoffice-close://cancel">Cancel</a>
<a class="confirm" href="backoffice-close://confirm">Yes, close</a>
</footer>
</main>
</body></html>`

        // Cover the entire renderer area with an opaque dark layer while the
        // native confirmation window is open. This prevents dashboard content
        // from remaining visible behind the dialog.
        try {
            await mainWindow.webContents.executeJavaScript(`(() => {
                let overlay = document.getElementById('backoffice-close-screen-overlay');

                // Area A (top application bar and left navigation) stays visible.
                // Cover only Area B: the workspace to the right of the sidebar
                // and below the top application bar.
                const sidebar = document.querySelector(
                    '#sidebar, #appSidebar, .sidebar, .app-sidebar, .main-sidebar, .navigation-sidebar, aside'
                );
                const topBar = document.querySelector(
                    '#topbar, #appHeader, .topbar, .app-header, .main-header, header'
                );

                const sidebarRect = sidebar?.getBoundingClientRect();
                const topBarRect = topBar?.getBoundingClientRect();

                const left = sidebarRect && sidebarRect.width > 0
                    ? Math.max(0, sidebarRect.right)
                    : 220;
                const top = topBarRect && topBarRect.height > 0
                    ? Math.max(0, topBarRect.bottom)
                    : 76;

                if (!overlay) {
                    overlay = document.createElement('div');
                    overlay.id = 'backoffice-close-screen-overlay';
                    document.documentElement.appendChild(overlay);
                }

                Object.assign(overlay.style, {
                    position: 'fixed',
                    left: left + 'px',
                    top: top + 'px',
                    right: '0',
                    bottom: '0',
                    width: 'auto',
                    height: 'auto',
                    background: '#101c26',
                    opacity: '1',
                    zIndex: '2147483647',
                    pointerEvents: 'all'
                });
            })()`);
        } catch (error) {
            console.error('Could not display the close-screen backdrop:', error);
        }

        closeConfirmationWindow = new BrowserWindow({
            parent: mainWindow,
            modal: true,
            width: 480,
            height: 270,
            resizable: false,
            minimizable: false,
            maximizable: false,
            show: false,
            frame: false,
            backgroundColor: '#f4f7fb',
            title: 'Close Legend Systems ERP',
            webPreferences: {
                contextIsolation: true,
                nodeIntegration: false,
                sandbox: true
            }
        });

        // The buttons are ordinary links in the modal's own webContents.
        // setWindowOpenHandler only handles new windows, so handle their
        // navigation here to prevent Windows treating the custom scheme as
        // an external protocol (which caused the Microsoft Store prompt).
        closeConfirmationWindow.webContents.on('will-navigate', (event, url) => {
            if (url !== 'backoffice-close://confirm' && url !== 'backoffice-close://cancel') {
                return;
            }

            event.preventDefault();

            if (url === 'backoffice-close://cancel') {
                if (closeConfirmationWindow && !closeConfirmationWindow.isDestroyed()) {
                    closeConfirmationWindow.close();
                }
                return;
            }

            // Confirmed: allow the main window's close handler to proceed.
            isQuitting = true;

            if (closeConfirmationWindow && !closeConfirmationWindow.isDestroyed()) {
                closeConfirmationWindow.close();
            }

            if (mainWindow && !mainWindow.isDestroyed()) {
                mainWindow.close();
            } else {
                app.quit();
            }
        });

        closeConfirmationWindow.once('ready-to-show', () => {
            if (closeConfirmationWindow && !closeConfirmationWindow.isDestroyed()) {
                closeConfirmationWindow.show();
            }
        });
        closeConfirmationWindow.on('closed', () => {
            closeConfirmationWindow = null;

            // Remove the opaque backdrop when the user cancels the dialog.
            // If the user confirms, the main window is closing anyway.
            if (mainWindow && !mainWindow.isDestroyed() && !isQuitting) {
                mainWindow.webContents.executeJavaScript(`(() => {
                    document.getElementById('backoffice-close-screen-overlay')?.remove();
                })()`).catch(error =>
                    console.error('Could not remove the close-screen backdrop:', error)
                );
            }
        });
        closeConfirmationWindow.loadURL('data:text/html;charset=UTF-8,' + encodeURIComponent(confirmationHtml));
    });


    // ==================================================
    // SHOW AND MAXIMIZE WINDOW
    // ==================================================

    mainWindow.once('ready-to-show', () => {

        maximizeWindow();

    });


    // ==================================================
    // HANDLE EXTERNAL WINDOWS
    // ==================================================

    mainWindow.webContents.setWindowOpenHandler(({ url }) => {

        try {

            const targetUrl = new URL(url);

            if (
                targetUrl.protocol === 'http:' ||
                targetUrl.protocol === 'https:'
            ) {

                if (targetUrl.origin !== localOrigin) {

                    shell.openExternal(url);

                }

            }

        } catch (error) {

            console.error(
                'Invalid external URL:',
                error
            );

        }

        return {
            action: 'deny'
        };

    });


    // ==================================================
    // HANDLE PAGE NAVIGATION
    // ==================================================

    mainWindow.webContents.on(
        'will-navigate',
        (event, navigationUrl) => {

            try {

                const targetUrl = new URL(navigationUrl);

                // Allow all local BackOffice pages.
                if (targetUrl.origin === localOrigin) {
                    return;
                }

                // Block unsupported protocols.
                if (
                    targetUrl.protocol !== 'http:' &&
                    targetUrl.protocol !== 'https:'
                ) {

                    event.preventDefault();

                    return;
                }

                // Open external websites in browser.
                event.preventDefault();

                shell.openExternal(navigationUrl);

            } catch (error) {

                event.preventDefault();

                console.error(
                    'Navigation error:',
                    error
                );

            }

        }
    );


    // ==================================================
    // HANDLE PAGE LOAD ERRORS
    // ==================================================

    mainWindow.webContents.on(
        'did-fail-load',
        (
            event,
            errorCode,
            errorDescription,
            validatedURL,
            isMainFrame
        ) => {

            if (!isMainFrame) {
                return;
            }

            // Ignore interrupted navigation.
            if (errorCode === -3) {
                return;
            }

            console.error('Page load failed:', {
                errorCode,
                errorDescription,
                validatedURL
            });

        }
    );


    // ==================================================
    // DEVELOPMENT TOOLS
    // ==================================================

    if (!app.isPackaged) {

        mainWindow.webContents.on(
            'before-input-event',
            (_event, input) => {

                if (
                    input.control &&
                    input.shift &&
                    input.key.toLowerCase() === 'i'
                ) {

                    mainWindow.webContents.openDevTools();

                }

            }
        );

    }


    // ==================================================
    // LOAD LOGIN PAGE
    // ==================================================

    try {

        await mainWindow.loadURL(
            `${baseUrl}/central-login.html`
        );

        // Ensure the window is maximized after loading.
        maximizeWindow();

    } catch (error) {

        if (error.code !== 'ERR_ABORTED') {

            throw error;

        }

    }


    // ==================================================
    // WINDOW CLOSED
    // ==================================================

    mainWindow.on('closed', () => {

        mainWindow = null;

    });

}


// ==================================================
// APPLICATION STARTUP
// ==================================================

app.whenReady().then(async () => {

    try {

        await createWindow();

    } catch (error) {

        console.error(
            'BackOffice startup error:',
            error
        );

        await dialog.showMessageBox({

            type: 'error',

            title: 'Legend Systems ERP',

            message: 'The application could not start.',

            detail: error.stack || String(error)

        });

        app.quit();

    }

});


// ==================================================
// CLOSE APPLICATION
// ==================================================

app.on('window-all-closed', () => {

    if (process.platform !== 'darwin') {

        app.quit();

    }

});


// ==================================================
// REOPEN APPLICATION WINDOW (MAC)
// ==================================================

app.on('activate', async () => {

    if (BrowserWindow.getAllWindows().length === 0) {

        try {

            await createWindow();

        } catch (error) {

            console.error(
                'Could not reopen Legend Systems:',
                error
            );

        }

    }

});


// ==================================================
// APPLICATION QUIT
// ==================================================

app.on('before-quit', () => {

    isQuitting = true;

    // Clear transient renderer session data and Chromium cache on exit.
    // The durable company-settings.json file is deliberately preserved.
    try {
        if (mainWindow && !mainWindow.isDestroyed()) {
            mainWindow.webContents.executeJavaScript(
                'try { sessionStorage.clear(); } catch (e) {}'
            ).catch(() => { });
        }

        const appSession = require('electron').session.defaultSession;
        appSession.clearCache().catch(error =>
            console.error('Could not clear temporary application cache:', error)
        );
    } catch (error) {
        console.error('Temporary data cleanup failed:', error);
    }

    if (server && server.listening) {

        server.close();

        server = null;

        serverUrl = null;

        serverPromise = null;

    }

});
