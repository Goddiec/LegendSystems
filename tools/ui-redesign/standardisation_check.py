"""Offline, read-only UI audit: renders existing templates, blocks all network
traffic except local static assets, strips application scripts. Never calls APIs.
Run at repository root: python tools/ui-redesign/standardisation_check.py
Set CHROMIUM_EXECUTABLE for a local Chromium. --priority limits to requested pages.
"""
import argparse, asyncio, json, os, re, threading
from collections import Counter
from functools import partial
from http.server import SimpleHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from urllib.parse import urlparse
from playwright.async_api import async_playwright

ROOT = Path(os.environ.get("LEGEND_VISUAL_ROOT", Path(__file__).resolve().parents[2]))
OUT = Path(os.environ.get("LEGEND_VERIFY_OUTPUT", Path(__file__).resolve().parents[2]/"docs/ui-redesign/standardisation"))
PRIORITY = ["index.html","product.html","customer.html","supplier.html","store.html",
            "processcustomer.html","processsupplier.html","ledger.html","generalledger.html",
            "cashbook.html","journalentry.html","stockadjustment.html","ibt.html","bom.html",
            "useraccount.html","usergroups.html","companysettings.html","inventorycategory.html",
            "warehouses.html","manufacturingproductionplanning.html","crm/accounts.html","POS/index.html"]
CAPTURE = set(PRIORITY[:10]) | {"POS/index.html", "inventorycategory.html", "usergroups.html"}
SIZES = [(1024,768),(1280,720),(1366,768),(1440,900),(1920,1080),(2560,1440)]
parser=argparse.ArgumentParser()
parser.add_argument("--priority", action="store_true")
parser.add_argument("--page", action="append", help="Render specific named templates (repeatable)")
parser.add_argument("--all-sizes", action="store_true", help="Check every template at all six requested sizes")
parser.add_argument("--desktop", action="store_true", help="Desktop resolution only for all templates")
parser.add_argument("--no-screenshots",action="store_true")
args=parser.parse_args()
OUT.mkdir(parents=True,exist_ok=True)
class Static(SimpleHTTPRequestHandler):
    def log_message(self,*a): pass
