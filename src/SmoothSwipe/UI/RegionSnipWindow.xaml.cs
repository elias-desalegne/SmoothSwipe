using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using SmoothSwipe.Native;
using SmoothSwipe.Services;

namespace SmoothSwipe.UI;

/// <summary>
/// Flagship single-HWND atomic live region snip overlay:
/// - Renders the subtle dim surround, 100% live crystal-clear selection hole, pixel-exact symmetric
///   #8AB4F8 border, dark outer halo, corner accents, and DPI-scaled Material Dark dimension pill
///   into ONE premultiplied 32-bit DIB surface pushed atomically via UpdateLayeredWindowIndirect.
/// - Temporary WH_KEYBOARD_LL / WH_MOUSE_LL hooks consume Escape, Enter, right-click cancel, and
///   hotkey-mode left-click commit cleanly without leaking stray clicks/keys to underlying apps.
/// </summary>
public sealed class RegionSnipWindow
{
    private const int BaseFrameOuterPad = 7;
    private const float BaseBadgeCornerRadius = 7f;
    private const float BaseBadgePadX = 10f;
    private const float BaseBadgePadY = 4.5f;

    private static readonly Color DimColor = Color.FromArgb(88, 12, 14, 20);
    private static readonly Color OuterHaloColor = Color.FromArgb(135, 0, 0, 0);
    private static readonly Color AccentBorderColor = Color.FromArgb(255, 138, 180, 248); // #8AB4F8
    private static readonly Color CornerAccentColor = Color.FromArgb(245, 255, 255, 255);
    private static readonly Color BadgeFillColor = Color.FromArgb(242, 30, 31, 34);       // #F21E1F22
    private static readonly Color BadgeBorderColor = Color.FromArgb(220, 68, 72, 84);
    private static readonly Color BadgeTextColor = Color.FromArgb(255, 232, 234, 237);    // #E8EAED

    private readonly SnipVaultService _vault;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _pollTimer;
    private readonly Win32Interop.LowLevelHookProc _mouseHookProc;
    private readonly Win32Interop.LowLevelHookProc _keyboardHookProc;

    private nint _overlayHwnd;
    private nint _mouseHook;
    private nint _keyboardHook;
    private LayeredSurface? _surface;
    private Rectangle _virtualRect;
    private float _dpiScale = 1f;
    private bool _isActive;
    private bool _hasPushedInitialFrame;
    private Point _startPx;
    private int _lastCurX = int.MinValue;
    private int _lastCurY = int.MinValue;
    private Rectangle _prevSelectionDirty;
    private Rectangle _prevBadgeDirty;

    // Input state tracking so 1-finger double-tap & hold never leaves a stuck mouse button
    // while Ctrl+Alt+X hotkey mode cleanly swallows click-to-commit and right-click-to-cancel.
    private bool _startedWithLeftDown;
    private bool _swallowedLeftDown;
    private bool _reanchoredToPressDrag;
    private Point _pressDownPx;
    private bool _swallowedRightDown;
    private bool _wasLeftDown;
    private bool _wasRightDown;
    private bool _wasEnterDown;

    public nint OverlayHandle => _isActive ? _overlayHwnd : 0;

    public RegionSnipWindow(SnipVaultService vault)
    {
        _vault = vault;
        _dispatcher = System.Windows.Application.Current.Dispatcher;
        _mouseHookProc = OnLowLevelMouseEvent;
        _keyboardHookProc = OnLowLevelKeyboardEvent;
        _pollTimer = new DispatcherTimer(DispatcherPriority.Render, _dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(8)
        };
        _pollTimer.Tick += OnPollTick;
    }

