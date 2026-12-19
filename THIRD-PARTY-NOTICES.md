# Third-party notices

MultiKey Dashboard uses the following projects. Each one remains under its own licence.

## Bundled with the app (NuGet packages)

- **Microsoft.Web.WebView2**: Microsoft Edge WebView2 SDK. BSD-style licence, © Microsoft Corporation.
- **NAudio**: MIT licence, © Mark Heath and contributors.
- **LibreHardwareMonitorLib**: MPL-2.0, © LibreHardwareMonitor contributors.
- **Microsoft.Diagnostics.Tracing.TraceEvent**: MIT licence, © Microsoft Corporation.
- **System.Management**: MIT licence, © .NET Foundation and contributors.
- **QRCoder**: MIT licence, © Raffael Herrmann and contributors.
- **Nefarius.ViGEm.Client**: MIT licence, © Nefarius Software Solutions e.U.
- **Microsoft.ML.OnnxRuntime**: MIT licence, © Microsoft Corporation.
- **.NET runtime, WPF and Windows Forms** (included in self-contained builds): MIT licence, © .NET Foundation and contributors.

## Icons

- **Phosphor Icons** (https://phosphoricons.com, https://github.com/phosphor-icons/core): MIT licence, © 2023 Phosphor Icons. The regular and fill weights of the icons the app uses are bundled in `wwwroot/icons.js`.

  > MIT License
  >
  > Copyright (c) 2023 Phosphor Icons
  >
  > Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation files (the "Software"), to deal in the Software without restriction, including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the following conditions:
  >
  > The above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software.
  >
  > THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.

- **Lucide** icon shapes (https://lucide.dev): ISC licence, © Lucide Contributors. Some module scripts still define Lucide-style icons with `MK.addIcons`; they are shown only where no Phosphor icon is mapped.

## Downloaded by the setup program or the app (not included in this repository)

These are downloaded from the official sources only when needed.

- **Interception** (https://github.com/oblitum/Interception), © Francisco Lopes. The driver and `interception.dll` are licensed for non-commercial use under the LGPL-3.0; commercial use needs a licence from the author.
- **Microsoft Edge WebView2 Runtime**, © Microsoft Corporation, under Microsoft's licence terms.
- **VB-Audio Virtual Cable** (https://vb-audio.com/Cable/), © VB-Audio Software. Donationware; see its licence.
- **PawnIO** (https://pawnio.eu), © namazso. See its licence.
- **cloudflared** (https://github.com/cloudflare/cloudflared), © Cloudflare, Inc. Apache-2.0.
- **Microsoft Dev Tunnels CLI** (`devtunnel`), © Microsoft Corporation, under Microsoft's licence terms. Downloaded only when you turn on remote access through Dev Tunnels.
- **FFmpeg** (https://ffmpeg.org; builds from https://github.com/BtbN/FFmpeg-Builds). GPL build, downloaded on first use by Capture and Creator and run as a separate program.
- **whisper.cpp** (https://github.com/ggml-org/whisper.cpp), MIT licence, and **Whisper** speech models (https://huggingface.co/ggerganov/whisper.cpp), MIT licence, © OpenAI. Downloaded only when you install captions in the Creator tab.
- **MediaPipe selfie segmentation model** (https://huggingface.co/onnx-community/mediapipe_selfie_segmentation), Apache-2.0, © Google LLC; the ONNX file is a conversion published by the onnx-community organisation, checked against a pinned SHA-256. Downloaded only when you turn on background blur in the Studio tab.
- **ViGEmBus** driver (https://github.com/nefarius/ViGEmBus), BSD-3-Clause, © Nefarius Software Solutions e.U. The project is archived. Downloaded only if you ask for it in Games > Controller.
- **RivaTuner Statistics Server (RTSS)**, © Unwinder. Not downloaded by the app; the FPS limit uses your own installed copy.
- **PhoneBox** (https://github.com/ersinkoc/phonebox), MIT licence, © 2026 Ersin KOÇ. The Windows agent is downloaded from its GitHub releases when you install it from the PhoneBox tab, checked against its SHA-256 and run unmodified.
- **RustyFiles** (https://github.com/gelenmedya/rustyfiles) and its add-ons HyperDownload, HyperTask, inalterm and rustyeq, MIT licence, © 2026 Özer Güzel (gelenmedya). Downloaded from GitHub releases when you install them from the RustyFiles tab and run unmodified.
- **ARGUS Core** (https://github.com/Odingard/argus-core), © 2026 Odingard Security. The core is MIT-licensed; the package also contains `argus/pro` code under separate commercial terms. Installed with pip into a private Python environment when you install it from the Argus tab.
- **LocalSend** (Apache-2.0, © Tien Do Nam), **Syncthing** (MPL-2.0, © The Syncthing Authors), **Flow Launcher** (MIT, © Flow Launcher contributors), **ShareX** (GPL-3.0, © ShareX Team) and **RustDesk** (AGPL-3.0, © Purslane Ltd). Each is downloaded from its official releases when you install it from its tab and runs unmodified as a separate program; none of their code is part of this app.
- **Blocklists** for the ad blocker: StevenBlack/hosts (MIT), OISD and AdGuard DNS filter (GPL-3.0). Downloaded at run time; not included.

**Pi-hole** (https://pi-hole.net, EUPL-1.2) is not included or downloaded. The Pi-hole tab is an independent implementation that can also talk to your own Pi-hole through its public API.

## Online services the app can use

- **LRCLIB** (https://lrclib.net) for lyrics.
- **Cloudflare** speed test endpoints and quick tunnels.
- **Spotify Web API**, under Spotify's developer terms.
- **api.ipify.org**, only when you ask to see your public IP.
- **GitHub API**, to check for app updates and to download the tools listed above.
- **Epic Games Store**, **GamerPower**, **CheapShark** and **Steam** public endpoints for free games and prices.
- **Twitch** chat (read-only) and, with your own client ID, the Twitch API.
- **Microsoft Dev Tunnels**, only when you turn on remote access through it.
- **Filtering DNS** (AdGuard DNS, Cloudflare for Families), only when you choose one.
