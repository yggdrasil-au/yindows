#nullable enable
using System;
using System.Collections.Generic;
using yggdrasilKernel.Contracts.OS;

namespace yggdrasilKernel.UI.Core;

public enum LiveMotionState {
    Idle = 0,
    RampingUp = 1,
    Running = 2,
    Settling = 3,
    Settled = 4,
}

public readonly record struct DynamicKeyframeRef(double Hour, string RelativePath);

/// <summary>
/// Tracks macOS-inspired unified live wallpaper continuity, easing curves,
/// circadian time-of-day buckets, and Desktop occlusion pausing.
/// </summary>
public sealed class LiveBackgroundSessionState {
    /* :: :: Constants :: START :: */

    public const double RampUpDurationSeconds = 0.9;
    public const double SettleDurationSeconds = 1.8;
    public const double MaxDeltaSeconds = 0.25;

    /* :: :: Constants :: END :: */
    // //
    /* :: :: Fields :: START :: */

    private bool _isLockedOrLogin;
    private bool _hasRenderedInitialFrame;
    private double _rampStartRate;
    private double _rampElapsed;
    private double _settleStartRate;
    private double _settleElapsed;
    private LiveDesktopBehavior _desktopBehavior = LiveDesktopBehavior.SettleOnUnlock;

    /* :: :: Fields :: END :: */
    // //
    /* :: :: Properties :: START :: */

    public double PhaseSeconds { get; private set; }
    public double MotionRate { get; private set; }
    public LiveMotionState MotionState { get; private set; } = LiveMotionState.Idle;
    public string ActivePackId { get; private set; } = "procedural.aurora";
    public BackgroundMode ActiveMode { get; private set; } = BackgroundMode.LiveAnimated;
    public DateTime LastFrameTimestamp { get; private set; } = DateTime.MinValue;
    public int LastRenderedSolarBucket { get; private set; } = -1;
    public bool IsLockedOrLogin => _isLockedOrLogin;
    public LiveDesktopBehavior DesktopBehavior => _desktopBehavior;

    /* :: :: Properties :: END :: */
    // //
    /* :: :: Transitions :: START :: */

    public void EnterLockedOrLogin(string packId, BackgroundMode mode, DateTime now) {
        string normalizedPack = NormalizePackId(packId, mode);
        bool samePack = string.Equals(ActivePackId, normalizedPack, StringComparison.OrdinalIgnoreCase);

        _isLockedOrLogin = true;
        ActivePackId = normalizedPack;
        ActiveMode = mode;
        LastFrameTimestamp = now;
        _hasRenderedInitialFrame = false;
        LastRenderedSolarBucket = -1;

        if (!samePack) {
            PhaseSeconds = 0.0;
            MotionRate = 0.0;
        }

        if (mode == BackgroundMode.DynamicTimeOfDay) {
            MotionRate = 0.0;
            MotionState = LiveMotionState.Settled;
            return;
        }

        if (MotionRate >= 0.999) {
            MotionRate = 1.0;
            MotionState = LiveMotionState.Running;
        } else {
            _rampStartRate = MotionRate;
            _rampElapsed = 0.0;
            MotionState = LiveMotionState.RampingUp;
        }
    }

    public void EnterDesktop(
        string packId,
        BackgroundMode mode,
        LiveDesktopBehavior behavior,
        DateTime now,
        bool forcePreviewSettle = false
    ) {
        string normalizedPack = NormalizePackId(packId, mode);
        bool samePack = string.Equals(ActivePackId, normalizedPack, StringComparison.OrdinalIgnoreCase);

        _isLockedOrLogin = false;
        _desktopBehavior = behavior;
        ActivePackId = normalizedPack;
        ActiveMode = mode;
        LastFrameTimestamp = now;
        _hasRenderedInitialFrame = false;
        LastRenderedSolarBucket = -1;

        if (!samePack) {
            PhaseSeconds = 0.0;
            MotionRate = 0.0;
        }

        if (mode == BackgroundMode.DynamicTimeOfDay) {
            MotionRate = 0.0;
            MotionState = LiveMotionState.Settled;
            return;
        }

        if (behavior == LiveDesktopBehavior.AlwaysAnimate) {
            if (MotionRate >= 0.999) {
                MotionRate = 1.0;
                MotionState = LiveMotionState.Running;
            } else {
                _rampStartRate = MotionRate;
                _rampElapsed = 0.0;
                MotionState = LiveMotionState.RampingUp;
            }
            return;
        }

        double startRate = forcePreviewSettle ? 1.0 : Math.Max(0.25, MotionRate);
        if (!samePack && !forcePreviewSettle) {
            startRate = 1.0;
        }
        _settleStartRate = Math.Clamp(startRate, 0.0, 1.0);
        _settleElapsed = 0.0;
        MotionRate = _settleStartRate;
        MotionState = LiveMotionState.Settling;
    }

