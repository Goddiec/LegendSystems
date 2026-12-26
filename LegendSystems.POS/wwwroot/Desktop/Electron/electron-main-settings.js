// Add these imports near the top of your existing Electron main.js:
const { ipcMain, app } = require("electron");
const fs = require("fs");
const path = require("path");

// Native settings file location:
// Windows: %APPDATA%\LegendSystemsPOS\settings.json
// macOS:   ~/Library/Application Support/LegendSystemsPOS/settings.json
// Linux:   ~/.config/LegendSystemsPOS/settings.json
function getSettingsFilePath() {
    return path.join(app.getPath("userData"), "settings.json");
}

ipcMain.handle("pos-settings:load", async () => {
    const filePath = getSettingsFilePath();

    try {
        if (!fs.existsSync(filePath)) {
            return {};
        }

        const raw = await fs.promises.readFile(filePath, "utf8");
        return raw.trim() ? JSON.parse(raw) : {};
    } catch (error) {
        console.error("Failed to load POS settings:", error);
        throw error;
    }
});

ipcMain.handle("pos-settings:save", async (_event, settings) => {
    const filePath = getSettingsFilePath();
    const folder = path.dirname(filePath);

    await fs.promises.mkdir(folder, { recursive: true });

    const tempPath = filePath + ".tmp";
    await fs.promises.writeFile(
        tempPath,
        JSON.stringify(settings ?? {}, null, 2),
        "utf8"
    );

    // Atomic replacement reduces risk of a partially-written settings file.
    await fs.promises.rename(tempPath, filePath);

    return { success: true, path: filePath };
});
