# Writing a module

A module is one feature area (System, Devices, Network, ...). It is made of **new files only**:

| Part | Where |
|------|-------|
| C# host side | `Modules/<Name>/*.cs`, namespace `MultiKeyDashboard.Modules.<Name>` |
| Page side | `wwwroot/modules/<id>.js` and optionally `wwwroot/modules/<id>.css` |

The app finds modules by reflection (`IAppModule`) and loads every `wwwroot/modules/*.js` and `*.css` automatically. You do not edit `MainWindow`, `BridgeApi`, `index.html`, `app.js` or `styles.css`.

The full contract is in [Core/ModuleFramework.cs](Core/ModuleFramework.cs). [Core/AppModule.cs](Core/AppModule.cs) with [../wwwroot/modules/app.js](../wwwroot/modules/app.js) is a complete small example.

## C# side

```csharp
public sealed class SystemModule : IAppModule
{
    private ModuleContext _ctx = null!;
    public string Id => "system";
    public void Start(ModuleContext ctx) { _ctx = ctx; /* runs at app start, even hidden in tray */ }
    public void Handle(string type, JsonElement payload) { /* "system.<type>" from the page, UI thread */ }
    public void OnPageReady() { /* page (re)loaded: push state with _ctx.Post */ }
    public void Dispose() { /* stop timers, threads, servers */ }
}
```

`ModuleContext` provides:

- `Post(type, payload)`: send to the page from any thread. Use the `"<id>.<name>"` form for types. Payloads are serialised to camelCase JSON.
- `Toast(message, kind)`: kind is `info`, `success` or `error`. `Notify(title, message)` shows a tray balloon, which works while hidden.
- Settings:
  - `GetSettings<T>()` and `SaveSettings<T>(T)` store per-module settings in `config.json`. They use camelCase; `T` needs a parameterless constructor.
  - `DataDirectory` is `%APPDATA%\MultiKeyDashboard`.
  - `IconsDirectory` is served to the page at `https://icons.local/`. Put images in `IconsDirectory\<id>\...` and reference them as `https://icons.local/<id>/<file>`.
- `RegisterAction(type, press, release)`: a macro-key action type.
  - Handlers run on the **keyboard thread**: return within milliseconds and push slow work to `Task.Run`.
  - Return `null` for success or an error string.
  - The action `Target` is a free string that you define.
- `RunAction(type, target)` runs any action (for example `media`/`playpause`). `RunBinding(id)` runs a saved shortcut.
- `ShowDashboard(view)`, `SetTrayText(text)`, `OnUi(action)`, `Dispatcher`, `MainWindow`.
- `Audio` (`AudioService`, may be null), `Icons` (`IconService`), `Interception`, `Config` (read-only use).
- `IsElevated`: the installed app runs **as administrator**. Dev and test builds (`-p:TestNoAdmin=true`) do not. Every admin-only feature must check this and show a clear "needs administrator" state instead of failing.
- JSON helpers: `ModuleContext.GetString/GetBool/GetDouble/GetInt(payload, "name")` and `ModuleContext.Read<T>(payload)`.

Rules:

- **Launching things for the user:** never use `Process.Start` with `UseShellExecute`. Use `UserLauncher.Open(target)` or `UserLauncher.Start(exe, args)` so apps, URLs and games do not start as administrator. Running system tools you control (powercfg, netsh, schtasks) with `Process.Start` and `UseShellExecute = false` is fine.
- **Startup:** `Start` must not block. Do disk, WMI and network work on background tasks, and never throw from timers or background threads.
- **Cost:** poll only while needed. Fast polling (about 1 s) only while the module's view is visible, which the page tells you via `onShow`/`onHide` messages. Background polling only for features that need it, such as the overlay, alerts and the tray tooltip.
- **Disposal:** dispose everything you start.

## Page side

Wrap the file in an IIFE and use `window.MK`. The full API is at the end of `wwwroot/app.js`.

```js
(() => {
  const MK = window.MK;
  MK.registerView({ id: 'system', title: 'System', subtitle: '...', icon: 'monitor', order: 50,
    mount(el) { el.innerHTML = `...`; }, onShow() { MK.send('system.watch', { on: true }); },
    onHide() { MK.send('system.watch', { on: false }); } });
  MK.on('system.stats', (p) => { /* update DOM */ });
  MK.registerActions([{ type: 'system.toggle', target: 'darkmode', label: 'Toggle dark mode', icon: 'moon', group: 'System' }]);
})();
```

- **Views:** `registerView` adds a sidebar entry. Orders: launcher 10, audio 30, media 35, games 40, discord 45, system 50, rgb 55, devices 60, security 65, network 70, remote 80, settings 99.
- **Other placements:**
  - `addSection('dashboard' | 'audio', el)` appends a section to an existing view.
  - `addSidebarWidget(el)` adds a small sidebar widget.