    public void BeginSnip()
    {
        _dispatcher.BeginInvoke(() =>
        {
            if (_isActive)
            {
                CancelSnip();
                return;
            }

            if (!Win32Interop.GetCursorPos(out var pt))
                return;

            var r = Win32Interop.GetVirtualScreenRect();
            if (r.Width < 4 || r.Height < 4)
                return;

            _virtualRect = new Rectangle(r.Left, r.Top, r.Width, r.Height);
            _dpiScale = Win32Interop.GetMonitorDpiScaleAtPoint(pt.X, pt.Y);
            _startPx = new Point(pt.X, pt.Y);
            _lastCurX = int.MinValue;
            _lastCurY = int.MinValue;
            _prevSelectionDirty = Rectangle.Empty;
            _prevBadgeDirty = Rectangle.Empty;
            _hasPushedInitialFrame = false;

            _wasLeftDown = (Win32Interop.GetAsyncKeyState(0x01) & 0x8000) != 0;
            _startedWithLeftDown = _wasLeftDown;
            _swallowedLeftDown = false;
            _reanchoredToPressDrag = false;
            _swallowedRightDown = false;
            _wasRightDown = (Win32Interop.GetAsyncKeyState(0x02) & 0x8000) != 0;
            _wasEnterDown = (Win32Interop.GetAsyncKeyState(0x0D) & 0x8000) != 0;

            EnsureOverlayWindowAndSurface(_virtualRect, _dpiScale);
            if (_overlayHwnd == 0 || _surface is null)
                return;

            _isActive = true;
            InstallInputHooks();
            RenderAndPresent(pt.X, pt.Y, forceFullUpload: true);

            Win32Interop.ShowWindow(_overlayHwnd, Win32Interop.SW_SHOWNOACTIVATE);
            Win32Interop.SetWindowPos(
                _overlayHwnd,
                Win32Interop.HWND_TOPMOST,
                _virtualRect.Left,
                _virtualRect.Top,
                _virtualRect.Width,
                _virtualRect.Height,
                Win32Interop.SWP_NOACTIVATE | Win32Interop.SWP_SHOWWINDOW);

            _pollTimer.Start();
        });
    }

    public void CommitFromTouchRelease()
    {
        _dispatcher.BeginInvoke(CommitAtCurrentCursor);
    }

    public void Close()
    {
        _dispatcher.BeginInvoke(() =>
        {
            _isActive = false;
            _pollTimer.Stop();
            UninstallInputHooks();
            DisposeOverlay();
        });
    }

    private void CommitAtCurrentCursor()
    {
        if (!_isActive) return;
        if (!Win32Interop.GetCursorPos(out var pt))
        {
            CancelSnip();
            return;
        }
        CommitSnip(pt.X, pt.Y);
    }

    private void InstallInputHooks()
    {
        nint hMod = Win32Interop.GetModuleHandle(null);
        if (_mouseHook == 0)
        {
            _mouseHook = Win32Interop.SetWindowsHookEx(Win32Interop.WH_MOUSE_LL, _mouseHookProc, hMod, 0);
        }
        if (_keyboardHook == 0)
        {
            _keyboardHook = Win32Interop.SetWindowsHookEx(Win32Interop.WH_KEYBOARD_LL, _keyboardHookProc, hMod, 0);
        }
    }

    private void UninstallInputHooks()
    {
        if (_mouseHook != 0)
        {
            Win32Interop.UnhookWindowsHookEx(_mouseHook);
            _mouseHook = 0;
        }
        if (_keyboardHook != 0)
        {
            Win32Interop.UnhookWindowsHookEx(_keyboardHook);
            _keyboardHook = 0;
        }
        _swallowedLeftDown = false;
        _swallowedRightDown = false;
    }

    private nint OnLowLevelKeyboardEvent(int nCode, nint wParam, nint lParam)
    {
        if (nCode >= 0 && _isActive)
        {
            int msg = (int)wParam;
            if (msg is Win32Interop.WM_KEYDOWN or Win32Interop.WM_SYSKEYDOWN)
            {
                var info = Marshal.PtrToStructure<Win32Interop.KBDLLHOOKSTRUCT>(lParam);
                if (info.vkCode == 0x1B) // VK_ESCAPE
                {
                    _dispatcher.BeginInvoke(CancelSnip);
                    return 1; // Consume Escape so underlying app is unaffected
                }
                if (info.vkCode == 0x0D) // VK_RETURN
                {
                    _dispatcher.BeginInvoke(CommitAtCurrentCursor);
                    return 1; // Consume Enter so underlying app is unaffected
                }
            }
        }
        return Win32Interop.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
    }

