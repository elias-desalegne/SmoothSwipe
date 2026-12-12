using SmoothSwipe.Models;

namespace SmoothSwipe.Actions;

public enum WindowTransitionKind
{
    Minimize,
    RestoreFromMinimize,
    Maximize,
    Unmaximize
}

public readonly record struct TransitionRectF(float Left, float Top, float Right, float Bottom)
{
    public float Width => Right - Left;
    public float Height => Bottom - Top;
    public float CenterX => Left + Width * 0.5f;
    public float CenterY => Top + Height * 0.5f;

    public static TransitionRectF FromScreenRect(ScreenRect r) =>
        new(r.Left, r.Top, r.Right, r.Bottom);
}

public readonly record struct TransitionFrameState(
    TransitionRectF Bounds,
    float Opacity,
    float CornerRadiusDip,
    float TiltDegrees,
    float ShadowOpacity,
    float RimOpacity,
    float SheenOpacity,
    float SheenProgress,
    float BackdropOpacity = 0.0f);

public readonly record struct WindowTransitionOptions(
    WindowMinimizeAnimationStyle MinimizeStyle,
    WindowMaximizeAnimationStyle MaximizeStyle,
    int SpeedPercent = 100,
    int CornerRadiusDip = 14,
    bool EnableGlassSheen = true,
    bool EnableShadow = true,
    WindowAnimationCurve Curve = WindowAnimationCurve.Silky,
    int DepthPercent = 100,
    bool EnableBackdropVignette = true)
{
    public static WindowTransitionOptions Default => new(
        WindowMinimizeAnimationStyle.DockGlide,
        WindowMaximizeAnimationStyle.FluidMorph,
        100,
        14,
        true,
        true,
        WindowAnimationCurve.Silky,
        100,
        true);

    public double DurationMultiplier => Math.Clamp(SpeedPercent, 50, 160) / 100.0;
    public float ClampedCornerRadius => Math.Clamp(CornerRadiusDip, 0, 24);
    public double DepthMultiplier => Math.Clamp(DepthPercent, 50, 150) / 100.0;
}

/// <summary>
/// Abstraction for high-frame-rate GPU window minimize, restore, and maximize visual transitions.
/// </summary>
public interface IWindowTransitionAnimator : IDisposable
{
    void PlayMinimize(IReadOnlyList<nint> hwnds, WindowTransitionOptions options, Action executeNativeMinimize);
    void PlayRestoreFromMinimize(IReadOnlyList<nint> hwnds, WindowTransitionOptions options, Action executeNativeRestore);
    void PlayMaximizeOrRestore(nint hwnd, bool maximizing, WindowTransitionOptions options, Action executeNativeCommand);
    void PlayPreview(nint hwnd, WindowTransitionKind kind, WindowTransitionOptions options) { }
}

/// <summary>
/// Pure spatial kinematics, curated easing curves, and geometry for GPU window transitions.
/// </summary>
public static class WindowTransitionMath
{
    public const double MaximizeNativeTriggerNormalizedT = 0.96;
    public const double RestoreNativeTriggerNormalizedT = 0.96;

    public static double Clamp01(double t) => Math.Clamp(t, 0.0, 1.0);

    public static double SmoothStep(double t)
    {
        double x = Clamp01(t);
        return x * x * (3.0 - 2.0 * x);
    }

    public static double EaseOutCubic(double t)
    {
        double inv = 1.0 - Clamp01(t);
        return 1.0 - inv * inv * inv;
    }

    public static double EaseOutQuart(double t)
    {
        double inv = 1.0 - Clamp01(t);
        return 1.0 - inv * inv * inv * inv;
    }

    public static double EaseOutQuint(double t)
    {
        double inv = 1.0 - Clamp01(t);
        return 1.0 - inv * inv * inv * inv * inv;
    }

    public static double EaseOutExpo(double t)
    {
        double x = Clamp01(t);
        return x >= 1.0 ? 1.0 : 1.0 - Math.Pow(2.0, -10.0 * x);
    }

    public static double EaseInOutQuart(double t)
    {
        double x = Clamp01(t);
        return x < 0.5
            ? 8.0 * x * x * x * x
            : 1.0 - Math.Pow(-2.0 * x + 2.0, 4.0) * 0.5;
    }

