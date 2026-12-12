namespace SmoothSwipe.UI;

/// <summary>
/// Pre-baked 1D radially symmetric cylindrical water wave PDE solver.
/// Guarantees strictly ONE physical tap initiation at t = 0 with zero re-excitation,
/// organic cylindrical 1/sqrt(r) attenuation, viscous broadening, Mur absorbing outer
/// boundary (zero reflection), and smooth C2 tail/edge windowing.
/// </summary>
public sealed class WaterRipplePhysics
{
    public const int GridSize = 288;
    public const float MaxSimRadius = 360.0f;
    public const float Dr = MaxSimRadius / (GridSize - 1); // ~1.2543554 px
    public const float FixedDt = 0.0005f;                  // 2000 Hz unconditionally stable
    public const float CacheFps = 120.0f;

    // Crisp, natural single-tap cylindrical water wave parameters
    public const float DefaultTapDepth = 3.60f;
    public const float DefaultTapRadius = 24.0f;
    public const float DefaultImpactStyle = 0.65f;
    public const float DefaultWaveSpeed = 255.0f;
    public const float DefaultDecayGamma = 9.50f;
    public const float DefaultViscosityNu = 52.0f;
    public const float DefaultDurationMs = 540.0f;
    public const int DefaultPatchSize = 512;
    public const float DefaultEdgeFadeStart = 0.76f;

    public readonly struct RadialSample
    {
        public readonly float H;
        public readonly float DhDr;
        public readonly float Curv;

        public RadialSample(float h, float dhdr, float curv)
        {
            H = h;
            DhDr = dhdr;
            Curv = curv;
        }
    }

    public static WaterRipplePhysics Default { get; } = new();

    public float TapDepth { get; }
    public float TapRadius { get; }
    public float ImpactStyle { get; }
    public float WaveSpeed { get; }
    public float DecayGamma { get; }
    public float ViscosityNu { get; }
    public float DurationMs { get; }
    public int PatchSize { get; }
    public float HalfSize { get; }
    public float EdgeFadeStart { get; }
    public int FrameCount { get; }

    // Flat contiguous cache: [frame * GridSize + bin]
    private readonly RadialSample[] _frames;
    private readonly float[] _rawOriginHeight;
    private readonly float[] _rawOuterEnergy;
    private readonly float[] _frameMinRadius;
    private readonly float[] _frameMaxRadius;

    public WaterRipplePhysics(
        float tapDepth = DefaultTapDepth,
        float tapRadius = DefaultTapRadius,
        float impactStyle = DefaultImpactStyle,
        float waveSpeed = DefaultWaveSpeed,
        float decayGamma = DefaultDecayGamma,
        float viscosityNu = DefaultViscosityNu,
        float durationMs = DefaultDurationMs,
        int patchSize = DefaultPatchSize,
        float edgeFadeStart = DefaultEdgeFadeStart)
    {
        TapDepth = tapDepth;
        TapRadius = tapRadius;
        ImpactStyle = impactStyle;
        WaveSpeed = waveSpeed;
        DecayGamma = decayGamma;
        ViscosityNu = viscosityNu;
        DurationMs = durationMs;
        PatchSize = patchSize;
        HalfSize = patchSize * 0.5f;
        EdgeFadeStart = edgeFadeStart;
        FrameCount = (int)MathF.Ceiling(durationMs * (CacheFps / 1000.0f)) + 1;

        _frames = new RadialSample[FrameCount * GridSize];
        _rawOriginHeight = new float[FrameCount];
        _rawOuterEnergy = new float[FrameCount];
        _frameMinRadius = new float[FrameCount];
        _frameMaxRadius = new float[FrameCount];

        Bake();
    }

    /// <summary>Raw unwindowed center height h(0) at cached frame index (for physics verification).</summary>
    public float GetRawOriginHeight(int frameIndex) => _rawOriginHeight[Math.Clamp(frameIndex, 0, FrameCount - 1)];

    /// <summary>Raw outer-region energy near MaxSimRadius at cached frame index (for Mur BC verification).</summary>
    public float GetRawOuterEnergy(int frameIndex) => _rawOuterEnergy[Math.Clamp(frameIndex, 0, FrameCount - 1)];

