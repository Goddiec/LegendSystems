const { contextBridge, ipcRenderer } = require('electron');

contextBridge.exposeInMainWorld('posNativeSettings', {
    load: () => ipcRenderer.invoke('pos-settings:load'),
    save: (settings) => ipcRenderer.invoke('pos-settings:save', settings)
});

contextBridge.exposeInMainWorld('posNativePrinter', {
    printA4: (pdf, options = {}) => ipcRenderer.invoke('pos-printer:print-a4', pdf, options),
    getPrinters: () => ipcRenderer.invoke('pos-printer:get-list'),
    printReceipt: (receipt, options = {}) =>
        ipcRenderer.invoke('pos-printer:print-receipt', receipt, options)
});


// Backwards-compatible settings bridge used by Till Settings and other POS pages.
contextBridge.exposeInMainWorld('POSSettingsStorage', {
    load: () => ipcRenderer.invoke('pos-settings:load'),
    save: settings => ipcRenderer.invoke('pos-settings:save', settings)
});
