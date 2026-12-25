# BackOffice Web theme

ERP pages load `wwwroot/js/erp-theme.js` in the document head and then render against `wwwroot/css/erp-theme.css`. Dark is the default. The existing `legend_systems_theme` localStorage key is the persisted preference for each Web origin. Keep session, company, and sign-out state separate from that preference. Company Settings reads the active theme and updates the same key through the appearance checkbox.

Same-origin frames and windows read the preference as they load and receive storage events when it changes. Restored browser history entries reread the preference. Browser and Electron origins may have separate storage. If storage is unavailable, the current document retains its in-memory selection.

## Working area and shell

- Use `--erp-bg` for the workspace, `--erp-surface` and `--erp-surface-raised` for panels, cards and dialogs, and `--erp-surface-soft` for table and section headers.
- Use `--erp-text`, `--erp-text-soft`, and `--erp-muted` for text roles. Use `--erp-input`, `--erp-border`, and `--erp-focus` for controls.
- Use the `--erp-row-*` tokens for zebra striping, hover, and selection. Use `--erp-secondary` for secondary controls and the primary, success, warning, and danger tokens for semantic actions.
- Scope navigation colours to `erp-shell-header` and `erp-shell-sidebar`. Their navy, muted text, amber selection, and scrollbar colours are independent of the working area.
- Use the chart grid and text tokens for axes and labels. Keep series and status colours meaningful. Keep generated print documents and third-party viewer internals under their existing component styles.

## Page-specific colours

Several modules load legacy workspace rules after the shared stylesheet. Adapt the original declaration with \`light-dark(lightValue, existingDarkValue)\` when the dark presentation needs to be preserved. Set \`color-scheme: var(--erp-workspace-scheme)\` on any component that previously forced the native dark scheme. Use \`--erp-text\` for text, even where older pages used the ambiguous \`--navy\` name. Use semantic text tokens for status and financial information and keep foreground colours paired with their backgrounds. The authentication branding panel keeps its own navy palette.

See [the page audit](ERP-THEME-AUDIT.md) for browser measurements and remaining live checks.

## Review in Visual Studio

Open the ERP shell and Company Settings. Toggle White Mode with the existing checkbox, open an embedded module, switch companies, sign out and back in, and restart the browser on the same URL. Check that the checkbox and shell still agree. At smaller widths, check wide transaction grids, the company selector, profile menu, and document dialogs. Use a backup or development environment for transaction and report checks.

## Semantic component palettes

Use the shared foreground, surface and border as a set. A tinted status surface needs its own readable text instead of the ordinary muted text token. The role names are success, warning, danger, info, neutral, draft, disabled, lookup, selected and hover. Existing success and warning foreground aliases remain available for older labels. New paired status rules use the foreground, surface and border roles together.

Apply the roles in the original component rule so page-specific rules can keep their layout and existing Dark Mode palette. Neutral tabs use the neutral pair. Selected tabs use the selected pair or the established primary action treatment. Keep the focus indicator visible and independent of hover. Disabled lookup buttons use the disabled palette in Light Mode. Use the same semantic class for static and generated badges. Keep the navy palette on the permanent shell and authentication branding.

## Modal dimensions

Set the standard width, height and maxima in the `:root` block at the top of [wwwroot/css/erp-modal.css](wwwroot/css/erp-modal.css). The defaults are 90vw and 85vh, capped at 1200 × 800 px. This block also owns the radius, header and footer heights, padding and viewport clearance. Change the values there and reload the page. The viewport limits still apply.

Load the shared stylesheet in each page that owns a modal. Put `erp-modal` on the window surface inside an overlay, or on the native dialog. Use `erp-modal-header`, `erp-modal-body` and `erp-modal-footer` for new markup. Make long content scroll in the body and retain the header, footer and close controls. A lookup iframe fills the available content area, and the lookup document manages its grid scroll. Keep modal width and height out of module CSS, inline styles and JavaScript.

Use `erp-modal--compact` for confirmations, permission notices and simple account prompts. Document previews can use `erp-modal--expanded`, with the preview's minimise action selecting the shared collapsed state. Browser-native prompts and third-party component internals retain their own presentation. Toasts, loading layers, embedded report content and workspace pages such as Bank Allocation Review have their own layout.

To check the configuration in Visual Studio, open an inventory lookup, a cashbook lookup, a report filter, a licence editor and the Bank Feeds allocation rules. Temporarily change `--erp-modal-max-width` to `1400px` and `--erp-modal-max-height` to `650px`. Reload each owning page and repeat at 1920 × 1080, 1600 × 900, 1366 × 768, 1280 × 720 and 1024 × 768 in both themes. Check that the larger width applies when space permits, the lower height cap applies and the lookup's selection still returns to the parent. Restore your preferred values.

## Report selector dialogs

Report selector widths are defined in `wwwroot/css/report-selector-host.css`. Set the selector page's `data-report-selector` attribute to `small`, `standard`, `financial`, `large`, or `extra-large`. The native dialog centers over the entire application and caps the selector at 95vw by 90dvh.

Include `wwwroot/css/report-selector.css` and `wwwroot/js/report-selector-size.js` on report selector pages. The child reports its intrinsic height on layout changes. The host script accepts matching same-origin messages from its selector iframe. Keep selector content in normal flow and use the shared header and action classes so the iframe owns the scroll area. Report layout and viewer styling use their existing files.
