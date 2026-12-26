"""Execute only presentation scripts on a local fixture, never ERP services."""
from pathlib import Path
from playwright.sync_api import sync_playwright
from http.server import ThreadingHTTPServer, SimpleHTTPRequestHandler
from functools import partial
import os
import threading

ROOT = Path(__file__).resolve().parents[2]
WEB = ROOT/'LegendSystems.Web/wwwroot'
POS = ROOT/'LegendSystems.POS/wwwroot'

class Static(SimpleHTTPRequestHandler):
    def log_message(self, *args): pass

server = ThreadingHTTPServer(('127.0.0.1', 0), partial(Static, directory=str(ROOT)))
threading.Thread(target=server.serve_forever, daemon=True).start()
base = f'http://127.0.0.1:{server.server_port}'
with sync_playwright() as pw:
    browser = pw.chromium.launch(executable_path=os.environ.get('CHROMIUM_EXECUTABLE') or None,
        args=['--no-sandbox','--disable-dev-shm-usage','--disable-gpu','--no-zygote'])
    page = browser.new_page(viewport={'width':1366,'height':768})
    errors = []
    page.on('pageerror', lambda error: errors.append(str(error)))
    def route(r):
        if not r.request.url.startswith(base+'/'):
            return r.abort()
        if r.request.url.endswith('/fixture'):
            return r.fulfill(status=200, content_type='text/html', body='''<!DOCTYPE html><html><head>
            <title>Legend Systems ERP | Inventory</title>
            <link rel="stylesheet" href="/LegendSystems.Web/wwwroot/css/erp-theme.css">
            </head><body><header class="erp-shell-header"><button id="sidebarToggle">Navigation</button>
            <label><input type="checkbox" id="erpLightModeToggle">Light mode</label>
            <span id="erpThemeModeLabel"></span></header>
            <div class="app-layout"><aside id="sidebar" class="erp-shell-sidebar"></aside>
            <main id="mainContent"><span id="legendBreadcrumbCurrent"></span></main></div></body></html>''')
        return r.continue_()
    page.route('**/*', route)
    page.goto(base+'/fixture')
    page.add_script_tag(content=(WEB/'js/erp-theme.js').read_text())
    page.add_script_tag(content=(WEB/'js/legend-workspace.js').read_text())
    page.evaluate("document.dispatchEvent(new Event('DOMContentLoaded'))")
    assert page.locator('html').get_attribute('data-theme') == 'dark'
    assert page.locator('#sidebarToggle').get_attribute('aria-expanded') == 'true'
    assert page.locator('#legendBreadcrumbCurrent').inner_text() == 'Inventory'
    # Reproduce the existing app handler's class mutation, without running app.js.
    page.evaluate("document.querySelector('#sidebar').classList.add('mobile-open')")
    assert page.locator('#sidebarToggle').get_attribute('aria-expanded') == 'false'
    page.evaluate("document.title='Legend Systems ERP | Process Customer'")
    assert page.locator('#legendBreadcrumbCurrent').inner_text() == 'Process Customer'
    page.set_viewport_size({'width':390,'height':844})
    page.wait_for_function("document.querySelector('#sidebarToggle').getAttribute('aria-expanded')==='true'")
    page.evaluate("document.querySelector('#sidebar').classList.remove('mobile-open')")
    assert page.locator('#sidebarToggle').get_attribute('aria-expanded') == 'false'
    page.keyboard.press('Tab')
    assert page.locator('#sidebarToggle').evaluate("e=> e === document.activeElement")
    assert page.locator('#sidebarToggle').evaluate("e=>getComputedStyle(e).outlineStyle") != 'none'
    page.locator('#erpLightModeToggle').check()
    assert page.locator('html').get_attribute('data-theme') == 'light'
    assert page.evaluate("localStorage.getItem('legend_systems_theme')") == 'light'
    assert page.evaluate("getComputedStyle(document.documentElement).getPropertyValue('--legend-primary').trim()").lower() == '#9333ea'
    page.reload()
    page.add_script_tag(content=(WEB/'js/erp-theme.js').read_text())
    assert page.locator('html').get_attribute('data-theme') == 'light'
    page.add_script_tag(content=(POS/'js/pos-theme.js').read_text())
    page.evaluate('PosTheme.setDark(false)')
    assert page.locator('html').get_attribute('data-pos-theme') == 'light'
    page.evaluate('PosTheme.setDark(true)')
    assert page.locator('html').get_attribute('data-pos-theme') == 'dark'
    assert not errors, errors
    browser.close()
server.shutdown()
print('PASS: isolated theme preference, keyboard focus visibility, sidebar accessibility state, breadcrumbs, POS theme API; no page errors.')
