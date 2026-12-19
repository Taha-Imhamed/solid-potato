# Theme guide

The page has two themes: **light** (the default: white surfaces, blue primary) and **dark** (black surfaces, green primary, greys for everything else). The theme is the `data-theme` attribute on `<html>` (`light` or `dark`). Users pick Light, Dark or System in **Settings > Appearance** or with the toggle at the bottom of the sidebar.

Write module CSS once, with the variables below, and it works in both themes. Do not hard-code colours.

## Rules

- Use the tokens below for every colour, shadow and radius. No hex, `rgb()` or `#fff`, except for content colours: user-picked colours, brand logos, QR codes and text on photos or cover art.
- For tints, mix a token with transparency: `color-mix(in srgb, var(--primary) 12%, transparent)`.
- The dark theme has **one** accent: green. Do not add other accent colours (no blue, purple, teal). Use `--success`, `--warning` and `--danger` only to mean ok, warning and error.
- Text on a `--primary` background uses `--primary-contrast`. It is white in light and near-black in dark, because white on green fails contrast.
- Prefix module classes with the module id (`.sys-`, `.net-`, ...).
- Use the component classes below before writing your own.

## Tokens

Shared by both themes:

| Token | Use |
|---|---|
| `--radius-sm` 6px, `--radius` 8px, `--radius-lg` 10px, `--radius-xl` 14px, `--radius-pill` | corners: controls `--radius`, cards `--radius-lg`, modals `--radius-xl` |
| `--space-1` … `--space-10` (4, 8, 12, 16, 20, 24, 32, 40 px) | spacing |
| `--text-xs` 11, `--text-sm` 12, `--text-base` 13, `--text-md` 14, `--text-lg` 16, `--text-xl` 20, `--text-2xl` 24 px | type scale |
| `--font`, `--font-display`, `--font-mono` | Segoe UI Variable / Inter / system stack; Cascadia for code |

Per theme:

| Token | Light | Dark | Use |
|---|---|---|---|
| `--surface-0` | #f9fafb | #0a0a0a | page background, inset areas |
| `--surface-1` | #ffffff | #111111 | cards, sidebar, modals |
| `--surface-2` | #f3f4f6 | #181818 | subtle fills, hover |
| `--surface-3` | #e5e7eb | #262626 | strong fills, meter tracks |
| `--input-bg` | #ffffff | #0a0a0a | text inputs, selects |
| `--border` / `--border-soft` / `--border-strong` | #e5e7eb / #eef0f3 / #d1d5db | #262626 / #1c1c1c / #3a3a3a | borders: default, row dividers, controls |
| `--text` / `--muted` / `--dim` | #111827 / #4b5563 / #6b7280 | #ededed / #a1a1a1 / #8b8b8b | text: body, secondary, hints (all AA) |
| `--primary` | #2563eb | #22c55e | primary buttons, active states, charts |
| `--primary-hover`, `--primary-active` | #1d4ed8, #1e40af | #4ade80, #16a34a | button states |
| `--primary-contrast` | #ffffff | #04130a | text and icons on `--primary` |
| `--primary-text` | #1d4ed8 | #4ade80 | primary-coloured text and icons on surfaces |
| `--primary-soft`, `--primary-soft-strong`, `--primary-line` | blue 8% / 14% / 38% | green 10% / 16% / 42% | selected backgrounds, selected borders |
| `--success`, `--success-text`, `--success-soft` | green | green | ok state (dot/fill, text, background) |
| `--warning`, `--warning-text`, `--warning-soft` | amber | muted amber | warning state |
| `--danger`, `--danger-text`, `--danger-soft` | red | muted red | error and destructive actions |
| `--focus-ring` | blue ring | green ring | `box-shadow` for keyboard focus |
| `--shadow-xs`, `--shadow-sm`, `--shadow-md`, `--shadow-lg` | soft grey | black | elevation: cards xs, hover sm, popovers md, modals lg |
| `--overlay` | | | modal backdrop |
| `--chart-1`, `--chart-2`, `--chart-3`, `--chart-grid` | primary, slate greys | primary, greys | chart series and grid lines |
| `--skeleton`, `--skeleton-shine` | | | skeleton loading |

### Older names (still work)

Older module CSS keeps working through aliases: `--bg` = `--surface-0`, `--surface` = `--surface-1`, `--sidebar`, `--surface-hover`, `--accent` and `--accent-2` = `--primary`, `--accent-text` = `--primary-text`, `--accent-soft`, `--accent-line`, `--teal` = `--primary-text`, `--teal-soft`, `--green` / `--amber` / `--red` = the status `-text` colours, `--green-soft` / `--amber-soft` / `--red-soft`, `--ring`, `--shadow` = `--shadow-lg`. Use the new names in new code.

The aliases are resolved on `:root`. If you override a token inside an element (for example a panel that is always dark because it sits on a photo), override the alias too: set both `--primary-text` and `--accent-text`. See `.media-hero` in `modules/media.css`.

## Components (styles.css)