    public bool Advance(DateTime now, int targetFps, bool isDesktopOccluded) {
        int clampedFps = Math.Clamp(targetFps, 5, 30);

        if (!_hasRenderedInitialFrame) {
            _hasRenderedInitialFrame = true;
            LastFrameTimestamp = now;
            if (ActiveMode == BackgroundMode.DynamicTimeOfDay) {
                LastRenderedSolarBucket = ComputeSolarBucket(now);
            }
            return true;
        }

        if (ActiveMode == BackgroundMode.DynamicTimeOfDay) {
            int bucket = ComputeSolarBucket(now);
            if (bucket != LastRenderedSolarBucket) {
                LastRenderedSolarBucket = bucket;
                LastFrameTimestamp = now;
                return true;
            }
            return false;
        }

        if (!_isLockedOrLogin && _desktopBehavior == LiveDesktopBehavior.AlwaysAnimate && isDesktopOccluded) {
            LastFrameTimestamp = now;
            return false;
        }

        if (MotionState == LiveMotionState.Settled || MotionState == LiveMotionState.Idle) {
            LastFrameTimestamp = now;
            return false;
        }

        double elapsedMs = LastFrameTimestamp == DateTime.MinValue
            ? 1000.0
            : (now - LastFrameTimestamp).TotalMilliseconds;
        if (elapsedMs < 0.0) {
            LastFrameTimestamp = now;
            return false;
        }

        double minIntervalMs = 1000.0 / clampedFps;
        if (elapsedMs < minIntervalMs) {
            return false;
        }

        double dt = Math.Clamp(elapsedMs / 1000.0, 0.0, MaxDeltaSeconds);
        LastFrameTimestamp = now;

        if (MotionState == LiveMotionState.RampingUp) {
            _rampElapsed += dt;
            double u = Math.Clamp(_rampElapsed / RampUpDurationSeconds, 0.0, 1.0);
            double ease = 1.0 - (1.0 - u) * (1.0 - u);
            MotionRate = _rampStartRate + (1.0 - _rampStartRate) * ease;
            PhaseSeconds += dt * MotionRate;
            if (u >= 1.0) {
                MotionRate = 1.0;
                MotionState = LiveMotionState.Running;
            }
            return true;
        }

        if (MotionState == LiveMotionState.Running) {
            MotionRate = 1.0;
            PhaseSeconds += dt;
            return true;
        }

        if (MotionState == LiveMotionState.Settling) {
            _settleElapsed += dt;
            double u = Math.Clamp(_settleElapsed / SettleDurationSeconds, 0.0, 1.0);
            double oneMinusU = 1.0 - u;
            MotionRate = _settleStartRate * oneMinusU * oneMinusU * oneMinusU;
            PhaseSeconds += dt * MotionRate;
            if (u >= 1.0 || MotionRate <= 0.002) {
                MotionRate = 0.0;
                MotionState = LiveMotionState.Settled;
            }
            return true;
        }

        return false;
    }

    public static int ComputeSolarBucket(DateTime localNow) {
        int totalMinutes = localNow.Hour * 60 + localNow.Minute;
        return totalMinutes / 2;
    }

    public static double ComputeLocalHour24(DateTime localNow) {
        return localNow.Hour + localNow.Minute / 60.0 + localNow.Second / 3600.0;
    }

    private static string NormalizePackId(string? packId, BackgroundMode mode) {
        if (!string.IsNullOrWhiteSpace(packId)) {
            return packId.Trim();
        }
        return mode == BackgroundMode.DynamicTimeOfDay ? "procedural.solar" : "procedural.aurora";
    }

    /* :: :: Transitions :: END :: */
}

/// <summary>
/// Pure software pixel renderer for Tier 1 procedural scenes, Tier 2 solar circadian
/// keyframes & disk manifest blending, and zero-allocation buffer writes.
/// </summary>
public static class LiveBackgroundRenderer {
    /* :: :: Constants :: START :: */

    public const int DefaultRenderWidth = 320;
    public const int DefaultRenderHeight = 180;

    private static readonly int[] SinLut = BuildSinLut();

    private readonly record struct SolarStop(
        double Hour,
        uint ZenithArgb,
        uint MidArgb,
        uint HorizonArgb,
        uint MountainFarArgb,
        uint MountainNearArgb,
        uint CelestialArgb,
        int NightStars256
    );

    private static readonly SolarStop[] SolarStops = {
        new(0.0,  0xFF050816u, 0xFF0B142Bu, 0xFF14213Du, 0xFF0A1020u, 0xFF050810u, 0xFFDCE6FFu, 255),
        new(5.0,  0xFF0E1738u, 0xFF282B5Eu, 0xFF6B4E71u, 0xFF1A1E36u, 0xFF0D1020u, 0xFFFFDFB0u, 180),
        new(6.5,  0xFF26407Du, 0xFF8A5A7Au, 0xFFE89A68u, 0xFF2E2A45u, 0xFF171426u, 0xFFFFE599u, 45),
        new(9.0,  0xFF1E6BB8u, 0xFF5DA4E3u, 0xFFBCE1F7u, 0xFF3E6485u, 0xFF213A52u, 0xFFFFF4C2u, 0),
        new(13.0, 0xFF0E5CA8u, 0xFF4395DCu, 0xFFCDE9F9u, 0xFF396182u, 0xFF1D364Cu, 0xFFFFFFE0u, 0),
        new(17.5, 0xFF205493u, 0xFF6A84B8u, 0xFFF2C28Au, 0xFF364564u, 0xFF1B2436u, 0xFFFFDC96u, 0),
        new(19.2, 0xFF242B61u, 0xFF87466Eu, 0xFFE87A54u, 0xFF271F38u, 0xFF130F20u, 0xFFFFAA66u, 60),
        new(21.0, 0xFF0A102Au, 0xFF161F45u, 0xFF2D3059u, 0xFF0E1328u, 0xFF070914u, 0xFFDCE6FFu, 220),
    };