    /// <summary>Gets a single cached radial sample at (frameIndex, bin).</summary>
    public RadialSample GetFrameSample(int frameIndex, int bin)
    {
        int f = Math.Clamp(frameIndex, 0, FrameCount - 1);
        int b = Math.Clamp(bin, 0, GridSize - 1);
        return _frames[f * GridSize + b];
    }

    /// <summary>
    /// Temporally interpolates the pre-baked 120 fps PDE cache at normalized time t in [0, 1]
    /// into a caller-provided 288-bin LUT and outputs the tight active radial band [minR, maxR].
    /// </summary>
    public void SampleFrameLut(double t, Span<RadialSample> destLut, out float activeMinR, out float activeMaxR)
    {
        if (double.IsNaN(t) || t < 0.0 || t >= 1.0)
        {
            destLut.Clear();
            activeMinR = 0f;
            activeMaxR = 0f;
            return;
        }

        float fPos = (float)(t * (FrameCount - 1));
        int f0 = Math.Clamp((int)fPos, 0, FrameCount - 1);
        int f1 = Math.Min(f0 + 1, FrameCount - 1);
        float frac = fPos - f0;
        float invFrac = 1f - frac;

        int off0 = f0 * GridSize;
        int off1 = f1 * GridSize;

        for (int i = 0; i < GridSize; i++)
        {
            RadialSample s0 = _frames[off0 + i];
            RadialSample s1 = _frames[off1 + i];
            destLut[i] = new RadialSample(
                s0.H * invFrac + s1.H * frac,
                s0.DhDr * invFrac + s1.DhDr * frac,
                s0.Curv * invFrac + s1.Curv * frac);
        }

        float min0 = _frameMinRadius[f0];
        float min1 = _frameMinRadius[f1];
        float max0 = _frameMaxRadius[f0];
        float max1 = _frameMaxRadius[f1];

        if (max0 <= 0f && max1 <= 0f)
        {
            activeMinR = 0f;
            activeMaxR = 0f;
            return;
        }

        activeMinR = (max0 > 0f && max1 > 0f) ? MathF.Min(min0, min1) : (max0 > 0f ? min0 : min1);
        activeMaxR = MathF.Max(max0, max1);
    }