- **Icons:**
  - `MK.icon(name, cls)` returns an SVG string.
  - `<i data-icon="name">` inside mounted HTML is hydrated automatically. Call `MK.hydrate(el)` after later `innerHTML` changes.
  - `MK.addIcons({ name: '<svg inner markup>' })` adds icons: 24×24 viewBox, stroke style, Lucide paths.
  - Existing names: see `wwwroot/icons.js`.
- **Shortcut editor:**
  - `MK.registerActions([...])` lists actions in the editor's "More" tab.
  - `MK.bindKey({ type, target, label, name })` opens the editor preset to an action ("Bind to key" buttons).
  - `MK.bindingsFor(type, target)` and `MK.describeBinding(b)` show existing bindings.
- **Helpers:** `MK.toast`, `MK.escapeHtml` (always escape names and paths), `MK.formatBytes`, `MK.img(url, fallbackIcon)`, `MK.setRangeFill(input)` (call on range inputs after setting a value), `MK.state` (devices, bindings, elevated).

## CSS building blocks (in styles.css; use these before writing your own)

- **Layout:** `.section`, `.section-head`, `.card` (`.card-head`, `.card-title`, `.card-icon`, `.card-body`), `.grid-2`, `.grid-3`, `.grid-4`, `.stack`, `.row`, `.row-between`.
- **Lists:** `.list`, `.list-row`, `.list-icon`, `.list-main` (strong + span), `.list-empty`.
- **Stats:** `.stat-tile` (`.stat-label`, `.stat-value`, `.stat-sub`), `.meter` (child `span` width = %, plus `.warn`/`.bad`).
- **Controls:**
  - Toggles: `.toggle-tile` (`.on`), `.switch` (input + `.slider`).
  - Buttons: `.btn` (`.btn-primary`, `.btn-ghost`, `.small`, `.danger`).
  - Labels and tabs: `.badge` (`ok`/`warn`/`bad`/`accent`), `.tabs-inline`, `.spinner`.
  - Status: `.status-line` (`.ok`/`.bad`), `.mono`.
- **Rules:** prefix module-specific classes with the module id (`.sys-`, `.net-`, ...) so modules never clash. Keep to the theme variables (`--bg`, `--panel`, `--accent`, `--text`, `--muted`, ...).

## Building and testing without disturbing others

Several modules are developed at once and the user's real app may be running. Do not build in the project folder.

1. **Copy the project:** copy it without `bin`/`obj` into your own scratch folder. In the copy, delete other teams' `Modules/<Name>` folders and `wwwroot/modules/*` files, but keep `Core`, `app.js` and your own files.
2. **Build:** `"C:\Program Files\dotnet\dotnet.exe" build -p:TestNoAdmin=true -o <copy>\out`. Add `-p:TestNoAdmin=true` so the app runs without admin, as your shell is not elevated.
3. **Run isolated:** before starting `out\MultiKeyDashboard.exe`, set `MKD_DATA_DIR=<copy>\data`. A test instance then:
   - uses its own config, icons and WebView2 profile,
   - has its own single-instance lock, so it runs beside the real app and the other teams' copies,
   - does **not** start keyboard interception.
   **Never run a build without `MKD_DATA_DIR`**: it would share the user's real config.
4. **Look at the page:** also set `WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS=--remote-debugging-port=<your port>`. Then drive the page with the Chrome DevTools protocol. The helper `tools/cdp.mjs` works like this: `node cdp.mjs <port> <out.png|-> "<js expr>" [waitMs]`. It evaluates the expression (no top-level await) and optionally saves a screenshot.
5. **Stop it:** kill only **your own** process id when done.

## Command palette, lazy loading and performance

### Lazy loading (page side)

With **Settings > Performance > Load tabs only when opened** on (the default), a module's `wwwroot/modules/<id>*.js|css` files load the first time its tab opens, not at start. Scripts named `<id>.<part>.js` (for example `audioplus.voice.js`) belong to module `<id>` and load with it, in name order.

Before the script loads, the sidebar shows the tab from a **manifest**. The built-in table is `MODULE_MANIFEST` in `wwwroot/app.js`. A module can ship its own `wwwroot/modules/<id>.manifest.json`, which takes precedence:

```json
{
  "eager": false,
  "view": { "id": "network", "title": "Network", "subtitle": "...", "icon": "wifi", "order": 70, "group": "apps" },
  "views": ["audio"],
  "title": "Network",
  "description": "Speed test, ping monitor ...",
  "icon": "wifi"
}
```

