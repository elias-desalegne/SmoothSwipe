using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SmoothSwipe.Native;
using PixelFormat = System.Drawing.Imaging.PixelFormat;

namespace SmoothSwipe.Services;

public sealed class SnipEntry
{
    public string Id { get; init; } = string.Empty;
    public string FilePath { get; init; } = string.Empty;
    public DateTime CapturedUtc { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public bool IsFullScreen { get; init; }

    public string DimensionsLabel => $"{Width} × {Height}";
    public string KindLabel => IsFullScreen ? "Full Screen" : "Region Snip";
    public string TimeLabel => CapturedUtc.ToLocalTime().ToString("HH:mm:ss");
}

public sealed class ClipboardTextEntry
{
    public string Id { get; init; } = string.Empty;
    public string Text { get; init; } = string.Empty;
    public DateTime CopiedUtc { get; init; }

    public string PreviewText
    {
        get
        {
            string flat = Text.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ').Trim();
            return flat.Length <= 140 ? flat : $"{flat[..137]}...";
        }
    }

    public string MetaLabel
    {
        get
        {
            string trimmed = Text.TrimStart();
            bool isLink = trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                          trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
            return isLink ? $"Link • {Text.Length} chars" : $"{Text.Length} chars";
        }
    }

    public string TimeLabel => CopiedUtc.ToLocalTime().ToString("h:mm tt");
}

/// <summary>
/// Persistent, reliable Snip &amp; Screenshot Vault stored in %AppData%\SmoothSwipe\SnipVault.
/// Every capture auto-copies to the Windows clipboard AND stays saved in SmoothSwipe's own
/// vault so screenshots are never lost even when Windows Clipboard fails or overwrites them.
/// </summary>
public sealed class SnipVaultService
{
    private const int MaxStoredSnips = 30;
    private const int MaxStoredTextItems = 30;
    private readonly string _vaultDir;
    private readonly string _textHistoryPath;
    private readonly Func<int, int, int, int, Bitmap?>? _captureOverride;
    private readonly List<SnipEntry> _entries = [];
    private readonly List<ClipboardTextEntry> _textEntries = [];
    private readonly object _lock = new();
    private DateTime _suppressClipboardCaptureUntilUtc = DateTime.MinValue;
    private DateTime _suppressTextCaptureUntilUtc = DateTime.MinValue;
    private string _lastClipboardSignature = string.Empty;
    private string _lastClipboardText = string.Empty;

    public event Action? VaultChanged;

    public SnipVaultService(string? customVaultDir = null, Func<int, int, int, int, Bitmap?>? captureOverride = null)
    {
        _vaultDir = customVaultDir ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "SmoothSwipe",
            "SnipVault");
        _textHistoryPath = Path.Combine(_vaultDir, "clipboard_history.json");
        _captureOverride = captureOverride;
        Directory.CreateDirectory(_vaultDir);
        LoadExistingEntries();
        LoadExistingTextEntries();
    }

    public IReadOnlyList<SnipEntry> GetEntries()
    {
        lock (_lock)
        {
            return _entries.ToList();
        }
    }

    public IReadOnlyList<ClipboardTextEntry> GetTextEntries()
    {
        lock (_lock)
        {
            return _textEntries.ToList();
        }
    }

    public SnipEntry? CaptureActiveMonitor()
    {
        nint fg = Win32Interop.GetForegroundWindow();
        nint hMon = Win32Interop.MonitorFromWindow(fg, Win32Interop.MONITOR_DEFAULTTONEAREST);
        var mi = new Win32Interop.MONITORINFO { cbSize = Marshal.SizeOf<Win32Interop.MONITORINFO>() };
        if (Win32Interop.GetMonitorInfo(hMon, ref mi))
        {
            var r = mi.rcMonitor;
            return CaptureRegion(r.Left, r.Top, r.Width, r.Height, isFullScreen: true);
        }

        var virt = Win32Interop.GetVirtualScreenRect();
        return CaptureRegion(virt.Left, virt.Top, virt.Width, virt.Height, isFullScreen: true);
    }