server=ThreadingHTTPServer(("127.0.0.1",0), partial(Static,directory=str(ROOT)))
threading.Thread(target=server.serve_forever,daemon=True).start()
base=f"http://127.0.0.1:{server.server_port}"
files=[str(x.relative_to(ROOT/"LegendSystems.Web/wwwroot")) for x in sorted((ROOT/"LegendSystems.Web/wwwroot").rglob("*.html"))]
files+=["POS/"+str(x.relative_to(ROOT/"LegendSystems.POS/wwwroot")) for x in sorted((ROOT/"LegendSystems.POS/wwwroot").rglob("*.html")) if x.name!="a4-print.html"]
files=args.page if args.page else PRIORITY if args.priority else files
# Capture data about actual visible elements, rather than assuming a linked
# stylesheet means the whole page has been accepted.
METRICS=r"""() => {
const d=document.documentElement;
const vis=e=>{const r=e.getBoundingClientRect();return r.width>1&&r.height>1&&getComputedStyle(e).visibility!=='hidden'&&e.checkVisibility({checkOpacity:true,checkVisibilityCSS:true})};
const box=e=>{const a=e.getBoundingClientRect(),s=getComputedStyle(e);return [a.x,a.y,a.width,a.height,parseFloat(s.fontSize)].map(x=>Math.round(x*10)/10)};
const controls=[...document.querySelectorAll('button,input,select,textarea')].map((e,i)=>[e,i]).filter(([e])=>vis(e)).map(([e,i])=>[i,e.id||e.getAttribute('data-action')||e.tagName,...box(e)]);
const toolbars=[...document.querySelectorAll('[data-legend-toolbar],#productPage .p-toolbar')].filter(vis).map(e=>({class:e.className,kind:e.dataset.legendToolbar||'approved-master',box:box(e),buttons:[...e.querySelectorAll('button[data-legend-action],button.p-btn')].filter(vis).length,background:getComputedStyle(e).backgroundColor}));
const colours=new Map();
for(const e of document.querySelectorAll('body,body *')){
 if(!vis(e)||['SCRIPT','STYLE','SVG','PATH','CIRCLE','RECT','OPTION'].includes(e.tagName.toUpperCase()))continue;
 const r=e.getBoundingClientRect(),s=getComputedStyle(e),c=s.backgroundColor,m=c.match(/rgba?\((\d+),\s*(\d+),\s*(\d+)(?:,\s*([\d.]+))?\)/);
 if(!m||(+m[4]===0)||r.width*r.height<4000)continue;
 const [rr,g,b]=m.slice(1,4).map(Number),max=Math.max(rr,g,b),min=Math.min(rr,g,b);
 // Detect sizeable blue/navy and light/grey surfaces; purple accents and semantic status colours excluded.
 const semantic=!!e.closest('[class*="success"],[class*="warning"],[class*="danger"],[class*="error"],[class*="status"],[class*="badge"],[class*="paid"],[class*="overdue"],[class*="chart"],[class*="positive"],[class*="negative"],[class*="profit"],[class*="loss"]');
 if(!semantic && ((b>rr+12&&b>=g+2&&g>=rr+3)||(max-min<=10&&max>=35)||(min>=100&&max-min<35))) {
   const key=c+'|'+e.tagName+'#'+e.id+'.'+String(e.className).split(' ').slice(0,3).join('.');
   if(!colours.has(key))colours.set(key,[c,e.tagName,e.id,String(e.className),Math.round(r.width*r.height)]);
 }
}
return {width:innerWidth,height:innerHeight,docWidth:d.scrollWidth,docHeight:d.scrollHeight,theme:d.getAttribute('data-theme')||d.getAttribute('data-pos-theme'),body:getComputedStyle(document.body).backgroundColor,controls,toolbars,suspectSurfaces:[...colours.values()].sort((a,b)=>b[4]-a[4]).slice(0,15)};
}"""
async def main():
 async with async_playwright() as p:
  browser=await p.chromium.launch(executable_path=os.environ.get("CHROMIUM_EXECUTABLE") or "/usr/bin/chromium",args=["--no-sandbox","--disable-dev-shm-usage","--disable-gpu"])
  queue=asyncio.Queue()
  for file in files:
   sizes=SIZES if (file in PRIORITY or args.all_sizes) and not args.desktop else [(1366,768)]
   for w,h in sizes:queue.put_nowait((file,w,h))
  results=[]
  async def worker():
   ctx=await browser.new_context(viewport={"width":1366,"height":768},device_scale_factor=1)
   page=await ctx.new_page()
   mode="light"
   async def route(r):
    url=urlparse(r.request.url)
    if f"{url.scheme}://{url.netloc}"!=base:return await r.abort()
    if r.request.resource_type=="document" and url.path.endswith(".html"):
     file=ROOT/url.path.lstrip("/")
     if not file.is_file():return await r.abort()
     source=file.read_text(encoding="utf-8-sig")
     source=re.sub(r"<script\b[^>]*>[\s\S]*?</script\s*>","",source,flags=re.I)
     pos="LegendSystems.POS" in url.path
     attr="data-pos-theme" if pos else "data-theme"
     source=re.sub(r'(<html\b[^>]*?)\sdata-(?:pos-)?theme=["\'][^"\']*["\']',r"\1",source,flags=re.I)
     # Some inherited pages omit html/head. Set theme for both fragment and
     # complete document templates, without depending on an application script.
     if re.search(r"<html\b",source,re.I):
      source=re.sub(r"<html\b",f'<html {attr}="{mode}" style="color-scheme:{mode}"',source,count=1,flags=re.I)
     else:
      source=re.sub(r"^\s*<!doctype[^>]*>","",source,count=1,flags=re.I)
      source=f'<!doctype html><html {attr}="{mode}" style="color-scheme:{mode}">'+source+"</html>"
     source=re.sub(r'(href|src)=(["\'])/(?!/)',lambda m:m[1]+"="+m[2]+("/LegendSystems.POS/wwwroot/" if pos else "/LegendSystems.Web/wwwroot/"),source)
     return await r.fulfill(status=200,content_type="text/html; charset=utf-8",body=source)
    if r.request.resource_type in ("stylesheet","image","font"):return await r.continue_()
    return await r.abort()
   await ctx.route("**/*",route)
   while not queue.empty():
    try:file,w,h=queue.get_nowait()
    except asyncio.QueueEmpty:break
    project="LegendSystems.POS" if file.startswith("POS/") else "LegendSystems.Web"
    target=file.removeprefix("POS/")
    await page.set_viewport_size({"width":w,"height":h})
    a={}
    for mode in ("light","dark"):
     try:
      await page.goto(f"{base}/{project}/wwwroot/{target}",wait_until="load",timeout=20000)
      await page.evaluate("document.fonts.ready")
      if file=="index.html":
       await page.evaluate("""() => {const host=document.querySelector('#modulePage');host.hidden=false;const frame=document.createElement('iframe');frame.title='Inventory';frame.src='product.html';frame.style.cssText='width:100%;height:100%;flex:1;min-height:0;border:0';host.append(frame)}""")
       await page.locator("#modulePage iframe").content_frame.locator("#productPage").wait_for(timeout=5000)
      m=await page.evaluate(METRICS)
      a[mode]=m
      if not args.no_screenshots and file in CAPTURE and (w,h)==(1366,768):
       await page.screenshot(path=str(OUT/(file.replace("/","-").removesuffix(".html")+"-"+mode+".png")),animations="disabled")
     except Exception as exc:a[mode]={"error":str(exc)[:250]}
    l,d=a.get("light",{}),a.get("dark",{})
    lb={q[0]:q[2:] for q in l.get("controls",[])};db={q[0]:q[2:] for q in d.get("controls",[])}
    # Stable controls with >1px geometry/font differences.
    diffs=[i for i in lb.keys()&db.keys() if any(abs(x-y)>1 for x,y in zip(lb[i],db[i]))]
    report={"page":file,"size":[w,h],"light":{k:v for k,v in l.items() if k not in ("controls","suspectSurfaces")},"dark":{k:v for k,v in d.items() if k!="controls"},"controlCounts":[len(lb),len(db)],"parityDifferences":len(diffs),"visibilityDifferences":len(lb.keys()^db.keys())}
    results.append(report)
    if len(results)%30==0:print(f"{len(results)} theme pairs checked",flush=True)
   await ctx.close()
  await asyncio.gather(*(worker() for _ in range(4)))
  await browser.close()
 results.sort(key=lambda x:(x["page"], x["size"]))
 (OUT/"verification.json").write_text(json.dumps(results,indent=2)+"\n")
 print(f"{len(results)} theme pairs / {2*len(results)} renders; {sum('error' in r['light'] or 'error' in r['dark'] for r in results)} errors; {sum(r['parityDifferences']>0 or r['visibilityDifferences']>0 for r in results)} geometry/visibility flags; {sum(bool(r['dark'].get('suspectSurfaces')) for r in results)} possible legacy surface flags")
asyncio.run(main())
server.shutdown()