    private nint OnLowLevelMouseEvent(int nCode, nint wParam, nint lParam)
    {
        if (nCode >= 0 && _isActive)
        {
            int msg = (int)wParam;
            switch (msg)
            {
                case Win32Interop.WM_RBUTTONDOWN:
                    _swallowedRightDown = true;
                    _dispatcher.BeginInvoke(CancelSnip);
                    return 1; // Consume right-click cancel (prevents context menu popup)

                case Win32Interop.WM_RBUTTONUP:
                    if (_swallowedRightDown)
                    {
                        _swallowedRightDown = false;
                        return 1;
                    }
                    break;

                case Win32Interop.WM_LBUTTONDOWN:
                    if (!_startedWithLeftDown)
                    {
                        var downInfo = Marshal.PtrToStructure<Win32Interop.MSLLHOOKSTRUCT>(lParam);
                        _pressDownPx = new Point(downInfo.pt.X, downInfo.pt.Y);
                        _reanchoredToPressDrag = false;
                        _swallowedLeftDown = true;
                        return 1; // Consume hotkey/touch-mode down (prevents clicking underlying links/buttons)
                    }
                    break;

                case Win32Interop.WM_MOUSEMOVE:
                    if (_swallowedLeftDown && !_reanchoredToPressDrag)
                    {
                        var moveInfo = Marshal.PtrToStructure<Win32Interop.MSLLHOOKSTRUCT>(lParam);
                        if (Math.Abs(moveInfo.pt.X - _pressDownPx.X) >= 8 || Math.Abs(moveInfo.pt.Y - _pressDownPx.Y) >= 8)
                        {
                            _reanchoredToPressDrag = true;
                            var newAnchor = _pressDownPx;
                            _dispatcher.BeginInvoke(() =>
                            {
                                if (!_isActive) return;
                                _startPx = newAnchor;
                                RenderAndPresent(moveInfo.pt.X, moveInfo.pt.Y, forceFullUpload: true);
                            });
                        }
                    }
                    break;

                case Win32Interop.WM_LBUTTONUP:
                    if (_swallowedLeftDown)
                    {
                        _swallowedLeftDown = false;
                        _dispatcher.BeginInvoke(CommitAtCurrentCursor);
                        return 1; // Consume hotkey-mode left-click up and commit
                    }
                    if (_startedWithLeftDown)
                    {
                        _dispatcher.BeginInvoke(CommitAtCurrentCursor);
                        // Pass WM_LBUTTONUP through so the OS/underlying app never sees a stuck left button
                    }
                    break;
            }
        }
        return Win32Interop.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    private void OnPollTick(object? sender, EventArgs e)
    {
        if (!_isActive)
        {
            _pollTimer.Stop();
            return;
        }

        // Fallback input polling if low-level hooks failed to install
        if (_keyboardHook == 0)
        {
            if ((Win32Interop.GetAsyncKeyState(0x1B) & 0x8000) != 0)
            {
                CancelSnip();
                return;
            }

            bool enterDown = (Win32Interop.GetAsyncKeyState(0x0D) & 0x8000) != 0;
            bool committedByEnter = enterDown && !_wasEnterDown;
            _wasEnterDown = enterDown;
            if (committedByEnter)
            {
                CommitAtCurrentCursor();
                return;
            }
        }

        if (_mouseHook == 0)
        {
            bool rightDown = (Win32Interop.GetAsyncKeyState(0x02) & 0x8000) != 0;
            if (rightDown && !_wasRightDown)
            {
                CancelSnip();
                return;
            }
            _wasRightDown = rightDown;
        }

        if (!Win32Interop.GetCursorPos(out var pt))
            return;

        if (pt.X != _lastCurX || pt.Y != _lastCurY)
        {
            RenderAndPresent(pt.X, pt.Y, forceFullUpload: !_hasPushedInitialFrame);
        }

        if (_mouseHook == 0)
        {
            bool leftDown = (Win32Interop.GetAsyncKeyState(0x01) & 0x8000) != 0;
            bool committedByClick = !leftDown && _wasLeftDown;
            _wasLeftDown = leftDown;
            if (committedByClick)
            {
                CommitSnip(pt.X, pt.Y);
            }
        }
    }

    private void EnsureOverlayWindowAndSurface(Rectangle bounds, float dpiScale)
    {
        _surface?.Dispose();
        _surface = LayeredSurface.Create(bounds.Width, bounds.Height, dpiScale);
        if (_surface is null)
            return;

        // Fill once with the subtle dim tint; subsequent frames only touch dirty sub-regions.
        _surface.FillAll(DimColor);

        if (_overlayHwnd == 0 || !Win32Interop.IsWindow(_overlayHwnd))
        {
            _overlayHwnd = CreateLayeredOverlayHwnd(bounds);
        }
        else
        {
            Win32Interop.SetWindowPos(
                _overlayHwnd,
                Win32Interop.HWND_TOPMOST,
                bounds.Left,
                bounds.Top,
                bounds.Width,
                bounds.Height,
                Win32Interop.SWP_NOACTIVATE);
        }
    }

    internal static nint CreateLayeredOverlayHwnd(Rectangle bounds)
    {
        int exStyle =
            Win32Interop.WS_EX_LAYERED |
            Win32Interop.WS_EX_TRANSPARENT |
            Win32Interop.WS_EX_TOPMOST |
            Win32Interop.WS_EX_TOOLWINDOW |
            Win32Interop.WS_EX_NOACTIVATE;

        return Win32Interop.CreateWindowEx(
            exStyle,
            "Static",
            "SmoothSwipeRegionSnip",
            Win32Interop.WS_POPUP,
            bounds.Left,
            bounds.Top,
            bounds.Width,
            bounds.Height,
            0,
            0,
            Win32Interop.GetModuleHandle(null),
            0);
    }

    private void RenderAndPresent(int curX, int curY, bool forceFullUpload)
    {
        if (_overlayHwnd == 0 || _surface is null)
            return;

        _lastCurX = curX;
        _lastCurY = curY;

        int surfW = _surface.Width;
        int surfH = _surface.Height;
        var g = _surface.Graphics;

        // 1. Restore previously modified regions back to the clean dim background
        if (!forceFullUpload)
        {
            g.CompositingMode = CompositingMode.SourceCopy;
            g.SmoothingMode = SmoothingMode.None;
            if (!_prevSelectionDirty.IsEmpty)
            {
                g.FillRectangle(_surface.DimBrush, _prevSelectionDirty);
            }
            if (!_prevBadgeDirty.IsEmpty)
            {
                g.FillRectangle(_surface.DimBrush, _prevBadgeDirty);
            }
        }

        // 2. Compute current selection in surface-local physical pixels
        var (_, localSel) = ComputeSelectionRect(_startPx.X, _startPx.Y, curX, curY, _virtualRect);
        Rectangle nextSelectionDirty;
        Rectangle nextBadgeDirty = Rectangle.Empty;

        if (localSel.Width >= 4 && localSel.Height >= 4)
        {
            RenderSelectionFrame(_surface, localSel);

            int pad = (int)Math.Ceiling(BaseFrameOuterPad * _surface.DpiScale) + 2;
            nextSelectionDirty = ClampToSurface(
                Rectangle.Inflate(localSel, pad, pad),
                surfW,
                surfH);

            // Draw DPI-scaled floating Material Dark dimension pill (W × H)
            if (localSel.Width >= 16 && localSel.Height >= 16)
            {
                string label = $"{localSel.Width} × {localSel.Height}";
                int padX = (int)Math.Round(BaseBadgePadX * _surface.DpiScale);
                int padY = (int)Math.Round(BaseBadgePadY * _surface.DpiScale);
                SizeF textSize = g.MeasureString(label, _surface.BadgeFont, PointF.Empty, StringFormat.GenericTypographic);
                int badgeW = (int)Math.Ceiling(textSize.Width) + padX * 2;
                int badgeH = (int)Math.Ceiling(textSize.Height) + padY * 2;

                Rectangle badgeRect = ComputeBadgeRect(localSel, badgeW, badgeH, surfW, surfH);
                DrawBadgePill(g, _surface, badgeRect, label);
                nextBadgeDirty = ClampToSurface(Rectangle.Inflate(badgeRect, 3, 3), surfW, surfH);
            }
        }
        else
        {
            // Subtle anchor reticle at the starting point before the user drags out a region
            int ax = Math.Clamp(_startPx.X - _virtualRect.Left, 0, surfW - 1);
            int ay = Math.Clamp(_startPx.Y - _virtualRect.Top, 0, surfH - 1);
            float rOuter = 5f * _surface.DpiScale;
            float rInner = 3f * _surface.DpiScale;

            g.CompositingMode = CompositingMode.SourceOver;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.FillEllipse(_surface.AnchorHaloBrush, ax - rOuter, ay - rOuter, rOuter * 2f, rOuter * 2f);
            g.FillEllipse(_surface.AnchorDotBrush, ax - rInner, ay - rInner, rInner * 2f, rInner * 2f);

            int dirtyR = (int)Math.Ceiling(rOuter) + 3;
            nextSelectionDirty = ClampToSurface(new Rectangle(ax - dirtyR, ay - dirtyR, dirtyR * 2, dirtyR * 2), surfW, surfH);
        }

        // 3. Push atomically to DWM via UpdateLayeredWindowIndirect
        Rectangle dirty = forceFullUpload
            ? new Rectangle(0, 0, surfW, surfH)
            : ComputeDirtyUnion(_prevSelectionDirty, _prevBadgeDirty, nextSelectionDirty, nextBadgeDirty, surfW, surfH);

        PushLayeredFrame(_overlayHwnd, _surface, _virtualRect, forceFullUpload ? null : dirty);
        _hasPushedInitialFrame = true;
        _prevSelectionDirty = nextSelectionDirty;
        _prevBadgeDirty = nextBadgeDirty;
    }

    /// <summary>
    /// Punches out the 100% transparent live hole at <paramref name="localSel"/> and draws a
    /// razor-sharp symmetric 2px #8AB4F8 border + 1px dark outer halo strictly OUTSIDE the hole,
    /// plus crisp rounded white corner accents when large enough.
    /// </summary>
    internal static void RenderSelectionFrame(LayeredSurface surface, Rectangle localSel)
    {
        var g = surface.Graphics;
        int l = localSel.Left;
        int t = localSel.Top;
        int r = localSel.Right;
        int b = localSel.Bottom;
        int w = localSel.Width;
        int h = localSel.Height;

        // 1. Punch out 100% transparent live hole for the selected region [l..r-1, t..b-1]
        g.CompositingMode = CompositingMode.SourceCopy;
        g.SmoothingMode = SmoothingMode.None;
        g.FillRectangle(surface.ClearBrush, localSel);

        // 2. Pixel-exact symmetric 2px Google Blue border strictly OUTSIDE the hole
        g.CompositingMode = CompositingMode.SourceOver;
        g.SmoothingMode = SmoothingMode.None;
        g.FillRectangle(surface.AccentBrush, l - 2, t - 2, w + 4, 2); // Top
        g.FillRectangle(surface.AccentBrush, l - 2, b, w + 4, 2);     // Bottom
        g.FillRectangle(surface.AccentBrush, l - 2, t, 2, h);         // Left
        g.FillRectangle(surface.AccentBrush, r, t, 2, h);             // Right

        // 3. Pixel-exact symmetric 1px subtle dark outer halo outside the 2px border
        g.FillRectangle(surface.HaloBrush, l - 3, t - 3, w + 6, 1);   // Top
        g.FillRectangle(surface.HaloBrush, l - 3, b + 2, w + 6, 1);   // Bottom
        g.FillRectangle(surface.HaloBrush, l - 3, t - 2, 1, h + 4);   // Left
        g.FillRectangle(surface.HaloBrush, r + 2, t - 2, 1, h + 4);   // Right

        // 4. Subtle white rounded L-shaped corner accents centered symmetrically on the 2px border
        int minSize = (int)Math.Round(32 * surface.DpiScale);
        if (w >= minSize && h >= minSize)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float arm = 10f * surface.DpiScale;
            DrawCornerAccents(g, surface.CornerPen, localSel, arm);
        }
    }

