# Dual LCD

One Windows desktop app for Thermalright Trofeo Vision LCDs (11.3", 9.16", and 6.86"). The installed app looks for the screen immediately. Demo Mode, from inside the app, still draws every theme when you want a sample.

The window is Avalonia on .NET 8 so the core builds and tests on Windows and Linux. USB, NVML, ADLX, DXGI, and the virtual-display driver are Windows-only.

## Screens

| Screen | USB | Picture the panel actually shows |
|---|---|---|
| Trofeo Vision 6.86" | `0416:5302` HID, inbox driver | 1280×480 when the handshake PM is 128 or 68 |
| Trofeo Vision 9.16" | `0416:5408` LY bulk, WinUSB | **1920×462** |
| Trofeo Vision 9.16" LY1 | `0416:5409` | 1920×462, different handshake. Not confirmed on glass. |
| Trofeo Vision 11.3" | `0416:5408` LY bulk, **WinUSB** (same id as the 9.16") | **1920×440** by default |

The 6.86" HID path writes report id `0x00` plus 512 bytes, one report at a time. The 9.16" and the 11.3" use the same LY bulk path: a 2048-byte handshake (`02 FF … 01 …`), then 512-byte chunks (16 byte header, 496 bytes of JPEG), padded to a multiple of 4, then 4096-byte bulk writes and a 512-byte ACK.

**The 11.3" needs WinUSB on Windows.** It is `0416:5408`, the same id as the 9.16". Install TRCC once, or bind WinUSB with Zadig, then close TRCC. The inbox HID driver will not carry this panel. Dual LCD tells the 11.3" from the 9.16" when handshake byte 20 is `0x05` (`PM = 64 + 5 = 69`). TRCC draws that panel at **1920×440**. InfoPanel-linux uses **1920×400** for the same byte, and the firmware may report height 480. The inspector has a live picture-size control — `1920×440`, `1920×400`, or `1920×480` — so you can lock the size that fills the glass without flicker or clipping. The virtual-display list includes those three sizes and a 2× fallback for each (`3840×880`, `3840×800`, `3840×960`) because the height is under 640.

## Layouts

Step 2 has a **Layouts** gallery with six built-in presets, designed at 1920×440 and scaled for 1920×480, 1920×400, and 1280×480 (narrow panels reflow tall columns to 2×2):

- **Full Media + HUD**: one photo or GIF with a frosted telemetry bar
- **Split Media + Telemetry**: media on the left, a 2×3 card grid on the right
- **Dual-Zone Split**: two media zones with a stat strip
- **Telemetry Dashboard**: four columns of cards over a dimmed background
- **Minimal Clock + Media**: a large clock and date beside the media
- **Performance Strip**: black with crimson 60-second sparklines