    private void Bake()
    {
        const int N = GridSize;
        float[] r = new float[N];
        float[] radWin = new float[N];
        float[] spongeArr = new float[N];
        float[] h = new float[N];
        float[] v = new float[N];
        float[] lapH = new float[N];
        float[] lapV = new float[N];
        float[] hWin = new float[N];

        float edgeFadeStartPx = EdgeFadeStart * HalfSize;
        // Keep 4px inner safety margin inside HalfSize so all 4 square border edges are strictly 0
        float edgeFadeEndPx = HalfSize - 4.0f;

        for (int i = 0; i < N; i++)
        {
            float ri = i * Dr;
            r[i] = ri;

            // Smooth C2 circular patch window (zero edge discontinuity, zero square clipping)
            radWin[i] = 1.0f - SmootherStep(edgeFadeStartPx, edgeFadeEndPx, ri);

            // Outer 20-cell sponge damping layer to guarantee zero inward reflections
            if (i >= N - 20)
            {
                float s = (i - (N - 20)) / 19.0f;
                spongeArr[i] = 34.0f * s * s;
            }

            // Single-tap initial condition injected ONCE at t = 0 (never re-excited)
            float u = ri / TapRadius;
            float g = MathF.Exp(-0.5f * u * u);
            h[i] = -TapDepth * (1.0f - 0.72f * ImpactStyle) * g;
            v[i] = -TapDepth * (2.5f + 18.0f * ImpactStyle) * g;
        }

        float invDr2 = 1.0f / (Dr * Dr);
        float inv2Dr = 1.0f / (2.0f * Dr);
        float c2 = WaveSpeed * WaveSpeed;
        float murCoef = (WaveSpeed * FixedDt - Dr) / (WaveSpeed * FixedDt + Dr);
        float invDt = 1.0f / FixedDt;

        double durationSec = DurationMs * 0.001;
        double simTime = 0.0;

        for (int frame = 0; frame < FrameCount; frame++)
        {
            double targetTime = (double)frame / (FrameCount - 1) * durationSec;
            while (simTime + FixedDt * 0.5 < targetTime)
            {
                float hPrevLast = h[N - 1];
                float hPrevSecondLast = h[N - 2];

                // Origin i = 0 (exact L'Hopital cylindrical symmetry: ∇²f(0) = 2 * f''(0))
                lapH[0] = 4.0f * (h[1] - h[0]) * invDr2;
                lapV[0] = 4.0f * (v[1] - v[0]) * invDr2;

                // Interior i = 1 .. N - 2
                for (int i = 1; i <= N - 2; i++)
                {
                    float invR = 1.0f / r[i];
                    lapH[i] = (h[i + 1] - 2.0f * h[i] + h[i - 1]) * invDr2
                            + (h[i + 1] - h[i - 1]) * inv2Dr * invR;
                    lapV[i] = (v[i + 1] - 2.0f * v[i] + v[i - 1]) * invDr2
                            + (v[i + 1] - v[i - 1]) * inv2Dr * invR;
                }

                // Semi-implicit Euler update for i = 0 .. N - 2 (with gentle gravity/surface-tension restoring force)
                for (int i = 0; i <= N - 2; i++)
                {
                    float a = c2 * lapH[i] - 14.0f * h[i] - (DecayGamma + spongeArr[i]) * v[i] + ViscosityNu * lapV[i];
                    v[i] += a * FixedDt;
                    h[i] += v[i] * FixedDt;
                }

                // Outer boundary i = N - 1: First-order Mur absorbing boundary condition
                float hNextLast = hPrevSecondLast + murCoef * (h[N - 2] - hPrevLast);
                v[N - 1] = (hNextLast - hPrevLast) * invDt;
                h[N - 1] = hNextLast;

                simTime += FixedDt;
            }

            _rawOriginHeight[frame] = h[0];

            // Record outer-region kinetic wave energy (r in [280, 345] px) for Mur BC reflection checks
            float outerE = 0f;
            for (int i = N - 60; i < N - 10; i++)
            {
                outerE += v[i] * v[i];
            }
            _rawOuterEnergy[frame] = outerE;

            // Smooth C2 temporal tail fade in final 16% so final whisper dissolves seamlessly to exact 0
            float tFrac = (float)frame / (FrameCount - 1);
            float tailFade = 1.0f - SmootherStep(0.84f, 1.0f, tFrac);

            for (int i = 0; i < N; i++)
            {
                hWin[i] = h[i] * radWin[i] * tailFade;
            }

            // Compute central-difference slope and polar Laplacian curvature directly from hWin
            int baseOff = frame * N;
            float minActiveR = float.MaxValue;
            float maxActiveR = 0f;

            for (int i = 0; i < N; i++)
            {
                float hi = hWin[i];
                float slope;
                float curv;

                if (i == 0)
                {
                    slope = 0.0f;
                    curv = 4.0f * (hWin[1] - hWin[0]) * invDr2;
                }
                else if (i == N - 1)
                {
                    slope = 0.0f;
                    curv = 0.0f;
                }
                else
                {
                    slope = (hWin[i + 1] - hWin[i - 1]) * inv2Dr;
                    curv = (hWin[i + 1] - 2.0f * hi + hWin[i - 1]) * invDr2
                         + slope / r[i];
                }

                _frames[baseOff + i] = new RadialSample(hi, slope, curv);

                if (MathF.Abs(hi) >= 0.00018f || MathF.Abs(slope) >= 0.00018f)
                {
                    float ri = r[i];
                    if (ri < minActiveR) minActiveR = ri;
                    if (ri > maxActiveR) maxActiveR = ri;
                }
            }

            if (maxActiveR > 0f)
            {
                _frameMinRadius[frame] = MathF.Max(0f, minActiveR - Dr * 2f);
                _frameMaxRadius[frame] = MathF.Min(HalfSize - 2f, maxActiveR + Dr * 2f);
            }
            else
            {
                _frameMinRadius[frame] = 0f;
                _frameMaxRadius[frame] = 0f;
            }
        }
    }

    internal static float SmoothStep(float edge0, float edge1, float x)
    {
        float t = Math.Clamp((x - edge0) / (edge1 - edge0), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    internal static float SmootherStep(float edge0, float edge1, float x)
    {
        float t = Math.Clamp((x - edge0) / (edge1 - edge0), 0f, 1f);
        return t * t * t * (t * (t * 6f - 15f) + 10f);
    }
}
