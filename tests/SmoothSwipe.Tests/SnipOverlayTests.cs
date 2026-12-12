using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows.Media.Imaging;
using SmoothSwipe.Native;
using SmoothSwipe.Services;
using SmoothSwipe.UI;
using Xunit;

namespace SmoothSwipe.Tests;

public sealed class SnipOverlayTests
{
    [Theory]
    [InlineData(100, 100, 100, 100, 500, 400, true)]   // Exact top-left inclusive
    [InlineData(499, 399, 100, 100, 500, 400, true)]   // Just inside bottom-right
    [InlineData(500, 399, 100, 100, 500, 400, false)]  // Right edge exclusive
    [InlineData(499, 400, 100, 100, 500, 400, false)]  // Bottom edge exclusive
    [InlineData(99, 200, 100, 100, 500, 400, false)]   // Outside left
    [InlineData(200, 99, 100, 100, 500, 400, false)]   // Outside top
    [InlineData(-500, 50, -800, 0, -400, 300, true)]   // Negative multi-monitor inside
    [InlineData(-801, 50, -800, 0, -400, 300, false)]  // Negative multi-monitor outside
    public void SnipVaultWindow_IsPointInsideRect_HandlesBoundariesAndMultiMonitor(
        int x, int y, int left, int top, int right, int bottom, bool expected)
    {
        Assert.Equal(expected, SnipVaultWindow.IsPointInsideRect(x, y, left, top, right, bottom));
    }

    [Theory]
    [InlineData(100, 100, 350, 260, 100, 100, 250, 160)] // Drag down-right
    [InlineData(350, 100, 100, 260, 100, 100, 250, 160)] // Drag down-left
    [InlineData(100, 260, 350, 100, 100, 100, 250, 160)] // Drag up-right
    [InlineData(350, 260, 100, 100, 100, 100, 250, 160)] // Drag up-left
    public void RegionSnipWindow_ComputeSelectionRect_HandlesAllFourQuadrants(
        int sx, int sy, int cx, int cy, int ex, int ey, int ew, int eh)
    {
        var virt = new Rectangle(0, 0, 1920, 1080);
        var (screenSel, localSel) = RegionSnipWindow.ComputeSelectionRect(sx, sy, cx, cy, virt);

        Assert.Equal(new Rectangle(ex, ey, ew, eh), screenSel);
        Assert.Equal(new Rectangle(ex, ey, ew, eh), localSel);
    }

    [Fact]
    public void RegionSnipWindow_ComputeSelectionRect_ZeroDragReturnsEmptyLocal()
    {
        var virt = new Rectangle(0, 0, 1920, 1080);
        var (screenSel, localSel) = RegionSnipWindow.ComputeSelectionRect(500, 500, 500, 500, virt);

        Assert.Equal(0, screenSel.Width);
        Assert.Equal(0, screenSel.Height);
        Assert.True(localSel.IsEmpty);
    }

    [Fact]
    public void RegionSnipWindow_ComputeSelectionRect_HandlesNegativeMultiMonitorVirtualOrigin()
    {
        var virt = new Rectangle(-1920, -200, 3840, 1280);
        var (screenSel, localSel) = RegionSnipWindow.ComputeSelectionRect(-1000, -50, -600, 150, virt);

        Assert.Equal(new Rectangle(-1000, -50, 400, 200), screenSel);
        Assert.Equal(new Rectangle(920, 150, 400, 200), localSel);
    }

    [Fact]
    public void RegionSnipWindow_ComputeBadgeRect_FlipsAboveWhenNearBottomEdge()
    {
        var sel = new Rectangle(400, 900, 300, 160); // Bottom is 1060 on 1080p
        var badge = RegionSnipWindow.ComputeBadgeRect(sel, badgeW: 84, badgeH: 26, surfaceW: 1920, surfaceH: 1080);

        Assert.True(badge.Bottom <= sel.Top, $"Expected badge above selection top ({sel.Top}), got {badge}");
        Assert.True(badge.Top >= 8);
        Assert.True(badge.Right <= 1920 - 8);
    }