    public Bitmap? CaptureVirtualScreenBitmap(out Rectangle virtualRect)
    {
        var r = Win32Interop.GetVirtualScreenRect();
        virtualRect = new Rectangle(r.Left, r.Top, r.Width, r.Height);
        if (virtualRect.Width < 4 || virtualRect.Height < 4) return null;
        try
        {
            return CaptureFromScreen(virtualRect.Left, virtualRect.Top, virtualRect.Width, virtualRect.Height);
        }
        catch
        {
            return null;
        }
    }

    public SnipEntry? SaveCroppedBitmap(Bitmap frozenScreen, int relX, int relY, int width, int height)
    {
        if (width < 4 || height < 4) return null;

        try
        {
            int x = Math.Clamp(relX, 0, Math.Max(0, frozenScreen.Width - 1));
            int y = Math.Clamp(relY, 0, Math.Max(0, frozenScreen.Height - 1));
            int w = Math.Min(width, frozenScreen.Width - x);
            int h = Math.Min(height, frozenScreen.Height - y);
            if (w < 4 || h < 4) return null;

            using var cropped = frozenScreen.Clone(new Rectangle(x, y, w, h), PixelFormat.Format32bppArgb);
            DateTime now = DateTime.UtcNow;
            string id = $"{now:yyyyMMdd_HHmmss_fff}_snip";
            string filePath = Path.Combine(_vaultDir, $"{id}.png");
            cropped.Save(filePath, ImageFormat.Png);

            var entry = new SnipEntry
            {
                Id = id,
                FilePath = filePath,
                CapturedUtc = now,
                Width = w,
                Height = h,
                IsFullScreen = false
            };

            AddEntryAndPrune(entry);
            _suppressClipboardCaptureUntilUtc = DateTime.UtcNow.AddMilliseconds(1200);
            CopyFileToClipboard(filePath, out string sig);
            if (!string.IsNullOrEmpty(sig)) _lastClipboardSignature = sig;
            VaultChanged?.Invoke();
            return entry;
        }
        catch
        {
            return null;
        }
    }

    public SnipEntry? CaptureRegion(int physicalX, int physicalY, int width, int height, bool isFullScreen = false)
    {
        if (width < 4 || height < 4) return null;

        try
        {
            using var bmp = _captureOverride is not null
                ? _captureOverride(physicalX, physicalY, width, height)
                : CaptureFromScreen(physicalX, physicalY, width, height);
            if (bmp is null) return null;

            DateTime now = DateTime.UtcNow;
            string id = $"{now:yyyyMMdd_HHmmss_fff}_{(isFullScreen ? "full" : "snip")}";
            string filePath = Path.Combine(_vaultDir, $"{id}.png");
            bmp.Save(filePath, ImageFormat.Png);

            var entry = new SnipEntry
            {
                Id = id,
                FilePath = filePath,
                CapturedUtc = now,
                Width = width,
                Height = height,
                IsFullScreen = isFullScreen
            };

            AddEntryAndPrune(entry);
            _suppressClipboardCaptureUntilUtc = DateTime.UtcNow.AddMilliseconds(1200);
            CopyFileToClipboard(filePath, out string sig);
            if (!string.IsNullOrEmpty(sig)) _lastClipboardSignature = sig;
            VaultChanged?.Invoke();
            return entry;
        }
        catch
        {
            return null;
        }
    }

