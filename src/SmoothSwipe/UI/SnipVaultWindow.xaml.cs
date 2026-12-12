using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using SmoothSwipe.Native;
using SmoothSwipe.Services;

namespace SmoothSwipe.UI;

public sealed class SnipItemViewModel
{
    public SnipEntry Entry { get; init; } = null!;
    public BitmapImage? Thumbnail { get; init; }
    public string KindLabel => Entry.KindLabel;
    public string DimensionsLabel => Entry.DimensionsLabel;
    public string TimeLabel => Entry.CapturedUtc.ToLocalTime().ToString("h:mm tt");
}

public partial class SnipVaultWindow : Window
{
    private enum VaultTab { Screenshots, Clipboard }

    private readonly SnipVaultService _vault;
    private readonly ObservableCollection<SnipItemViewModel> _items = [];
    private readonly ObservableCollection<ClipboardTextEntry> _textItems = [];
    private readonly Dictionary<string, BitmapImage> _thumbCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Win32Interop.LowLevelHookProc _mouseHookProc;
    private readonly Win32Interop.LowLevelHookProc _keyboardHookProc;

    private nint _mouseHook;
    private nint _keyboardHook;
    private nint _hwnd;
    private DateTime _openedUtc = DateTime.MinValue;
    private bool _isShowing;
    private int _animGeneration;
    private bool _isClosingForExit;
    private VaultTab _activeTab = VaultTab.Screenshots;
    private string _lastSeenTopSnipId = string.Empty;
    private SnipItemViewModel? _pressedCard;
    private ClipboardTextEntry? _pressedTextCard;

    public nint ActiveHandle => _isShowing ? _hwnd : 0;

    public event Action? RequestRegionSnip;
    public event Action? RequestFullScreenCapture;

    public SnipVaultWindow(SnipVaultService vault)
    {
        InitializeComponent();
        _vault = vault;
        SnipsList.ItemsSource = _items;
        TextItemsList.ItemsSource = _textItems;
        _vault.VaultChanged += OnVaultChanged;
        _mouseHookProc = OnLowLevelMouseEvent;
        _keyboardHookProc = OnLowLevelKeyboardEvent;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        // Do NOT apply DWMWA_SYSTEMBACKDROP_TYPE on an AllowsTransparency="True" window
        // (it breaks DWM composition on Windows 11 and makes the window invisible).
        _hwnd = new WindowInteropHelper(this).Handle;
        long exStyle = Win32Interop.GetWindowLongPtr(_hwnd, Win32Interop.GWL_EXSTYLE);
        Win32Interop.SetWindowLongPtr(
            _hwnd,
            Win32Interop.GWL_EXSTYLE,
            (nint)(exStyle | Win32Interop.WS_EX_TOOLWINDOW | Win32Interop.WS_EX_NOACTIVATE));
    }

    protected override void OnClosed(EventArgs e)
    {
        UninstallDismissHooks();
        base.OnClosed(e);
    }

    public void PrepareForExit()
    {
        _isClosingForExit = true;
        UninstallDismissHooks();
        _vault.VaultChanged -= OnVaultChanged;
    }

