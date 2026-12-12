using System.Diagnostics;
using System.Runtime.InteropServices;
using SmoothSwipe.Native;

namespace SmoothSwipe.UI;

public enum RippleTone
{
    PureWater, // #FFFFFF, ToneIntensity = 0.00
    Cyan,      // #38E8FF — Snip / SnipVault / Capture
    Violet,    // #B78CFF — Ghost Mode / Focus Spotlight
    Mint       // #42F5B3 — Pin / Window Magic
}

/// <summary>
/// Single-initiation 1D cylindrical water wave PDE visual haptic overlay (512x512):
/// - Strictly ONE physical water tap initiation at t = 0 from WaterRipplePhysics (zero
///   analytical sine-wave packets, floating domes, or repeated center oscillations).
/// - Persistent Win32 layered HWND (WDA_EXCLUDEFROMCAPTURE) on a dedicated high-priority
///   render thread with DwmFlush vsync pacing and tight live active-box re-capture.
/// - Per-pixel Liquid Glass optical shader with Snell refraction, Cauchy RGB dispersion,
///   flat-baseline-subtracted studio specular glint, curvature caustics, WhiteBgContrast,
///   and opaque Lerp(origBg, shadedCol, activeMask) compositing (zero alpha-fade ghosting).
/// </summary>
public sealed class WaterRippleWindow
{
    internal const int SurfaceSize = WaterRipplePhysics.DefaultPatchSize; // 512
    private const int HalfSize = SurfaceSize / 2;                         // 256
    private const int PixelCount = SurfaceSize * SurfaceSize;
    private const double DurationMs = WaterRipplePhysics.DefaultDurationMs; // 850 ms

    // Pure optical water parameters (refraction-led, zero airbrush fog, zero dark-grey mud on white)
    private const float RefractionStrength = 18.5f;
    private const float ChromaticDispersion = 0.22f;
    private const float SpecularGlint = 0.85f;
    private const float WhiteBgContrast = 0.16f;
    private const float FresnelF0 = 0.025f;

    // Top-left studio key light L = normalize(-0.52, -0.58, 0.627)
    private static readonly float LightX;
    private static readonly float LightY;
    private static readonly float LightZ;

    // Blinn-Phong half vector H = normalize(L + (0, 0, 1))
    private static readonly float HalfVecX;
    private static readonly float HalfVecY;
    private static readonly float HalfVecZ;

    // Precomputed flat-surface specular baselines (high exponents only -> razor-thin water glint, zero milky fog)
    private static readonly float FlatSpecSharp;
    private static readonly float FlatSpecCore;

    // Precomputed 512x512 radial geometry tables
    private static readonly float[] DistTable = new float[PixelCount];
    private static readonly float[] RxTable = new float[PixelCount];
    private static readonly float[] RyTable = new float[PixelCount];

    static WaterRippleWindow()
    {
        float lLen = MathF.Sqrt(0.52f * 0.52f + 0.58f * 0.58f + 0.627f * 0.627f);
        LightX = -0.52f / lLen;
        LightY = -0.58f / lLen;
        LightZ = 0.627f / lLen;

        float hx = LightX;
        float hy = LightY;
        float hz = LightZ + 1.0f;
        float hLen = MathF.Sqrt(hx * hx + hy * hy + hz * hz);
        HalfVecX = hx / hLen;
        HalfVecY = hy / hLen;
        HalfVecZ = hz / hLen;

        FlatSpecSharp = MathF.Pow(HalfVecZ, 96.0f);
        FlatSpecCore = MathF.Pow(HalfVecZ, 240.0f);

        for (int y = 0; y < SurfaceSize; y++)
        {
            float dy = y - HalfSize;
            int row = y * SurfaceSize;
            for (int x = 0; x < SurfaceSize; x++)
            {
                float dx = x - HalfSize;
                float d = MathF.Sqrt(dx * dx + dy * dy);
                int idx = row + x;
                DistTable[idx] = d;
                if (d > 0.001f)
                {
                    float inv = 1.0f / d;
                    RxTable[idx] = dx * inv;
                    RyTable[idx] = dy * inv;
                }
            }
        }

        // Pre-bake the 1D cylindrical water wave PDE cache eagerly at startup
        _ = WaterRipplePhysics.Default;
    }

    private readonly object _lifecycleLock = new();
    private AutoResetEvent? _wakeEvent = new(false);
    private Thread? _renderThread;

