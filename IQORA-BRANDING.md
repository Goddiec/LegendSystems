# Legend Systems branding

Legend Systems is the parent brand for Legend Systems ERP and Legend Systems POS. Use the tagline
“Your entire business. One powerful platform.” and the public website #.

- The approved wordmark is Legend Systems in two colours. The compact application icon is gold IQ lettering on a rounded midnight navy square. The brand directory
  contains the compact mark, transparent light and dark wordmarks, and a multi-size
  Windows icon used by the web and desktop clients.
- Maintain the artwork and CSS tokens in LegendSystems.Web/wwwroot/brand and copy the
  same assets to LegendSystems.POS/wwwroot/brand so each application can serve and
  package its own assets independently.
- Use the dark wordmark on dark surfaces and the light wordmark on light surfaces.
  The compact mark is self-contained and works in both themes.
- Edit LegendSystems.API/ProductBrand.cs for server-authored names. Browser page titles
  and accessibility text are kept in markup so they are available before scripts load.
- Keep Electron application identifiers and data directories stable to preserve
  installed settings and existing desktop upgrades. Company logos in financial
  documents continue to come from the selected company.