    /* :: :: Constants :: END :: */
    // //
    /* :: :: Procedural Scenes :: START :: */

    public static void RenderProcedural(
        string packId,
        double phaseSeconds,
        double localHour24,
        int[] dst,
        int width,
        int height
    ) {
        if (dst is null || width <= 0 || height <= 0 || dst.Length < width * height) {
            return;
        }

        if (string.Equals(packId, "procedural.ocean", StringComparison.OrdinalIgnoreCase)) {
            RenderOcean(phaseSeconds, dst, width, height);
            return;
        }
        if (string.Equals(packId, "procedural.cosmos", StringComparison.OrdinalIgnoreCase)) {
            RenderCosmos(phaseSeconds, dst, width, height);
            return;
        }
        if (string.Equals(packId, "procedural.solar", StringComparison.OrdinalIgnoreCase)) {
            RenderSolar(phaseSeconds, localHour24, dst, width, height);
            return;
        }

        RenderAurora(phaseSeconds, dst, width, height);
    }

    private static void RenderAurora(double phase, int[] dst, int width, int height) {
        int t1 = (int)(phase * 14.0);
        int t2 = (int)(phase * 9.0);
        int t3 = (int)(phase * 21.0);

        for (int y = 0; y < height; y++) {
            int fy = (y * 255) / Math.Max(1, height - 1);
            int skyR = LerpByte(4, 14, fy);
            int skyG = LerpByte(8, 28, fy);
            int skyB = LerpByte(24, 52, fy);
            int rowOffset = y * width;

            for (int x = 0; x < width; x++) {
                int r = skyR;
                int g = skyG;
                int b = skyB;

                int w1 = SinAt((x * 180) / width + t1) * height / 14000;
                int w2 = SinAt((x * 260) / width - t2 + 70) * height / 16000;
                int w3 = SinAt((x * 340) / width + t3 + 150) * height / 18000;

                int c1Y = height * 36 / 100 + w1;
                int c2Y = height * 48 / 100 + w2;
                int c3Y = height * 28 / 100 + w3;

                int d1 = y - c1Y;
                if (d1 >= -height / 6 && d1 <= height / 3) {
                    int shimmer = 140 + (SinAt((x * 520) / width + t3 * 2) >> 4);
                    int band = d1 < 0 ? 255 + (d1 * 255) / Math.Max(1, height / 6) : 255 - (d1 * 255) / Math.Max(1, height / 3);
                    int weight = Math.Clamp((band * Math.Clamp(shimmer, 40, 255)) >> 8, 0, 255);
                    r += (22 * weight) >> 9;
                    g += (226 * weight) >> 9;
                    b += (176 * weight) >> 9;
                }

                int d2 = y - c2Y;
                if (d2 >= -height / 7 && d2 <= height / 4) {
                    int shimmer = 130 + (SinAt((x * 410) / width - t1 * 2 + 44) >> 4);
                    int band = d2 < 0 ? 255 + (d2 * 255) / Math.Max(1, height / 7) : 255 - (d2 * 255) / Math.Max(1, height / 4);
                    int weight = Math.Clamp((band * Math.Clamp(shimmer, 40, 255)) >> 8, 0, 255);
                    r += (42 * weight) >> 9;
                    g += (245 * weight) >> 9;
                    b += (152 * weight) >> 9;
                }

                int d3 = y - c3Y;
                if (d3 >= -height / 7 && d3 <= height / 4) {
                    int shimmer = 115 + (SinAt((x * 360) / width + t2 * 3 + 120) >> 4);
                    int band = d3 < 0 ? 255 + (d3 * 255) / Math.Max(1, height / 7) : 255 - (d3 * 255) / Math.Max(1, height / 4);
                    int weight = Math.Clamp((band * Math.Clamp(shimmer, 30, 255)) >> 8, 0, 255);
                    r += (122 * weight) >> 9;
                    g += (66 * weight) >> 9;
                    b += (244 * weight) >> 9;
                }

                if (r > 255) {
                    r = 255;
                }
                if (g > 255) {
                    g = 255;
                }
                if (b > 255) {
                    b = 255;
                }
                dst[rowOffset + x] = unchecked((int)0xFF000000u) | (r << 16) | (g << 8) | b;
            }
        }

        DrawStars(dst, width, height, 68, 220, phase * 0.25, maxYFraction: 65, seedBase: 19);
    }