    /// <summary>
    /// Critically-tuned micro-spring curve with subtle tactile settle (no cartoon bounce).
    /// </summary>
    public static double SpringSettle(double t, double overshoot = 0.014)
    {
        if (t <= 0.0) return 0.0;
        if (t >= 1.0) return 1.0;

        double baseEase = EaseOutQuart(t);
        if (overshoot <= 0.0) return baseEase;

        double bell = Math.Sin(Math.PI * Math.Pow(t, 0.85)) * Math.Pow(t, 0.65) * (1.0 - t) * 3.8;
        return baseEase + overshoot * bell;
    }

    /// <summary>
    /// Applies the user-selected physics curve on top of normalized time.
    /// </summary>
    public static double ApplyCurve(double t, WindowAnimationCurve curve, bool allowOvershoot, double springOvershoot = 0.014)
    {
        double x = Clamp01(t);
        return curve switch
        {
            WindowAnimationCurve.Snappy => EaseOutExpo(x),
            WindowAnimationCurve.Spring => allowOvershoot ? SpringSettle(x, springOvershoot) : EaseOutQuart(x),
            WindowAnimationCurve.Cinematic => EaseOutCubic(x) * 0.55 + EaseInOutQuart(x) * 0.45,
            _ => EaseOutQuint(x) // Silky
        };
    }

    public static double GetDurationMs(WindowTransitionKind kind, WindowTransitionOptions options)
    {
        double baseMs = kind switch
        {
            WindowTransitionKind.Minimize => options.MinimizeStyle switch
            {
                WindowMinimizeAnimationStyle.SilkDissolve => 185.0,
                WindowMinimizeAnimationStyle.DockGlide => 200.0,
                WindowMinimizeAnimationStyle.SpringPop => 235.0,
                WindowMinimizeAnimationStyle.CardDrop => 250.0,
                WindowMinimizeAnimationStyle.HorizonTuck => 240.0,
                WindowMinimizeAnimationStyle.ZenScale => 210.0,
                WindowMinimizeAnimationStyle.CurtainDrift => 230.0,
                WindowMinimizeAnimationStyle.GlassFold => 245.0,
                _ => 225.0 // SpatialRecede
            },
            WindowTransitionKind.RestoreFromMinimize => options.MinimizeStyle switch
            {
                WindowMinimizeAnimationStyle.SilkDissolve => 195.0,
                WindowMinimizeAnimationStyle.DockGlide => 210.0,
                WindowMinimizeAnimationStyle.SpringPop => 250.0,
                WindowMinimizeAnimationStyle.CardDrop => 260.0,
                WindowMinimizeAnimationStyle.HorizonTuck => 245.0,
                WindowMinimizeAnimationStyle.ZenScale => 220.0,
                WindowMinimizeAnimationStyle.CurtainDrift => 235.0,
                WindowMinimizeAnimationStyle.GlassFold => 250.0,
                _ => 235.0 // SpatialRecede
            },
            WindowTransitionKind.Maximize => options.MaximizeStyle switch
            {
                WindowMaximizeAnimationStyle.SilkCrossfade => 170.0,
                WindowMaximizeAnimationStyle.SpringExpand => 230.0,
                WindowMaximizeAnimationStyle.CenterBloom => 235.0,
                WindowMaximizeAnimationStyle.LiftAndLock => 245.0,
                WindowMaximizeAnimationStyle.VelvetSnap => 215.0,
                WindowMaximizeAnimationStyle.StudioZoom => 240.0,
                _ => 215.0 // FluidMorph
            },
            WindowTransitionKind.Unmaximize => options.MaximizeStyle switch
            {
                WindowMaximizeAnimationStyle.SilkCrossfade => 170.0,
                WindowMaximizeAnimationStyle.SpringExpand => 235.0,
                WindowMaximizeAnimationStyle.CenterBloom => 230.0,
                WindowMaximizeAnimationStyle.LiftAndLock => 240.0,
                WindowMaximizeAnimationStyle.VelvetSnap => 210.0,
                WindowMaximizeAnimationStyle.StudioZoom => 235.0,
                _ => 210.0 // FluidMorph
            },
            _ => 220.0
        };

        double curveFactor = options.Curve switch
        {
            WindowAnimationCurve.Snappy => 0.86,
            WindowAnimationCurve.Cinematic => 1.12,
            _ => 1.0
        };

        return Math.Clamp(baseMs * curveFactor * options.DurationMultiplier, 100.0, 480.0);
    }