- `eager: true` loads the module at start, right after the first paint. Use it when the module adds a sidebar widget (`addSidebarWidget`), a section to an always-present view (`addSection`), or must run code before its tab opens. Today devices, media and system are eager because of their sidebar widgets.
- `view` is the placeholder tab. Your `registerView` call later fills it in, with your own title, icon and badge.
- `views` lists other views whose first opening loads the module. For example, audioplus loads when **Audio** opens.
- A module with no manifest entry (no `view` and no `views`) loads at start, as before. New modules keep working without any change.
- To make most of a module lazy, split it: put the widget or always-needed part in an eager module and keep the tab in a lazy one.

What keeps lazy modules working:

- **Actions:** every action you register is cached per module, keyed by the `<id>.` prefix of its type. On the next start, cached actions are listed (shortcut editor, command palette, phone deck) before your script loads. When it loads, your real registrations replace them. A module with no cache yet (first run, or a new app version) loads once in the background at idle to build its cache.
- **Host messages:** `"<id>.*"` messages that arrive before your script loads are buffered, last one per type. They are replayed to the listeners your script adds while loading. Sending `"<id>.get"` at load still works and is still recommended.
- `MK.loadModule(id)` loads a module now. `MK.openView(id)` opens a tab and resolves with its element once its script has run. `MK.listModules()` lists the page-side state.

### Turning modules off (host side)

In **Settings > Performance** each module has an On/Off switch, separate from hiding its tab. The setting is `app.disabledModules` in `config.json`.

- A turned-off module is **not started**: `Start` is never called. Its page script does not load, and its tab shows a "Turn on" panel.
- Turning a module on starts a new instance at once and calls `OnPageReady`. Turning it off calls `Dispose` at once. After that, `ModuleContext.RegisterAction` handlers return "turned off" instead of running, so make `Dispose` complete.
- `app` cannot be turned off. Interception and the basic audio features are not modules, and they always run.
- Hidden tabs keep running their background features unless they are turned off.

### Window visibility: `ModuleContext.WindowVisibleChanged`

```csharp
ctx.WindowVisibleChanged += visible =>
{
    // UI thread. Also raised when the user changes "Pause background work when the window is hidden".
    _timer.Interval = ctx.ShouldThrottle ? TimeSpan.FromSeconds(30) : TimeSpan.FromSeconds(2);
};
```

- `IsWindowVisible` is true when the window is shown and not minimized.
- `PauseBackgroundWhenHidden` is the user's option.
- `ShouldThrottle` is true when the option is on and the window is hidden.
- Never slow down macro-key actions, alerts the user asked for, or audio routing.
- On the page side, use `document.hidden` and `visibilitychange`.

`ModuleContext.AddTrayMenuItem(text, onClick)` adds a tray menu item.

### Command palette: `MK.registerSearch`

The palette opens with Ctrl+K or Ctrl+P, from the sidebar search box, from the tray's **Search...** item, and with an optional global shortcut (Settings > Command palette). It already finds:

- every tab, including hidden ones
- every action from `registerActions` (Enter runs it; Tab shows Bind to key)
- macro shortcuts
- launcher favourites
- quick commands
- the **headings and setting titles of every tab**: `.card-head h3`, `.section-head h3`, `.setting-row strong`, `label.field > span`, and any element with a `data-search="extra keywords"` attribute. Use `data-search-title` to override the text.

Add your own entries:

```js
const remove = MK.registerSearch([
  { id: 'network.speedtest', title: 'Run a speed test', subtitle: 'Network', keywords: 'internet bandwidth',
    icon: 'gauge', section: 'Network', command: true, run: () => MK.send('network.speedtest', {}) },
  { id: 'network.wifi', title: 'Wi-Fi QR code', icon: 'qr-code', view: 'network' }   // no run: opens the view
]);
```

- `id` must be unique. Prefix it with your module id.
- `command: true` keeps the entry when the user types `>` (commands only).
- `actions: [{ label, icon, run }]` adds entries to the Tab menu.
- `MK.unregisterSearch('network.*')` removes entries by id prefix.
- Ranking uses fuzzy matching on the title, substring matching on keywords and subtitle, and how recently and how often the user picked the entry. Usage is stored in `localStorage`.

Other new `MK` members:

- `MK.openPalette(query?)` and `MK.closePalette()`
- `MK.openWizard()` and `MK.wizardOpen()`
- `MK.listViews()`
- `MK.runAction({ type, target, label })`
- `MK.editBinding(id)`
- `MK.appSettings`
- `MK.lazyLoading`
- `MK.dialogOpen`

The `mk-check-updates` window event is a stub for an updater: set `event.detail.handled = true` when you handle it.

Window events:

- `mk-view-mounted` and `mk-view-shown` (`detail.id`)
- `mk-module-loaded` (`detail.id`)
- `mk-modules-ready`