**Customize this layout** edits a preset in place: accent colour, dim, vignette, tint, and text opacity; per zone, the media (fit, fill, or stretch, plus zoom and pan), dim, card opacity, and frosted glass; and per card, any of 20+ metrics with a bar or sparkline, plus clock, date, and custom text. Changes save silently. Editing a built-in makes a "(custom)" copy. Save As, Rename, Duplicate, Delete, Import, and Export use JSON files in `%LOCALAPPDATA%\DualLcd\presets\`.

## Telemetry

CPU temperature, load, clock, and package power are read from LibreHardwareMonitorLib **0.9.6** (`Core (Tctl/Tdie)`, `CPU Total`, `Package`). PawnIO must be **2.2.0 or newer** for Ryzen clocks. 2.1.0 reports bad clocks on a Ryzen 7 7800X3D. If the CPU temperature is missing, the theme shows "—".

GPU order:

- **Nvidia RTX 30/40/50:** LibreHardwareMonitorLib 0.9.6 with GPUs enabled. That library already talks to `nvapi64.dll` and `nvml.dll` in user mode, so Dual LCD does not open NVML itself. Temperatures of 0, 255, above 150 °C, or NaN are treated as unavailable (RTX 50 hotspot `0`, OEM Blackwell memory `255`). After sleep or a GPU dropout the LibreHardwareMonitor session is closed and opened again, because 0.9.6 caches an NVML handle that crashes if the driver restarted. If package watts come back empty, NVAPI power percent is shown instead. HWiNFO shared memory (`Global\HWiNFO_SENS_SM2`) can override hotspot and per-chip memory temperature when that option is on. Windows GPU performance counters are the last resort (load and VRAM only).
- **AMD Radeon:** LibreHardwareMonitor, then Windows GPU engine counters (`engtype_3D`). ADLX is preferred when `amdadlx64.dll` is present; this build does not ship an ADLX wrapper, so an RX 9070 XT is read through LibreHardwareMonitor.

The active discrete adapter is chosen automatically. `AMD Radeon Graphics` on a Ryzen and Intel UHD are treated as integrated and lose to a GeForce RTX or a Radeon RX. The name on the themes is that adapter's real name. Virtual Display settings has a picker if more than one discrete GPU is installed.

## Wallpaper Engine

Virtual monitors come from the signed [Virtual Display Driver](https://github.com/VirtualDrivers/Virtual-Display-Driver). Dual LCD does not download or install the driver. It writes `C:\VirtualDisplayDriver\vdd_settings.xml` and sends UTF-16 commands on `\\.\pipe\MTTVirtualDisplayPipe`:

- `SETGPU "<discrete GPU friendly name>"`
- `SETDISPLAYCOUNT 2`
- `RELOAD_DRIVER`
- `PING` / `GETSETTINGS`

Modes, primary refresh 30 Hz (60 Hz stays available as `g_refresh_rate`):

- Trofeo 6.86" `1280×480`, and `2560×960`
- Trofeo 9.16" `1920×462`, and `3840×924`
- Trofeo 11.3" `1920×440` (default), `1920×400`, and `1920×480`, each with a 2× fallback

Displays stay SDR 8-bit (`HDRPlus` and `SDR10bit` are false). Capture is DXGI Desktop Duplication on the adapter that owns the virtual output. The output is chosen by the monitor string (`Virtual Display Driver`, `MttVDD`, or `IddSampleDriver`) or by the panel size, never by assuming `\\.\DISPLAY1`. Frames are `B8G8R8A8_UNORM`. `DXGI_ERROR_ACCESS_LOST` recreates the duplication. Corner-lock coordinates are calculated so the virtual monitor touches the primary without overlapping it; applying that placement with `SetDisplayConfig` is still a follow-up on the real desktop.

In Wallpaper Engine:

1. Install Virtual Display Driver from Virtual Driver Control and approve the driver. Install the VC++ redistributable if `VCRUNTIME140.dll` is missing.
2. In Dual LCD, open **Virtual displays**, confirm the discrete GPU, and write the settings script from an elevated PowerShell.
3. Windows **Settings → System → Display**: Extend, not Duplicate. Set each virtual monitor to the panel size (or the 2× fallback) and scale **100%**.
4. Arrange each virtual monitor so it only touches a physical monitor at a corner.
5. Wallpaper Engine monitor list: assign a wallpaper per virtual display. Do not group or clone it with another monitor.
6. Wallpaper Engine → Settings → Performance, **low-end preset**: frame-rate limit **30 FPS**. **Other application maximized / fullscreen = Pause** on the virtual monitors (the LCD keeps the last frame; a telemetry HUD still updates). Prefer video or light-scene wallpapers, low quality and post-processing, audio processing off, and a resolution no larger than the virtual monitor. Leave HDR off, scale at 100%, and Extend rather than Duplicate. Turn Night Light, colour profiles, and desktop icons off on the virtual monitors. A 2× fallback mode uses about four times the pixels.

Dual LCD does not close another company's app unless you click **Close & Connect** and then confirm **Close it completely**. The installer can start Dual LCD with Windows (on by default; clear the checkbox to skip it). Removing Dual LCD asks before it removes PawnIO, and the answer defaults to No. The Trofeo screen driver in this beta is self-signed; a public release uses an EV certificate and Microsoft attestation (`installer/drivers/SIGNING.md`).
7. In Dual LCD set that screen to **Virtual Monitor**. The optional telemetry HUD draws CPU and GPU on top of the captured wallpaper.

## Run and build

```bash
dotnet test DualLcd.sln
dotnet run --project src/DualLcd.App -- --selftest
```

The window:

```bash
dotnet run --project src/DualLcd.App
```

`--startup` opens minimized. Closing the window hides it; **Exit** is on the tray menu. The process name is `DualLcd`. It must never contain `USBLCD`, because Thermalright TRCC kills any process with that substring.

Simulation is the default until you turn it off. Profiles and logs are under `%LOCALAPPDATA%\DualLcd`.

## Windows installer

MSIX is not used. Virtual Display Driver and PawnIO are kernel-adjacent pieces that have to be installed with their own signed setup programs and an administrator prompt.

On a Windows machine with the .NET 8 SDK and Inno Setup 6 (`iscc` on `PATH`):

```powershell
powershell -ExecutionPolicy Bypass -File scripts\build-installer.ps1
```

That runs the test suite, publishes a self-contained `win-x64` build, compiles `dist\DualLcd-Setup.exe`, writes `dist\DualLcd-win-x64-portable.zip`, and records `dist\SHA256SUMS.txt`. GitHub Actions does the same on `windows-latest` (`.github/workflows/build-windows-installer.yml`).

The setup is per-user. Its components page offers:

| Menu item | Default | What it does |
|---|---|---|
| Dual LCD application | Required | Installs `DualLcd.exe`, a Start menu shortcut, an optional desktop shortcut, and an optional HKCU Run value `DualLcd` that starts the app hidden (`--startup`). |
| PawnIO 2.2.0 or newer | Checked when PawnIO 2.2.0 or newer is not already installed | Downloads the official signed `PawnIO_setup.exe` (or uses `installer/prereqs/PawnIO_setup.exe` if you placed it there before building) and runs `PawnIO_setup.exe -install -silent` after you confirm. The SHA-256 is checked. WinRing0 is never used. Uninstall leaves PawnIO in place. |
| Virtual Display Driver | Checked when `C:\VirtualDisplayDriver` is missing | Downloads the signed `VirtualDriverControl-2.0.1-x64.exe` from the Virtual Display Driver 26.12.3 release, or uses a copy in `installer/prereqs/`. You approve the administrator prompt and choose install inside that app. Dual LCD can then back up `vdd_settings.xml` once and seed Trofeo 6.86" (`1280×480`, `2560×960`), 9.16" (`1920×462`, `3840×924`), and 11.3" (`1920×440`, `1920×400`, `1920×480` and the 2× sizes). |
| Zadig | Unchecked | Launches official Zadig 2.9 so you can bind WinUSB to USB `0416:5408` (Trofeo 9.16" and 11.3"). The wizard tells you not to change `0416:5302`. Dual LCD does not press Replace Driver for you. |

FFmpeg is not a component. MP4 and WebM backgrounds are not supported yet.

A second copy signals `Local\DualLcd.Show` and exits. The installer uses `Local\DualLcd.Instance` so an upgrade can ask you to close the running window. Uninstall closes Dual LCD first, removes the `DualLcd` / `Dual LCD` startup entries (HKCU and HKLM), deletes `helper-setup.log` and the payloads folder, restores or deletes the seeded `vdd_settings.xml`, and asks before deleting `%LOCALAPPDATA%\DualLcd`. It does not stop TRCC, and it does not change USB drivers.

The build is unsigned. SmartScreen will say "Windows protected your PC" until you choose More info → Run anyway.

## Sleep, hot-plug, and other apps

Only one program can hold a panel. Dual LCD notices TRCC, USBLCD, and USBLCDNEW by exact process name. SignalRGB, Libre Panel, and InfoPanel are mentioned only when the port is actually busy. It shows a banner and **Release device**. It does not kill them. Ask-to-close posts `WM_CLOSE` to those vendor windows.

Sleep uses `PowerRegisterSuspendResumeNotification` (`PBT_APMSUSPEND`, `PBT_APMRESUMEAUTOMATIC`, `PBT_APMRESUMESUSPEND`), not only `PowerModeChanged`. Handles are closed on suspend and again on wake, then reopened after two seconds, because a panel can accept writes after sleep without drawing them. Hot-plug is a one-second scan of HID and WinUSB devices. Each screen moves through missing → opening → handshake → streaming, or backoff (0.5 s, 1, 2, 4, then 5 s). A panel that fails that whole window stays failed until Retry or until it is unplugged and plugged back in. Simulation stays on until you turn it off; that choice is saved in `machine.json`, so a later sign-in with `--startup` drives the panels.

## Layout of the code

- `DualLcd.Core` — catalog, profiles, layout presets, GPU choice, virtual-display plan, reconnect
- `DualLcd.Protocols` — Trofeo HID and LY, baseline JPEG
- `DualLcd.Rendering` — Obsidian, Graphite Split, and Crimson themes, and the layout preset compositor
- `DualLcd.Session` — the screen, simulation, conflicts, capture pacing
- `DualLcd.Platform` — Windows HID, WinUSB, NVML, PawnIO probe, DXGI notes
- `DualLcd.App` — the window

Themes are drawn at 1280×480, 1920×462, and 1920×440. Graphite Split is a full-bleed background with a frosted dock. Crimson is black with 60-second sparklines. Virtual Monitor mode can add a small translucent CPU/GPU HUD.