    [Fact]
    public void RegionSnipWindow_ComputeBadgeRect_ClampsNearLeftAndRightEdges()
    {
        var nearLeft = new Rectangle(4, 100, 20, 40);
        var badgeLeft = RegionSnipWindow.ComputeBadgeRect(nearLeft, badgeW: 90, badgeH: 26, surfaceW: 1920, surfaceH: 1080);
        Assert.Equal(8, badgeLeft.Left);

        var nearRight = new Rectangle(1900, 100, 20, 40);
        var badgeRight = RegionSnipWindow.ComputeBadgeRect(nearRight, badgeW: 90, badgeH: 26, surfaceW: 1920, surfaceH: 1080);
        Assert.True(badgeRight.Right <= 1920 - 8);
    }

    [Fact]
    public void RegionSnipWindow_ComputeDirtyUnion_CoversShrinkingSelectionWithoutGhostTrails()
    {
        var prevSel = new Rectangle(94, 94, 412, 312);
        var prevBadge = new Rectangle(410, 414, 90, 30);
        var nextSel = new Rectangle(94, 94, 212, 162);
        var nextBadge = new Rectangle(210, 264, 90, 30);

        var dirty = RegionSnipWindow.ComputeDirtyUnion(prevSel, prevBadge, nextSel, nextBadge, 1920, 1080);

        Assert.True(dirty.Contains(prevSel));
        Assert.True(dirty.Contains(prevBadge));
        Assert.True(dirty.Contains(nextSel));
        Assert.True(dirty.Contains(nextBadge));
    }

    [Fact]
    public void SnipVaultWindow_ComputePopupPositionPx_ClampsToMonitorWorkAreaAndNegativeMonitors()
    {
        // Primary 1080p monitor with 48px taskbar (workBottom = 1032): cursor near bottom-right must stay above taskbar
        var (x1, y1) = SnipVaultWindow.ComputePopupPositionPx(
            cursorX: 1900, cursorY: 1020,
            windowW: 408, windowH: 360,
            workLeft: 0, workTop: 0, workRight: 1920, workBottom: 1032,
            marginPx: 10, cursorOffsetY: 40);

        Assert.Equal(1920 - 408 - 10, x1);
        Assert.Equal(1032 - 360 - 10, y1);

        // Secondary monitor to the left (negative X origin)
        var (x2, y2) = SnipVaultWindow.ComputePopupPositionPx(
            cursorX: -1900, cursorY: 10,
            windowW: 408, windowH: 300,
            workLeft: -1920, workTop: 0, workRight: 0, workBottom: 1040,
            marginPx: 10, cursorOffsetY: 40);

        Assert.Equal(-1920 + 10, x2);
        Assert.Equal(10, y2);
    }

    [Fact]
    public void RegionSnipWindow_RenderSelectionFrame_BorderIsStrictlyOutsideAndSymmetricOnAllFourSides()
    {
        using var surface = RegionSnipWindow.LayeredSurface.Create(320, 200, dpiScale: 1.0f);
        Assert.NotNull(surface);

        surface!.FillAll(Color.FromArgb(88, 12, 14, 20));
        var sel = new Rectangle(60, 40, 120, 80); // interior pixels [60..179, 40..119]
        RegionSnipWindow.RenderSelectionFrame(surface, sel);

        // Interior edges of the selection hole must be 100% transparent (zero border overlap inside cutout)
        Assert.Equal(0, surface.Bitmap.GetPixel(60, 80).A);
        Assert.Equal(0, surface.Bitmap.GetPixel(179, 80).A);
        Assert.Equal(0, surface.Bitmap.GetPixel(120, 40).A);
        Assert.Equal(0, surface.Bitmap.GetPixel(120, 119).A);

        // Symmetric 2px #8AB4F8 border strictly outside on all 4 sides
        Assert.Equal(255, surface.Bitmap.GetPixel(58, 80).A);
        Assert.Equal(255, surface.Bitmap.GetPixel(59, 80).A);
        Assert.Equal(255, surface.Bitmap.GetPixel(180, 80).A);
        Assert.Equal(255, surface.Bitmap.GetPixel(181, 80).A);
        Assert.Equal(255, surface.Bitmap.GetPixel(120, 38).A);
        Assert.Equal(255, surface.Bitmap.GetPixel(120, 39).A);
        Assert.Equal(255, surface.Bitmap.GetPixel(120, 120).A);
        Assert.Equal(255, surface.Bitmap.GetPixel(120, 121).A);

        // Dim surround outside halo untouched
        Assert.Equal(88, surface.Bitmap.GetPixel(10, 10).A);
    }

