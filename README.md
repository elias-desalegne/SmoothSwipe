# SmoothSwipe

A native Windows 11 **Precision Touchpad & Touchscreen Gesture Engine** built in C# / .NET 8 (WPF + Win32 + Raw HID).

## Features
- **Dual-Digitizer Raw HID Input Engine**:
  - **Native Precision Touchpad (`WM_INPUT`, 120Hz+)** with resting-thumb rejection, multi-finger coherence, TipTap Left/Right, holds, and top-edge brightness slide.
  - **Native Touchscreen Gesture Engine (`WM_INPUT`, Usage `0x04`)**:
    - **Predictive Screen-Margin Back / Forward** with a silky-smooth animated **Predictive Edge Capsule**, cancel hysteresis, outer-bezel exclusion (preserving Windows 11 Widgets & Notification Center), scrollbar protection, and **Smart Browser Guard** (preventing double-back in Chrome/Edge).
    - **Classic vs. Ergonomic One-Handed Mode** (Left = Back & Right = Forward, or Both Screen Margins = Back).
    - **2-Finger Parallel Touchscreen Swipes** (Back, Forward, Minimize, Restore) with strict **Pinch-to-Zoom & Palm Rejection**.
    - **2-Finger & 3-Finger Screen Holds** summoning the **Radial Action Wheel** or **Snip Vault** directly under your fingers on the glass.
    - **Rightward Notification Toast Flick** to dismiss Windows 11 notifications.
  - **Global Hotkey Fallback (`RegisterHotKey`)** with zero stuck-modifier bugs and automatic deduplication.
- **Window Magic & Overlays**:
  - **Smart Minimize / Restore LIFO Stack**, **Ghost Mode** (translucent + optional click-through), **Always on Top**, **Window Shelf** (44px touch-friendly edge peek tabs), and **Focus Spotlight** (cinema dimming).
  - **Touch-Ready Region Snip & Snip Vault** (instant clipboard + screenshot vault with touch-drag, click-drag, and move-click capture).
  - **Water-Droplet Visual Haptic Ripple** & **Fluent OSD Pill**.
- **Fluent Windows 11 Mica Settings Studio**:
  - Token-driven design system (`DesignTokens.xaml` + `FluentDark.xaml`), 1-finger touch inertia scrolling across all pages, per-app profiles, and a **Live Dual-Digitizer Visualizer** (Precision Touchpad + Touchscreen).

## Build & Run
Run the published portable executable directly:
```powershell
dist\SmoothSwipe.exe
```
Or launch minimized to the system tray:
```powershell
dist\SmoothSwipe.exe --minimized
```

To rebuild from source:
```powershell
dotnet publish src\SmoothSwipe\SmoothSwipe.csproj -c Release -r win-x64 --no-self-contained -p:PublishSingleFile=true -o dist
```