    private void StopAnimations()
    {
        double curOpacity = Opacity;
        BeginAnimation(OpacityProperty, null);
        Opacity = curOpacity;

        double curSx = CardScale.ScaleX;
        double curSy = CardScale.ScaleY;
        CardScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty, null);
        CardScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty, null);
        CardScale.ScaleX = curSx;
        CardScale.ScaleY = curSy;

        double curY = CardTranslate.Y;
        CardTranslate.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, null);
        CardTranslate.Y = curY;
    }

    public void ToggleAtCursor((int X, int Y)? screenPx = null)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_isShowing)
            {
                HideVault();
                return;
            }

            int gen = ++_animGeneration;
            _isShowing = true;
            _pressedCard = null;
            _openedUtc = DateTime.UtcNow;
            IsHitTestVisible = true;
            RefreshItems();

            // Smart tab selection: surface newly captured screenshots automatically,
            // or show Clipboard tab if Screenshots is empty and text history exists.
            if (_items.Count > 0 && !string.Equals(_items[0].Entry.Id, _lastSeenTopSnipId, StringComparison.OrdinalIgnoreCase))
            {
                _activeTab = VaultTab.Screenshots;
                _lastSeenTopSnipId = _items[0].Entry.Id;
            }
            else if (_items.Count == 0 && _textItems.Count > 0)
            {
                _activeTab = VaultTab.Clipboard;
            }
            UpdateTabUi();

            // Cancel any in-flight fade-out and position BEFORE Show() so it never flashes at the old spot
            StopAnimations();
            Opacity = 0;
            CardScale.ScaleX = 0.95;
            CardScale.ScaleY = 0.95;
            CardTranslate.Y = 8;

            PrePositionNearPoint(screenPx);
            if (!IsVisible) Show();
            _hwnd = new WindowInteropHelper(this).Handle;
            UpdateLayout();
            PositionNearPoint(screenPx);

            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var dur = TimeSpan.FromMilliseconds(145);
            BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, dur) { EasingFunction = ease });
            CardScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty, new DoubleAnimation(0.95, 1.0, dur) { EasingFunction = ease });
            CardScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty, new DoubleAnimation(0.95, 1.0, dur) { EasingFunction = ease });
            CardTranslate.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, new DoubleAnimation(8, 0, dur) { EasingFunction = ease });

            InstallDismissHooks();
            _ = gen;
        });
    }

    public void DismissIfOpen()
    {
        if (Dispatcher.CheckAccess())
        {
            HideVault(immediate: true);
        }
        else
        {
            Dispatcher.BeginInvoke(() => HideVault(immediate: true));
        }
    }

    private void HideVault() => HideVault(immediate: false);

    private void HideVault(bool immediate)
    {
        if (!_isShowing && !IsVisible) return;

        int gen = ++_animGeneration;
        _isShowing = false;
        _pressedCard = null;
        IsHitTestVisible = false;
        UninstallDismissHooks();

        if (immediate || !IsVisible)
        {
            StopAnimations();
            Opacity = 0;
            if (IsVisible) Hide();
            return;
        }

        double startOpacity = Opacity;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var dur = TimeSpan.FromMilliseconds(110);
        var fadeOut = new DoubleAnimation(startOpacity, 0, dur) { EasingFunction = ease };
        fadeOut.Completed += (_, _) =>
        {
            if (_animGeneration == gen && !_isShowing && IsVisible)
            {
                StopAnimations();
                Opacity = 0;
                Hide();
            }
        };
        BeginAnimation(OpacityProperty, fadeOut);
        CardScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty, new DoubleAnimation(CardScale.ScaleX, 0.97, dur) { EasingFunction = ease });
        CardScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty, new DoubleAnimation(CardScale.ScaleY, 0.97, dur) { EasingFunction = ease });
        CardTranslate.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, new DoubleAnimation(CardTranslate.Y, 6, dur) { EasingFunction = ease });
    }

    private void InstallDismissHooks()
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

    private void UninstallDismissHooks()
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
    }

    private nint OnLowLevelMouseEvent(int nCode, nint wParam, nint lParam)
    {
        if (nCode >= 0 && IsVisible && !_isClosingForExit)
        {
            int msg = (int)wParam;
            if (msg is Win32Interop.WM_LBUTTONDOWN
                    or Win32Interop.WM_RBUTTONDOWN
                    or Win32Interop.WM_MBUTTONDOWN
                    or Win32Interop.WM_XBUTTONDOWN)
            {
                if ((DateTime.UtcNow - _openedUtc).TotalMilliseconds >= 140 && _hwnd != 0)
                {
                    var info = Marshal.PtrToStructure<Win32Interop.MSLLHOOKSTRUCT>(lParam);
                    if (Win32Interop.GetWindowRect(_hwnd, out var rect) &&
                        !IsPointInsideRect(info.pt.X, info.pt.Y, rect.Left, rect.Top, rect.Right, rect.Bottom))
                    {
                        Dispatcher.BeginInvoke(() => HideVault());
                    }
                }
            }
        }
        return Win32Interop.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    private nint OnLowLevelKeyboardEvent(int nCode, nint wParam, nint lParam)
    {
        if (nCode >= 0 && IsVisible && !_isClosingForExit)
        {
            int msg = (int)wParam;
            if (msg is Win32Interop.WM_KEYDOWN or Win32Interop.WM_SYSKEYDOWN)
            {
                var info = Marshal.PtrToStructure<Win32Interop.KBDLLHOOKSTRUCT>(lParam);
                if (info.vkCode == 0x1B) // VK_ESCAPE
                {
                    Dispatcher.BeginInvoke(() => HideVault());
                    return 1; // Consume Escape so it does not leak to the underlying app
                }
            }
        }
        return Win32Interop.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
    }

    internal static bool IsPointInsideRect(int x, int y, int left, int top, int right, int bottom) =>
        x >= left && x < right && y >= top && y < bottom;

    private void OnVaultChanged()
    {
        if (!IsVisible) return;
        Dispatcher.BeginInvoke(RefreshItems);
    }

    private void RefreshItems()
    {
        var entries = _vault.GetEntries();
        var activeIds = new HashSet<string>(entries.Select(e => e.Id), StringComparer.OrdinalIgnoreCase);
        foreach (string staleKey in _thumbCache.Keys.Where(k => !activeIds.Contains(k)).ToList())
        {
            _thumbCache.Remove(staleKey);
        }

        // Remove items no longer in the vault in-place (preserves scroll & avoids card flicker)
        for (int i = _items.Count - 1; i >= 0; i--)
        {
            if (!activeIds.Contains(_items[i].Entry.Id))
            {
                _items.RemoveAt(i);
            }
        }

        // Insert missing items at their exact position
        for (int i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            if (i < _items.Count && string.Equals(_items[i].Entry.Id, e.Id, StringComparison.OrdinalIgnoreCase))
                continue;

            int existingIdx = -1;
            for (int j = i + 1; j < _items.Count; j++)
            {
                if (string.Equals(_items[j].Entry.Id, e.Id, StringComparison.OrdinalIgnoreCase))
                {
                    existingIdx = j;
                    break;
                }
            }

            if (existingIdx >= 0)
            {
                _items.Move(existingIdx, i);
                continue;
            }

            if (!_thumbCache.TryGetValue(e.Id, out var thumb))
            {
                thumb = SnipVaultService.LoadThumbnail(e.FilePath);
                if (thumb is not null) _thumbCache[e.Id] = thumb;
            }

            _items.Insert(i, new SnipItemViewModel
            {
                Entry = e,
                Thumbnail = thumb
            });
        }

        RefreshTextItems();
        UpdateTabUi();
    }

    private void RefreshTextItems()
    {
        var textEntries = _vault.GetTextEntries();
        var activeIds = new HashSet<string>(textEntries.Select(t => t.Id), StringComparer.OrdinalIgnoreCase);

        for (int i = _textItems.Count - 1; i >= 0; i--)
        {
            if (!activeIds.Contains(_textItems[i].Id))
            {
                _textItems.RemoveAt(i);
            }
        }

        for (int i = 0; i < textEntries.Count; i++)
        {
            var entry = textEntries[i];
            if (i < _textItems.Count && string.Equals(_textItems[i].Id, entry.Id, StringComparison.OrdinalIgnoreCase))
                continue;

            int existingIdx = -1;
            for (int j = i + 1; j < _textItems.Count; j++)
            {
                if (string.Equals(_textItems[j].Id, entry.Id, StringComparison.OrdinalIgnoreCase))
                {
                    existingIdx = j;
                    break;
                }
            }

            if (existingIdx >= 0)
            {
                _textItems.Move(existingIdx, i);
                continue;
            }

            _textItems.Insert(i, entry);
        }
    }

    private void UpdateTabUi()
    {
        bool isSnips = _activeTab == VaultTab.Screenshots;
        ScreenshotsTabBtn.Background = isSnips
            ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(45, 47, 54))
            : System.Windows.Media.Brushes.Transparent;
        ScreenshotsTabBtn.Foreground = new System.Windows.Media.SolidColorBrush(
            isSnips ? System.Windows.Media.Color.FromRgb(232, 234, 237) : System.Windows.Media.Color.FromRgb(154, 160, 166));

        ClipboardTabBtn.Background = !isSnips
            ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(45, 47, 54))
            : System.Windows.Media.Brushes.Transparent;
        ClipboardTabBtn.Foreground = new System.Windows.Media.SolidColorBrush(
            !isSnips ? System.Windows.Media.Color.FromRgb(232, 234, 237) : System.Windows.Media.Color.FromRgb(154, 160, 166));

        int count = isSnips ? _items.Count : _textItems.Count;
        CountText.Text = count.ToString();
        CountBadge.Visibility = count == 0 ? Visibility.Collapsed : Visibility.Visible;

        ScreenshotsScroll.Visibility = isSnips && count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ClipboardScroll.Visibility = !isSnips && count > 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyState.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;

        if (count == 0)
        {
            if (isSnips)
            {
                EmptyIcon.Text = "\uE722";
                EmptyTitle.Text = "No screenshots yet";
                EmptySubtitle.Text = "Double-tap & hold 1 finger to snip, or press Win+Shift+S. Click any card here to paste.";
            }
            else
            {
                EmptyIcon.Text = "\uE8C8";
                EmptyTitle.Text = "No copied text yet";
                EmptySubtitle.Text = "Copy any text or link with Ctrl+C and it will appear here. Click any item to paste.";
            }
        }
    }

    private void ScreenshotsTabBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_activeTab == VaultTab.Screenshots) return;
        _activeTab = VaultTab.Screenshots;
        UpdateTabUi();
    }

    private void ClipboardTabBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_activeTab == VaultTab.Clipboard) return;
        _activeTab = VaultTab.Clipboard;
        UpdateTabUi();
    }

    private void PrePositionNearPoint((int X, int Y)? overridePx)
    {
        Win32Interop.POINT pt;
        if (overridePx is { } customPt)
        {
            pt = new Win32Interop.POINT { X = customPt.X, Y = customPt.Y };
        }
        else if (!Win32Interop.GetCursorPos(out pt))
        {
            return;
        }

        if (!Win32Interop.GetMonitorWorkAreaAtPoint(pt.X, pt.Y, out var workArea))
        {
            workArea = Win32Interop.GetVirtualScreenRect();
        }

        float dpiScale = Win32Interop.GetMonitorDpiScaleAtPoint(pt.X, pt.Y);
        int marginPx = (int)Math.Round(10 * dpiScale);
        int cursorOffsetY = (int)Math.Round(40 * dpiScale);

        Measure(new System.Windows.Size(Width, MaxHeight));
        int estW = (int)Math.Round(Width * dpiScale);
        int estH = (int)Math.Round(Math.Clamp(DesiredSize.Height, 140, MaxHeight) * dpiScale);

        var (x, y) = ComputePopupPositionPx(
            pt.X, pt.Y, estW, estH,
            workArea.Left, workArea.Top, workArea.Right, workArea.Bottom,
            marginPx, cursorOffsetY);

        if (PresentationSource.FromVisual(this)?.CompositionTarget is { } ct)
        {
            var dipPt = ct.TransformFromDevice.Transform(new System.Windows.Point(x, y));
            Left = dipPt.X;
            Top = dipPt.Y;
        }
        else
        {
            Left = x / dpiScale;
            Top = y / dpiScale;
        }

        if (_hwnd != 0)
        {
            Win32Interop.SetWindowPos(
                _hwnd,
                Win32Interop.HWND_TOPMOST,
                x,
                y,
                0,
                0,
                Win32Interop.SWP_NOSIZE | Win32Interop.SWP_NOACTIVATE);
        }
    }

    private void PositionNearPoint((int X, int Y)? overridePx)
    {
        UpdateLayout();

        Win32Interop.POINT pt;
        bool hasPt;
        if (overridePx is { } customPt)
        {
            pt = new Win32Interop.POINT { X = customPt.X, Y = customPt.Y };
            hasPt = true;
        }
        else
        {
            hasPt = Win32Interop.GetCursorPos(out pt);
        }

        if (!hasPt || _hwnd == 0)
        {
            var work = SystemParameters.WorkArea;
            Left = work.Left + (work.Width - Width) / 2.0;
            Top = work.Top + (work.Height - ActualHeight) / 2.0;
            return;
        }

        if (!Win32Interop.GetMonitorWorkAreaAtPoint(pt.X, pt.Y, out var workArea))
        {
            workArea = Win32Interop.GetVirtualScreenRect();
        }

        float dpiScale = Win32Interop.GetMonitorDpiScaleAtPoint(pt.X, pt.Y);
        int marginPx = (int)Math.Round(10 * dpiScale);
        int cursorOffsetY = (int)Math.Round(40 * dpiScale);

        int winW = Win32Interop.GetWindowRect(_hwnd, out var wr) && wr.Width > 0
            ? wr.Width
            : (int)Math.Round(Width * dpiScale);
        int winH = wr.Height > 0
            ? wr.Height
            : (int)Math.Round(Math.Max(180, ActualHeight) * dpiScale);

        var (x, y) = ComputePopupPositionPx(
            pt.X, pt.Y, winW, winH,
            workArea.Left, workArea.Top, workArea.Right, workArea.Bottom,
            marginPx, cursorOffsetY);

        Win32Interop.SetWindowPos(
            _hwnd,
            Win32Interop.HWND_TOPMOST,
            x,
            y,
            0,
            0,
            Win32Interop.SWP_NOSIZE | Win32Interop.SWP_NOACTIVATE);

        // If moving across mixed-DPI monitors caused PerMonitorV2 to resize the window, re-clamp once.
        if (Win32Interop.GetWindowRect(_hwnd, out var afterRect) &&
            (afterRect.Width != winW || afterRect.Height != winH) &&
            afterRect.Width > 0 && afterRect.Height > 0)
        {
            var (x2, y2) = ComputePopupPositionPx(
                pt.X, pt.Y, afterRect.Width, afterRect.Height,
                workArea.Left, workArea.Top, workArea.Right, workArea.Bottom,
                marginPx, cursorOffsetY);
            if (x2 != x || y2 != y)
            {
                Win32Interop.SetWindowPos(
                    _hwnd,
                    Win32Interop.HWND_TOPMOST,
                    x2,
                    y2,
                    0,
                    0,
                    Win32Interop.SWP_NOSIZE | Win32Interop.SWP_NOACTIVATE);
            }
        }
    }

    internal static (int X, int Y) ComputePopupPositionPx(
        int cursorX, int cursorY,
        int windowW, int windowH,
        int workLeft, int workTop, int workRight, int workBottom,
        int marginPx = 10, int cursorOffsetY = 40)
    {
        int targetX = cursorX - windowW / 2;
        int targetY = cursorY - cursorOffsetY;

        int minX = workLeft + marginPx;
        int maxX = Math.Max(minX, workRight - windowW - marginPx);
        int minY = workTop + marginPx;
        int maxY = Math.Max(minY, workBottom - windowH - marginPx);

        return (Math.Clamp(targetX, minX, maxX), Math.Clamp(targetY, minY, maxY));
    }

    private void SnipCard_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is SnipItemViewModel vm)
        {
            _pressedCard = vm;
        }
    }

    private void SnipCard_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is SnipItemViewModel vm && ReferenceEquals(_pressedCard, vm))
        {
            _pressedCard = null;
            HideVault();
            _vault.PasteEntry(vm.Entry);
        }
        else
        {
            _pressedCard = null;
        }
    }

    private void CopyBtn_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is System.Windows.Controls.Button btn && btn.Tag is SnipItemViewModel vm)
        {
            _vault.CopyToClipboard(vm.Entry);
            HideVault();
        }
    }

    private void DeleteBtn_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is System.Windows.Controls.Button btn && btn.Tag is SnipItemViewModel vm)
        {
            _vault.DeleteEntry(vm.Entry);
        }
    }

    private void NewSnipBtn_Click(object sender, RoutedEventArgs e)
    {
        HideVault();
        RequestRegionSnip?.Invoke();
    }

    private void FullScreenBtn_Click(object sender, RoutedEventArgs e)
    {
        HideVault();
        RequestFullScreenCapture?.Invoke();
    }

    private void ClearAllBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_activeTab == VaultTab.Screenshots)
            _vault.ClearAll();
        else
            _vault.ClearAllText();
    }

    private void TextCard_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is ClipboardTextEntry entry)
        {
            _pressedTextCard = entry;
        }
    }

    private void TextCard_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is ClipboardTextEntry entry && ReferenceEquals(_pressedTextCard, entry))
        {
            _pressedTextCard = null;
            HideVault();
            _vault.PasteTextEntry(entry);
        }
        else
        {
            _pressedTextCard = null;
        }
    }

    private void CopyTextBtn_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is System.Windows.Controls.Button btn && btn.Tag is ClipboardTextEntry entry)
        {
            _vault.CopyTextToClipboard(entry);
            HideVault();
        }
    }

    private void DeleteTextBtn_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is System.Windows.Controls.Button btn && btn.Tag is ClipboardTextEntry entry)
        {
            _vault.DeleteTextEntry(entry);
        }
    }

    private void Window_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            HideVault();
        }
    }
}