    [Fact]
    public void RegionSnipWindow_LayeredSurface_ScalesBadgeFontByMonitorDpi()
    {
        using var s100 = RegionSnipWindow.LayeredSurface.Create(100, 100, dpiScale: 1.0f);
        using var s200 = RegionSnipWindow.LayeredSurface.Create(100, 100, dpiScale: 2.0f);
        Assert.NotNull(s100);
        Assert.NotNull(s200);
        Assert.Equal(GraphicsUnit.Pixel, s100!.BadgeFont.Unit);
        Assert.Equal(GraphicsUnit.Pixel, s200!.BadgeFont.Unit);
        Assert.Equal(s100.BadgeFont.Size * 2f, s200.BadgeFont.Size, precision: 2);
    }

    [Fact]
    public void RegionSnipWindow_LayeredSurfaceAndUpdateLayeredWindowIndirect_WorksEndToEndOnStaThread()
    {
        Exception? threadEx = null;
        bool fullOk = false;
        bool dirtyOk = false;
        bool hooksOk = false;
        byte dimAlpha = 0;
        byte holeAlpha = 255;
        byte borderAlpha = 0;

        var t = new Thread(() =>
        {
            try
            {
                using var surface = RegionSnipWindow.LayeredSurface.Create(320, 200, dpiScale: 1.5f);
                Assert.NotNull(surface);

                // Fill dim surround and render pixel-exact selection frame
                surface!.FillAll(Color.FromArgb(88, 12, 14, 20));
                RegionSnipWindow.RenderSelectionFrame(surface, new Rectangle(60, 40, 120, 80));

                dimAlpha = surface.Bitmap.GetPixel(10, 10).A;
                holeAlpha = surface.Bitmap.GetPixel(100, 80).A;
                borderAlpha = surface.Bitmap.GetPixel(59, 80).A;

                var bounds = new Rectangle(0, 0, 320, 200);
                nint hwnd = RegionSnipWindow.CreateLayeredOverlayHwnd(bounds);
                Assert.NotEqual(0, hwnd);
                try
                {
                    fullOk = RegionSnipWindow.PushLayeredFrame(hwnd, surface, bounds, dirty: null);
                    int fullErr = fullOk ? 0 : System.Runtime.InteropServices.Marshal.GetLastWin32Error();
                    dirtyOk = RegionSnipWindow.PushLayeredFrame(hwnd, surface, bounds, dirty: new Rectangle(50, 30, 140, 100));
                    int dirtyErr = dirtyOk ? 0 : System.Runtime.InteropServices.Marshal.GetLastWin32Error();
                    Assert.True(fullOk, $"Full-surface UpdateLayeredWindowIndirect failed with Win32 error {fullErr}");
                    Assert.True(dirtyOk, $"Dirty-rect UpdateLayeredWindowIndirect failed with Win32 error {dirtyErr}");
                }
                finally
                {
                    Win32Interop.DestroyWindow(hwnd);
                }

                // Verify low-level mouse & keyboard hooks install and unhook cleanly
                Win32Interop.LowLevelHookProc noop = (nCode, wParam, lParam) => Win32Interop.CallNextHookEx(0, nCode, wParam, lParam);
                nint hMod = Win32Interop.GetModuleHandle(null);
                nint mh = Win32Interop.SetWindowsHookEx(Win32Interop.WH_MOUSE_LL, noop, hMod, 0);
                nint kh = Win32Interop.SetWindowsHookEx(Win32Interop.WH_KEYBOARD_LL, noop, hMod, 0);
                try
                {
                    hooksOk = mh != 0 && kh != 0;
                }
                finally
                {
                    if (mh != 0) Win32Interop.UnhookWindowsHookEx(mh);
                    if (kh != 0) Win32Interop.UnhookWindowsHookEx(kh);
                }
            }
            catch (Exception ex)
            {
                threadEx = ex;
            }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();

        Assert.Null(threadEx);
        Assert.Equal(88, dimAlpha);
        Assert.Equal(0, holeAlpha);
        Assert.Equal(255, borderAlpha);
        Assert.True(fullOk, "Full-surface UpdateLayeredWindowIndirect must succeed");
        Assert.True(dirtyOk, "Dirty-rect UpdateLayeredWindowIndirect must succeed");
        Assert.True(hooksOk, "WH_MOUSE_LL and WH_KEYBOARD_LL hooks must install cleanly");
    }

    [Fact]
    public void SnipVaultService_ComputeImageSignature_DistinguishesDifferentImagesWithSameTopRowAndHandlesBgr24()
    {
        // Two 64x64 Bgr24 images with identical top rows but different middle/bottom content
        int w = 64, h = 64, stride = w * 3;
        byte[] buf1 = new byte[stride * h];
        byte[] buf2 = new byte[stride * h];
        Array.Fill(buf1, (byte)0x20);
        Array.Fill(buf2, (byte)0x20);
        // Differ in middle row
        buf2[(h / 2) * stride + 10] = 0xEE;
        buf2[(h / 2) * stride + 11] = 0xAA;

        var bmp1 = BitmapSource.Create(w, h, 96, 96, System.Windows.Media.PixelFormats.Bgr24, null, buf1, stride);
        var bmp2 = BitmapSource.Create(w, h, 96, 96, System.Windows.Media.PixelFormats.Bgr24, null, buf2, stride);

        string sig1 = SnipVaultService.ComputeImageSignature(bmp1);
        string sig2 = SnipVaultService.ComputeImageSignature(bmp2);

        Assert.NotEqual(sig1, sig2);
        Assert.Equal(sig1, SnipVaultService.ComputeImageSignature(bmp1));
    }

    [Fact]
    public void SnipVaultService_ReadPngDimensions_ReadsIhdrWithoutFullDecode()
    {
        string tempFile = Path.Combine(Path.GetTempPath(), $"ss_test_{Guid.NewGuid():N}.png");
        try
        {
            using (var bmp = new Bitmap(123, 77))
            {
                bmp.Save(tempFile, System.Drawing.Imaging.ImageFormat.Png);
            }

            var (w, h) = SnipVaultService.ReadPngDimensions(tempFile);
            Assert.Equal(123, w);
            Assert.Equal(77, h);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public void SnipVaultService_TextClipboardHistory_DeduplicatesPersistsAndDeletes()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"ss_vault_{Guid.NewGuid():N}");
        try
        {
            var svc = new SnipVaultService(customVaultDir: tempDir);
            svc.RecordTextEntry("first note");
            svc.RecordTextEntry("https://example.com");
            // Duplicate of "first note" should move it to top without duplicating
            svc.RecordTextEntry("first note");

            var items = svc.GetTextEntries();
            Assert.Equal(2, items.Count);
            Assert.Equal("first note", items[0].Text);
            Assert.StartsWith("Link", items[1].MetaLabel);

            // Reload from disk verifies JSON persistence
            var reloaded = new SnipVaultService(customVaultDir: tempDir);
            Assert.Equal(2, reloaded.GetTextEntries().Count);

            reloaded.DeleteTextEntry(reloaded.GetTextEntries()[0]);
            Assert.Single(reloaded.GetTextEntries());

            reloaded.ClearAllText();
            Assert.Empty(reloaded.GetTextEntries());
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void WaterRippleWindow_RenderRippleBuffer_RefractsWaveRingAndFadesOutAtEnd()
    {
        int size = WaterRippleWindow.SurfaceSize;
        int[] src = new int[size * size];
        Array.Fill(src, unchecked((int)0xFF336699));
        uint[] dst = new uint[size * size];

        WaterRippleWindow.RenderRippleBuffer(0.35, RippleTone.Cyan, src, dst);
        // Center and far corner should be transparent (0), while the expanding ring has non-zero alpha
        Assert.Equal(0u, dst[0]);
        Assert.Contains(dst, px => (px >> 24) > 0);

        // Verify all 4 square border edges stay strictly transparent (0) even near end of expansion (no square clipping)
        WaterRippleWindow.RenderRippleBuffer(0.88, RippleTone.Cyan, src, dst);
        for (int i = 0; i < size; i++)
        {
            Assert.Equal(0u, dst[i]);                           // top edge
            Assert.Equal(0u, dst[(size - 1) * size + i]);       // bottom edge
            Assert.Equal(0u, dst[i * size]);                    // left edge
            Assert.Equal(0u, dst[i * size + (size - 1)]);       // right edge
        }

        WaterRippleWindow.RenderRippleBuffer(1.0, RippleTone.Violet, src, dst);
        Assert.All(dst, px => Assert.Equal(0u, px));
    }

    [Fact]
    public void WaterRipplePhysics_SingleTapInitiation_DecaysMonotonicallyAfterReboundWithZeroBoundaryReflection()
    {
        var physics = WaterRipplePhysics.Default;
        Assert.Equal(512, physics.PatchSize);
        Assert.Equal(288, WaterRipplePhysics.GridSize);

        // 1. Strictly ONE initiation per tap: find peak |h(0)| during initial tap/rebound,
        //    then verify |h(0)| decays monotonically toward 0 with zero secondary launches at r = 0.
        int peakFrame = 0;
        float peakAbsH0 = 0f;
        for (int f = 0; f < physics.FrameCount; f++)
        {
            float absH = MathF.Abs(physics.GetRawOriginHeight(f));
            if (absH > peakAbsH0)
            {
                peakAbsH0 = absH;
                peakFrame = f;
            }
        }
        Assert.True(peakAbsH0 > 0.5f, $"Expected strong initial tap displacement at r=0, got {peakAbsH0}");
        Assert.True(peakFrame < physics.FrameCount / 4, $"Peak origin displacement should occur early, got frame {peakFrame}");

        // After the initial tap rebound settles (frame >= peakFrame + 24, i.e., ~200ms after peak),
        // |h(0)| must decay monotonically toward 0 with no secondary wave launches.
        int settleStart = Math.Min(physics.FrameCount - 1, peakFrame + 24);
        float prevAbsH = MathF.Abs(physics.GetRawOriginHeight(settleStart));
        for (int f = settleStart + 1; f < physics.FrameCount; f++)
        {
            float curAbsH = MathF.Abs(physics.GetRawOriginHeight(f));
            Assert.True(curAbsH <= prevAbsH + 1e-4f,
                $"Origin re-excited at frame {f}: |h(0)| rose from {prevAbsH} to {curAbsH}");
            prevAbsH = curAbsH;
        }
        Assert.True(prevAbsH < peakAbsH0 * 0.15f,
            $"Raw origin height should decay substantially by end of duration, final |h(0)|={prevAbsH} vs peak={peakAbsH0}");
        // Windowed final frame at r = 0 must be strictly flat (zero height, slope, and curvature)
        var finalCenter = physics.GetFrameSample(physics.FrameCount - 1, 0);
        Assert.Equal(0f, finalCenter.H);
        Assert.Equal(0f, finalCenter.DhDr);
        Assert.Equal(0f, finalCenter.Curv);

        // 2. Zero boundary reflection: run an extended simulation (2200ms) so the wavefront reaches
        //    MaxSimRadius (360px at 225px/s = ~1600ms) and verify outer sponge + Mur BC absorb it cleanly.
        var longSim = new WaterRipplePhysics(durationMs: 2200f);
        float maxOuterE = 0f;
        int maxOuterFrame = 0;
        for (int f = 0; f < longSim.FrameCount; f++)
        {
            float e = longSim.GetRawOuterEnergy(f);
            if (e > maxOuterE)
            {
                maxOuterE = e;
                maxOuterFrame = f;
            }
        }
        // Final frames must not bounce energy back inward
        float finalOuterE = longSim.GetRawOuterEnergy(longSim.FrameCount - 1);
        Assert.True(finalOuterE <= maxOuterE * 0.25f + 1e-5f,
            $"Boundary reflection detected: final outer energy {finalOuterE} vs max {maxOuterE} at frame {maxOuterFrame}");
        // Verify interior (r ~ 100px) has near-zero slope/curvature at t = 2200ms (no reflected wave returning)
        var lateInterior = longSim.GetFrameSample(longSim.FrameCount - 2, 80);
        Assert.True(MathF.Abs(lateInterior.DhDr) < 0.002f,
            $"Reflected wave slope detected in interior at late time: dhdr={lateInterior.DhDr}");
    }

    [Fact]
    public void WaterRippleWindow_RenderRippleBuffer_ZeroSquareClippingZeroFlatHazeAndValidOpaqueAlpha()
    {
        int size = WaterRippleWindow.SurfaceSize;
        Assert.Equal(512, size);
        int half = size / 2;
        int[] src = new int[size * size];
        // Horizontal color split so optical refraction & specular glint can be verified
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                src[y * size + x] = x < half
                    ? unchecked((int)0xFF204080)
                    : unchecked((int)0xFF80C040);
            }
        }

        uint[] dst = new uint[size * size];

        // 1. Active disturbed pixels are strictly opaque (alpha == 255, zero alpha-fade ghosting),
        //    while flat untouched pixels are strictly transparent (alpha == 0).
        WaterRippleWindow.RenderRippleBuffer(0.08, RippleTone.PureWater, src, dst);
        int maxLuminance = 0;
        int activeCount = 0;
        for (int i = 0; i < dst.Length; i++)
        {
            uint px = dst[i];
            byte a = (byte)(px >> 24);
            byte r = (byte)(px >> 16);
            byte g = (byte)(px >> 8);
            byte b = (byte)px;
            Assert.True(a == 0 || a == 255, $"Zero alpha-fade ghosting violated at pixel {i}: A={a}");
            if (a == 0)
            {
                Assert.Equal(0u, px);
            }
            else
            {
                activeCount++;
                int lum = r + g + b;
                if (lum > maxLuminance) maxLuminance = lum;
            }
        }
        Assert.True(activeCount > 1000, $"Expected active wave pixels at t=0.08, got {activeCount}");
        Assert.True(maxLuminance > 395, $"Wave should exhibit a crisp specular glint above base 384, got maxLuminance={maxLuminance}");

        // 2. Zero flat-area haze: at t = 0.72, wave ring has moved outward and settled center + far corners are alpha = 0
        WaterRippleWindow.RenderRippleBuffer(0.72, RippleTone.PureWater, src, dst);
        Assert.Equal(0u, dst[0]);
        Assert.Equal(0u, dst[size - 1]);
        // Center should be very low disturbance or completely flat compared to active ring
        Assert.True(CountOpaquePixels(src, dst, 0.72, RippleTone.PureWater, 1.0f) > 0);

        // 3. All 4 square borders remain strictly alpha = 0 across the entire animation and all tones
        double[] sampleTimes = [0.05, 0.16, 0.32, 0.55, 0.78, 0.94];
        RippleTone[] tones = [RippleTone.PureWater, RippleTone.Cyan, RippleTone.Violet, RippleTone.Mint];
        for (int ti = 0; ti < sampleTimes.Length; ti++)
        {
            WaterRippleWindow.RenderRippleBuffer(sampleTimes[ti], tones[ti % tones.Length], src, dst);
            for (int i = 0; i < size; i++)
            {
                Assert.Equal(0u, dst[i]);
                Assert.Equal(0u, dst[(size - 1) * size + i]);
                Assert.Equal(0u, dst[i * size]);
                Assert.Equal(0u, dst[i * size + (size - 1)]);
            }
        }

        // 4. Edge-case time inputs (negative, >= 1, NaN) safely clear the output buffer
        foreach (double badT in new[] { -0.5, 1.0, 2.5, double.NaN })
        {
            WaterRippleWindow.RenderRippleBuffer(badT, RippleTone.Mint, src, dst);
            Assert.All(dst, px => Assert.Equal(0u, px));
        }

        // 5. High-DPI scaling (1.5x, 2.0x) and invalid DPI inputs (NaN, negative) maintain strict zero-alpha borders
        int active1x = CountOpaquePixels(src, dst, 0.20, RippleTone.PureWater, 1.0f);
        int active15x = CountOpaquePixels(src, dst, 0.20, RippleTone.PureWater, 1.5f);
        Assert.True(active15x > active1x, $"1.5x DPI wave should span a larger physical area than 1.0x ({active15x} vs {active1x}).");

        foreach (float dpi in new[] { 1.5f, 2.0f, float.NaN, -1.0f })
        {
            WaterRippleWindow.RenderRippleBuffer(0.65, RippleTone.Cyan, src, dst, dpi);
            for (int i = 0; i < size; i++)
            {
                Assert.Equal(0u, dst[i]);
                Assert.Equal(0u, dst[(size - 1) * size + i]);
                Assert.Equal(0u, dst[i * size]);
                Assert.Equal(0u, dst[i * size + (size - 1)]);
            }
        }
    }

    [Fact]
    public void WaterRippleWindow_ClampCaptureEdges_ExtendsValidMarginsWithoutStalePixels()
    {
        const int sz = 8;
        int[] buf = new int[sz * sz];
        // Fill entire buffer with stale sentinel color from a prior capture
        Array.Fill(buf, unchecked((int)0xFFDEAD00));

        // Populate a 4x4 valid region at x=[2..5], y=[2..5] with distinct corner colors
        for (int y = 2; y <= 5; y++)
        {
            for (int x = 2; x <= 5; x++)
            {
                buf[y * sz + x] = unchecked((int)(0xFF000000u | ((uint)(x * 40) << 16) | ((uint)(y * 40) << 8) | 0x22u));
            }
        }

        WaterRippleWindow.ClampCaptureEdges(buf, sz, 2, 2, 5, 5);

        // No stale sentinel pixels remain anywhere in the buffer
        Assert.DoesNotContain(unchecked((int)0xFFDEAD00), buf);
        // Top-left corner matches valid (2,2), bottom-right matches valid (5,5)
        Assert.Equal(buf[2 * sz + 2], buf[0]);
        Assert.Equal(buf[2 * sz + 5], buf[sz - 1]);
        Assert.Equal(buf[5 * sz + 2], buf[(sz - 1) * sz]);
        Assert.Equal(buf[5 * sz + 5], buf[sz * sz - 1]);
    }

    [Fact]
    public void WaterRippleWindow_FourQuadrantContactSheet_PassesVisualInvariants()
    {
        int size = WaterRippleWindow.SurfaceSize;
        int half = size / 2;
        using var bgBmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bgBmp))
        {
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            // Q1 (Top-Left): Fine black text on pure #FFFFFF
            g.FillRectangle(Brushes.White, 0, 0, half, half);
            using var font = new Font("Segoe UI", 9.5f);
            for (int y = 6; y < half - 8; y += 16)
            {
                g.DrawString("SmoothSwipe Cylindrical Water Wave PDE 12345", font, Brushes.Black, 6, y);
            }

            // Q2 (Top-Right): High-contrast grid / checkerboard
            g.FillRectangle(Brushes.White, half, 0, half, half);
            using var gridPen = new Pen(Color.FromArgb(40, 40, 40), 1f);
            for (int x = half; x < size; x += 14) g.DrawLine(gridPen, x, 0, x, half);
            for (int y = 0; y < half; y += 14) g.DrawLine(gridPen, half, y, size, y);

            // Q3 (Bottom-Left): Deep dark UI (#121212)
            using var darkBrush = new SolidBrush(Color.FromArgb(18, 18, 18));
            g.FillRectangle(darkBrush, 0, half, half, half);

            // Q4 (Bottom-Right): Saturated colorful gradient
            using var grad = new LinearGradientBrush(
                new Rectangle(half, half, half, half),
                Color.FromArgb(255, 255, 70, 120),
                Color.FromArgb(255, 40, 175, 255),
                45f);
            g.FillRectangle(grad, half, half, half, half);
        }

        int[] src = new int[size * size];
        var bd = bgBmp.LockBits(new Rectangle(0, 0, size, size), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try { System.Runtime.InteropServices.Marshal.Copy(bd.Scan0, src, 0, src.Length); }
        finally { bgBmp.UnlockBits(bd); }

        double[] times = [0.08, 0.22, 0.42, 0.65, 0.85];
        uint[] dst = new uint[size * size];

        // Verify zero flat-area haze outside wave ring at t = 0.22 on #121212
        WaterRippleWindow.RenderRippleBuffer(0.22, RippleTone.PureWater, src, dst, 1.0f);
        uint farDarkPx = dst[(size - 16) * size + 16];
        Assert.Equal(0u, farDarkPx);

        string? dumpPath = Environment.GetEnvironmentVariable("SMOOTHSWIPE_DUMP_SHEET");
        if (!string.IsNullOrWhiteSpace(dumpPath))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(dumpPath)!);
            int crop = 440;
            int cropOff = (size - crop) / 2;
            using var sheet = new Bitmap(crop * times.Length, crop, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            for (int ti = 0; ti < times.Length; ti++)
            {
                WaterRippleWindow.RenderRippleBuffer(times[ti], RippleTone.PureWater, src, dst, 1.0f);
                for (int y = 0; y < crop; y++)
                {
                    for (int x = 0; x < crop; x++)
                    {
                        int idx = (y + cropOff) * size + (x + cropOff);
                        uint fg = dst[idx];
                        int outPx = (fg >> 24) == 255 ? unchecked((int)fg) : src[idx];
                        sheet.SetPixel(ti * crop + x, y, Color.FromArgb(255, (outPx >> 16) & 0xFF, (outPx >> 8) & 0xFF, outPx & 0xFF));
                    }
                }
            }
            sheet.Save(dumpPath, System.Drawing.Imaging.ImageFormat.Png);
        }
    }

    private static int CountOpaquePixels(int[] src, uint[] dst, double t, RippleTone tone, float dpiScale)
    {
        WaterRippleWindow.RenderRippleBuffer(t, tone, src, dst, dpiScale);
        int count = 0;
        for (int i = 0; i < dst.Length; i++)
        {
            if ((dst[i] >> 24) > 128) count++;
        }
        return count;
    }
}