    // Shared trigger state
    private int _generation;
    private int _pendingX;
    private int _pendingY;
    private int _pendingTone;
    private float _pendingDpiScale = 1.0f;
    private float _pendingDurationScale = 1.0f;
    private bool _pendingLiveRecapture = true;
    private Func<nint>? _pendingBehindHwndProvider;
    private volatile bool _disposed;

    // Resources strictly owned by _renderThread
    private nint _hwnd;
    private nint _outputDc;
    private nint _outputBitmap;
    private nint _outputOldBitmap;
    private nint _outputBits;
    private nint _captureDc;
    private nint _captureBitmap;
    private nint _captureOldBitmap;
    private nint _captureBits;
    private bool _isVisible;
    private bool _excludedFromCapture;
    private int _dstX;
    private int _dstY;

    public void TriggerAtCursor(
        RippleTone tone = RippleTone.PureWater,
        bool allowLiveRecapture = true,
        float durationScale = 1.0f,
        Func<nint>? behindHwndProvider = null,
        (int X, int Y)? screenPx = null)
    {
        if (_disposed) return;

        Win32Interop.POINT pt;
        if (screenPx is { } customPt)
        {
            pt = new Win32Interop.POINT { X = customPt.X, Y = customPt.Y };
        }
        else if (!Win32Interop.GetCursorPos(out pt))
        {
            return;
        }

        float dpiScale = Win32Interop.GetMonitorDpiScaleAtPoint(pt.X, pt.Y);

        lock (_lifecycleLock)
        {
            if (_disposed || _wakeEvent == null) return;

            if (_renderThread == null)
            {
                _renderThread = new Thread(RenderThreadMain)
                {
                    IsBackground = true,
                    Priority = ThreadPriority.AboveNormal,
                    Name = "SmoothSwipe.WaterWavePDE"
                };
                _renderThread.Start();
            }

            Volatile.Write(ref _pendingX, pt.X - HalfSize);
            Volatile.Write(ref _pendingY, pt.Y - HalfSize);
            Volatile.Write(ref _pendingTone, (int)tone);
            Volatile.Write(ref _pendingDpiScale, dpiScale);
            Volatile.Write(ref _pendingDurationScale, Math.Clamp(durationScale, 0.45f, 1.5f));
            _pendingLiveRecapture = allowLiveRecapture;
            _pendingBehindHwndProvider = behindHwndProvider;
            Interlocked.Increment(ref _generation);
            _wakeEvent.Set();
        }
    }

    public void Close()
    {
        Thread? thread;
        lock (_lifecycleLock)
        {
            if (_disposed) return;
            _disposed = true;
            Interlocked.Increment(ref _generation);
            _wakeEvent?.Set();
            thread = _renderThread;
            if (thread == null)
            {
                _wakeEvent?.Dispose();
                _wakeEvent = null;
            }
        }

        if (thread != null && thread.IsAlive)
        {
            _ = thread.Join(400);
        }

        lock (_lifecycleLock)
        {
            if (_renderThread == null || !_renderThread.IsAlive)
            {
                _wakeEvent?.Dispose();
                _wakeEvent = null;
            }
        }
    }

    private void RenderThreadMain()
    {
        try
        {
            while (!_disposed)
            {
                AutoResetEvent? wake;
                lock (_lifecycleLock)
                {
                    wake = _wakeEvent;
                }
                if (wake == null) break;

                try
                {
                    wake.WaitOne(50);
                }
                catch (ObjectDisposedException)
                {
                    break;
                }

                DrainWin32Messages();
                if (_disposed) break;

                int gen = Volatile.Read(ref _generation);
                if (gen == 0) continue;

                int dstX = Volatile.Read(ref _pendingX);
                int dstY = Volatile.Read(ref _pendingY);
                var tone = (RippleTone)Volatile.Read(ref _pendingTone);
                float dpiScale = Volatile.Read(ref _pendingDpiScale);
                float durationScale = Volatile.Read(ref _pendingDurationScale);
                bool liveRecapture = _pendingLiveRecapture;
                Func<nint>? behindProvider = _pendingBehindHwndProvider;

                PlayAnimation(gen, dstX, dstY, tone, dpiScale, durationScale, liveRecapture, behindProvider);

                if (Volatile.Read(ref _generation) == gen)
                {
                    _ = Interlocked.CompareExchange(ref _generation, 0, gen);
                }
            }
        }
        finally
        {
            CleanupOwnedResources();
        }
    }

