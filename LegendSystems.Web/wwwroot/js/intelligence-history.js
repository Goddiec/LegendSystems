(() => {
    'use strict';
    const request = (value) => new Promise((resolve, reject) => {
        value.onsuccess = () => resolve(value.result);
        value.onerror = () => reject(value.error);
    });
    let connection;
    function open() {
        if (connection) return connection;
        const opening = indexedDB.open('backoffice-intelligence-v2', 1);
        opening.onupgradeneeded = () => {
            const store = opening.result.createObjectStore('chats', { keyPath: 'id' });
            store.createIndex('scope', 'scope');
        };
        connection = request(opening);
        return connection;
    }
    async function transaction(mode, action) {
        const db = await open();
        const tx = db.transaction('chats', mode);
        const settled = new Promise((resolve, reject) => {
            tx.oncomplete = resolve;
            tx.onabort = () => reject(tx.error);
            tx.onerror = () => reject(tx.error);
        });
        const store = tx.objectStore('chats');
        try {
            const result = await action(store);
            await settled;
            return result;
        } catch (error) {
            await settled.catch(() => {});
            throw error;
        }
    }
    function list(scope) {
        return transaction('readwrite', async store => {
            const cutoff = Date.now() - 30 * 86400000;
            const chats = await request(store.index('scope').getAll(scope));
            for (const chat of chats) if (chat.updated < cutoff) store.delete(chat.id);
            return chats.filter(chat => chat.updated >= cutoff);
        });
    }
    function save(chat) {
        return transaction('readwrite', async store => {
            const items = await request(store.index('scope').getAll(chat.scope));
            const expired = items.filter(item => item.id !== chat.id)
                .sort((left, right) => right.updated - left.updated).slice(19);
            for (const item of expired) store.delete(item.id);
            store.put(chat);
        });
    }
    function remove(scope, id) {
        return transaction('readwrite', async store => {
            const chat = await request(store.get(id));
            if (chat?.scope === scope) store.delete(id);
        });
    }
    function clear(scope) {
        return transaction('readwrite', async store => {
            for (const id of await request(store.index('scope').getAllKeys(scope))) store.delete(id);
        });
    }
    window.backOfficeIntelligenceHistory = { list, save, remove, clear };
})();