**Buttons:** `.btn` is the secondary button (white with a border). Add one of:
- `.btn-primary`: blue in light, green in dark
- `.btn-secondary` or `.btn-ghost`: the same as plain `.btn`
- `.btn-quiet`: no border, for toolbars
- `.btn-danger` or `.danger`: red on hover
- `.btn-danger-solid`: solid red

Sizes: `.btn-sm` (or `.small`) is 28px, the default is 34px, `.btn-lg` is 40px. `.btn-block` makes the button full width. Put the icon first: `<button class="btn btn-primary"><i data-icon="plus"></i>Add</button>`. `.icon-btn` is a 32px square icon button; add `.ghost` to drop its border.

**Inputs:** `.text-input` or `.input`, `.select`, `textarea.input`. Wrap them in `<label class="field"><span>Label</span>…</label>`. Put help text in `.hint`. Add `.invalid` to show an error border.

**Toggles:** `<label class="switch"><input type="checkbox"><span class="slider"></span></label>`. `.toggle-tile` (with `.on`) is a large toggle button.

**Cards:** `.card`, containing `.card-head` (with `.card-title`, `.card-icon`, `h3` and `p`, and `.card-actions` on the right), then `.card-body`, and optionally `.card-foot`. Use `.section` for vertical rhythm, and `.section-head` with `h3` and `.section-sub` for a section title.

**Stat tiles:** `.stat-tile`, containing `.stat-label` (with an icon), `.stat-value`, `.stat-sub`, and optionally `.stat-delta` (`.down`). `.meter` is a progress bar: `<div class="meter"><span style="width:40%"></span></div>`; add `.warn` or `.bad` to colour it.

**Badges:** `.badge`, with `.ok`, `.warn`, `.bad`, `.accent` (or `.primary`) or `.outline`. Add `<span class="dot"></span>` inside for a status dot. `.chip` is a small outlined label.

**Tables:** `<div class="table-wrap"><table class="table">…</table></div>`. Header cells are sticky. Add `td.num` for right-aligned numbers and `td.muted` for secondary cells.

**Lists:** `.list` containing `.list-row` items. Each row has `.list-icon`, then `.list-main` with `strong` and `span`, then any actions. `.list-empty` shows an empty list.

**Tabs:**
- `.tabs-inline` or `.segmented`: a segmented control (`button.active`)
- `.tab-bar`: underline tabs (`button.active`)

**Feedback:**
- Toasts: `MK.toast(message, 'info' | 'success' | 'error')`
- `.notice` (with `.warn` or `.bad`): inline messages
- `.status-line` (with `.ok`, `.warn` or `.err`): one line of status
- `.spinner`: loading indicator
- Skeleton loading: `<div class="skeleton line" style="width:60%"></div>`, and `.skeleton.circle` for round placeholders

**Empty states:** `.empty-state` containing `.empty-art` (an icon), `h4`, `p` and optionally a `.btn`. Add `.small` for a compact version.

**Modals:** `.overlay` containing `.modal-card`, which holds `.modal-head`, `.modal-body` and `.modal-foot` (`.modal-foot-right` holds the buttons).

**Settings rows:** `.setting-row`, with a `div` holding `strong` and `span` on the left and the control on the right.

**Focus:** every control shows `--focus-ring` on `:focus-visible`. Keep buttons as `<button>`, so that keyboard users can reach them.

## Sidebar

`MK.registerView({ id, title, icon, order, group })` adds a sidebar tab.

- Without `group`, the tab goes in the main list, sorted by `order`.
- `group: 'apps'` puts it under the labelled **Apps** section below the main tabs. Any other name makes its own labelled section.
- `group: 'bottom'` pins the tab to the sidebar footer. Settings is there.

Active tabs show the filled icon and a soft primary pill. The sidebar can collapse to icons only; the choice is remembered. Each tab's `title` becomes its tooltip. Users can hide any tab, in any group, in **Settings > Sidebar tabs**.

## Icons

Icons are Phosphor (regular weight; the active sidebar tab uses the fill weight). Use `MK.icon('name')` or `<i data-icon="name"></i>`. The older names (`zap`, `trash-2`, `layout-dashboard`, ...) are aliases. The list is `ALIAS` in `icons.js`, and `MK.hasIcon(name)` checks a name. To add an icon, use `MK.addIcons({ name: { regular: '<path …/>', fill: '<path …/>' } })` with paths from `@phosphor-icons/core` (256×256). A plain string still works as a 24×24 Lucide stroke icon.

## Charts and JS colours

- SVG charts: colour them with CSS classes or `var(--chart-1)` in attributes. They follow the theme by themselves.
- Canvas, or colours computed in JS: read them with `MK.cssVar('--primary')`, and redraw on theme change:

```js
const stop = MK.onTheme(({ theme }) => redraw());   // runs now, then on every change
window.addEventListener('mk-theme', (e) => redraw()); // or listen yourself; e.detail = { theme, mode }
```

- `MK.theme` returns `{ mode: 'light' | 'dark' | 'system', resolved: 'light' | 'dark' }`.
- `MK.setTheme(mode)` changes the theme and saves it.
