"""Static regression guard: compares the redesign against its migration baseline.
Run from any directory using Python 3. No API, database, or app execution.
"""
from collections import Counter
from html.parser import HTMLParser
from pathlib import Path
import re
import subprocess
import sys

ROOT = Path(__file__).resolve().parents[2]
BASE = sys.argv[1] if len(sys.argv) > 1 else '10259b41d2e9febb44719c12d94b5b9322de0ce6'
def git(*args):
    return subprocess.check_output(['git', '-C', str(ROOT), *args]).decode('utf-8')

class Contract(HTMLParser):
    def __init__(self, source):
        super().__init__(convert_charrefs=True)
        self.ids, self.controls, self.bindings = Counter(), Counter(), Counter()
        self.feed(source)
    def handle_starttag(self, tag, attrs):
        a = dict(attrs)
        if 'id' in a: self.ids[a['id']] += 1
        if tag in {'button','select','input','textarea','option','form','fieldset','a'}:
            attributes = tuple(sorted((k, v) for k, v in attrs if not k.startswith('data-legend-') and k not in {'aria-label','aria-controls','aria-expanded','title'}))
            self.controls[(tag, attributes)] += 1
        for k, v in attrs:
            if not k.startswith('data-legend-') and (k.startswith('on') or k.startswith('data-') or k in {'role','name','for'}):
                self.bindings[(tag, k, v)] += 1
    handle_startendtag = handle_starttag

def scripts(source):
    return [s for s in re.findall(r'<script\b[^>]*>[\s\S]*?</script\s*>', source, flags=re.I)
            if not any(marker in s for marker in ('src="/js/legend-workspace.js', 'src="/js/legend-navigation.js',
                '// Initialise nested flyout behaviour for every menu that uses the'))]

paths = git('ls-tree','-r','--name-only',BASE).splitlines()
html = [p for p in paths if p.endswith('.html') and p.startswith(('LegendSystems.Web/wwwroot/','LegendSystems.POS/wwwroot/'))]
changed = git('diff','--name-only',BASE).splitlines()
for p in changed:
    assert p.startswith(('LegendSystems.Web/wwwroot/','LegendSystems.POS/wwwroot/','docs/ui-redesign/','tools/ui-redesign/')), f'Out-of-scope path: {p}'
    if p in paths and p.startswith(("LegendSystems.Web/wwwroot/","LegendSystems.POS/wwwroot/")):
        assert p.endswith(('.css','.html')), f'Non-presentation source modified: {p}'
count = 0
for p in html:
    after = (ROOT / p).read_bytes().decode('utf-8-sig')
    before = git('show',f'{BASE}:{p}').lstrip('\ufeff')
    if before != after:
        b, a = Contract(before), Contract(after)
        for label in ('ids','controls','bindings'):
            assert not (getattr(b,label)-getattr(a,label)), f'{p}: removed {label}: {getattr(b,label)-getattr(a,label)}'
        assert scripts(before)==scripts(after), f'{p}: original scripts altered'
        count += 1
    if p.endswith('/a4-print.html'):
        assert before==after, 'Fiscal print template modified'
        continue
    assert any(name in after for name in ('erp-theme.css','pos-theme.css','legend-design.css')), f'No foundation entry: {p}'
for name in ('legend-design.css','legend-standard.css','fonts/Plus-Jakarta-Sans-LICENSE.txt','fonts/plus-jakarta-sans-latin-wght-normal.woff2','fonts/plus-jakarta-sans-latin-ext-wght-normal.woff2'):
    a = ROOT/'LegendSystems.Web/wwwroot/brand'/name
    b = ROOT/'LegendSystems.POS/wwwroot/brand'/name
    assert a.read_bytes()==b.read_bytes(), f'Web/POS foundation mismatch: {name}'
print(f'PASS: {len(html)} HTML templates checked; {count} modified templates preserved original scripts, IDs, controls and bindings.')
print('PASS: all interactive templates load shared design; A4 print template unchanged; Web and POS foundation copies match.')
print('PASS: existing backend, JavaScript, configuration and migration files are outside the diff.')
