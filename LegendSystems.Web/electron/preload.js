'use strict';

const { contextBridge, ipcRenderer } = require('electron');

// Expose only the desktop actions required by the renderer.
// Node integration remains disabled and context isolation remains enabled.
contextBridge.exposeInMainWorld('backofficeElectron', Object.freeze({
    closeApp: () => ipcRenderer.invoke('backoffice:close-app'),
    loadCompanySettings: () => ipcRenderer.invoke('backoffice:company-settings:load'),
    saveCompanySettings: settings =>
        ipcRenderer.invoke('backoffice:company-settings:save', settings),
    getPrinters: () => ipcRenderer.invoke('backoffice:printers:list'),
    printDocumentPdf: request => ipcRenderer.invoke('backoffice:document:print-pdf', request)
}));