    private static void RenderOcean(double phase, int[] dst, int width, int height) {
        int t1 = (int)(phase * 16.0);
        int t2 = (int)(phase * 11.0);
        int t3 = (int)(phase * 23.0);
        int horizonY = height * 42 / 100;

        for (int y = 0; y < height; y++) {
            int rowOffset = y * width;
            int rBase;
            int gBase;
            int bBase;

            if (y < horizonY) {
                int f = (y * 255) / Math.Max(1, horizonY);
                rBase = LerpByte(8, 32, f);
                gBase = LerpByte(26, 98, f);
                bBase = LerpByte(62, 152, f);
            } else {
                int f = ((y - horizonY) * 255) / Math.Max(1, height - horizonY);
                rBase = LerpByte(12, 4, f);
                gBase = LerpByte(72, 22, f);
                bBase = LerpByte(128, 48, f);
            }

            for (int x = 0; x < width; x++) {
                int r = rBase;
                int g = gBase;
                int b = bBase;

                // Subtle horizon glow pocket drifting gently horizontally.
                int sunX = width / 2 + (SinAt(t2 / 2) * width) / 5120;
                int dx = x - sunX;
                int dy = y - horizonY;
                int distSq = dx * dx + dy * dy * 4;
                int glowRadiusSq = (width / 3) * (width / 3);
                if (distSq < glowRadiusSq) {
                    int glow = ((glowRadiusSq - distSq) * 90) / Math.Max(1, glowRadiusSq);
                    r += glow;
                    g += (glow * 3) / 4;
                    b += glow / 2;
                }

                // 4 layered flowing wave ribbons.
                for (int layer = 0; layer < 4; layer++) {
                    int baseWaveY = horizonY + (height - horizonY) * (layer * 2 + 1) / 9;
                    int amp = 5 + layer * 3;
                    int freq = 220 + layer * 60;
                    int speed = (layer % 2 == 0 ? 1 : -1) * (t1 + layer * t3 / 3);
                    int waveY = baseWaveY + (SinAt((x * freq) / width + speed + layer * 53) * amp) / 1024;
                    if (y >= waveY) {
                        int depthFade = Math.Clamp((y - waveY) * 6, 0, 255);
                        int crest = (y - waveY <= 2) ? 65 : 0;
                        int wr = LerpByte(18 + layer * 6, 4 + layer * 2, depthFade) + crest / 2;
                        int wg = LerpByte(108 + layer * 18, 28 + layer * 8, depthFade) + crest;
                        int wb = LerpByte(168 + layer * 14, 62 + layer * 10, depthFade) + crest;
                        r = wr;
                        g = wg;
                        b = wb;
                    }
                }

                if (r > 255) {
                    r = 255;
                }
                if (g > 255) {
                    g = 255;
                }
                if (b > 255) {
                    b = 255;
                }
                dst[rowOffset + x] = unchecked((int)0xFF000000u) | (r << 16) | (g << 8) | b;
            }
        }
    }

    private static void RenderCosmos(double phase, int[] dst, int width, int height) {
        int driftA = (int)(phase * 7.0);
        int driftB = (int)(phase * 5.0);

        int neb1X = width * 32 / 100 + (SinAt(driftA) * width) / 12000;
        int neb1Y = height * 42 / 100 + (SinAt(driftB + 64) * height) / 14000;
        int neb2X = width * 70 / 100 + (SinAt(-driftB + 110) * width) / 10000;
        int neb2Y = height * 58 / 100 + (SinAt(driftA + 180) * height) / 12000;
        int r1Sq = (width / 2) * (width / 2);
        int r2Sq = (width * 2 / 5) * (width * 2 / 5);

        for (int y = 0; y < height; y++) {
            int fy = (y * 255) / Math.Max(1, height - 1);
            int baseR = LerpByte(4, 12, fy);
            int baseG = LerpByte(6, 10, fy);
            int baseB = LerpByte(18, 34, fy);
            int rowOffset = y * width;

            for (int x = 0; x < width; x++) {
                int r = baseR;
                int g = baseG;
                int b = baseB;

                int dx1 = x - neb1X;
                int dy1 = y - neb1Y;
                int d1Sq = dx1 * dx1 + dy1 * dy1 * 2;
                if (d1Sq < r1Sq) {
                    int w = ((r1Sq - d1Sq) * 140) / Math.Max(1, r1Sq);
                    r += (w * 72) >> 8;
                    g += (w * 28) >> 8;
                    b += (w * 165) >> 8;
                }

                int dx2 = x - neb2X;
                int dy2 = y - neb2Y;
                int d2Sq = dx2 * dx2 + dy2 * dy2 * 2;
                if (d2Sq < r2Sq) {
                    int w = ((r2Sq - d2Sq) * 120) / Math.Max(1, r2Sq);
                    r += (w * 18) >> 8;
                    g += (w * 96) >> 8;
                    b += (w * 180) >> 8;
                }

                if (r > 255) {
                    r = 255;
                }
                if (g > 255) {
                    g = 255;
                }
                if (b > 255) {
                    b = 255;
                }
                dst[rowOffset + x] = unchecked((int)0xFF000000u) | (r << 16) | (g << 8) | b;
            }
        }

        // Three parallax drifting star layers.
        DrawStars(dst, width, height, 60, 150, phase * 1.4, maxYFraction: 100, seedBase: 11);
        DrawStars(dst, width, height, 42, 200, phase * 3.0, maxYFraction: 100, seedBase: 37);
        DrawStars(dst, width, height, 22, 255, phase * 5.2, maxYFraction: 100, seedBase: 73);
    }