    /// <summary>
    /// Computes the endpoint rect for a minimize (or start rect for a restore) according to the chosen style.
    /// </summary>
    public static ScreenRect ComputeMinimizeEndpointRect(
        ScreenRect normalOrMaxRect,
        ScreenRect workArea,
        WindowMinimizeAnimationStyle style,
        float dpiScale = 1.0f,
        int depthPercent = 100)
    {
        float scale = float.IsFinite(dpiScale) ? Math.Clamp(dpiScale, 1.0f, 3.0f) : 1.0f;
        double depth = Math.Clamp(depthPercent, 50, 150) / 100.0;

        static double ScaleByDepth(double baseScale, double d)
        {
            double shrink = (1.0 - baseScale) * d;
            return Math.Clamp(1.0 - shrink, 0.24, 0.98);
        }

        switch (style)
        {
            case WindowMinimizeAnimationStyle.DockGlide:
            {
                // Window visibly shrinks down INTO the taskbar (where its button lives), staying solid until it arrives
                double s = ScaleByDepth(0.16, depth);
                int w = Math.Max(160, (int)Math.Round(normalOrMaxRect.Width * s));
                int h = Math.Max(100, (int)Math.Round(normalOrMaxRect.Height * s));
                double laneCenterX = workArea.CenterX + (normalOrMaxRect.CenterX - workArea.CenterX) * 0.45;
                int left = (int)Math.Round(laneCenterX - w * 0.5);
                left = Math.Clamp(left, workArea.Left + 16, Math.Max(workArea.Left + 16, workArea.Right - w - 16));
                int top = workArea.Bottom - h / 2 + (int)Math.Round(20 * scale);
                return new ScreenRect(left, top, left + w, top + h);
            }

            case WindowMinimizeAnimationStyle.SilkDissolve:
            {
                double s = ScaleByDepth(0.94, depth);
                int w = Math.Max(160, (int)Math.Round(normalOrMaxRect.Width * s));
                int h = Math.Max(100, (int)Math.Round(normalOrMaxRect.Height * s));
                int drop = (int)Math.Round(18.0 * Math.Min(scale, 1.5f) * depth);
                int left = normalOrMaxRect.CenterX - w / 2;
                int top = normalOrMaxRect.CenterY - h / 2 + drop;
                return new ScreenRect(left, top, left + w, top + h);
            }

            case WindowMinimizeAnimationStyle.SpringPop:
            {
                double s = ScaleByDepth(0.82, depth);
                int w = Math.Max(140, (int)Math.Round(normalOrMaxRect.Width * s));
                int h = Math.Max(90, (int)Math.Round(normalOrMaxRect.Height * s));
                int drop = (int)Math.Round(42.0 * Math.Min(scale, 1.5f) * depth);
                int left = normalOrMaxRect.CenterX - w / 2;
                int top = normalOrMaxRect.CenterY - h / 2 + drop;
                return new ScreenRect(left, top, left + w, top + h);
            }

            case WindowMinimizeAnimationStyle.CardDrop:
            {
                double s = ScaleByDepth(0.84, depth);
                int w = Math.Max(160, (int)Math.Round(normalOrMaxRect.Width * s));
                int h = Math.Max(100, (int)Math.Round(normalOrMaxRect.Height * s));
                int drop = (int)Math.Round(Math.Clamp(workArea.Height * 0.11, 72.0, 128.0) * Math.Min(scale, 1.5f) * depth);
                int left = normalOrMaxRect.CenterX - w / 2;
                int top = normalOrMaxRect.CenterY - h / 2 + drop;
                return new ScreenRect(left, top, left + w, top + h);
            }

            case WindowMinimizeAnimationStyle.HorizonTuck:
            {
                double sw = ScaleByDepth(0.92, depth);
                double sh = ScaleByDepth(0.54, depth);
                int w = Math.Max(180, (int)Math.Round(normalOrMaxRect.Width * sw));
                int h = Math.Max(90, (int)Math.Round(normalOrMaxRect.Height * sh));
                int left = normalOrMaxRect.CenterX - w / 2;
                int top = Math.Min(workArea.Bottom - h + (int)Math.Round(12 * scale), normalOrMaxRect.Bottom - h + (int)Math.Round(24 * scale));
                return new ScreenRect(left, top, left + w, top + h);
            }

            case WindowMinimizeAnimationStyle.ZenScale:
            {
                double s = ScaleByDepth(0.86, depth);
                int w = Math.Max(160, (int)Math.Round(normalOrMaxRect.Width * s));
                int h = Math.Max(100, (int)Math.Round(normalOrMaxRect.Height * s));
                int left = normalOrMaxRect.CenterX - w / 2;
                int top = normalOrMaxRect.CenterY - h / 2;
                return new ScreenRect(left, top, left + w, top + h);
            }

            case WindowMinimizeAnimationStyle.CurtainDrift:
            {
                // Airy downward whisper float with minimal 5% scale change
                double s = ScaleByDepth(0.95, depth);
                int w = Math.Max(160, (int)Math.Round(normalOrMaxRect.Width * s));
                int h = Math.Max(100, (int)Math.Round(normalOrMaxRect.Height * s));
                int drop = (int)Math.Round(Math.Clamp(workArea.Height * 0.08, 56.0, 96.0) * Math.Min(scale, 1.5f) * depth);
                int left = normalOrMaxRect.CenterX - w / 2;
                int top = normalOrMaxRect.CenterY - h / 2 + drop;
                return new ScreenRect(left, top, left + w, top + h);
            }

            case WindowMinimizeAnimationStyle.GlassFold:
            {
                // Architectural horizontal tighten + crisp vertical tuck
                double sw = ScaleByDepth(0.74, depth);
                double sh = ScaleByDepth(0.84, depth);
                int w = Math.Max(160, (int)Math.Round(normalOrMaxRect.Width * sw));
                int h = Math.Max(100, (int)Math.Round(normalOrMaxRect.Height * sh));
                int drop = (int)Math.Round(Math.Clamp(workArea.Height * 0.065, 48.0, 84.0) * Math.Min(scale, 1.5f) * depth);
                int left = normalOrMaxRect.CenterX - w / 2;
                int top = normalOrMaxRect.CenterY - h / 2 + drop;
                return new ScreenRect(left, top, left + w, top + h);
            }

            case WindowMinimizeAnimationStyle.SpatialRecede:
            default:
            {
                double s = ScaleByDepth(0.80, depth);
                int w = Math.Max(140, (int)Math.Round(normalOrMaxRect.Width * s));
                int h = Math.Max(90, (int)Math.Round(normalOrMaxRect.Height * s));
                int drop = (int)Math.Round(Math.Clamp(workArea.Height * 0.055, 44.0, 72.0) * Math.Min(scale, 1.5f) * depth);
                int left = normalOrMaxRect.CenterX - w / 2;
                int top = normalOrMaxRect.CenterY - h / 2 + drop;
                return new ScreenRect(left, top, left + w, top + h);
            }
        }
    }