    private void PlayAnimation(
        int gen,
        int dstX,
        int dstY,
        RippleTone tone,
        float dpiScale,
        float durationScale,
        bool allowLiveRecapture,
        Func<nint>? behindHwndProvider)
    {
        EnsureOverlayAndSurfaces();
        if (_hwnd == 0 || _outputBits == 0 || _captureBits == 0)
            return;

        if (_isVisible && !_excludedFromCapture)
        {
            Win32Interop.ShowWindow(_hwnd, Win32Interop.SW_HIDE);
            _isVisible = false;
            _ = Win32Interop.DwmFlush();
        }

        if (!CapturePatchFast(dstX, dstY, HalfSize))
            return;

        _dstX = dstX;
        _dstY = dstY;
        float effectiveScale = float.IsFinite(dpiScale) ? Math.Clamp(dpiScale, 1.0f, 1.55f) : 1.0f;
        double effectiveDurationMs = DurationMs * durationScale;

        nint ResolveInsertAfter()
        {
            if (behindHwndProvider != null)
            {
                try
                {
                    nint h = behindHwndProvider();
                    if (h != 0 && Win32Interop.IsWindow(h) && Win32Interop.IsWindowVisible(h))
                        return h;
                }
                catch { }
            }
            return Win32Interop.HWND_TOPMOST;
        }

        var watch = Stopwatch.StartNew();
        RenderAndPresent(0.01, tone, dpiScale);
        nint lastInsertAfter = ResolveInsertAfter();
        Win32Interop.SetWindowPos(
            _hwnd,
            lastInsertAfter,
            _dstX,
            _dstY,
            SurfaceSize,
            SurfaceSize,
            Win32Interop.SWP_NOACTIVATE | Win32Interop.SWP_SHOWWINDOW);
        _isVisible = true;

        int frameIndex = 0;
        Span<WaterRipplePhysics.RadialSample> probeLut = stackalloc WaterRipplePhysics.RadialSample[WaterRipplePhysics.GridSize];
        while (!_disposed && Volatile.Read(ref _generation) == gen)
        {
            DrainWin32Messages();

            double beforeFlush = watch.Elapsed.TotalMilliseconds;
            int hr = Win32Interop.DwmFlush();
            double afterFlush = watch.Elapsed.TotalMilliseconds;

            if (hr != 0 || (afterFlush - beforeFlush) < 1.0)
            {
                Thread.Sleep(8);
            }

            if (_disposed || Volatile.Read(ref _generation) != gen)
                return;

            double elapsedMs = watch.Elapsed.TotalMilliseconds;
            double t = elapsedMs / effectiveDurationMs;
            if (t >= 1.0)
                break;

            frameIndex++;

            // Tuck behind newly opened SmoothSwipe popups/overlays so popup UI stays 100% sharp
            if (behindHwndProvider != null && frameIndex <= 12)
            {
                nint desiredAfter = ResolveInsertAfter();
                if (desiredAfter != Win32Interop.HWND_TOPMOST && desiredAfter != lastInsertAfter)
                {
                    lastInsertAfter = desiredAfter;
                    Win32Interop.SetWindowPos(
                        _hwnd,
                        desiredAfter,
                        0,
                        0,
                        0,
                        0,
                        Win32Interop.SWP_NOMOVE | Win32Interop.SWP_NOSIZE | Win32Interop.SWP_NOACTIVATE);
                }
            }

            // Continuous 60 Hz live background sync when running above normal apps (GhostMode, Pin, etc.)
            if (allowLiveRecapture && _excludedFromCapture && (frameIndex & 1) == 0)
            {
                WaterRipplePhysics.Default.SampleFrameLut(t, probeLut, out _, out float simMaxR);
                int livePad = Math.Clamp((int)MathF.Ceiling(simMaxR * effectiveScale) + 12, 64, HalfSize);
                _ = CapturePatchFast(_dstX, _dstY, livePad);
            }

            RenderAndPresent(t, tone, dpiScale);
        }

        if (!_disposed && Volatile.Read(ref _generation) == gen && _isVisible)
        {
            Win32Interop.ShowWindow(_hwnd, Win32Interop.SW_HIDE);
            _isVisible = false;
        }
    }

