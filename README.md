# MultiKey Dashboard

**An all-in-one control center for your Windows PC.** Turn a second keyboard or numpad into a macro pad, and control your audio, music, games, system, devices, network and security from one app, or from your phone.

[**Download the latest setup**](https://github.com/Taha-Imhamed/solid-potato/releases/latest) · Windows 10 (2004+) / Windows 11, 64-bit

![System tab](docs/screen-system.png)

---

## Install

1. Download `MultiKeyDashboard-Setup-<version>.exe` from [Releases](https://github.com/Taha-Imhamed/solid-potato/releases/latest).
2. Run it and click **Install**. The setup:
   - installs the app to `Program Files`,
   - downloads what it needs from the official sources: the **Interception** keyboard driver, and the **WebView2** runtime if it is missing,
   - offers two optional extras: **VB-Audio Virtual Cable** (play the soundboard and voice effects into your mic) and **PawnIO** (CPU temperatures),
   - sets the app to start in the tray when you sign in.
3. **Restart** when asked. The keyboard driver only loads after a restart.

> Windows SmartScreen may warn about the setup, because it is not code-signed. Click **More info → Run anyway** if you trust this repository.

## Update (keep your settings)

Already have MultiKey Dashboard? Download **[MultiKeyDashboard-Updater.exe](https://github.com/Taha-Imhamed/solid-potato/releases/latest/download/MultiKeyDashboard-Updater.exe)** and run it. Do not uninstall first.

The updater:
1. finds the version you have,
2. downloads the newest setup from this repository's releases and checks its SHA-256 against the release's `latest.json`,
3. backs up your data to `%APPDATA%\MultiKeyDashboard\backups\before-update-<old>-to-<new>-<time>.zip` (the newest 5 backups are kept),
4. installs the update over the old version with the options you chose last time, and reopens the app.

Your data is never in the install folder: settings, keyboards, key bindings, sounds, icons and module data live in `%APPDATA%\MultiKeyDashboard`, which neither the setup nor the uninstaller deletes. Running the full setup over an existing install does the same backup and keeps everything too.

To restore a backup: exit the app from the tray, unzip the backup into `%APPDATA%\MultiKeyDashboard` (replace the files), and open the app again.

Settings are saved crash-safely: each save writes a new file and swaps it in, and the previous version is kept as `config.json.bak`. If `config.json` is ever damaged, the app loads the backup copy and keeps the damaged file aside instead of starting empty.

The app runs as administrator. It needs that for the keyboard driver, temperatures, the FPS counter, services, Wi-Fi passwords and the firewall rule for the phone remote. Apps, games and websites you open from it still start as your normal user.

---

## What it does

| Tab | Features |
|---|---|
| **Dashboard** | Tell keyboards apart: your main keyboard types normally, keys on a second keyboard or numpad run actions. Visual key editor, real app and website icons, custom pictures. **Ctrl + Alt + Esc** pauses everything. |
| **Launcher** | Favourite apps, sites, folders and files with real icons. Groups (Work, School, Gaming…) that open together. **Ctrl + Alt + Space** opens a quick search for apps, games and URLs. |
| **Audio** | Choose the output device, play on two headphones at once, share mics between headsets, soundboard into your mic (with pages, trimming and ducking), per-app volume and per-app output, push-to-talk, noise reduction and voice effects, record a single app, mic test. |
| **Media** | Now playing (Spotify, browsers…) with controls, synced lyrics, listening history, and Spotify playlists, search and queue. |
| **Games** | Steam, Epic and Xbox library with cover art. **Game mode**: closes chosen apps, uses the high-performance power plan and silences notifications. |
| **Chat & calls** | Discord mute, deafen, push-to-talk and leave call on macro keys, plus favourite voice channels. |
| **System** | CPU, GPU, RAM, disk and network usage; temperatures; top apps with End task; quick toggles (dark mode, Wi-Fi, Bluetooth, power plan, brightness); startup apps; services; uninstaller; temp cleaner; alerts; battery health; an always-on-top overlay with FPS. |
| **RGB lighting** | Control keyboard, mouse, RAM and fan lighting through OpenRGB: colours, effects, profiles, and sync with Game mode or music. |
| **Devices** | Bluetooth devices with one-key connect and battery level, USB devices with plug-in alerts, mouse settings and speed presets, controller tester, webcam preview and settings, printers, safe eject. |
| **Security** | Defender status and quick scan, firewall, apps using your camera or mic right now, failed sign-in alerts. |
| **Network** | Speed test, devices on your network, ping monitor with alerts, saved Wi-Fi passwords, share Wi-Fi as a QR code. |
| **Phone remote** | Scan a QR code and your phone becomes a Stream Deck–style button pad: pages and folders, media and volume, shutdown, restart and sleep, wake-on-LAN. It works on your home network, or from anywhere through Microsoft Dev Tunnels or a Cloudflare link, protected by a PIN. Send files and text both ways, share the clipboard, and find, lock or ring your PC. |
| **Automations** | Rules: "when X, only if Y, do Z". Triggers include app start, device connect, time, sunset, lock, battery, Wi-Fi and idle. Any action from any tab can run. Templates, history and import/export. |
| **Capture** | Instant replay (save the last 30 seconds with a key), screen recorder with mic and webcam bubble, GIF maker, key overlay. |
| **Creator** | Automatic captions on your PC (whisper.cpp), clip editor with 9:16 export, thumbnail maker, stream markers. |
| **Studio** | Teleprompter hidden from recordings, webcam background blur or removal. |
| **Streaming** | OBS control (scenes, record, stream, audio), overlays for your stream, read-only Twitch chat. |
| **Clipboard** | History with search, pinned snippets, popup on Ctrl+Shift+V. |
| **Vault** | 2FA codes, an encrypted private folder and app lock behind a PIN. |
| **Displays** | Refresh rate, HDR, resolution, scaling and monitor profiles with an automatic undo; dark mode at sunset. |
| **Windows** | Saved window layouts, pin on top, transparency, snap zones, panic button, privacy screen. |
| **Files** | Disk space map, duplicate finder, download manager. |
| **Screen time** | Time per app and site, and an electricity cost estimate. |
| **Developer** | Ports in use, environment variables, JSON/Base64/hash/regex tools, local servers, Git status. |
| **Ad block & Privacy** | Windows privacy switches with undo, filtering DNS, block an app from the internet, data use per app. |
| **Pi-hole** | A Pi-hole-style ad blocker on this PC with a dashboard and query log, or a remote for your own Pi-hole. |
| **Apps** | Install, update and open RustyFiles, PhoneBox, ARGUS, LocalSend, Syncthing, Flow Launcher, ShareX and RustDesk. They run as separate programs. |
| **Backup** | Back up and restore all settings to one file or a OneDrive folder; in-app update check. |
| **Settings** | Light and dark themes, start with Windows, hide tabs you don't use, load tabs only when opened. Press **Ctrl+K** to search every tab, setting and action. |

Almost everything can be put on a key: each feature has a **Bind to key** button.

<table>
  <tr>
    <td><img src="docs/screen-security.png" alt="Security tab" /></td>
    <td><img src="docs/screen-remote.png" alt="Phone remote tab" /></td>
  </tr>
  <tr>
    <td><img src="docs/screen-launcher.png" alt="Launcher tab" /></td>
    <td><img src="docs/screen-settings.png" alt="Settings tab" /></td>
  </tr>
</table>

---

## Optional setup

| Feature | What you need |
|---|---|
| Soundboard and voice effects heard by others | VB-Audio Virtual Cable (offered by the setup). Choose **CABLE Output** as your mic in Discord or games. |
| CPU temperatures | PawnIO (offered by the setup). |
| Spotify playlists and search | A free app on [developer.spotify.com](https://developer.spotify.com/dashboard) and a **Spotify Premium** account. The Media tab shows the steps. |
| Discord controls | Set the same keybinds in Discord once. The Chat & calls tab shows how. |
| RGB lighting | [OpenRGB](https://openrgb.org) with its SDK server turned on. |
| Phone remote from anywhere | Microsoft Dev Tunnels (sign in once with GitHub or Microsoft; uses port 443) or Cloudflare (no account; your network must allow outgoing port 7844). The app downloads the tool the first time you turn it on. |
| Duo cam, Streaming | [OBS Studio](https://obsproject.com). |
| FPS limit | RivaTuner Statistics Server (RTSS). |
| Keyboard-to-controller | The ViGEmBus driver, downloaded only if you ask. Some anti-cheat systems flag virtual controllers and overlays. |

---

## Build from source

Requirements: Windows 10/11 x64, the [.NET 8 SDK or newer](https://dotnet.microsoft.com/download), and [Inno Setup 6.5+](https://jrsoftware.org/isinfo.php) for the setup program.

```powershell
git clone https://github.com/Taha-Imhamed/solid-potato.git
cd solid-potato

# Run a development build (no admin needed; admin-only features show a hint)
dotnet run

# Build the setup program, the updater and latest.json -> installer\Output\
powershell -ExecutionPolicy Bypass -File installer\build.ps1
```

For the keyboard features in a development build, copy the 64-bit `interception.dll` from the [Interception release](https://github.com/oblitum/Interception/releases) next to the project file.

### Project layout

```
App.xaml.cs, MainWindow.xaml.cs   WPF host, tray icon, WebView2
BridgeApi.cs                      messages between the page and the app
InterceptionService.cs            per-keyboard input (Interception driver)
ActionExecutor.cs                 macro actions
AudioService.cs                   audio engine (NAudio)
Modules/                          one folder per feature (System, Devices, Network, ...)
  README.md                       how to write a module
wwwroot/                          the dashboard UI (HTML, CSS, JS)
  modules/                        each module's page code
  remote/                         the phone remote page
installer/                        setup program (Inno Setup) and build script
```

Each tab is a module: a C# class in `Modules/<Name>/` plus `wwwroot/modules/<id>.js`. See [Modules/README.md](Modules/README.md) to add your own.

---

## Privacy

Everything runs on your PC. There is no account, no telemetry and no analytics. Settings live in `%APPDATA%\MultiKeyDashboard`. The app only connects to the internet for features you use:
- website icons
- game cover art
- lyrics ([LRCLIB](https://lrclib.net))
- the speed test (Cloudflare)
- Spotify, after you sign in
- your public IP, only when you click to show it
- the phone remote "from anywhere" (Microsoft Dev Tunnels or Cloudflare), only when you turn it on

---

## Code signing policy

Free code signing provided by [SignPath.io](https://about.signpath.io), certificate by [SignPath Foundation](https://signpath.org).

Until signing is approved, releases are unsigned and Windows SmartScreen may warn about them.

- Committers and reviewers: [Taha-Imhamed](https://github.com/Taha-Imhamed)
- Approvers: [Taha-Imhamed](https://github.com/Taha-Imhamed)

Every release is built from this repository by [GitHub Actions](.github/workflows/release.yml) on GitHub-hosted runners. Each signing request is approved by hand.

**Privacy policy:** this program will not transfer any information to other networked systems unless specifically requested by the user or the person installing or operating it. The [Privacy](#privacy) section lists exactly when it connects and where to. The setup shows the same list before installing.

---

## Credits

Built with .NET, WPF and [WebView2](https://developer.microsoft.com/microsoft-edge/webview2/), plus these projects:

| Project | Used for |
|---|---|
| [Interception](https://github.com/oblitum/Interception) | Telling keyboards apart |
| [NAudio](https://github.com/naudio/NAudio) | Audio |
| [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) | Temperatures |
| [TraceEvent](https://github.com/microsoft/perfview) | The FPS counter |
| [QRCoder](https://github.com/codebude/QRCoder) | QR codes |
| [Lucide](https://lucide.dev) | Icons |

See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

## License

[MIT](LICENSE) © Taha Imhamed. Components downloaded by the setup (Interception, VB-Cable, PawnIO, WebView2) keep their own licences.
