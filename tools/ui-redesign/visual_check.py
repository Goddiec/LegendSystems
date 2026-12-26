"""Offline visual checks. No application scripts or API requests are executed.
Requires Python playwright and Chromium. Run from repository root.
"""
from pathlib import Path
from playwright.sync_api import sync_playwright
from http.server import ThreadingHTTPServer, SimpleHTTPRequestHandler
from functools import partial
import threading, re, sys, json, os
from urllib.parse import urlparse
ROOT = Path(os.environ.get('LEGEND_VISUAL_ROOT', Path(__file__).resolve().parents[2]))
OUT = Path(__file__).resolve().parents[2] / 'docs/ui-redesign'
OUT.mkdir(parents=True, exist_ok=True)
PAGES = ['index.html','product.html','customer.html','processcustomer.html','processsupplier.html','central-login.html']
SIZES = [(1024,768),(1280,720),(1366,768),(1920,1080),(2560,1440),(768,1024),(390,844)]
phase = sys.argv[1] if len(sys.argv)>1 else 'after'
scan_all = phase == 'all'
if scan_all:
    PAGES = [str(x.relative_to(ROOT/'LegendSystems.Web/wwwroot')) for x in sorted((ROOT/'LegendSystems.Web/wwwroot').rglob('*.html'))]
    PAGES += ['POS/'+str(x.relative_to(ROOT/'LegendSystems.POS/wwwroot')) for x in sorted((ROOT/'LegendSystems.POS/wwwroot').rglob('*.html')) if x.name != 'a4-print.html']
class Static(SimpleHTTPRequestHandler):
    def log_message(self,*args): pass
server = ThreadingHTTPServer(('127.0.0.1',0),partial(Static,directory=str(ROOT)))
threading.Thread(target=server.serve_forever,daemon=True).start()
base = f'http://127.0.0.1:{server.server_port}'
results=[]
with sync_playwright() as p:
    browser = p.chromium.launch(executable_path=os.environ.get('CHROMIUM_EXECUTABLE') or None,args=['--no-sandbox','--disable-dev-shm-usage','--disable-gpu','--no-zygote'])
    context = browser.new_context(viewport={'width':1366,'height':768}, device_scale_factor=1)
    mode = 'light'
    def route(r):
        url = urlparse(r.request.url)
        if f'{url.scheme}://{url.netloc}' != base: return r.abort()
        if r.request.resource_type == 'document' and url.path.endswith('.html'):
            file = ROOT / url.path.lstrip('/')
            if not file.is_file(): return r.abort()
            source = file.read_text(encoding='utf-8-sig')
            source = re.sub(r'<script\b[^>]*>[\s\S]*?</script\s*>','',source,flags=re.I)
            source = re.sub(r'(<html\b[^>]*?)\sdata-(?:pos-)?theme=["\'][^"\']*["\']',r'\1',source,flags=re.I)
            attr = 'data-pos-theme' if 'LegendSystems.POS' in url.path else 'data-theme'
            source = re.sub(r'<html\b',f'<html {attr}="{mode}" style="color-scheme:{mode}"',source,count=1,flags=re.I)
            # Absolute application links resolve against their own project's static root.
            source = re.sub(r'(href|src)=(["\'])/(?!/)',lambda m:m[1]+'='+m[2]+('/LegendSystems.POS/wwwroot/' if 'LegendSystems.POS' in url.path else '/LegendSystems.Web/wwwroot/'),source)
            return r.fulfill(status=200,content_type='text/html; charset=utf-8',body=source)
        if r.request.resource_type in ('stylesheet','image','font'): return r.continue_()
        return r.abort()
    context.route('**/*',route)
    page=context.new_page()
    for mode in ('light','dark'):
        for file in (PAGES if scan_all else PAGES + ['POS/index.html','POS/login.html']):
            project='LegendSystems.POS' if file.startswith('POS/') else 'LegendSystems.Web'
            target=file.removeprefix('POS/')
            sizes=[(1366,768)] if phase=='before' or scan_all else SIZES
            for w,h in sizes:
                page.set_viewport_size({'width':w,'height':h})
                page.goto(f'{base}/{project}/wwwroot/{target}',wait_until='load')
                if target=='index.html' and project=='LegendSystems.Web':
                    page.evaluate("""() => { const host=document.querySelector('#modulePage');host.hidden=false;const frame=document.createElement('iframe');frame.title='Inventory';frame.src='product.html';frame.style.cssText='width:100%;height:100%;flex:1;min-height:0;border:0';host.append(frame); }""")
                    page.wait_for_timeout(100)
                if target=='index.html' and project=='LegendSystems.POS':
                    # The POS normally reveals its main workspace after authentication.
                    pass
                metrics=page.evaluate("""() => ({width:innerWidth,height:innerHeight,docWidth:document.documentElement.scrollWidth,docHeight:document.documentElement.scrollHeight,controls:document.querySelectorAll('input,select,textarea,button').length})""")
                results.append({'page':file,'theme':mode,'viewport':[w,h],**metrics})
                if not scan_all and (((w,h)==(1366,768) and (mode=='light' or target in ('index.html','product.html','processsupplier.html'))) or (phase=='after' and mode=='light' and (w,h) in [(390,844),(1024,768)] and file in ['index.html','processcustomer.html','processsupplier.html'])):
                    name=file.replace('/','-').replace('.html','')
                    suffix = '' if (w,h)==(1366,768) else f'-{w}x{h}'
                    page.screenshot(path=str(OUT/f'{phase}-{name}-{mode}{suffix}.png'),full_page=False,animations='disabled')
    browser.close()
server.shutdown()
(OUT/f'{phase}-visual-results.json').write_text(json.dumps(results,indent=2)+'\n')
print(f'{phase}: {len(results)} offline layouts inspected; {sum(r["docWidth"]>r["width"]+2 for r in results)} root horizontal overflow observations')
