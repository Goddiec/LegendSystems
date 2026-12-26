// BackOffice POS Settings Storage
// Electron native settings.json storage.
// Supports settings pages running inside an iframe/modal.
// Browser: IndexedDB fallback.
//
// Electron must NEVER silently fall back to browser storage.

(function () {

    const DB_NAME = 'LegendSystemsPOSSettings';
    const STORE_NAME = 'settings';
    const KEY = 'tillSettings';

    // --------------------------------------------------
    // DETECT ELECTRON
    // --------------------------------------------------

    function isElectron() {

        return (
            !!window.posNativeSettings ||
            !!window.parent?.posNativeSettings ||
            !!window.top?.posNativeSettings ||
            navigator.userAgent.toLowerCase().includes('electron')
        );

    }

    // --------------------------------------------------
    // FIND NATIVE ELECTRON BRIDGE
    // --------------------------------------------------

    function getNativeBridge() {

        // Current window
        if (
            window.posNativeSettings &&
            typeof window.posNativeSettings.load === 'function' &&
            typeof window.posNativeSettings.save === 'function'
        ) {
            return window.posNativeSettings;
        }

        // Parent window - important for iframe/modal settings pages
        try {

            if (
                window.parent &&
                window.parent.posNativeSettings &&
                typeof window.parent.posNativeSettings.load === 'function' &&
                typeof window.parent.posNativeSettings.save === 'function'
            ) {
                return window.parent.posNativeSettings;
            }

        } catch (error) {
            console.warn('Unable to access parent Electron bridge:', error);
        }

        // Top window
        try {

            if (
                window.top &&
                window.top.posNativeSettings &&
                typeof window.top.posNativeSettings.load === 'function' &&
                typeof window.top.posNativeSettings.save === 'function'
            ) {
                return window.top.posNativeSettings;
            }

        } catch (error) {
            console.warn('Unable to access top Electron bridge:', error);
        }

        return null;
    }

    // --------------------------------------------------
    // BROWSER DATABASE
    // --------------------------------------------------

    function openDb() {

        return new Promise((resolve, reject) => {

            const request = indexedDB.open(DB_NAME, 1);

            request.onupgradeneeded = () => {

                const db = request.result;

                if (!db.objectStoreNames.contains(STORE_NAME)) {

                    db.createObjectStore(STORE_NAME);

                }

            };

            request.onsuccess = () => {

                resolve(request.result);

            };

            request.onerror = () => {

                reject(request.error);

            };

        });

    }

    // --------------------------------------------------
    // BROWSER LOAD
    // --------------------------------------------------

    async function browserLoad() {

        const db = await openDb();

        return new Promise((resolve, reject) => {

            const transaction = db.transaction(
                STORE_NAME,
                'readonly'
            );

            const request = transaction
                .objectStore(STORE_NAME)
                .get(KEY);

            request.onsuccess = () => {

                resolve(request.result || {});

            };

            request.onerror = () => {

                reject(request.error);

            };

            transaction.oncomplete = () => {

                db.close();

            };

        });

    }

    // --------------------------------------------------
    // BROWSER SAVE
    // --------------------------------------------------

    async function browserSave(settings) {

        const db = await openDb();

        return new Promise((resolve, reject) => {

            const transaction = db.transaction(
                STORE_NAME,
                'readwrite'
            );

            transaction
                .objectStore(STORE_NAME)
                .put(settings, KEY);

            transaction.oncomplete = () => {

                db.close();

                resolve();

            };

            transaction.onerror = () => {

                db.close();

                reject(transaction.error);

            };

        });

    }

    // --------------------------------------------------
    // PUBLIC STORAGE SERVICE
    // --------------------------------------------------

    window.POSSettingsStorage = {

        // --------------------------------------------------
        // IS ELECTRON
        // --------------------------------------------------

        isElectron() {

            return isElectron();

        },

        // --------------------------------------------------
        // IS NATIVE STORAGE AVAILABLE
        // --------------------------------------------------

        isNative() {

            return !!getNativeBridge();

        },

        // --------------------------------------------------
        // LOAD SETTINGS
        // --------------------------------------------------

        async load() {

            const electron = isElectron();

            const bridge = getNativeBridge();

            // Electron must use native storage
            if (electron) {

                if (!bridge) {

                    throw new Error(
                        'Electron native settings bridge is missing. ' +
                        'Settings cannot be loaded from browser storage.'
                    );

                }

                return await bridge.load();

            }

            // Normal browser
            return await browserLoad();

        },

        // --------------------------------------------------
        // SAVE SETTINGS
        // --------------------------------------------------

        async save(settings) {

            const electron = isElectron();

            const bridge = getNativeBridge();

            // Electron must use native storage
            if (electron) {

                if (!bridge) {

                    throw new Error(
                        'Electron native settings bridge is missing. ' +
                        'Settings cannot be saved to browser storage.'
                    );

                }

                return await bridge.save(settings);

            }

            // Normal browser
            return await browserSave(settings);

        }

    };

})();