    public void CaptureClipboardImageIfNew()
    {
        bool allowImage = DateTime.UtcNow >= _suppressClipboardCaptureUntilUtc;
        bool allowText = DateTime.UtcNow >= _suppressTextCaptureUntilUtc;
        if (!allowImage && !allowText)
            return;

        BitmapSource? img = null;
        string? text = null;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                if (allowImage && System.Windows.Clipboard.ContainsImage())
                {
                    img = System.Windows.Clipboard.GetImage();
                    break;
                }
                if (allowText && System.Windows.Clipboard.ContainsText())
                {
                    text = System.Windows.Clipboard.GetText();
                    break;
                }
                return;
            }
            catch
            {
                if (attempt == 2) return;
                Thread.Sleep(25);
            }
        }

        if (text is not null)
        {
            RecordTextEntry(text);
            return;
        }

        if (img is null || img.PixelWidth < 4 || img.PixelHeight < 4)
            return;

        try
        {
            string sig = ComputeImageSignature(img);
            if (sig == _lastClipboardSignature)
                return;
            _lastClipboardSignature = sig;

            DateTime now = DateTime.UtcNow;
            string id = $"{now:yyyyMMdd_HHmmss_fff}_clip";
            string filePath = Path.Combine(_vaultDir, $"{id}.png");

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(img));
            using (var fs = File.Create(filePath))
            {
                encoder.Save(fs);
            }

            var entry = new SnipEntry
            {
                Id = id,
                FilePath = filePath,
                CapturedUtc = now,
                Width = img.PixelWidth,
                Height = img.PixelHeight,
                IsFullScreen = false
            };

            AddEntryAndPrune(entry);
            VaultChanged?.Invoke();
        }
        catch
        {
            // Ignore malformed clipboard images gracefully
        }
    }

    public bool CopyToClipboard(SnipEntry entry)
    {
        if (!File.Exists(entry.FilePath)) return false;
        _suppressClipboardCaptureUntilUtc = DateTime.UtcNow.AddMilliseconds(1200);
        bool ok = CopyFileToClipboard(entry.FilePath, out string sig);
        if (!string.IsNullOrEmpty(sig)) _lastClipboardSignature = sig;
        return ok;
    }

    public void PasteEntry(SnipEntry entry)
    {
        if (!CopyToClipboard(entry)) return;
        ScheduleCleanPaste();
    }

    public void DeleteEntry(SnipEntry entry)
    {
        lock (_lock)
        {
            _entries.RemoveAll(e => e.Id == entry.Id);
        }
        try
        {
            if (File.Exists(entry.FilePath)) File.Delete(entry.FilePath);
        }
        catch { }
        VaultChanged?.Invoke();
    }

    public void ClearAll()
    {
        List<SnipEntry> toDelete;
        lock (_lock)
        {
            toDelete = _entries.ToList();
            _entries.Clear();
        }
        foreach (var e in toDelete)
        {
            try
            {
                if (File.Exists(e.FilePath)) File.Delete(e.FilePath);
            }
            catch { }
        }
        VaultChanged?.Invoke();
    }

    public ClipboardTextEntry? RecordTextEntry(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        // Ignore huge multi-megabyte payloads to keep vault snappy
        if (text.Length > 200_000)
            text = text[..200_000];

        if (string.Equals(text, _lastClipboardText, StringComparison.Ordinal))
            return null;
        _lastClipboardText = text;

        DateTime now = DateTime.UtcNow;
        var entry = new ClipboardTextEntry
        {
            Id = $"{now:yyyyMMdd_HHmmss_fff}_{Guid.NewGuid().ToString("N")[..6]}_txt",
            Text = text,
            CopiedUtc = now
        };

        lock (_lock)
        {
            _textEntries.RemoveAll(t => string.Equals(t.Text, text, StringComparison.Ordinal));
            _textEntries.Insert(0, entry);
            if (_textEntries.Count > MaxStoredTextItems)
            {
                _textEntries.RemoveRange(MaxStoredTextItems, _textEntries.Count - MaxStoredTextItems);
            }
        }

        SaveTextEntries();
        VaultChanged?.Invoke();
        return entry;
    }

    public bool CopyTextToClipboard(ClipboardTextEntry entry)
    {
        if (string.IsNullOrEmpty(entry.Text)) return false;
        _suppressTextCaptureUntilUtc = DateTime.UtcNow.AddMilliseconds(1200);
        _lastClipboardText = entry.Text;

        bool copied = false;
        void SetOnSta()
        {
            int[] delays = [15, 25, 35, 50, 65, 80];
            for (int i = 0; i < delays.Length; i++)
            {
                try
                {
                    System.Windows.Clipboard.SetDataObject(entry.Text, copy: true);
                    copied = true;
                    return;
                }
                catch
                {
                    Thread.Sleep(delays[i]);
                }
            }
        }

        if (System.Windows.Application.Current?.Dispatcher is { } dispatcher)
        {
            if (dispatcher.CheckAccess()) SetOnSta();
            else dispatcher.Invoke(SetOnSta);
            return copied;
        }
        return false;
    }

    public void PasteTextEntry(ClipboardTextEntry entry)
    {
        if (!CopyTextToClipboard(entry)) return;
        ScheduleCleanPaste();
    }

    private static void ScheduleCleanPaste()
    {
        _ = Task.Run(async () =>
        {
            await Task.Delay(110);
            // Wait briefly if Alt or Shift is still physically held from a shortcut so Ctrl+V isn't corrupted
            for (int i = 0; i < 8; i++)
            {
                bool altDown = (Win32Interop.GetAsyncKeyState(0x12) & 0x8000) != 0;   // VK_MENU
                bool shiftDown = (Win32Interop.GetAsyncKeyState(0x10) & 0x8000) != 0; // VK_SHIFT
                if (!altDown && !shiftDown) break;
                await Task.Delay(25);
            }
            Win32Interop.SendKeyCombo(Win32Interop.VK_CONTROL, 0x56);
        });
    }

    public void DeleteTextEntry(ClipboardTextEntry entry)
    {
        lock (_lock)
        {
            _textEntries.RemoveAll(t => t.Id == entry.Id);
        }
        SaveTextEntries();
        VaultChanged?.Invoke();
    }

    public void ClearAllText()
    {
        lock (_lock)
        {
            _textEntries.Clear();
        }
        _lastClipboardText = string.Empty;
        SaveTextEntries();
        VaultChanged?.Invoke();
    }

    private void LoadExistingTextEntries()
    {
        try
        {
            if (!File.Exists(_textHistoryPath)) return;
            string json = File.ReadAllText(_textHistoryPath);
            var loaded = JsonSerializer.Deserialize<List<ClipboardTextEntry>>(json);
            if (loaded is not null)
            {
                lock (_lock)
                {
                    _textEntries.Clear();
                    _textEntries.AddRange(loaded.Take(MaxStoredTextItems));
                }
            }
        }
        catch { }
    }

    private void SaveTextEntries()
    {
        try
        {
            List<ClipboardTextEntry> snapshot;
            lock (_lock)
            {
                snapshot = _textEntries.ToList();
            }
            string json = JsonSerializer.Serialize(snapshot);
            File.WriteAllText(_textHistoryPath, json);
        }
        catch { }
    }

    public static BitmapImage? LoadThumbnail(string filePath, int decodeWidth = 280)
    {
        try
        {
            if (!File.Exists(filePath)) return null;
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.DecodePixelWidth = decodeWidth;
            bi.UriSource = new Uri(filePath, UriKind.Absolute);
            bi.EndInit();
            bi.Freeze();
            return bi;
        }
        catch
        {
            return null;
        }
    }

    private static Bitmap CaptureFromScreen(int physicalX, int physicalY, int width, int height)
    {
        var bmp = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.CopyFromScreen(physicalX, physicalY, 0, 0, new System.Drawing.Size(width, height), CopyPixelOperation.SourceCopy);
        return bmp;
    }

    private void AddEntryAndPrune(SnipEntry entry)
    {
        List<SnipEntry> pruned = [];
        lock (_lock)
        {
            _entries.Insert(0, entry);
            while (_entries.Count > MaxStoredSnips)
            {
                var last = _entries[^1];
                _entries.RemoveAt(_entries.Count - 1);
                pruned.Add(last);
            }
        }

        foreach (var old in pruned)
        {
            try
            {
                if (File.Exists(old.FilePath)) File.Delete(old.FilePath);
            }
            catch { }
        }
    }

    private void LoadExistingEntries()
    {
        try
        {
            var files = Directory.GetFiles(_vaultDir, "*.png")
                .OrderByDescending(File.GetCreationTimeUtc)
                .Take(MaxStoredSnips);

            foreach (string file in files)
            {
                try
                {
                    var (w, h) = ReadPngDimensions(file);
                    bool isFull = Path.GetFileNameWithoutExtension(file).EndsWith("_full", StringComparison.OrdinalIgnoreCase);
                    _entries.Add(new SnipEntry
                    {
                        Id = Path.GetFileNameWithoutExtension(file),
                        FilePath = file,
                        CapturedUtc = File.GetCreationTimeUtc(file),
                        Width = w,
                        Height = h,
                        IsFullScreen = isFull
                    });
                }
                catch { }
            }
        }
        catch { }
    }

    internal static (int Width, int Height) ReadPngDimensions(string filePath)
    {
        Span<byte> header = stackalloc byte[24];
        using (var fs = File.OpenRead(filePath))
        {
            if (fs.Read(header) == 24 &&
                header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47 &&
                header[12] == (byte)'I' && header[13] == (byte)'H' && header[14] == (byte)'D' && header[15] == (byte)'R')
            {
                int w = (header[16] << 24) | (header[17] << 16) | (header[18] << 8) | header[19];
                int h = (header[20] << 24) | (header[21] << 16) | (header[22] << 8) | header[23];
                if (w > 0 && h > 0) return (w, h);
            }
        }

        using var img = Image.FromFile(filePath);
        return (img.Width, img.Height);
    }

    internal static string ComputeImageSignature(BitmapSource source)
    {
        BitmapSource bgra = source.Format == PixelFormats.Bgra32
            ? source
            : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);

        int width = bgra.PixelWidth;
        int height = bgra.PixelHeight;
        int stride = width * 4;
        byte[] rowBuf = new byte[stride];

        ulong hash = 14695981039346656037UL;
        const ulong prime = 1099511628211UL;

        int rowsToSample = Math.Min(8, height);
        int stepY = Math.Max(1, height / rowsToSample);

        for (int y = 0; y < height; y += stepY)
        {
            bgra.CopyPixels(new Int32Rect(0, y, width, 1), rowBuf, stride, 0);
            for (int x = 0; x + 2 < stride; x += 4)
            {
                hash ^= rowBuf[x];
                hash *= prime;
                hash ^= rowBuf[x + 1];
                hash *= prime;
                hash ^= rowBuf[x + 2];
                hash *= prime;
            }
        }

        return $"{width}x{height}:{hash:X16}";
    }

    private static bool CopyFileToClipboard(string filePath, out string signature)
    {
        signature = string.Empty;
        try
        {
            byte[] pngBytes = File.ReadAllBytes(filePath);
            var bi = new BitmapImage();
            using (var mem = new MemoryStream(pngBytes))
            {
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.StreamSource = mem;
                bi.EndInit();
                bi.Freeze();
            }

            signature = ComputeImageSignature(bi);
            bool copied = false;

            void SetOnSta()
            {
                int[] delays = [15, 25, 35, 50, 65, 80, 100, 120];
                for (int attempt = 0; attempt < delays.Length; attempt++)
                {
                    try
                    {
                        var data = new System.Windows.DataObject();
                        data.SetImage(bi);
                        data.SetData("PNG", new MemoryStream(pngBytes), autoConvert: false);
                        System.Windows.Clipboard.SetDataObject(data, copy: true);
                        copied = true;
                        return;
                    }
                    catch
                    {
                        Thread.Sleep(delays[attempt]);
                    }
                }
            }

            if (System.Windows.Application.Current?.Dispatcher is { } dispatcher)
            {
                if (dispatcher.CheckAccess()) SetOnSta();
                else dispatcher.Invoke(SetOnSta);
                return copied;
            }
            return false;
        }
        catch
        {
            return false;
        }
    }
}