    private unsafe bool CapturePatchFast(int left, int top, int boxPad)
    {
        // Clamp capture strictly to the single monitor containing the ripple center
        // so straddling mixed-DPI monitor boundaries never pulls mismatched-scale pixels.
        var centerPt = new Win32Interop.POINT { X = left + HalfSize, Y = top + HalfSize };
        nint hMon = Win32Interop.MonitorFromPoint(centerPt, Win32Interop.MONITOR_DEFAULTTONEAREST);
        var mi = new Win32Interop.MONITORINFO { cbSize = Marshal.SizeOf<Win32Interop.MONITORINFO>() };
        var bounds = (hMon != 0 && Win32Interop.GetMonitorInfo(hMon, ref mi))
            ? mi.rcMonitor
            : Win32Interop.GetVirtualScreenRect();

        int vLeft = bounds.Left;
        int vTop = bounds.Top;
        int vRight = bounds.Right;
        int vBottom = bounds.Bottom;

        if (vRight <= vLeft || vBottom <= vTop)
            return false;

        int clampedPad = Math.Clamp(boxPad, 32, HalfSize);
        int boxMin = HalfSize - clampedPad;
        int boxMax = HalfSize + clampedPad;

        int reqLeft = left + boxMin;
        int reqTop = top + boxMin;
        int reqRight = left + boxMax;
        int reqBottom = top + boxMax;

        int srcLeft = Math.Max(reqLeft, vLeft);
        int srcTop = Math.Max(reqTop, vTop);
        int srcRight = Math.Min(reqRight, vRight);
        int srcBottom = Math.Min(reqBottom, vBottom);

        if (srcRight <= srcLeft || srcBottom <= srcTop)
            return false;

        int dstOffsetX = srcLeft - left;
        int dstOffsetY = srcTop - top;
        int copyW = srcRight - srcLeft;
        int copyH = srcBottom - srcTop;

        nint screenDc = Win32Interop.GetDC(0);
        if (screenDc == 0)
            return false;

        bool ok;
        try
        {
            ok = Win32Interop.BitBlt(
                _captureDc,
                dstOffsetX,
                dstOffsetY,
                copyW,
                copyH,
                screenDc,
                srcLeft,
                srcTop,
                Win32Interop.SRCCOPY);
        }
        finally
        {
            _ = Win32Interop.ReleaseDC(0, screenDc);
        }

        if (!ok)
            return false;

        if (clampedPad == HalfSize && (dstOffsetX > 0 || dstOffsetY > 0 || copyW < SurfaceSize || copyH < SurfaceSize))
        {
            ClampCaptureEdges(
                (int*)_captureBits,
                SurfaceSize,
                dstOffsetX,
                dstOffsetY,
                dstOffsetX + copyW - 1,
                dstOffsetY + copyH - 1);
        }

        return true;
    }

    internal static unsafe void ClampCaptureEdges(int[] pixels, int size, int validMinX, int validMinY, int validMaxX, int validMaxY)
    {
        fixed (int* p = pixels)
        {
            ClampCaptureEdges(p, size, validMinX, validMinY, validMaxX, validMaxY);
        }
    }

    internal static unsafe void ClampCaptureEdges(int* pixels, int size, int validMinX, int validMinY, int validMaxX, int validMaxY)
    {
        if (pixels == null || size <= 0)
            return;

        validMinX = Math.Clamp(validMinX, 0, size - 1);
        validMaxX = Math.Clamp(validMaxX, validMinX, size - 1);
        validMinY = Math.Clamp(validMinY, 0, size - 1);
        validMaxY = Math.Clamp(validMaxY, validMinY, size - 1);

        if (validMinX > 0 || validMaxX < size - 1)
        {
            for (int y = validMinY; y <= validMaxY; y++)
            {
                int row = y * size;
                if (validMinX > 0)
                {
                    int leftPx = pixels[row + validMinX];
                    for (int x = 0; x < validMinX; x++)
                        pixels[row + x] = leftPx;
                }
                if (validMaxX < size - 1)
                {
                    int rightPx = pixels[row + validMaxX];
                    for (int x = validMaxX + 1; x < size; x++)
                        pixels[row + x] = rightPx;
                }
            }
        }

        int rowBytes = size * sizeof(int);
        int* topSrc = pixels + validMinY * size;
        for (int y = 0; y < validMinY; y++)
        {
            Buffer.MemoryCopy(topSrc, pixels + y * size, rowBytes, rowBytes);
        }

        int* botSrc = pixels + validMaxY * size;
        for (int y = validMaxY + 1; y < size; y++)
        {
            Buffer.MemoryCopy(botSrc, pixels + y * size, rowBytes, rowBytes);
        }
    }

