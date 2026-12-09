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