    private static void DrawCornerAccents(Graphics g, Pen pen, Rectangle sel, float armLength)
    {
        float l = sel.Left - 1f;
        float t = sel.Top - 1f;
        float r = sel.Right + 1f;
        float b = sel.Bottom + 1f;

        // Top-left
        g.DrawLine(pen, l, t + armLength, l, t);
        g.DrawLine(pen, l, t, l + armLength, t);
        // Top-right
        g.DrawLine(pen, r - armLength, t, r, t);
        g.DrawLine(pen, r, t, r, t + armLength);
        // Bottom-left
        g.DrawLine(pen, l, b - armLength, l, b);
        g.DrawLine(pen, l, b, l + armLength, b);
        // Bottom-right
        g.DrawLine(pen, r - armLength, b, r, b);
        g.DrawLine(pen, r, b - armLength, r, b);
    }

    private static void DrawBadgePill(Graphics g, LayeredSurface surface, Rectangle rect, string label)
    {
        g.CompositingMode = CompositingMode.SourceOver;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        int radius = (int)Math.Round(BaseBadgeCornerRadius * surface.DpiScale);
        using var path = CreateRoundedRectPath(rect, radius);
        g.FillPath(surface.BadgeFillBrush, path);
        g.DrawPath(surface.BadgeBorderPen, path);

        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        using var sf = new StringFormat(StringFormat.GenericTypographic)
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center
        };
        g.DrawString(label, surface.BadgeFont, surface.BadgeTextBrush, rect, sf);
    }

    private static GraphicsPath CreateRoundedRectPath(Rectangle rect, int radius)
    {
        int safeRadius = Math.Clamp(radius, 1, Math.Max(1, Math.Min(rect.Width, rect.Height) / 2));
        int d = safeRadius * 2;
        var path = new GraphicsPath();
        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    internal static unsafe bool PushLayeredFrame(nint hwnd, LayeredSurface surface, Rectangle virtualRect, Rectangle? dirty)
    {
        var ptDst = new Win32Interop.POINT { X = virtualRect.Left, Y = virtualRect.Top };
        var size = new Win32Interop.SIZE { cx = surface.Width, cy = surface.Height };
        var ptSrc = new Win32Interop.POINT { X = 0, Y = 0 };
        var blend = new Win32Interop.BLENDFUNCTION
        {
            BlendOp = Win32Interop.AC_SRC_OVER,
            BlendFlags = 0,
            SourceConstantAlpha = 255,
            AlphaFormat = Win32Interop.AC_SRC_ALPHA
        };

        var dirtyRect = dirty is { Width: > 0, Height: > 0 } d
            ? new Win32Interop.RECT { Left = d.Left, Top = d.Top, Right = d.Right, Bottom = d.Bottom }
            : default;

        var info = new Win32Interop.UPDATELAYEREDWINDOWINFO
        {
            cbSize = Marshal.SizeOf<Win32Interop.UPDATELAYEREDWINDOWINFO>(),
            hdcDst = 0,
            pptDst = (nint)(&ptDst),
            psize = (nint)(&size),
            hdcSrc = surface.MemoryDc,
            pptSrc = (nint)(&ptSrc),
            crKey = 0,
            pblend = (nint)(&blend),
            dwFlags = Win32Interop.ULW_ALPHA,
            prcDirty = dirty is { Width: > 0, Height: > 0 } ? (nint)(&dirtyRect) : 0
        };

        bool ok = Win32Interop.UpdateLayeredWindowIndirect(hwnd, ref info);
        if (!ok && info.prcDirty != 0)
        {
            // Fallback to full surface upload if dirty-rect update is rejected by DWM
            info.prcDirty = 0;
            ok = Win32Interop.UpdateLayeredWindowIndirect(hwnd, ref info);
        }
        return ok;
    }

    private void HideAndReleaseSurface()
    {
        if (_overlayHwnd != 0 && Win32Interop.IsWindow(_overlayHwnd))
        {
            Win32Interop.ShowWindow(_overlayHwnd, Win32Interop.SW_HIDE);
        }
        _surface?.Dispose();
        _surface = null;
        _hasPushedInitialFrame = false;
    }

    private void DisposeOverlay()
    {
        HideAndReleaseSurface();
        if (_overlayHwnd != 0 && Win32Interop.IsWindow(_overlayHwnd))
        {
            Win32Interop.DestroyWindow(_overlayHwnd);
        }
        _overlayHwnd = 0;
    }

    private void CommitSnip(int endX, int endY)
    {
        if (!_isActive) return;
        _isActive = false;
        _pollTimer.Stop();
        UninstallInputHooks();
        HideAndReleaseSurface();

        var (_, localSel) = ComputeSelectionRect(_startPx.X, _startPx.Y, endX, endY, _virtualRect);
        int pxX = _virtualRect.Left + localSel.X;
        int pxY = _virtualRect.Top + localSel.Y;
        int pxW = localSel.Width;
        int pxH = localSel.Height;

        if (pxW >= 8 && pxH >= 8)
        {
            _ = Task.Run(() =>
            {
                // Wait two DWM vsyncs so the hidden overlay is guaranteed absent from screen capture
                _ = Win32Interop.DwmFlush();
                _ = Win32Interop.DwmFlush();
                _vault.CaptureRegion(pxX, pxY, pxW, pxH, isFullScreen: false);
            });
        }
    }

    private void CancelSnip()
    {
        if (!_isActive) return;
        _isActive = false;
        _pollTimer.Stop();
        UninstallInputHooks();
        HideAndReleaseSurface();
    }

    internal static (Rectangle ScreenSel, Rectangle LocalSel) ComputeSelectionRect(
        int startX, int startY, int curX, int curY, Rectangle virtualRect)
    {
        int sx = Math.Min(startX, curX);
        int sy = Math.Min(startY, curY);
        int sw = Math.Abs(curX - startX);
        int sh = Math.Abs(curY - startY);
        var screenSel = new Rectangle(sx, sy, sw, sh);

        var local = new Rectangle(sx - virtualRect.Left, sy - virtualRect.Top, sw, sh);
        var clamped = ClampToSurface(local, virtualRect.Width, virtualRect.Height);
        return (screenSel, clamped);
    }

    internal static Rectangle ComputeBadgeRect(Rectangle localSel, int badgeW, int badgeH, int surfaceW, int surfaceH)
    {
        int maxX = Math.Max(8, surfaceW - badgeW - 8);
        int bx = Math.Clamp(localSel.Right - badgeW, 8, maxX);
        int by = localSel.Bottom + 10;
        if (by + badgeH > surfaceH - 8)
        {
            by = Math.Max(8, localSel.Top - badgeH - 10);
        }
        return new Rectangle(bx, by, badgeW, badgeH);
    }

    internal static Rectangle ComputeDirtyUnion(
        Rectangle prevSel, Rectangle prevBadge, Rectangle nextSel, Rectangle nextBadge, int surfaceW, int surfaceH)
    {
        Rectangle u = Rectangle.Empty;
        u = UnionNonEmpty(u, prevSel);
        u = UnionNonEmpty(u, prevBadge);
        u = UnionNonEmpty(u, nextSel);
        u = UnionNonEmpty(u, nextBadge);
        return ClampToSurface(u, surfaceW, surfaceH);
    }

    private static Rectangle UnionNonEmpty(Rectangle acc, Rectangle r)
    {
        if (r.IsEmpty || r.Width <= 0 || r.Height <= 0) return acc;
        if (acc.IsEmpty || acc.Width <= 0 || acc.Height <= 0) return r;
        return Rectangle.Union(acc, r);
    }

    private static Rectangle ClampToSurface(Rectangle r, int surfaceW, int surfaceH)
    {
        if (r.Width <= 0 || r.Height <= 0 || surfaceW <= 0 || surfaceH <= 0)
            return Rectangle.Empty;

        int left = Math.Clamp(r.Left, 0, surfaceW);
        int top = Math.Clamp(r.Top, 0, surfaceH);
        int right = Math.Clamp(r.Right, 0, surfaceW);
        int bottom = Math.Clamp(r.Bottom, 0, surfaceH);
        return (right > left && bottom > top)
            ? Rectangle.FromLTRB(left, top, right, bottom)
            : Rectangle.Empty;
    }

    internal sealed class LayeredSurface : IDisposable
    {
        public int Width { get; }
        public int Height { get; }
        public float DpiScale { get; }
        public nint MemoryDc { get; }
        public Graphics Graphics { get; }
        internal Bitmap Bitmap => _bitmap;

        public SolidBrush DimBrush { get; } = new(DimColor);
        public SolidBrush ClearBrush { get; } = new(Color.FromArgb(0, 0, 0, 0));
        public SolidBrush AccentBrush { get; } = new(AccentBorderColor);
        public SolidBrush HaloBrush { get; } = new(OuterHaloColor);
        public SolidBrush AnchorHaloBrush { get; } = new(OuterHaloColor);
        public SolidBrush AnchorDotBrush { get; } = new(AccentBorderColor);
        public SolidBrush BadgeFillBrush { get; } = new(BadgeFillColor);
        public SolidBrush BadgeTextBrush { get; } = new(BadgeTextColor);
        public Pen CornerPen { get; }
        public Pen BadgeBorderPen { get; }
        public Font BadgeFont { get; }

        private readonly nint _hBitmap;
        private readonly nint _oldBitmap;
        private readonly Bitmap _bitmap;
        private bool _disposed;

        private LayeredSurface(int width, int height, float dpiScale, nint memDc, nint hBitmap, nint oldBitmap, Bitmap bitmap, Graphics graphics)
        {
            Width = width;
            Height = height;
            DpiScale = Math.Clamp(dpiScale, 1f, 3f);
            MemoryDc = memDc;
            _hBitmap = hBitmap;
            _oldBitmap = oldBitmap;
            _bitmap = bitmap;
            Graphics = graphics;

            CornerPen = new Pen(CornerAccentColor, 2.5f * DpiScale)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round
            };
            BadgeBorderPen = new Pen(BadgeBorderColor, Math.Max(1f, DpiScale * 0.9f));
            BadgeFont = new Font("Segoe UI", 12.5f * DpiScale, System.Drawing.FontStyle.Regular, GraphicsUnit.Pixel);
        }

        public static LayeredSurface? Create(int width, int height, float dpiScale = 1f)
        {
            if (width <= 0 || height <= 0) return null;

            nint memDc = Win32Interop.CreateCompatibleDC(0);
            if (memDc == 0) return null;

            var bmi = new Win32Interop.BITMAPINFO
            {
                bmiHeader = new Win32Interop.BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<Win32Interop.BITMAPINFOHEADER>(),
                    biWidth = width,
                    biHeight = -height, // Top-down 32-bit DIB
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = Win32Interop.BI_RGB
                }
            };

            nint hBitmap = Win32Interop.CreateDIBSection(memDc, ref bmi, Win32Interop.DIB_RGB_COLORS, out nint bits, 0, 0);
            if (hBitmap == 0 || bits == 0)
            {
                Win32Interop.DeleteDC(memDc);
                return null;
            }

            nint oldBitmap = Win32Interop.SelectObject(memDc, hBitmap);
            var bitmap = new Bitmap(width, height, width * 4, PixelFormat.Format32bppPArgb, bits);
            var graphics = Graphics.FromImage(bitmap);
            return new LayeredSurface(width, height, dpiScale, memDc, hBitmap, oldBitmap, bitmap, graphics);
        }

        public void FillAll(Color color)
        {
            Graphics.CompositingMode = CompositingMode.SourceCopy;
            Graphics.SmoothingMode = SmoothingMode.None;
            using var brush = new SolidBrush(color);
            Graphics.FillRectangle(brush, 0, 0, Width, Height);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            DimBrush.Dispose();
            ClearBrush.Dispose();
            AccentBrush.Dispose();
            HaloBrush.Dispose();
            AnchorHaloBrush.Dispose();
            AnchorDotBrush.Dispose();
            BadgeFillBrush.Dispose();
            BadgeTextBrush.Dispose();
            CornerPen.Dispose();
            BadgeBorderPen.Dispose();
            BadgeFont.Dispose();

            Graphics.Dispose();
            _bitmap.Dispose();
            if (_oldBitmap != 0) Win32Interop.SelectObject(MemoryDc, _oldBitmap);
            if (_hBitmap != 0) Win32Interop.DeleteObject(_hBitmap);
            if (MemoryDc != 0) Win32Interop.DeleteDC(MemoryDc);
        }
    }
}