    private unsafe void RenderAndPresent(double t, RippleTone tone, float dpiScale)
    {
        if (_hwnd == 0 || _outputBits == 0 || _captureBits == 0)
            return;

        RenderRippleBuffer(t, tone, (int*)_captureBits, (uint*)_outputBits, dpiScale);

        var ptDst = new Win32Interop.POINT { X = _dstX, Y = _dstY };
        var size = new Win32Interop.SIZE { cx = SurfaceSize, cy = SurfaceSize };
        var ptSrc = new Win32Interop.POINT { X = 0, Y = 0 };
        var blend = new Win32Interop.BLENDFUNCTION
        {
            BlendOp = Win32Interop.AC_SRC_OVER,
            BlendFlags = 0,
            SourceConstantAlpha = 255,
            AlphaFormat = Win32Interop.AC_SRC_ALPHA
        };

        var info = new Win32Interop.UPDATELAYEREDWINDOWINFO
        {
            cbSize = Marshal.SizeOf<Win32Interop.UPDATELAYEREDWINDOWINFO>(),
            hdcDst = 0,
            pptDst = (nint)(&ptDst),
            psize = (nint)(&size),
            hdcSrc = _outputDc,
            pptSrc = (nint)(&ptSrc),
            crKey = 0,
            pblend = (nint)(&blend),
            dwFlags = Win32Interop.ULW_ALPHA,
            prcDirty = 0
        };

        _ = Win32Interop.UpdateLayeredWindowIndirect(_hwnd, ref info);
    }

    internal static unsafe void RenderRippleBuffer(double t, RippleTone tone, int[] srcPixels, uint[] dst, float dpiScale = 1.0f)
    {
        fixed (int* pSrc = srcPixels)
        fixed (uint* pDst = dst)
        {
            RenderRippleBuffer(t, tone, pSrc, pDst, dpiScale);
        }
    }