    private static void RenderSolar(double phase, double localHour24, int[] dst, int width, int height) {
        double h = localHour24 % 24.0;
        if (h < 0.0) {
            h += 24.0;
        }

        SolarStop a = SolarStops[SolarStops.Length - 1];
        SolarStop b = SolarStops[0];
        double span = (24.0 - a.Hour) + b.Hour;
        double offset = h >= a.Hour ? h - a.Hour : (24.0 - a.Hour) + h;

        for (int i = 0; i < SolarStops.Length - 1; i++) {
            if (h >= SolarStops[i].Hour && h < SolarStops[i + 1].Hour) {
                a = SolarStops[i];
                b = SolarStops[i + 1];
                span = Math.Max(0.001, b.Hour - a.Hour);
                offset = h - a.Hour;
                break;
            }
        }

        int t256 = Math.Clamp((int)((offset * 256.0) / span), 0, 256);
        uint zenith = LerpArgb(a.ZenithArgb, b.ZenithArgb, t256);
        uint mid = LerpArgb(a.MidArgb, b.MidArgb, t256);
        uint horizon = LerpArgb(a.HorizonArgb, b.HorizonArgb, t256);
        uint mtnFar = LerpArgb(a.MountainFarArgb, b.MountainFarArgb, t256);
        uint mtnNear = LerpArgb(a.MountainNearArgb, b.MountainNearArgb, t256);
        uint celColor = LerpArgb(a.CelestialArgb, b.CelestialArgb, t256);
        int starAlpha = a.NightStars256 + (((b.NightStars256 - a.NightStars256) * t256) >> 8);

        bool isDay = h >= 6.0 && h < 19.5;
        double arcFrac = isDay ? (h - 6.0) / 13.5 : ((h >= 19.5 ? h - 19.5 : h + 4.5) / 10.5);
        int celX = (int)(width * (0.14 + 0.72 * arcFrac));
        int celY = (int)(height * (0.68 - Math.Sin(Math.Clamp(arcFrac, 0.0, 1.0) * Math.PI) * 0.50));
        int celRadius = Math.Max(6, height / 15);
        int haloRadiusSq = (celRadius * 5) * (celRadius * 5);
        int celRadiusSq = celRadius * celRadius;

        int midY = height * 46 / 100;
        int horizonY = height * 72 / 100;

        for (int y = 0; y < height; y++) {
            uint sky = y < midY
                ? LerpArgb(zenith, mid, (y * 256) / Math.Max(1, midY))
                : LerpArgb(mid, horizon, Math.Clamp(((y - midY) * 256) / Math.Max(1, horizonY - midY), 0, 256));

            int sr = (int)((sky >> 16) & 0xFFu);
            int sg = (int)((sky >> 8) & 0xFFu);
            int sb = (int)(sky & 0xFFu);
            int rowOffset = y * width;

            for (int x = 0; x < width; x++) {
                int r = sr;
                int g = sg;
                int bCol = sb;

                int dx = x - celX;
                int dy = y - celY;
                int dSq = dx * dx + dy * dy;
                if (dSq <= celRadiusSq) {
                    r = (int)((celColor >> 16) & 0xFFu);
                    g = (int)((celColor >> 8) & 0xFFu);
                    bCol = (int)(celColor & 0xFFu);
                } else if (dSq < haloRadiusSq) {
                    int halo = ((haloRadiusSq - dSq) * 110) / Math.Max(1, haloRadiusSq);
                    r = Math.Min(255, r + ((halo * (int)((celColor >> 16) & 0xFFu)) >> 8));
                    g = Math.Min(255, g + ((halo * (int)((celColor >> 8) & 0xFFu)) >> 8));
                    bCol = Math.Min(255, bCol + ((halo * (int)(celColor & 0xFFu)) >> 8));
                }

                // Distant & near mountain ridges.
                int farRidge = height * 66 / 100
                    - (SinAt((x * 320) / width + 22) * height) / 16000
                    - (SinAt((x * 780) / width + 91) * height) / 36000;
                int nearRidge = height * 77 / 100
                    - (SinAt((x * 260) / width + 140) * height) / 14000
                    - (SinAt((x * 640) / width + 45) * height) / 32000;

                if (y >= nearRidge) {
                    dst[rowOffset + x] = unchecked((int)mtnNear);
                } else if (y >= farRidge) {
                    dst[rowOffset + x] = unchecked((int)mtnFar);
                } else {
                    dst[rowOffset + x] = unchecked((int)0xFF000000u) | (r << 16) | (g << 8) | bCol;
                }
            }
        }

        if (starAlpha > 10) {
            DrawStars(dst, width, height, 60, starAlpha, phase * 0.2, maxYFraction: 58, seedBase: 53);
        }
    }

