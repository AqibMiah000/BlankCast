# BlankCast

Zero-lag Windows 10/11 (`x64`) AirPlay receiver & interactive Bluetooth LE HID controller wrapped in a pure monochrome `#000000` OLED desktop UI.

**No app is required on the iPhone or iPad.**

---

## Architecture

- **`core/` (`uxplay_core.dll`, C/C++20):**
  - Embeds `FDH2/UxPlay` (`OpenSSL`, `libplist`, `llhttp`, built-in `mdnsd` or Apple Bonjour SDK `dnssd.lib`) behind a clean C-ABI contract (`core/include/uxplay_bridge.h`).
  - Hardware-accelerated Direct3D pipeline (`d3d11h264dec`/`d3d11h265dec` -> `d3d11videosink sync=false force-aspect-ratio=true`, or `d3d12*` when selected) bound directly to a borderless Win32 child `HWND` via `GstVideoOverlay`.
  - **Adaptive Queue-Pruning Failsafe:** Bounded 2-frame leaky queue (`max-size-buffers=2 leaky=downstream`) that drops stale non-IDR frames and emits an upstream `force-key-unit` IDR recovery request under Wi-Fi jitter.
  - **WASAPI2 Low-Latency Audio:** Routes AAC-LC, AAC-ELD, ALAC, and LPCM streams to `wasapi2sink low-latency=true` and acquires `HIGH_PRIORITY_CLASS`, `timeBeginPeriod(1)`, and `SetThreadExecutionState(ES_CONTINUOUS | ES_DISPLAY_REQUIRED)` during active sessions.

- **`BlankCast.App/` (WinUI 3 / C# .NET 8, `x64`):**
  - **Bluetooth LE HID-over-GATT (`BluetoothHidPeripheralService`):** Advertises a standard composite HOGP Mouse + Keyboard + Consumer Control peripheral (`0x1812`) with a dedicated high-priority dispatcher thread.
  - **1:1 Viewport Input Mapper (`ViewportInputMapper`):** Accounts for letterboxing/pillarboxing, PerMonitorV2 DPI scaling, and `0°/90°/180°/270°` orientation, forwarding taps, drags/swipes, scroll wheels, `Esc`/right-click (Back/Home), `Win+H` (`Cmd+H`), `Win+Space` (`Cmd+Space`), and `Ctrl+C/V/X/A/Z`.
  - **Monochrome OLED UI:** Pure `#000000` background, `#FFFFFF` foreground, `1px` `#1A1A1A` borders, `IdleView` (with `5GHz`/`Wi-Fi 6`/`Ethernet` vs `2.4GHz` band badge and BLE HID status pill), `MirroringView` (auto-hiding floating top pill, Mini Always-on-Top mode, Fullscreen, Audio-Only OLED clock mode), and `SettingsDrawer`.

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
