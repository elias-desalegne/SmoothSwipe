# SmoothSwipe Design System Kit

## Direction & Palette
- **Surface**: Authentic Windows 11 Dark Mica (`#202020` base, translucent white-alpha card layers `#0DFFFFFF` and controls `#0FFFFFFF`).
- **Action Accent**: Calibrated Cyan (`#60CDFF`, hover `#7CE0FF`, muted wash `#2660CDFF`). Reserved strictly for interactive primary actions and active toggles — never mixed with health/status hues.
- **State Hues**: Healthy/Active (`#6CCB5F` + status word), Paused/Danger (`#FF99A4` + status word). Font weight never shifts to signal state (`NavItemStyle` and status badges keep constant weight).

## Geometry & Touch Ergonomics
- **Buttons & Inputs**: `8px` corners (`RadiusControl`), `36px+` minimum height (`40px` nav items, `44px` edge shelf touch targets).
- **Cards & Popovers**: `10px` corners (`RadiusCard`).
- **Pills (`999px`)**: Reserved for non-button status chips and transient HUD capsules (`OsdWindow`, `PredictiveEdgeOverlayWindow`).
- **Touch Scrolling**: Every `ScrollViewer` sets `PanningMode="VerticalOnly"` for native 1-finger inertia scrolling on touchscreen laptops.

## Button Hierarchy
1. `AccentButton` — Primary CTA (at most one per footer/card group, e.g. `Save & Apply`).
2. `SubtleButton` — Secondary actions (`Reset defaults`, `Test OSD`, filter chips, presets).
3. `DangerButton` — Destructive secondary twin (`Remove` profile/override).
