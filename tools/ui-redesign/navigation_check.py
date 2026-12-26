"""Offline navigation component acceptance test against the real ERP shell DOM.
Serves static assets only. Loads the real theme/workspace/flyout scripts plus the
unchanged root-toggle and route-dispatch handlers extracted verbatim from app.js.
A navigation spy replaces the data-backed destination loader; no auth/API/DB access.
CHROMIUM_EXECUTABLE=/path/to/chromium python tools/ui-redesign/navigation_check.py
"""
import asyncio, json, os, re, threading
from functools import partial
from http.server import SimpleHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from playwright.async_api import async_playwright

ROOT = Path(__file__).resolve().parents[2]
WEB = ROOT / 'LegendSystems.Web/wwwroot'
OUT = Path(os.environ.get('LEGEND_NAV_OUTPUT', ROOT / 'docs/ui-redesign/navigation'))
OUT.mkdir(parents=True, exist_ok=True)
SIZES = [(1024,768),(1280,720),(1366,768),(1440,900),(1920,1080),(2560,1440)]
SOURCE = (WEB/'index.html').read_text(encoding='utf-8-sig')
APP = (WEB/'js/app.js').read_text(encoding='utf-8-sig')
ROOT_HANDLERS = APP[APP.index('    if (sidebar && sidebarToggle) {'):APP.index('    // PAGE DISPLAY')]
ROOT_HANDLERS = ROOT_HANDLERS.rsplit('    // ==========================================\n',1)[0]
ROUTE_HANDLER = APP[APP.index('    document.addEventListener("click", event => {',APP.index('    // NAVIGATION CLICK HANDLER')):APP.index('    // Browser back/forward support.')]
KEEP = ('/js/erp-theme.js','/js/legend-workspace.js','/js/legend-navigation.js')
SHELL = re.sub(r'<script\b[^>]*>[\s\S]*?</script\s*>',lambda m:m[0] if any(f'src="{x}' in m[0] for x in KEEP) else '',SOURCE,flags=re.I)
SHELL = SHELL.replace('</body>', '<script>const sidebar=document.getElementById("sidebar"), sidebarToggle=document.getElementById("sidebarToggle");window.BackOfficeAuth={permissions:{ERPFinancialDash:1}};window.testRoutes=[];function navigateToPage(page){window.testRoutes.push(page);}' + ROOT_HANDLERS + ROUTE_HANDLER + '</script></body>')
PRODUCT = re.sub(r'<script\b[^>]*>[\s\S]*?</script\s*>',lambda m:m[0] if 'src="/js/erp-theme.js' in m[0] else '',(WEB/'product.html').read_text(encoding='utf-8-sig'),flags=re.I)
class Static(SimpleHTTPRequestHandler):
    def log_message(self,*args): pass