    internal static unsafe void RenderRippleBuffer(double t, RippleTone tone, int* srcPixels, uint* dst, float dpiScale = 1.0f)
    {
        new Span<uint>(dst, PixelCount).Clear();

        if (double.IsNaN(t) || t < 0.0 || t >= 0.999)
            return;

        // 1. Temporally interpolate pre-baked 120 fps PDE cache into stackalloc 288-bin LUT
        Span<WaterRipplePhysics.RadialSample> radialLut = stackalloc WaterRipplePhysics.RadialSample[WaterRipplePhysics.GridSize];
        WaterRipplePhysics.Default.SampleFrameLut(t, radialLut, out float simMinR, out float simMaxR);
        if (simMaxR <= 0.0f)
            return;

        // Consistent physical size on HiDPI displays while staying strictly inside the 512x512 circle
        float effectiveScale = float.IsFinite(dpiScale) ? Math.Clamp(dpiScale, 1.0f, 1.55f) : 1.0f;
        float invScale = 1.0f / effectiveScale;
        const float maxCircleRadius = HalfSize - 4.0f;                                   // 252 px
        const float edgeFadeStartPx = WaterRipplePhysics.DefaultEdgeFadeStart * HalfSize; // 194.56 px

        float activeMinR = MathF.Max(0.0f, simMinR * effectiveScale);
        float activeMaxR = MathF.Min(maxCircleRadius, simMaxR * effectiveScale);
        if (activeMaxR <= activeMinR)
            return;

        int activeCeil = (int)MathF.Ceiling(activeMaxR) + 1;
        int minY = Math.Max(1, HalfSize - activeCeil);
        int maxY = Math.Min(SurfaceSize - 2, HalfSize + activeCeil);
        int minX = Math.Max(1, HalfSize - activeCeil);
        int maxX = Math.Min(SurfaceSize - 2, HalfSize + activeCeil);

        // Restrained gesture tone (PureWater has ToneIntensity = 0; Cyan/Violet/Mint strictly on caustic glint)
        (float toneR, float toneG, float toneB, float toneIntensity) = tone switch
        {
            RippleTone.Cyan => (56.0f, 232.0f, 255.0f, 0.12f),   // #38E8FF
            RippleTone.Violet => (183.0f, 140.0f, 255.0f, 0.12f), // #B78CFF
            RippleTone.Mint => (66.0f, 245.0f, 179.0f, 0.12f),    // #42F5B3
            _ => (255.0f, 255.0f, 255.0f, 0.0f)                   // Pure Water (#FFFFFF)
        };

        const float invDr = 1.0f / WaterRipplePhysics.Dr;
        const int maxBin = WaterRipplePhysics.GridSize - 2;
        const float dispFactor = ChromaticDispersion * 0.24f;
        const float refrNormScale = RefractionStrength * 2.15f;
        const float refrSlopeScale = RefractionStrength * 0.35f;

        for (int y = minY; y <= maxY; y++)
        {
            int row = y * SurfaceSize;
            for (int x = minX; x <= maxX; x++)
            {
                int idx = row + x;
                float dist = DistTable[idx];
                if (dist > activeMaxR || dist < activeMinR)
                    continue;

                // 2. Linearly interpolate (h, dhdr, curv) at bin = dist / dr
                float lookupDist = dist * invScale;
                float binF = lookupDist * invDr;
                int b0 = (int)binF;
                if ((uint)b0 > (uint)maxBin)
                    continue;
                float bf = binF - b0;

                WaterRipplePhysics.RadialSample s0 = radialLut[b0];
                WaterRipplePhysics.RadialSample s1 = radialLut[b0 + 1];
                float h = s0.H + (s1.H - s0.H) * bf;
                float dhdr = s0.DhDr + (s1.DhDr - s0.DhDr) * bf;
                float curv = s0.Curv + (s1.Curv - s0.Curv) * bf;

                // Enforce physical circular edge fade when dpiScale > 1.0 so borders stay strictly 0
                if (effectiveScale > 1.001f && dist > edgeFadeStartPx)
                {
                    float pw = 1.0f - WaterRipplePhysics.SmootherStep(edgeFadeStartPx, maxCircleRadius, dist);
                    h *= pw;
                    dhdr *= pw;
                    curv *= pw;
                }

                // 3. Flat Screen Perfection: strictly alpha = 0 for untouched flat pixels
                //    (optical distortion depends on slope dhdr and curvature curv; a flat settled center is invisible)
                float absDhdr = MathF.Abs(dhdr);
                float absCurv = MathF.Abs(curv);
                if (absDhdr < 0.0002f && absCurv < 0.00018f)
                    continue;

                float rx = RxTable[idx];
                float ry = RyTable[idx];

                // 4. 3D Surface Normal: N = Normalize(-dhdr * rx * 2.65, -dhdr * ry * 2.65, 1.0)
                float nx = -dhdr * rx * 2.65f;
                float ny = -dhdr * ry * 2.65f;
                float invNLen = 1.0f / MathF.Sqrt(nx * nx + ny * ny + 1.0f);
                nx *= invNLen;
                ny *= invNLen;
                float nz = invNLen;

                // 5. Snell Refraction + Cauchy RGB Dispersion
                float shiftX = nx * refrNormScale + (dhdr * rx) * refrSlopeScale;
                float shiftY = ny * refrNormScale + (dhdr * ry) * refrSlopeScale;
                float shiftMag = MathF.Sqrt(shiftX * shiftX + shiftY * shiftY);

                float r, g, b;
                if (shiftMag * dispFactor < 0.08f)
                {
                    SampleRgb(srcPixels, x + shiftX, y + shiftY, out r, out g, out b);
                }
                else
                {
                    float rScale = 1.0f + dispFactor;
                    float bScale = 1.0f - dispFactor;
                    r = SampleChannel(srcPixels, x + shiftX * rScale, y + shiftY * rScale, 16);
                    g = SampleChannel(srcPixels, x + shiftX, y + shiftY, 8);
                    b = SampleChannel(srcPixels, x + shiftX * bScale, y + shiftY * bScale, 0);
                }

                // 6. Pure Optical Water Lighting (refraction-led, zero airbrush fog, zero dark-grey mud on white)
                float nDotL = nx * LightX + ny * LightY + nz * LightZ;
                float diffuseDelta = nDotL - LightZ;

                float nDotH = MathF.Max(0.0f, nx * HalfVecX + ny * HalfVecY + nz * HalfVecZ);
                float specSharp = MathF.Max(0.0f, MathF.Pow(nDotH, 96.0f) - FlatSpecSharp);
                float specCore = MathF.Max(0.0f, MathF.Pow(nDotH, 240.0f) - FlatSpecCore);

                float oneMinusNz = 1.0f - nz;
                float om2 = oneMinusNz * oneMinusNz;
                float fresnelDelta = (1.0f - FresnelF0) * (om2 * om2 * oneMinusNz);

                // Curvature caustics (-curv * 18): subtle light focusing on crests, whisper-soft trough contrast
                float causticRaw = Math.Clamp(-curv * 18.0f, -0.40f, 0.90f);
                float causticCrest = MathF.Max(0.0f, causticRaw);
                float causticTrough = MathF.Max(0.0f, -causticRaw);

                // Screen-adaptive contrast:
                // - On #FFFFFF white screens: at most 5-7% delicate meniscus contrast (shadeMult >= 0.93f, NEVER grey mud!)
                // - On #121212 dark screens: attenuated specular so dark apps stay sleek with only a crisp hairline glint
                float bgLuma = (r * 0.299f + g * 0.587f + b * 0.114f) * (1.0f / 255.0f);
                float slopeDark = MathF.Max(0.0f, -diffuseDelta) * (WhiteBgContrast * bgLuma);
                float troughDark = causticTrough * (0.35f * WhiteBgContrast * bgLuma);
                float shadeMult = Math.Clamp(1.0f - slopeDark - troughDark, 0.93f, 1.0f);

                r *= shadeMult;
                g *= shadeMult;
                b *= shadeMult;

                float darkAdapt = 0.60f + 0.40f * bgLuma;
                float specStrength = (specSharp * 155.0f + specCore * 310.0f + fresnelDelta * 95.0f) * SpecularGlint * darkAdapt;
                float causticBoost = (causticCrest * 18.0f + MathF.Max(0.0f, diffuseDelta) * 14.0f) * darkAdapt;

                float toneAddR = specStrength + causticBoost;
                float toneAddG = specStrength + causticBoost;
                float toneAddB = specStrength + causticBoost;
                if (toneIntensity > 0.001f)
                {
                    float crestTone = (causticCrest * 0.65f + specSharp * 0.50f) * toneIntensity;
                    float tMix = Math.Clamp(crestTone, 0.0f, 0.30f);
                    toneAddR = toneAddR * (1.0f - tMix) + (toneR * 0.35f) * tMix;
                    toneAddG = toneAddG * (1.0f - tMix) + (toneG * 0.35f) * tMix;
                    toneAddB = toneAddB * (1.0f - tMix) + (toneB * 0.35f) * tMix;
                }

                float shadedR = Math.Clamp(r + toneAddR, 0.0f, 255.0f);
                float shadedG = Math.Clamp(g + toneAddG, 0.0f, 255.0f);
                float shadedB = Math.Clamp(b + toneAddB, 0.0f, 255.0f);

                // 7. Zero Alpha-Fade Ghosting + Seamless Realistic Disappearance:
                //    Blend smoothly into original background pixel as optical energy fades,
                //    then write strictly opaque premultiplied BGRA (alpha = 255).
                float energyMetric = MathF.Max(absDhdr * 1.45f, absCurv * 4.5f);
                float activeMask = WaterRipplePhysics.SmootherStep(0.0002f, 0.014f, energyMetric);
                if (activeMask <= 0.001f)
                    continue;

                int origPx = srcPixels[idx];
                float origR = (origPx >> 16) & 0xFF;
                float origG = (origPx >> 8) & 0xFF;
                float origB = origPx & 0xFF;

                byte outR = (byte)Math.Clamp((int)(origR + (shadedR - origR) * activeMask + 0.5f), 0, 255);
                byte outG = (byte)Math.Clamp((int)(origG + (shadedG - origG) * activeMask + 0.5f), 0, 255);
                byte outB = (byte)Math.Clamp((int)(origB + (shadedB - origB) * activeMask + 0.5f), 0, 255);

                dst[idx] = 0xFF000000u | ((uint)outR << 16) | ((uint)outG << 8) | outB;
            }
        }
    }

