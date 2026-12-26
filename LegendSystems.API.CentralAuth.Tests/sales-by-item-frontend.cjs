const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const vm = require("node:vm");

const root = process.argv[2];
const criteria = JSON.parse(fs.readFileSync(0, "utf8"));
const origin = "https://erp.fixture";
const apiOrigin = "https://api.fixture";
const company = "registry_fixture";
const elements = [];
const messageHandlers = {};

function element(tag) {
    const node = {
        tag,
        style: {},
        classList: { add() {}, toggle() {} },
        append() {},
        appendChild() {},
        replaceChildren() {},
        addEventListener() {},
        setAttribute() {}
    };
    elements.push(node);
    return node;
}

const modulePage = element("main");
const selector = element("iframe");
selector.contentWindow = {};
const workspace = {
    location: new URL(origin),
    addEventListener(event, listener) { messageHandlers[event] = listener; }
};
const common = { console: { info() {}, error: console.error }, URL, URLSearchParams, TextEncoder, btoa, Headers };
function run(file, context) {
    vm.runInNewContext(fs.readFileSync(path.join(root, file), "utf8"), { ...common, ...context }, { filename: file });
}

run("js/report-workspace-integration.js", {
    window: workspace,
    document: {
        getElementById(id) {
            return { modulePage, salesByItemDialogFrame: selector, salesByItemDialog: {} }[id] ?? null;
        },
        querySelector() { return null; },
        createDocumentFragment() { return element("fragment"); },
        createElement: element
    }
});
messageHandlers.message({
    origin,
    source: selector.contentWindow,
    data: { type: "BACKOFFICE_SALES_BY_ITEM_SUBMIT", data: { ...criteria, printTo: "screen" } }
});

const frame = elements.find(node => node.className === "report-workspace-frame");
assert.ok(frame, "The workspace must open the report iframe");
let viewerOptions;
let prefilter;
const viewer = {
    location: new URL(frame.src),
    addEventListener() {},
    jQuery: { ajaxPrefilter(callback) { prefilter = callback; } },
    DevExpress: {},
    ko: { applyBindings(model) { viewerOptions = model.viewerOptions; } },
    API_BASE_URL: apiOrigin,
    apiUrl: action => apiOrigin + "/" + action,
    getApiHeaders: () => ({ Authorization: "Fixture report-test", "X-Company": company })
};
viewer.parent = viewer;
run("js/reports.js", { window: viewer, document: { getElementById() { return element("div"); } } });
const headers = {};
prefilter({ url: viewerOptions.requestOptions.host + viewerOptions.requestOptions.invokeAction }, null, {
    setRequestHeader(name, value) { headers[name] = value; },
    abort() { assert.fail("The authenticated openReport must not be aborted"); }
});
assert.equal(viewerOptions.requestOptions.invokeAction, "DXXRDV");
assert.equal(headers.authorization, "Fixture report-test");
assert.equal(headers["x-company"], company);
assert.equal(viewerOptions.reportUrl.split("~")[0], "SalesByItemReport");
assert.deepEqual(JSON.parse(Buffer.from(viewerOptions.reportUrl.split("~")[1], "base64url")), {
    ...criteria, printTo: "screen"
});
process.stdout.write(viewerOptions.reportUrl);