    public static ScreenRect ComputeInsetRect(ScreenRect target, double scaleFactor)
    {
        int w = Math.Max(160, (int)Math.Round(target.Width * scaleFactor));
        int h = Math.Max(100, (int)Math.Round(target.Height * scaleFactor));
        int left = target.CenterX - w / 2;
        int top = target.CenterY - h / 2;
        return new ScreenRect(left, top, left + w, top + h);
    }

    public static TransitionRectF LerpRect(ScreenRect from, ScreenRect to, double t)
    {
        float ft = (float)t;
        return new TransitionRectF(
            from.Left + (to.Left - from.Left) * ft,
            from.Top + (to.Top - from.Top) * ft,
            from.Right + (to.Right - from.Right) * ft,
            from.Bottom + (to.Bottom - from.Bottom) * ft);
    }

    public static TransitionFrameState ComputeFrame(
        WindowTransitionKind kind,
        ScreenRect srcRect,
        ScreenRect dstRect,
        double normalizedTime,
        float dpiScale,
        WindowTransitionOptions options)
    {
        double t = Clamp01(normalizedTime);
        float targetRadius = options.ClampedCornerRadius;
        float sheenMult = options.EnableGlassSheen ? 1.0f : 0.0f;
        float shadowMult = options.EnableShadow ? 1.0f : 0.0f;
        float vignetteMult = options.EnableBackdropVignette ? 1.0f : 0.0f;
        double depth = options.DepthMultiplier;

        switch (kind)
        {
            case WindowTransitionKind.Minimize:
            {
                double posT = options.Curve != WindowAnimationCurve.Silky
                    ? ApplyCurve(t, options.Curve, allowOvershoot: false)
                    : options.MinimizeStyle switch
                    {
                        WindowMinimizeAnimationStyle.DockGlide => EaseOutCubic(t),
                        WindowMinimizeAnimationStyle.SilkDissolve => EaseOutQuart(t),
                        WindowMinimizeAnimationStyle.CardDrop => EaseOutCubic(t),
                        WindowMinimizeAnimationStyle.HorizonTuck => EaseOutQuart(t),
                        WindowMinimizeAnimationStyle.ZenScale => EaseOutQuart(t),
                        WindowMinimizeAnimationStyle.CurtainDrift => EaseOutQuart(t),
                        WindowMinimizeAnimationStyle.GlassFold => EaseOutQuint(t),
                        _ => EaseOutExpo(t)
                    };
                var bounds = LerpRect(srcRect, dstRect, posT);

                double fadeStart = options.MinimizeStyle switch
                {
                    WindowMinimizeAnimationStyle.SilkDissolve => 0.06,
                    WindowMinimizeAnimationStyle.CurtainDrift => 0.14,
                    WindowMinimizeAnimationStyle.DockGlide => 0.62,
                    WindowMinimizeAnimationStyle.CardDrop => 0.28,
                    _ => 0.22
                };
                float opacity = t <= fadeStart
                    ? 1.0f
                    : (float)(1.0 - SmoothStep((t - fadeStart) / (1.0 - fadeStart)));

                float tilt = options.MinimizeStyle switch
                {
                    WindowMinimizeAnimationStyle.CardDrop => (float)(2.2 * depth * EaseOutCubic(t)),
                    WindowMinimizeAnimationStyle.GlassFold => (float)(-1.1 * depth * EaseOutQuint(t)),
                    _ => 0.0f
                };

                float radius = 8.0f + (targetRadius - 8.0f) * (float)posT;
                float shadow = shadowMult * (float)(0.42 * (1.0 - SmoothStep(t)));
                float rim = sheenMult * (float)(0.35 * (1.0 - SmoothStep(t)));
                float sheen = sheenMult * (float)(0.18 * Math.Sin(Math.PI * t));
                return new TransitionFrameState(bounds, opacity, Math.Max(0f, radius), tilt, shadow, rim, sheen, (float)t, 0.0f);
            }

            case WindowTransitionKind.RestoreFromMinimize:
            {
                bool styleUsesSpring = options.MinimizeStyle == WindowMinimizeAnimationStyle.SpringPop ||
                                       options.Curve == WindowAnimationCurve.Spring;
                double posT = styleUsesSpring
                    ? SpringSettle(t, overshoot: 0.014 * depth)
                    : ApplyCurve(t, options.Curve, allowOvershoot: false);

                var bounds = LerpRect(srcRect, dstRect, posT);

                float fadeIn = t < 0.18 ? (float)SmoothStep(t / 0.18) : 1.0f;
                float crossfadeOut = t > 0.74 ? (float)(1.0 - SmoothStep((t - 0.74) / 0.26)) : 1.0f;
                float opacity = Math.Min(fadeIn, crossfadeOut);

                float tilt = options.MinimizeStyle switch
                {
                    WindowMinimizeAnimationStyle.CardDrop => (float)(2.2 * depth * (1.0 - EaseOutQuint(t))),
                    WindowMinimizeAnimationStyle.GlassFold => (float)(-1.1 * depth * (1.0 - EaseOutQuint(t))),
                    _ => 0.0f
                };

                float radius = targetRadius + (8.0f - targetRadius) * (float)Clamp01(posT);
                float shadow = shadowMult * (float)(0.42 * Math.Sin(Math.PI * t));
                float rim = sheenMult * (float)(0.35 * Math.Sin(Math.PI * t));
                float sheen = sheenMult * (float)(0.18 * Math.Sin(Math.PI * t));
                return new TransitionFrameState(bounds, opacity, Math.Max(0f, radius), tilt, shadow, rim, sheen, 1.0f - (float)t, 0.0f);
            }

            case WindowTransitionKind.Maximize:
            {
                double curveT = ApplyCurve(t, options.Curve, allowOvershoot: false);
                double posT = options.MaximizeStyle switch
                {
                    WindowMaximizeAnimationStyle.VelvetSnap =>
                        options.Curve == WindowAnimationCurve.Silky
                            ? EaseOutExpo(t)
                            : EaseOutExpo(t) * 0.65 + curveT * 0.35,
                    WindowMaximizeAnimationStyle.SpringExpand =>
                        options.Curve == WindowAnimationCurve.Snappy
                            ? EaseOutExpo(t)
                            : EaseOutQuart(t) * 0.55 + curveT * 0.45,
                    WindowMaximizeAnimationStyle.SilkCrossfade =>
                        EaseOutQuart(t) * 0.50 + curveT * 0.50,
                    WindowMaximizeAnimationStyle.StudioZoom =>
                        EaseOutQuint(t) * 0.55 + curveT * 0.45,
                    _ => curveT
                };

                // Always start from exact srcRect so the real window underneath NEVER peeks out!
                TransitionRectF bounds;
                if (options.MaximizeStyle == WindowMaximizeAnimationStyle.CenterBloom)
                {
                    // Symmetrical center-weighted radial bloom: horizontal edges lead slightly ahead
                    // of vertical edges while staying strictly >= srcRect and <= dstRect at every t.
                    double edgeFast = Math.Pow(Clamp01(posT), 0.68);
                    double blend = Math.Clamp(0.55 * depth, 0.25, 0.85);
                    double edgeT = Clamp01(posT + (edgeFast - posT) * blend);

                    float left = (float)(srcRect.Left + (dstRect.Left - srcRect.Left) * edgeT);
                    float top = (float)(srcRect.Top + (dstRect.Top - srcRect.Top) * posT);
                    float right = (float)(srcRect.Right + (dstRect.Right - srcRect.Right) * edgeT);
                    float bottom = (float)(srcRect.Bottom + (dstRect.Bottom - srcRect.Bottom) * posT);
                    bounds = new TransitionRectF(
                        Math.Clamp(left, dstRect.Left, srcRect.Left),
                        Math.Clamp(top, dstRect.Top, srcRect.Top),
                        Math.Clamp(right, srcRect.Right, dstRect.Right),
                        Math.Clamp(bottom, srcRect.Bottom, dstRect.Bottom));
                }
                else
                {
                    bounds = LerpRect(srcRect, dstRect, posT);
                }

                if (options.MaximizeStyle == WindowMaximizeAnimationStyle.LiftAndLock)
                {
                    // Subtle upward elevation lift that locks smoothly into top edge without overshooting workArea
                    // or lifting Bottom above srcRect.Bottom (which would expose the stationary real window underneath).
                    float lift = (float)(Math.Sin(Math.PI * t) * (1.0 - t) * 14.0 * dpiScale * depth);
                    float newTop = Math.Max(dstRect.Top, bounds.Top - lift);
                    float actualLift = bounds.Top - newTop;
                    float newBottom = Math.Max(srcRect.Bottom, bounds.Bottom - actualLift);
                    bounds = new TransitionRectF(bounds.Left, newTop, bounds.Right, newBottom);
                }

                // Hold 100% opaque until overlay reaches workArea and SC_MAXIMIZE settles behind it
                float opacity = t > MaximizeNativeTriggerNormalizedT
                    ? (float)(1.0 - SmoothStep((t - MaximizeNativeTriggerNormalizedT) / (1.0 - MaximizeNativeTriggerNormalizedT)))
                    : 1.0f;

                float radius = Math.Min(8.0f, targetRadius) * (1.0f - (float)Clamp01(posT));
                float shadow = options.MaximizeStyle == WindowMaximizeAnimationStyle.SilkCrossfade
                    ? shadowMult * (float)(0.20 * (1.0 - SmoothStep(t)))
                    : shadowMult * (float)(0.34 * (1.0 - SmoothStep(t)));
                float rimBoost = options.MaximizeStyle switch
                {
                    WindowMaximizeAnimationStyle.StudioZoom => 0.56f,
                    WindowMaximizeAnimationStyle.CenterBloom => 0.44f,
                    WindowMaximizeAnimationStyle.SpringExpand => 0.42f,
                    WindowMaximizeAnimationStyle.SilkCrossfade => 0.14f,
                    _ => 0.34f
                };
                float rim = sheenMult * (float)(rimBoost * Math.Sin(Math.PI * t));
                float sheenBoost = options.MaximizeStyle switch
                {
                    WindowMaximizeAnimationStyle.StudioZoom => 0.24f,
                    WindowMaximizeAnimationStyle.SilkCrossfade => 0.06f,
                    _ => 0.15f
                };
                float sheen = sheenMult * (float)(sheenBoost * Math.Sin(Math.PI * t));
                float vignettePeak = options.MaximizeStyle == WindowMaximizeAnimationStyle.StudioZoom ? 0.14f : 0.10f;
                float backdrop = vignetteMult * (float)(vignettePeak * Math.Sin(Math.PI * t));
                return new TransitionFrameState(bounds, opacity, Math.Max(0f, radius), 0.0f, shadow, rim, sheen, (float)t, backdrop);
            }

            case WindowTransitionKind.Unmaximize:
            default:
            {
                // CRITICAL: Never allow posT > 1.0 during Unmaximize!
                // Because SC_RESTORE already resized the real window to dstRect before motion starts,
                // any overshoot past 1.0 would shrink the overlay smaller than dstRect and expose the real window edges!
                double curveT = ApplyCurve(t, options.Curve, allowOvershoot: false);
                double posT = options.MaximizeStyle switch
                {
                    WindowMaximizeAnimationStyle.VelvetSnap =>
                        options.Curve == WindowAnimationCurve.Silky
                            ? EaseOutExpo(t)
                            : EaseOutExpo(t) * 0.65 + curveT * 0.35,
                    WindowMaximizeAnimationStyle.SpringExpand =>
                        EaseOutQuint(t) * 0.55 + curveT * 0.45,
                    WindowMaximizeAnimationStyle.SilkCrossfade =>
                        EaseOutQuart(t) * 0.50 + curveT * 0.50,
                    WindowMaximizeAnimationStyle.StudioZoom =>
                        EaseOutQuint(t) * 0.55 + curveT * 0.45,
                    _ => curveT
                };
                posT = Clamp01(posT);

                // Always start from exact maximized srcRect and strictly contain dstRect at every t
                TransitionRectF bounds;
                if (options.MaximizeStyle == WindowMaximizeAnimationStyle.CenterBloom)
                {
                    double edgeSlow = Math.Clamp(posT * 0.78 + SmoothStep(t) * 0.22, 0.0, posT);
                    double blend = Math.Clamp(0.45 * depth, 0.20, 0.70);
                    double edgeT = posT + (edgeSlow - posT) * blend;

                    float left = (float)(srcRect.Left + (dstRect.Left - srcRect.Left) * edgeT);
                    float top = (float)(srcRect.Top + (dstRect.Top - srcRect.Top) * posT);
                    float right = (float)(srcRect.Right + (dstRect.Right - srcRect.Right) * edgeT);
                    float bottom = (float)(srcRect.Bottom + (dstRect.Bottom - srcRect.Bottom) * posT);
                    bounds = new TransitionRectF(
                        Math.Min(left, dstRect.Left),
                        Math.Min(top, dstRect.Top),
                        Math.Max(right, dstRect.Right),
                        Math.Max(bottom, dstRect.Bottom));
                }
                else
                {
                    bounds = LerpRect(srcRect, dstRect, posT);
                }

                float opacity = t > 0.88
                    ? (float)(1.0 - SmoothStep((t - 0.88) / 0.12))
                    : 1.0f;

                float radius = Math.Min(8.0f, targetRadius) * (float)posT;
                float shadow = options.MaximizeStyle == WindowMaximizeAnimationStyle.SilkCrossfade
                    ? shadowMult * (float)(0.22 * Math.Sin(Math.PI * t))
                    : shadowMult * (float)(0.38 * Math.Sin(Math.PI * t));
                float rimBoost = options.MaximizeStyle switch
                {
                    WindowMaximizeAnimationStyle.StudioZoom => 0.46f,
                    WindowMaximizeAnimationStyle.SilkCrossfade => 0.12f,
                    _ => 0.30f
                };
                float rim = sheenMult * (float)(rimBoost * Math.Sin(Math.PI * t));
                float sheen = sheenMult * (float)((options.MaximizeStyle == WindowMaximizeAnimationStyle.SilkCrossfade ? 0.05f : 0.14f) * Math.Sin(Math.PI * t));
                float backdrop = vignetteMult * (float)(0.08 * (1.0 - SmoothStep(t)));
                return new TransitionFrameState(bounds, opacity, Math.Max(0f, radius), 0.0f, shadow, rim, sheen, 1.0f - (float)t, backdrop);
            }
        }
    }
}