server = ThreadingHTTPServer(('127.0.0.1',0),partial(Static,directory=str(WEB)))
threading.Thread(target=server.serve_forever,daemon=True).start()
BASE = 'http://127.0.0.1:'+str(server.server_port)
TREE = """() => {
 const label=e=>e.textContent.replace('›','').trim();
 const roots=[...document.querySelectorAll('#sidebar .submenu[id]')];
 const out=[];
 for(const root of roots) {
  const rec=(panel,path)=>{const direct=[...panel.querySelectorAll(':scope > .submenu-item[data-page],:scope > .report-link[data-page],:scope > a[data-page]')];
    out.push({root:root.id,path,leaves:direct.map(e=>({page:e.dataset.page,permission:e.dataset.permission||null,label:label(e)}))});
    [...panel.querySelectorAll(':scope > .report-group')].forEach((g,i)=>rec(g.querySelector(':scope > .report-submenu'),[...path,{index:i,label:label(g.querySelector(':scope > .report-parent'))}]));
  };rec(root,[]);
 } return out;
}"""
METRICS = """(panel) => {
 const cs=e=>getComputedStyle(e), rect=e=>{const r=e.getBoundingClientRect();return [r.left,r.top,r.width,r.height].map(x=>Math.round(x*100)/100)};
 const rgb=s=>s.match(/\\d+\\.?\\d*/g).slice(0,3).map(Number), lum=s=>rgb(s).map(x=>x/255).map(x=>x<=.04045?x/12.92:((x+.055)/1.055)**2.4).reduce((a,v,i)=>a+v*[.2126,.7152,.0722][i],0);
 const contrast=(a,b)=>{const l=[lum(a),lum(b)].sort((x,y)=>y-x);return (l[0]+.05)/(l[1]+.05)};
 const p=cs(panel),items=[...panel.querySelectorAll(':scope > .submenu-item, :scope > .report-group > .report-parent,:scope > a[data-page]')].filter(e=>e.getClientRects().length);
 const errors=[], geometry=[];
 for(const e of items){const s=cs(e),bg=s.backgroundColor==='rgba(0, 0, 0, 0)'?p.backgroundColor:s.backgroundColor;
  if(e.matches('.report-parent[aria-expanded="true"]') && bg !== (document.documentElement.dataset.theme==='light'?'rgb(243, 232, 255)':'rgb(36, 16, 51)'))errors.push('selected background '+bg);
  if(contrast(s.color,bg)<4.5)errors.push('contrast '+e.textContent.trim()+': '+contrast(s.color,bg));
  geometry.push([rect(e)[2],rect(e)[3],s.fontSize,s.padding,s.borderRadius]);
 }
 return {errors,box:rect(panel),geometry,bg:p.backgroundColor,border:p.borderTopColor,radius:p.borderRadius,minContrast:Math.min(...items.map(e=>contrast(cs(e).color,cs(e).backgroundColor==='rgba(0, 0, 0, 0)'?p.backgroundColor:cs(e).backgroundColor))),viewportOverflow:document.documentElement.scrollWidth>innerWidth,items:items.length};
}"""
async def main():
 async with async_playwright() as pw:
  browser=await pw.chromium.launch(executable_path=os.environ.get('CHROMIUM_EXECUTABLE','/usr/bin/chromium'),args=['--no-sandbox','--disable-dev-shm-usage','--disable-gpu'])
  async def context(size):
   ctx=await browser.new_context(viewport={'width':size[0],'height':size[1]},device_scale_factor=1,reduced_motion='reduce')
   async def route(r):
    if not r.request.url.startswith(BASE+'/'):return await r.abort()
    path=r.request.url.split('?',1)[0]
    if path==BASE+'/index.html':return await r.fulfill(status=200,content_type='text/html',body=SHELL)
    if path==BASE+'/product.html':return await r.fulfill(status=200,content_type='text/html',body=PRODUCT)
    if r.request.resource_type in ('stylesheet','image','font') or any(path.endswith(x) for x in KEEP):return await r.continue_()
    return await r.abort()
   await ctx.route('**/*',route)
   page=await ctx.new_page()
   errors=[]
   page.on('pageerror',lambda e:errors.append(str(e)))
   await page.goto(BASE+'/index.html',wait_until='load')
   await page.evaluate('document.fonts.ready')
   await page.evaluate("""() => {const host=document.querySelector('#modulePage');host.hidden=false;const frame=document.createElement('iframe');frame.title='Inventory';frame.src='product.html';frame.style.cssText='width:100%;height:100%;flex:1;min-height:0;border:0';host.append(frame)}""")
   await page.locator('#modulePage iframe').content_frame.locator('#productPage').wait_for(timeout=5000)
   return ctx,page,errors
  ctx,page,_=await context(SIZES[0])
  tree=await page.evaluate(TREE)
  await ctx.close()
  print('Branches:',len(tree),'routes:',sum(len(x['leaves']) for x in tree),flush=True)
  result=[]
  async def wait_frame(page):
   await page.evaluate('new Promise(resolve=>requestAnimationFrame(()=>requestAnimationFrame(resolve)))')
  async def open_branch(page,b):
   await page.locator('#legendBreadcrumb').click()
   root=page.locator('#'+b['root'])
   toggle=page.locator(f'.menu-toggle[data-menu="{b["root"]}"]')
   if not await root.is_visible():await toggle.click()
   panel=root
   for node in b['path']:
    group=panel.locator(':scope > .report-group').nth(node['index'])
    trigger=group.locator(':scope > .report-parent')
    await trigger.scroll_into_view_if_needed()
    await trigger.click(timeout=3000)
    panel=group.locator(':scope > .report-submenu')
    await panel.wait_for(state='visible',timeout=3000)
    await wait_frame(page)
   return panel
  async def theme(page,mode):
   await page.evaluate('m=>BackOfficeTheme.setMode(m)',mode)
   await page.locator('#modulePage iframe').content_frame.locator('html').evaluate('(el,m)=>el.setAttribute("data-theme",m)',mode)
   await wait_frame(page)
  async def worker(size):
   ctx,page,pageerrors=await context(size)
   rows=[]
   for b in tree:
    name=b['root']+' / '+' / '.join(p['label'] for p in b['path']) if b['path'] else b['root']
    pair=[]
    for mode in ('light','dark'):
     row={'branch':name,'resolution':list(size),'theme':mode,'depth':len(b['path'])+1,'result':'PASS'}
     try:
      await theme(page,mode)
      panel=await open_branch(page,b)
      # Validate the full opened ancestry, not only the last popup.
      panels=await page.locator('#sidebar .report-submenu:popover-open').all()
      for pp in panels+[page.locator('#'+b['root']),panel]:
       m=await pp.evaluate(METRICS)
       assert not m['errors'],m['errors']
       assert m['bg']==('rgb(255, 255, 255)' if mode=='light' else 'rgb(8, 8, 8)'),m
       assert m['border']==('rgb(228, 228, 231)' if mode=='light' else 'rgb(38, 38, 38)'),m
       assert m['radius']=='10px' and not m['viewportOverflow'],m
       if await pp.evaluate("e=>e.matches('.report-submenu')"):
        x,y,w,h=m['box'];assert x>=7 and y>=7 and x+w<=size[0]-7 and y+h<=size[1]-7,m
      row['metrics']=await panel.evaluate(METRICS)
      # Each item can be scrolled into view and hit-tested without clipping.
      for item in await panel.locator(':scope > .submenu-item, :scope > .report-group > .report-parent, :scope > a[data-page]').all():
       if not await item.is_visible():continue
       await item.scroll_into_view_if_needed(timeout=3000)
       await wait_frame(page)
       assert await item.evaluate("""e=>{const r=e.getBoundingClientRect(),hit=document.elementFromPoint(r.x+r.width/2,r.y+r.height/2);return hit===e||e.contains(hit)}"""),'inaccessible '+str(await item.text_content())
      # Reopen from a clean state for screenshot; ensure anchor position is valid.
      if size==(1366,768):
       panel=await open_branch(page,b)
       slug=re.sub(r'[^a-z0-9]+','-',name.lower()).strip('-')
       shot=f'{slug}-{mode}.jpg'
       await page.screenshot(path=str(OUT/shot),type='jpeg',quality=83,animations='disabled')
       row['screenshot']=shot
      # Test live theme switching with the same popup still open.
      if mode=='light':
       await theme(page,'dark')
       switched=await panel.evaluate(METRICS)
       assert switched['bg']=='rgb(8, 8, 8)' and switched['geometry']==row['metrics']['geometry'], 'live switch/geometry'
      if pageerrors:raise AssertionError(pageerrors)
     except Exception as e:
      row['result']='FAIL';row['error']=str(e)[:800]
      print('FAIL',size,mode,name,str(e)[:200],flush=True)
      await page.keyboard.press('Escape')
     rows.append(row);pair.append(row)
    if all(r['result']=='PASS' for r in pair):
     if pair[0]['metrics']['geometry']!=pair[1]['metrics']['geometry']:
      for r in pair:r['result']='FAIL';r['error']='theme geometry parity'
   print('Finished',size,sum(r['result']=='PASS' for r in rows),'/',len(rows),flush=True)
   await ctx.close()
   return rows
  # Run the six resolutions in batches, avoiding excess browser resource use.
  for start in ([] if os.environ.get('LEGEND_INTERACTIONS_ONLY') else range(0,len(SIZES),2)):
   for batch in await asyncio.gather(*(worker(s) for s in SIZES[start:start+2])):result.extend(batch)
   (OUT/'verification.json').write_text(json.dumps({'branches':tree,'matrix':result},indent=2))
  # Every actual leaf dispatches through the original document route handler.
  ctx,page,pageerrors=await context((1366,768))
  interactions=[]
  async def check(name,fn):
   if os.environ.get('LEGEND_INTERACTION_FILTER') and os.environ['LEGEND_INTERACTION_FILTER'].lower() not in name.lower(): return
   try:await fn();interactions.append({'test':name,'result':'PASS'})
   except Exception as e:interactions.append({'test':name,'result':'FAIL','error':str(e)[:300]});print('FAIL',name,str(e)[:200],flush=True)
  async def routes():
   for b in tree:
    for leaf in b['leaves']:
     panel=await open_branch(page,b)
     item=panel.locator('[data-page]').filter(has_text=leaf['label'])
     item=panel.locator(':scope > [data-page="'+leaf['page'].replace('"','\\"')+'"]')
     await item.click(timeout=3000)
     assert await page.evaluate('testRoutes.at(-1)')==leaf['page'],leaf
  await check('All '+str(sum(len(b['leaves']) for b in tree))+' leaf routes dispatch through original app handler',routes)
  deep=next(b for b in tree if len(b['path'])==2)
  async def keyboard():
   p=await open_branch(page,deep)
   await p.locator(':scope > .submenu-item').first.focus()
   await page.keyboard.press('End')
   assert await p.locator(':scope > .submenu-item').last.evaluate('e=>document.activeElement===e')
   await page.keyboard.press('Home');await page.keyboard.press('ArrowDown');await page.keyboard.press('ArrowUp')
   assert await p.locator(':scope > .submenu-item').first.evaluate('e=>document.activeElement===e')
   await page.keyboard.press('Escape')
   assert not await p.is_visible()
   assert await page.locator('.report-parent:focus').count()==1
   await page.keyboard.press('ArrowRight');assert await p.is_visible()
   await page.keyboard.press('ArrowLeft');assert not await p.is_visible()
   await page.keyboard.press('Escape');assert await page.locator('.report-submenu:popover-open').count()==0
  await check('Keyboard arrows, Home/End, deepest Escape and focus restoration',keyboard)
  async def outside():
   await open_branch(page,deep)
   await page.locator('#legendBreadcrumb').click()
   assert await page.locator('.report-submenu:popover-open').count()==0
  await check('Click outside closes nested menus',outside)
  async def iframe_outside():
   await open_branch(page,deep)
   await page.locator('#modulePage iframe').content_frame.locator('#productPage').click(position={'x':900,'y':30})
   await page.wait_for_function("!document.querySelector('.report-submenu:popover-open')")
  await check('Click in embedded ERP module closes flyouts',iframe_outside)
  async def collapse():
   await open_branch(page,deep)
   await page.locator('#sidebarToggle').click()
   await wait_frame(page)
   assert await page.locator('.report-submenu:popover-open').count()==0
   await page.locator('#sidebarToggle').click()
   await open_branch(page,deep)
   assert await page.locator('.report-submenu:popover-open').count()==2
  await check('Sidebar collapse closes menus; reopen works',collapse)
  async def disabled():
   await page.locator('#legendBreadcrumb').click()
   # This branch has direct Dashboard and DashboardMain links; the historical
   # expanding dashboards group is commented out and cannot be clicked.
   await page.evaluate('BackOfficeAuth.permissions.ERPFinancialDash=0;applyDashboardMenuPermission()')
   for destination in ('Dashboard','DashboardMain'):
    await page.locator(f'#sidebar .nav-item[data-page="{destination}"]').click()
    assert await page.evaluate('testRoutes.at(-1)')==destination
   p=await open_branch(page,tree[0])
   t=p.locator('.report-parent').first
   await t.evaluate("e=>e.setAttribute('aria-disabled','true')")
   await t.click(force=True)
   assert await page.locator('.report-submenu:popover-open').count()==0
   await t.evaluate("e=>e.removeAttribute('aria-disabled')")
   # Existing permission-hidden leaf must remain hidden in both themes.
   leaf=p.locator(':scope > [data-permission]').first
   await leaf.evaluate("e=>e.hidden=true")
   for mode in ('light','dark'):
    await theme(page,mode)
    assert not await leaf.is_visible()
   await leaf.evaluate("e=>e.hidden=false")
  await check('Direct dashboard routes, disabled parent and hidden permission leaf',disabled)
  async def edge_scroll():
   await page.set_viewport_size({'width':960,'height':768})
   p=await open_branch(page,deep)
   # Test future arbitrary nesting using an isolated synthetic branch, without
   # adding or modifying any application route in the repository.
   await p.evaluate("""panel=>{
    const group=document.createElement('div');group.className='report-group';
    group.innerHTML='<button type="button" class="submenu-item report-parent">Edge check<span class="report-arrow">›</span></button><div class="report-submenu"></div>';
    const popup=group.lastElementChild;
    for(let i=0;i<40;i++){const b=document.createElement('button');b.className='submenu-item';b.textContent='Test option '+i;popup.append(b)}
    panel.append(group)
   }""")
   t=p.locator(':scope > .report-group:last-child > .report-parent')
   await t.click()
   edge=p.locator(':scope > .report-group:last-child > .report-submenu')
   await edge.wait_for(state='visible')
   assert await t.get_attribute('data-flyout-side')=='left', 'right-edge flip'
   assert await edge.evaluate('e=>e.scrollHeight>e.clientHeight'), 'internal scroll'
   await edge.locator('button').last.scroll_into_view_if_needed()
   await wait_frame(page)
   assert await edge.locator('button').last.evaluate("""e=>{const r=e.getBoundingClientRect();return e.contains(document.elementFromPoint(r.x+r.width/2,r.y+r.height/2))}""")
   await page.set_viewport_size({'width':1280,'height':720})
   await wait_frame(page)
   x,y,w,h=(await edge.evaluate(METRICS))['box']
   assert x>=7 and y>=7 and x+w<=1273 and y+h<=713
   await page.keyboard.press('Escape')
   assert not await edge.is_visible()
   await page.set_viewport_size({'width':1366,'height':768})
   await page.locator('#legendBreadcrumb').click()
  await check('Dynamic nested branch, screen edge flip, long menu scrolling and resize',edge_scroll)
  await ctx.close()
  (OUT/('interactions.json' if os.environ.get('LEGEND_INTERACTIONS_ONLY') else 'verification.json')).write_text(json.dumps({'branches':tree,'matrix':result,'interactions':interactions,'pageErrors':pageerrors},indent=2))
  await browser.close()
  assert all(r['result']=='PASS' for r in result+interactions), 'See verification.json'
  print('PASS all',len(result),'theme/resolution/branch checks and',len(interactions),'interaction tests',flush=True)
if __name__=='__main__':asyncio.run(main())