    private static void DrawStars(
        int[] dst,
        int width,
        int height,
        int count,
        int maxBrightness,
        double drift,
        int maxYFraction,
        int seedBase
    ) {
        int maxY = Math.Max(1, (height * maxYFraction) / 100);
        int driftPx = (int)(drift * 8.0);
        for (int i = 0; i < count; i++) {
            uint h = (uint)((i + seedBase) * 2654435761u);
            int sx = (int)((h % (uint)width) + (uint)(driftPx % width + width)) % width;
            int sy = (int)(((h >> 12) % (uint)maxY));
            int twinkle = 155 + (SinAt((int)(drift * 36.0) + i * 29) * 90) / 1024;
            int intensity = Math.Clamp((maxBrightness * twinkle) >> 8, 0, 255);
            int idx = sy * width + sx;
            int bg = dst[idx];
            int r = Math.Min(255, ((bg >> 16) & 0xFF) + intensity);
            int g = Math.Min(255, ((bg >> 8) & 0xFF) + intensity);
            int b = Math.Min(255, (bg & 0xFF) + Math.Min(255, intensity + intensity / 8));
            dst[idx] = unchecked((int)0xFF000000u) | (r << 16) | (g << 8) | b;
        }
    }

    /* :: :: Procedural Scenes :: END :: */
    // //
    /* :: :: Tier 2 Dynamic Manifest & Blending :: START :: */

    public static bool TryParseDynamicManifest(string? manifestText, out List<DynamicKeyframeRef> keyframes) {
        keyframes = new List<DynamicKeyframeRef>();
        if (string.IsNullOrWhiteSpace(manifestText)) {
            return false;
        }

        string[] lines = manifestText.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        for (int i = 0; i < lines.Length; i++) {
            string line = lines[i].Trim();
            if (line.Length == 0 || line.StartsWith('#')) {
                continue;
            }
            int sep = line.IndexOf('|');
            if (sep <= 0 || sep >= line.Length - 1) {
                continue;
            }
            string hourPart = line.Substring(0, sep).Trim();
            string pathPart = line.Substring(sep + 1).Trim();
            if (double.TryParse(hourPart, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double hour)
                && hour >= 0.0
                && hour < 24.0
                && pathPart.Length > 0) {
                keyframes.Add(new DynamicKeyframeRef(hour, pathPart));
            }
        }

        keyframes.Sort((l, r) => l.Hour.CompareTo(r.Hour));
        return keyframes.Count > 0;
    }

    public static void BlendFrames(int[] frameA, int[] frameB, int weight256, int[] dst) {
        int count = Math.Min(dst.Length, Math.Min(frameA.Length, frameB.Length));
        int wB = Math.Clamp(weight256, 0, 256);
        int wA = 256 - wB;
        for (int i = 0; i < count; i++) {
            int pA = frameA[i];
            int pB = frameB[i];
            int r = (((pA >> 16) & 0xFF) * wA + ((pB >> 16) & 0xFF) * wB + 128) >> 8;
            int g = (((pA >> 8) & 0xFF) * wA + ((pB >> 8) & 0xFF) * wB + 128) >> 8;
            int b = ((pA & 0xFF) * wA + (pB & 0xFF) * wB + 128) >> 8;
            dst[i] = unchecked((int)0xFF000000u) | (r << 16) | (g << 8) | b;
        }
    }

    /* :: :: Tier 2 Dynamic Manifest & Blending :: END :: */
    // //
    /* :: :: Helpers :: START :: */

    private static int[] BuildSinLut() {
        int[] lut = new int[256];
        for (int i = 0; i < 256; i++) {
            lut[i] = (int)Math.Round(Math.Sin(i * Math.PI * 2.0 / 256.0) * 1024.0);
        }
        return lut;
    }

    private static int SinAt(int index) => SinLut[index & 0xFF];

    private static int LerpByte(int a, int b, int t255) {
        return a + (((b - a) * t255) / 255);
    }

    private static uint LerpArgb(uint a, uint b, int t256) {
        int inv = 256 - t256;
        uint r = (uint)((((a >> 16) & 0xFFu) * (uint)inv + ((b >> 16) & 0xFFu) * (uint)t256 + 128u) >> 8);
        uint g = (uint)((((a >> 8) & 0xFFu) * (uint)inv + ((b >> 8) & 0xFFu) * (uint)t256 + 128u) >> 8);
        uint bCol = (uint)(((a & 0xFFu) * (uint)inv + (b & 0xFFu) * (uint)t256 + 128u) >> 8);
        return 0xFF000000u | (r << 16) | (g << 8) | bCol;
    }