    private static unsafe void SampleRgb(int* srcPixels, float sx, float sy, out float r, out float g, out float b)
    {
        float cx = Math.Clamp(sx, 0.0f, SurfaceSize - 1.001f);
        float cy = Math.Clamp(sy, 0.0f, SurfaceSize - 1.001f);
        int x0 = (int)cx;
        int y0 = (int)cy;
        float fx = cx - x0;
        float fy = cy - y0;

        int idx00 = y0 * SurfaceSize + x0;
        int p00 = srcPixels[idx00];
        int p10 = srcPixels[idx00 + 1];
        int p01 = srcPixels[idx00 + SurfaceSize];
        int p11 = srcPixels[idx00 + SurfaceSize + 1];

        float rTop = ((p00 >> 16) & 0xFF) + (((p10 >> 16) & 0xFF) - ((p00 >> 16) & 0xFF)) * fx;
        float rBot = ((p01 >> 16) & 0xFF) + (((p11 >> 16) & 0xFF) - ((p01 >> 16) & 0xFF)) * fx;
        r = rTop + (rBot - rTop) * fy;

        float gTop = ((p00 >> 8) & 0xFF) + (((p10 >> 8) & 0xFF) - ((p00 >> 8) & 0xFF)) * fx;
        float gBot = ((p01 >> 8) & 0xFF) + (((p11 >> 8) & 0xFF) - ((p01 >> 8) & 0xFF)) * fx;
        g = gTop + (gBot - gTop) * fy;

        float bTop = (p00 & 0xFF) + ((p10 & 0xFF) - (p00 & 0xFF)) * fx;
        float bBot = (p01 & 0xFF) + ((p11 & 0xFF) - (p01 & 0xFF)) * fx;
        b = bTop + (bBot - bTop) * fy;
    }

