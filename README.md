# BlankCast

Zero-lag Windows 10/11 (`x64`) AirPlay receiver & interactive Bluetooth LE HID controller wrapped in a pure monochrome `#000000` OLED desktop UI.

**No app is required on the iPhone or iPad.**

---

## Architecture

- **`core/` (`uxplay_core.dll`, C/C++20):**
  - Embeds `FDH2/UxPlay` (`OpenSSL`, `libplist`, `llhttp`, and a hybrid Windows DNS-SD layer preferring Apple Bonjour `dnssd.dll` when active with automatic built-in `mdnsd` fallback) behind a clean C-ABI contract (`core/include/uxplay_bridge.h`).
  - Hardware-accelerated Direct3D pipeline (`d3d11h264dec`/`d3d11h265dec` -> `d3d11videosink sync=false force-aspect-ratio=true`, or `d3d12*` when selected) bound directly to a borderless Win32 child `HWND` via `GstVideoOverlay`.
  - **Adaptive Queue-Pruning Failsafe:** Bounded 2-frame leaky queue (`max-size-buffers=2 leaky=downstream`) post-decode plus extreme backlog recovery and upstream `force-key-unit` IDR requests under Wi-Fi jitter.
  - **WASAPI2 Low-Latency Audio & Lip-Sync Offset:** Routes AAC-LC, AAC-ELD, ALAC, and LPCM streams to `wasapi2sink low-latency=true`, supports `±250 ms` audio/video sync offset, live volume/mute, and acquires `HIGH_PRIORITY_CLASS`, `timeBeginPeriod(1)`, and `SetThreadExecutionState(ES_CONTINUOUS | ES_DISPLAY_REQUIRED)` during active sessions.
  - **Direct GPU-to-PNG Screenshot Capture:** Downloads the active frame via `d3d11download` / `d3d12download` -> `pngenc` with zero per-frame copy overhead.

- **`BlankCast.App/` (WinUI 3 / C# .NET 8, `x64`):**
  - **Bluetooth LE HID-over-GATT (`BluetoothHidPeripheralService`):** Advertises a standard composite HOGP Mouse + Keyboard + Consumer Control peripheral (`0x1812`) with a dedicated high-priority dispatcher thread.
  - **1:1 Viewport Input Mapper (`ViewportInputMapper`):** Accounts for letterboxing/pillarboxing, PerMonitorV2 DPI scaling, and `0°/90°/180°/270°` orientation, forwarding taps, drags/swipes, scroll wheels, `Esc`/right-click (Back/Home), `Win+H` (`Cmd+H`), `Win+Space` (`Cmd+Space`), and `Ctrl+C/V/X/A/Z`.
  - **Monochrome OLED UI (`v1.1.0`):**
    - Pure `#000000` background, `#0A0A0A` surfaces, `#FFFFFF` foreground, `1px` `#1A1A1A` hairline borders, custom monochrome app icon, and a draggable borderless titlebar.
    - **Auto-Fit Phone Aspect Ratio (ON by default, toggleable):** Automatically resizes normal and Mini Always-on-Top windows to match your iPhone's portrait/landscape orientation without pillarboxing.
    - **Smooth Hover Control Sidebar + Edge Discovery Handle (`Alt+S`):** Audio volume slider & mute (`M`), PNG screenshot capture (`Ctrl+S` -> `%USERPROFILE%\Pictures\BlankCast\` + Clipboard), optional Live Telemetry HUD (FPS, decoder, dropped frames), Aspect Fit/Fill, Mini Mode (`Alt+T`), Fullscreen (`F11`), and Audio-Only OLED Clock Mode.
    - **System Tray & Windows Startup (Toggleable):** Optional minimize/close-to-tray background listening with auto-popup when your iPhone connects, plus toggleable Windows startup launch (`--background`).
    - **Auto-Update Check (Toggleable):** Subtle non-intrusive pill in `IdleView` when a newer GitHub Release is available.
    - **Accessibility:** Full keyboard navigation, screen-reader `AutomationProperties`, High Contrast & Windows Reduced Motion support, and an in-app Shortcuts overlay (`?` / `F1`).

---

## Prerequisites & Build

1. Install dependencies (one-time, idempotent):
   ```powershell
   powershell -ExecutionPolicy Bypass -File .\scripts\setup_windows_deps.ps1
   ```
2. Build & verify native core, tests, and WinUI 3 app:
   ```powershell
   powershell -ExecutionPolicy Bypass -File .\scripts\build_all.ps1
   ```

---

## Connecting Your iPhone / iPad (Zero iOS App Required)

1. **Screen Mirroring:** Ensure your iPhone/iPad and PC are on the same `5GHz` Wi-Fi network (or connect the iPhone to your PC's built-in **Windows Mobile Hotspot**). Open **iOS Control Center -> Screen Mirroring** and select **BlankCast** (or your custom Broadcast Name).
2. **PC Mouse & Keyboard Control (Optional):** On your iPhone, open **Settings -> Bluetooth** and pair with your PC once. For cursor pointer visibility on iOS, enable **Settings -> Accessibility -> Touch -> AssistiveTouch** if desired.
3. **Windows Firewall:** On first launch, allow `BlankCast.App.exe` on Private networks so mDNS and AirPlay RTSP/RTP packets are not blocked.

---

## Keyboard Shortcuts

| Shortcut | Action |
| :--- | :--- |
| `Alt + S` | Toggle Sidebar Controls |
| `Ctrl + S` | Capture PNG Screenshot (Pictures + Clipboard) |
| `M` / `Ctrl + M` | Mute / Unmute Audio |
| `Alt + T` | Toggle Always-on-Top Mini Mode |
| `F11` | Toggle Fullscreen |
| `Ctrl + A` | Toggle Aspect Fit / Fill |
| `Ctrl + P` | Toggle PC Control (BLE HID) |
| `Ctrl + D` | Disconnect Active Device |
| `Ctrl + ,` | Open / Close Settings |
| `?` / `F1` | Show Keyboard Shortcuts |
| `Esc` | Close Overlays / Exit Fullscreen |