    /* :: :: Helpers :: END :: */
}

/// <summary>
/// Tier 3 lightweight motion-loop container ("YBG1"):
/// 20-byte header + uint32[FrameCount] offset table + raw or RLE-compressed RGB565 frames.
/// </summary>
public sealed class YbgLoopContainer {
    /* :: :: Constants :: START :: */

    public const int HeaderSize = 20;
    public const int MaxFileBytes = 16 * 1024 * 1024;
    public const int MaxWidth = 1280;
    public const int MaxHeight = 720;
    public const int MaxFrames = 300;
    public const uint FlagRleRgb565 = 1u;

    /* :: :: Constants :: END :: */
    // //
    /* :: :: Fields :: START :: */

    private readonly byte[] _data;
    private readonly int[] _frameOffsets;

    /* :: :: Fields :: END :: */
    // //
    /* :: :: Constructor :: START :: */

    private YbgLoopContainer(byte[] data, int width, int height, int frameCount, int fps, uint flags, int[] frameOffsets) {
        _data = data;
        Width = width;
        Height = height;
        FrameCount = frameCount;
        Fps = fps;
        Flags = flags;
        _frameOffsets = frameOffsets;
    }

    /* :: :: Constructor :: END :: */
    // //
    /* :: :: Properties :: START :: */

    public int Width { get; }
    public int Height { get; }
    public int FrameCount { get; }
    public int Fps { get; }
    public uint Flags { get; }

    /* :: :: Properties :: END :: */
    // //
    /* :: :: Parse, Decode & Encode :: START :: */

    public static bool TryParse(byte[]? data, out YbgLoopContainer? loop, out string error) {
        loop = null;
        if (data is null || data.Length < HeaderSize) {
            error = "YBG file is truncated.";
            return false;
        }
        if (data.Length > MaxFileBytes) {
            error = $"YBG file exceeds {MaxFileBytes} byte limit.";
            return false;
        }
        if (data[0] != (byte)'Y' || data[1] != (byte)'B' || data[2] != (byte)'G' || data[3] != (byte)'1') {
            error = "Invalid YBG1 signature.";
            return false;
        }

        int width = ReadU16Le(data, 4);
        int height = ReadU16Le(data, 6);
        int frameCount = ReadU16Le(data, 8);
        int fps = ReadU16Le(data, 10);
        uint flags = ReadU32Le(data, 12);

        if (width < 1 || width > MaxWidth || height < 1 || height > MaxHeight) {
            error = $"Invalid YBG dimensions {width}x{height}.";
            return false;
        }
        if (frameCount < 1 || frameCount > MaxFrames) {
            error = $"Invalid YBG frame count {frameCount}.";
            return false;
        }
        if (fps < 1 || fps > 30) {
            fps = 15;
        }

        long tableEnd = HeaderSize + (long)frameCount * 4L;
        if (tableEnd > data.Length) {
            error = "YBG frame offset table is truncated.";
            return false;
        }

        int[] offsets = new int[frameCount];
        for (int i = 0; i < frameCount; i++) {
            uint off = ReadU32Le(data, HeaderSize + i * 4);
            if (off < tableEnd || off >= data.Length) {
                error = $"YBG frame {i} offset {off} is out of bounds.";
                return false;
            }
            if (i > 0 && off < offsets[i - 1]) {
                error = $"YBG frame {i} offset is not monotonic.";
                return false;
            }
            offsets[i] = (int)off;
        }

        loop = new YbgLoopContainer(data, width, height, frameCount, fps, flags, offsets);
        error = string.Empty;
        return true;
    }

    public bool DecodeFrame(int frameIndex, int[] dstArgb) {
        int pixelCount = Width * Height;
        if (dstArgb is null || dstArgb.Length < pixelCount || FrameCount <= 0) {
            return false;
        }

        int idx = ((frameIndex % FrameCount) + FrameCount) % FrameCount;
        int start = _frameOffsets[idx];
        int end = idx + 1 < FrameCount ? _frameOffsets[idx + 1] : _data.Length;
        if (end <= start || end > _data.Length) {
            return false;
        }

        if ((Flags & FlagRleRgb565) != 0) {
            int pos = start;
            int outIdx = 0;
            while (pos < end && outIdx < pixelCount) {
                byte control = _data[pos++];
                if ((control & 0x80) != 0) {
                    int count = (control & 0x7F) + 1;
                    if (pos + 2 > end) {
                        return false;
                    }
                    int argb = Rgb565ToArgb(ReadU16Le(_data, pos));
                    pos += 2;
                    int limit = Math.Min(pixelCount, outIdx + count);
                    while (outIdx < limit) {
                        dstArgb[outIdx++] = argb;
                    }
                } else {
                    int count = control + 1;
                    if (pos + count * 2 > end) {
                        return false;
                    }
                    int limit = Math.Min(pixelCount, outIdx + count);
                    while (outIdx < limit) {
                        dstArgb[outIdx++] = Rgb565ToArgb(ReadU16Le(_data, pos));
                        pos += 2;
                    }
                }
            }
            return outIdx == pixelCount;
        }

        if (end - start < pixelCount * 2) {
            return false;
        }
        int rawPos = start;
        for (int i = 0; i < pixelCount; i++) {
            dstArgb[i] = Rgb565ToArgb(ReadU16Le(_data, rawPos));
            rawPos += 2;
        }
        return true;
    }