    private static unsafe float SampleChannel(int* srcPixels, float sx, float sy, int shift)
    {
        float cx = Math.Clamp(sx, 0.0f, SurfaceSize - 1.001f);
        float cy = Math.Clamp(sy, 0.0f, SurfaceSize - 1.001f);
        int x0 = (int)cx;
        int y0 = (int)cy;
        float fx = cx - x0;
        float fy = cy - y0;

        int idx00 = y0 * SurfaceSize + x0;
        float c00 = (srcPixels[idx00] >> shift) & 0xFF;
        float c10 = (srcPixels[idx00 + 1] >> shift) & 0xFF;
        float c01 = (srcPixels[idx00 + SurfaceSize] >> shift) & 0xFF;
        float c11 = (srcPixels[idx00 + SurfaceSize + 1] >> shift) & 0xFF;

        float top = c00 + (c10 - c00) * fx;
        float bot = c01 + (c11 - c01) * fx;
        return top + (bot - top) * fy;
    }

    private void EnsureOverlayAndSurfaces()
    {
        if (_hwnd == 0 || !Win32Interop.IsWindow(_hwnd))
        {
            const int exStyle =
                Win32Interop.WS_EX_LAYERED |
                Win32Interop.WS_EX_TRANSPARENT |
                Win32Interop.WS_EX_TOOLWINDOW |
                Win32Interop.WS_EX_NOACTIVATE |
                Win32Interop.WS_EX_TOPMOST;

            _hwnd = Win32Interop.CreateWindowEx(
                exStyle,
                "Static",
                "SmoothSwipeWaterRipple",
                Win32Interop.WS_POPUP,
                0,
                0,
                SurfaceSize,
                SurfaceSize,
                0,
                0,
                Win32Interop.GetModuleHandle(null),
                0);
            _isVisible = false;
            _excludedFromCapture = _hwnd != 0 && Win32Interop.SetWindowDisplayAffinity(_hwnd, Win32Interop.WDA_EXCLUDEFROMCAPTURE);
        }

        if (_outputBitmap == 0)
        {
            CreateDibSurface(out _outputDc, out _outputBitmap, out _outputOldBitmap, out _outputBits);
        }

        if (_captureBitmap == 0)
        {
            CreateDibSurface(out _captureDc, out _captureBitmap, out _captureOldBitmap, out _captureBits);
        }
    }

    private static void CreateDibSurface(out nint dc, out nint bitmap, out nint oldBitmap, out nint bits)
    {
        dc = Win32Interop.CreateCompatibleDC(0);
        var bmi = new Win32Interop.BITMAPINFO
        {
            bmiHeader = new Win32Interop.BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<Win32Interop.BITMAPINFOHEADER>(),
                biWidth = SurfaceSize,
                biHeight = -SurfaceSize, // top-down DIB
                biPlanes = 1,
                biBitCount = 32,
                biCompression = Win32Interop.BI_RGB
            }
        };

        bitmap = Win32Interop.CreateDIBSection(dc, ref bmi, Win32Interop.DIB_RGB_COLORS, out bits, 0, 0);
        oldBitmap = Win32Interop.SelectObject(dc, bitmap);
    }

    private static void DrainWin32Messages()
    {
        while (Win32Interop.PeekMessage(out var msg, 0, 0, 0, Win32Interop.PM_REMOVE))
        {
            _ = Win32Interop.TranslateMessage(ref msg);
            _ = Win32Interop.DispatchMessage(ref msg);
        }
    }

    private void CleanupOwnedResources()
    {
        if (_hwnd != 0 && Win32Interop.IsWindow(_hwnd))
        {
            Win32Interop.DestroyWindow(_hwnd);
        }
        _hwnd = 0;
        _isVisible = false;
        _excludedFromCapture = false;

        DisposeDibSurface(ref _outputDc, ref _outputBitmap, ref _outputOldBitmap, ref _outputBits);
        DisposeDibSurface(ref _captureDc, ref _captureBitmap, ref _captureOldBitmap, ref _captureBits);
    }

    private static void DisposeDibSurface(ref nint dc, ref nint bitmap, ref nint oldBitmap, ref nint bits)
    {
        if (dc != 0 && oldBitmap != 0)
        {
            Win32Interop.SelectObject(dc, oldBitmap);
            oldBitmap = 0;
        }
        if (bitmap != 0)
        {
            Win32Interop.DeleteObject(bitmap);
            bitmap = 0;
        }
        if (dc != 0)
        {
            Win32Interop.DeleteDC(dc);
            dc = 0;
        }
        bits = 0;
    }
}