    public static byte[] EncodeRgb565Rle(int width, int height, int fps, IReadOnlyList<int[]> argbFrames) {
        if (width < 1 || width > MaxWidth || height < 1 || height > MaxHeight) {
            throw new ArgumentOutOfRangeException(nameof(width));
        }
        if (argbFrames is null || argbFrames.Count < 1 || argbFrames.Count > MaxFrames) {
            throw new ArgumentOutOfRangeException(nameof(argbFrames));
        }

        int frameCount = argbFrames.Count;
        int pixelCount = width * height;
        List<byte> payload = new();
        int[] offsets = new int[frameCount];
        int baseOffset = HeaderSize + frameCount * 4;

        for (int f = 0; f < frameCount; f++) {
            int[] frame = argbFrames[f];
            if (frame.Length < pixelCount) {
                throw new ArgumentException("Frame buffer shorter than width*height.");
            }
            offsets[f] = baseOffset + payload.Count;

            int i = 0;
            while (i < pixelCount) {
                ushort c0 = ArgbToRgb565(frame[i]);
                int runLen = 1;
                while (i + runLen < pixelCount && runLen < 128 && ArgbToRgb565(frame[i + runLen]) == c0) {
                    runLen++;
                }

                if (runLen >= 2) {
                    payload.Add((byte)(0x80 | (runLen - 1)));
                    payload.Add((byte)(c0 & 0xFF));
                    payload.Add((byte)(c0 >> 8));
                    i += runLen;
                } else {
                    int litStart = i;
                    int litLen = 1;
                    while (litStart + litLen < pixelCount && litLen < 128) {
                        ushort cur = ArgbToRgb565(frame[litStart + litLen]);
                        if (litStart + litLen + 1 < pixelCount && ArgbToRgb565(frame[litStart + litLen + 1]) == cur) {
                            break;
                        }
                        litLen++;
                    }
                    payload.Add((byte)(litLen - 1));
                    for (int k = 0; k < litLen; k++) {
                        ushort ck = ArgbToRgb565(frame[litStart + k]);
                        payload.Add((byte)(ck & 0xFF));
                        payload.Add((byte)(ck >> 8));
                    }
                    i += litLen;
                }
            }
        }

        byte[] output = new byte[baseOffset + payload.Count];
        output[0] = (byte)'Y';
        output[1] = (byte)'B';
        output[2] = (byte)'G';
        output[3] = (byte)'1';
        WriteU16Le(output, 4, (ushort)width);
        WriteU16Le(output, 6, (ushort)height);
        WriteU16Le(output, 8, (ushort)frameCount);
        WriteU16Le(output, 10, (ushort)Math.Clamp(fps, 1, 30));
        WriteU32Le(output, 12, FlagRleRgb565);
        WriteU32Le(output, 16, 0);

        for (int f = 0; f < frameCount; f++) {
            WriteU32Le(output, HeaderSize + f * 4, (uint)offsets[f]);
        }
        payload.CopyTo(output, baseOffset);
        return output;
    }

    private static ushort ArgbToRgb565(int argb) {
        int r = (argb >> 16) & 0xFF;
        int g = (argb >> 8) & 0xFF;
        int b = argb & 0xFF;
        return (ushort)(((r >> 3) << 11) | ((g >> 2) << 5) | (b >> 3));
    }

    private static int Rgb565ToArgb(ushort c) {
        int r5 = (c >> 11) & 0x1F;
        int g6 = (c >> 5) & 0x3F;
        int b5 = c & 0x1F;
        int r = (r5 << 3) | (r5 >> 2);
        int g = (g6 << 2) | (g6 >> 4);
        int b = (b5 << 3) | (b5 >> 2);
        return unchecked((int)0xFF000000u) | (r << 16) | (g << 8) | b;
    }

    private static ushort ReadU16Le(byte[] d, int off) => (ushort)(d[off] | (d[off + 1] << 8));

    private static uint ReadU32Le(byte[] d, int off) {
        return (uint)(d[off] | (d[off + 1] << 8) | (d[off + 2] << 16) | (d[off + 3] << 24));
    }

    private static void WriteU16Le(byte[] d, int off, ushort value) {
        d[off] = (byte)(value & 0xFF);
        d[off + 1] = (byte)(value >> 8);
    }

    private static void WriteU32Le(byte[] d, int off, uint value) {
        d[off] = (byte)(value & 0xFF);
        d[off + 1] = (byte)((value >> 8) & 0xFF);
        d[off + 2] = (byte)((value >> 16) & 0xFF);
        d[off + 3] = (byte)((value >> 24) & 0xFF);
    }

    /* :: :: Parse, Decode & Encode :: END :: */
}
