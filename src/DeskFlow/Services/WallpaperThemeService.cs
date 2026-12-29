using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DeskFlow.Native;

namespace DeskFlow.Services;

internal sealed record StagePalette(
    bool IsLightGlass,
    Color GlassStart,
    Color GlassEnd,
    Color RimStart,
    Color RimEnd,
    Color DividerColor,
    Color AccentColor,
    Color HoverColor,
    Color CardPrimaryInk,
    Color CardSecondaryInk,
    Color CardMutedInk,
    double CardAlphaBoost,
    double ClockShadowOpacity,
    bool ClockUseDarkInk,
    double RailShadowOpacity,
    bool RailUseDarkInk,
    double GlassAlphaScale = 1.0,
    double BorderStrength = 0.65,
    double CardShadowOpacity = 0.72)
{
    internal static readonly StagePalette NeutralDark = new(
        IsLightGlass: false,
        GlassStart: Color.FromRgb(26, 26, 30),
        GlassEnd: Color.FromRgb(14, 14, 18),
        RimStart: Color.FromArgb(86, 255, 255, 255),
        RimEnd: Color.FromArgb(30, 255, 255, 255),
        DividerColor: Color.FromArgb(34, 255, 255, 255),
        AccentColor: Color.FromRgb(196, 206, 224),
        HoverColor: Color.FromArgb(38, 255, 255, 255),
        CardPrimaryInk: Color.FromArgb(248, 255, 255, 255),
        CardSecondaryInk: Color.FromArgb(204, 255, 255, 255),
        CardMutedInk: Color.FromArgb(162, 255, 255, 255),
        CardAlphaBoost: 0.0,
        ClockShadowOpacity: 0.62,
        ClockUseDarkInk: false,
        RailShadowOpacity: 0.90,
        RailUseDarkInk: false,
        GlassAlphaScale: 1.0,
        BorderStrength: 0.65,
        CardShadowOpacity: 0.78);
}

internal sealed record DecodedWallpaperImage(
    WallpaperDecodeKey Key,
    int PixelWidth,
    int PixelHeight,
    int OrigWidth,
    int OrigHeight,
    byte[] BgraPixels,
    Color FallbackColor);

internal readonly record struct WallpaperSamplingContext(
    PixelRect MonitorRectPx,
    PixelRect WorkAreaRectPx,
    double DpiScale,
    WallpaperPositionMode Position,
    DesktopThemeMode ThemeMode,
    DipRect ClockWorkRectDip,
    DipRect RailWorkRectDip,
    DipRect? CenterCardWorkRectDip = null,
    DipRect? RightStageWorkRectDip = null,
    double BoxOpacity = 0.08,
    double TintStrength = 0.68,
    double BorderStrength = 0.65,
    Color? CustomGlassColor = null,
    Color? CustomAccentColor = null);

internal readonly record struct WallpaperSamplingKey(
    WallpaperDecodeKey DecodeKey,
    WallpaperSamplingContext Context);

/// <summary>
/// Pure deterministic wallpaper color and local luminance extractor.
/// Preserves original aspect ratio, uses 24-bin hue histograms (ambient + accent),
/// hysteresis polarity switching, WCAG >= 4.5 contrast guard, and exact WallpaperPosition mapping.
/// </summary>
internal static class WallpaperPaletteExtractor
{
    internal const int MaxSampleLongEdge = 160;
    private const double LightSwitchUpThreshold = 0.64;
    private const double LightSwitchDownThreshold = 0.56;

    internal static DecodedWallpaperImage DecodeImageStream(Stream stream, WallpaperDecodeKey key, Color fallbackColor)
    {
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
        var frame = decoder.Frames[0];
        int origW = Math.Max(1, frame.PixelWidth);
        int origH = Math.Max(1, frame.PixelHeight);

        double scale = Math.Min(1.0, MaxSampleLongEdge / (double)Math.Max(origW, origH));
        BitmapSource scaled = scale < 0.999
            ? new TransformedBitmap(frame, new ScaleTransform(scale, scale))
            : frame;
        var bgra = scaled.Format == PixelFormats.Bgra32
            ? scaled
            : new FormatConvertedBitmap(scaled, PixelFormats.Bgra32, null, 0);

        int w = Math.Max(1, bgra.PixelWidth);
        int h = Math.Max(1, bgra.PixelHeight);
        var pixels = new byte[w * h * 4];
        bgra.CopyPixels(pixels, w * 4, 0);
        return new DecodedWallpaperImage(key, w, h, origW, origH, pixels, fallbackColor);
    }

    internal static DecodedWallpaperImage FromSolidColor(WallpaperDecodeKey key, Color color)
    {
        var pixels = new byte[4 * 4 * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = color.B;
            pixels[i + 1] = color.G;
            pixels[i + 2] = color.R;
            pixels[i + 3] = 255;
        }
        return new DecodedWallpaperImage(key, 4, 4, 4, 4, pixels, color);
    }

    internal static StagePalette Extract(
        DecodedWallpaperImage image,
        WallpaperSamplingContext ctx,
        bool previousLightGlass)
    {
        double tintStrength = Math.Clamp(ctx.TintStrength, 0.0, 1.0);
        double rawBorderStrength = Math.Clamp(ctx.BorderStrength, 0.0, 1.0);
        double boxOpacity = Math.Clamp(ctx.BoxOpacity, 0.0, 0.65);

        // Local region luminance sampling (always computed so even NeutralClassic can keep shadows clean)
        var clockScreenNorm = WorkDipToMonitorNorm(ctx.ClockWorkRectDip, ctx.WorkAreaRectPx, ctx.MonitorRectPx, ctx.DpiScale);
        var railScreenNorm = WorkDipToMonitorNorm(ctx.RailWorkRectDip, ctx.WorkAreaRectPx, ctx.MonitorRectPx, ctx.DpiScale);

        var (clockLum, clockStd, _) = SampleRegionStats(image, clockScreenNorm, ctx.MonitorRectPx, ctx.Position);
        var (railLum, railStd, _) = SampleRegionStats(image, railScreenNorm, ctx.MonitorRectPx, ctx.Position);

        bool clockDarkInk = clockLum >= 0.80 && clockStd <= 0.10;
        bool railDarkInk = railLum >= 0.80 && railStd <= 0.10;
        double clockShadow = Math.Clamp(0.42 + clockLum * 0.52 + clockStd * 0.20, 0.45, 0.94);
        double railShadow = Math.Clamp(0.50 + railLum * 0.48 + railStd * 0.18, 0.52, 0.95);

        if (ctx.ThemeMode == DesktopThemeMode.NeutralClassic)
        {
            return StagePalette.NeutralDark with
            {
                ClockShadowOpacity = clockShadow,
                ClockUseDarkInk = clockDarkInk,
                RailShadowOpacity = railShadow,
                RailUseDarkInk = railDarkInk,
                BorderStrength = rawBorderStrength
            };
        }

        // Sample actual Center / Right card regions when supplied for regional luminance & composited contrast
        double sampledCardLum = -1;
        double sampledCardStd = 0.12;
        Color sampledCardBg = Color.FromRgb(40, 44, 52);
        if (ctx.CenterCardWorkRectDip is { Width: > 1, Height: > 1 } centerRect)
        {
            var cNorm = WorkDipToMonitorNorm(centerRect, ctx.WorkAreaRectPx, ctx.MonitorRectPx, ctx.DpiScale);
            var cStats = SampleRegionStats(image, cNorm, ctx.MonitorRectPx, ctx.Position);
            if (ctx.RightStageWorkRectDip is { Width: > 1, Height: > 1 } rightRect)
            {
                var rNorm = WorkDipToMonitorNorm(rightRect, ctx.WorkAreaRectPx, ctx.MonitorRectPx, ctx.DpiScale);
                var rStats = SampleRegionStats(image, rNorm, ctx.MonitorRectPx, ctx.Position);
                sampledCardLum = cStats.MeanLum * 0.52 + rStats.MeanLum * 0.48;
                sampledCardStd = Math.Max(cStats.StdDev, rStats.StdDev);
                sampledCardBg = BlendRgb(cStats.MeanRgb, rStats.MeanRgb, 0.48);
            }
            else
            {
                sampledCardLum = cStats.MeanLum;
                sampledCardStd = cStats.StdDev;
                sampledCardBg = cStats.MeanRgb;
            }
        }

        // 24-bin hue histogram (15 deg per bin) separating primary ambient, secondary ambient, and vibrant accent
        const int Bins = 24;
        var ambWeight = new double[Bins];
        var ambSin = new double[Bins];
        var ambCos = new double[Bins];
        var ambSat = new double[Bins];

        var accWeight = new double[Bins];
        var accSin = new double[Bins];
        var accCos = new double[Bins];
        var accSat = new double[Bins];

        double globalLumSum = 0, cardLumSum = 0;
        double globalR = 0, globalG = 0, globalB = 0;
        int globalCount = 0, cardCount = 0;
        int w = image.PixelWidth, h = image.PixelHeight;
        int step = Math.Max(1, Math.Min(w, h) / 48);

        for (int y = 0; y < h; y += step)
        {
            double ny = (y + 0.5) / h;
            int row = y * w * 4;
            for (int x = 0; x < w; x += step)
            {
                double nx = (x + 0.5) / w;
                int i = row + x * 4;
                double r = image.BgraPixels[i + 2] / 255.0;
                double g = image.BgraPixels[i + 1] / 255.0;
                double b = image.BgraPixels[i] / 255.0;

                double relLum = RelativeLuminance(r, g, b);
                globalLumSum += relLum;
                globalR += r;
                globalG += g;
                globalB += b;
                globalCount++;
                if (nx is >= 0.22 and <= 0.98 && ny is >= 0.10 and <= 0.92)
                {
                    cardLumSum += relLum;
                    cardCount++;
                }

                RgbToHsl(r, g, b, out double hue, out double sat, out double lum);
                if (sat < 0.08 || lum < 0.05 || lum > 0.95) continue;

                int bin = (int)Math.Floor(hue * Bins) % Bins;
                if (bin < 0) bin += Bins;
                double rad = hue * Math.PI * 2.0;
                double sRad = Math.Sin(rad);
                double cRad = Math.Cos(rad);

                double wa = (0.35 + sat * 1.45) * Math.Max(0.1, 1.0 - Math.Abs(lum - 0.50) * 0.9);
                ambWeight[bin] += wa;
                ambSin[bin] += sRad * wa;
                ambCos[bin] += cRad * wa;
                ambSat[bin] += sat * wa;

                double wc = sat * sat * Math.Max(0.05, 1.0 - Math.Abs(lum - 0.55) * 1.1);
                accWeight[bin] += wc;
                accSin[bin] += sRad * wc;
                accCos[bin] += cRad * wc;
                accSat[bin] += sat * wc;
            }
        }

        double globalLum = globalCount > 0 ? globalLumSum / globalCount : 0.3;
        double fallbackCardLum = cardCount > 0 ? cardLumSum / cardCount : globalLum;
        double effectiveLum = sampledCardLum >= 0
            ? sampledCardLum * 0.75 + globalLum * 0.25
            : fallbackCardLum * 0.70 + globalLum * 0.30;

        if (sampledCardLum < 0 && globalCount > 0)
        {
            sampledCardBg = Color.FromRgb(
                (byte)Math.Clamp(Math.Round(globalR / globalCount * 255), 0, 255),
                (byte)Math.Clamp(Math.Round(globalG / globalCount * 255), 0, 255),
                (byte)Math.Clamp(Math.Round(globalB / globalCount * 255), 0, 255));
        }

        // Handle Custom mode directly with user-chosen base & accent colors
        if (ctx.ThemeMode == DesktopThemeMode.Custom)
        {
            return BuildCustomPalette(
                ctx.CustomGlassColor ?? Color.FromRgb(28, 36, 54),
                ctx.CustomAccentColor ?? Color.FromRgb(122, 166, 247),
                boxOpacity, rawBorderStrength, sampledCardBg, sampledCardStd,
                clockShadow, clockDarkInk, railShadow, railDarkInk);
        }

        var (ambHue, ambS, hasAmb, ambBestBin) = PickDominantBinWithIndex(ambWeight, ambSin, ambCos, ambSat, minTotalWeight: globalCount * 0.04);
        var (secHue, secS, hasSec) = hasAmb
            ? PickSecondaryBin(ambWeight, ambSin, ambCos, ambSat, ambBestBin, minTotalWeight: globalCount * 0.025)
            : (0.0, 0.0, false);
        var (accHue, accS, hasAcc, _) = PickDominantBinWithIndex(accWeight, accSin, accCos, accSat, minTotalWeight: globalCount * 0.015);
        if (!hasAcc && hasAmb) { accHue = ambHue; accS = Math.Max(ambS, 0.38); hasAcc = true; }

        bool isVivid = ctx.ThemeMode == DesktopThemeMode.WallpaperVivid;
        bool isMinimal = ctx.ThemeMode == DesktopThemeMode.MinimalTransparent;

        bool isLight = ctx.ThemeMode switch
        {
            DesktopThemeMode.WallpaperLight => true,
            DesktopThemeMode.WallpaperDark => false,
            DesktopThemeMode.MinimalTransparent => effectiveLum >= 0.76 && sampledCardStd <= 0.14,
            DesktopThemeMode.WallpaperVivid => previousLightGlass ? effectiveLum > 0.68 : effectiveLum >= 0.74,
            _ => previousLightGlass
                ? effectiveLum > LightSwitchDownThreshold
                : effectiveLum >= LightSwitchUpThreshold
        };

        double glassAlphaScale = isMinimal ? 0.36 : 1.0;
        double effectiveBorderStrength = isMinimal ? rawBorderStrength * 0.42 : rawBorderStrength;
        double baseCardAlpha = boxOpacity <= 0.001
            ? 0.0
            : Math.Clamp((0.08 + boxOpacity * 0.88) * glassAlphaScale, 0.03, 0.68);

        double hueBlendFactor = hasSec ? (isVivid ? 0.42 : 0.24) : 0.0;
        double endHue = hasSec ? BlendHue(ambHue, secHue, hueBlendFactor) : ambHue;

        if (isLight)
        {
            double satMult = isVivid ? (0.34 + 0.56 * tintStrength) : (0.20 + 0.44 * tintStrength);
            double satCap = isVivid ? 0.56 : 0.40;
            double gSatStart = hasAmb ? Math.Clamp(ambS * satMult, 0.08 * tintStrength, satCap) : 0.02;
            double gSatEnd = hasAmb ? Math.Clamp((hasSec ? (ambS + secS) * 0.5 : ambS) * satMult * 0.88, 0.06 * tintStrength, satCap * 0.90) : 0.02;
            double lumStart = isVivid ? 0.88 : 0.92;
            double lumEnd = isVivid ? 0.80 : 0.84;

            var glassStart = HslToRgb(ambHue, gSatStart, lumStart);
            var glassEnd = HslToRgb(endHue, gSatEnd, lumEnd);
            var accent = hasAcc && tintStrength > 0.02
                ? HslToRgb(accHue, Math.Clamp(accS * (0.55 + 0.42 * tintStrength), 0.38, isVivid ? 0.84 : 0.76), isVivid ? 0.36 : 0.40)
                : Color.FromRgb(48, 56, 70);

            var primaryInk = Color.FromArgb(242, 20, 22, 27);
            var secondaryInk = Color.FromArgb(196, 32, 36, 44);
            var mutedInk = Color.FromArgb(156, 46, 52, 62);
            double alphaBoost = boxOpacity <= 0.001 ? 0.0 : (isMinimal ? 0.0 : 0.12);

            // Real alpha-composited contrast check against actual sampled card region
            var midGlass = BlendRgb(glassStart, glassEnd, 0.5);
            double cardShadow = Math.Clamp(0.24 + sampledCardStd * 0.85, 0.18, 0.62);
            if (boxOpacity > 0.001)
            {
                double testAlpha = Math.Clamp(baseCardAlpha + alphaBoost, 0.04, 0.78);
                var composited = AlphaComposite(midGlass, testAlpha, sampledCardBg);
                if (ContrastRatio(primaryInk, composited) < 4.5 || ContrastRatio(primaryInk, midGlass) < 4.5)
                {
                    primaryInk = Color.FromArgb(252, 12, 14, 18);
                    secondaryInk = Color.FromArgb(214, 24, 28, 36);
                    glassStart = HslToRgb(ambHue, Math.Min(gSatStart, isVivid ? 0.34 : 0.22), 0.94);
                    glassEnd = HslToRgb(endHue, Math.Min(gSatEnd, isVivid ? 0.30 : 0.18), 0.88);
                    if (!isMinimal)
                    {
                        var reMid = BlendRgb(glassStart, glassEnd, 0.5);
                        if (ContrastRatio(primaryInk, AlphaComposite(reMid, testAlpha, sampledCardBg)) < 4.5)
                            alphaBoost = Math.Min(0.26, alphaBoost + 0.12);
                    }
                }
            }

            // On very bright/snowy wallpapers, use a cool-tinted darker hairline rim so borders remain visible without glare
            bool veryBrightBackdrop = effectiveLum >= 0.78;
            Color rimBase = veryBrightBackdrop
                ? BlendRgb(Color.FromRgb(76, 86, 102), accent, 0.35 * tintStrength)
                : BlendRgb(Colors.White, accent, 0.18 * tintStrength);
            byte rimA1 = ScaleAlpha(veryBrightBackdrop ? 96 : 168, effectiveBorderStrength);
            byte rimA2 = ScaleAlpha(veryBrightBackdrop ? 42 : 84, effectiveBorderStrength);
            byte divA = ScaleAlpha(44, effectiveBorderStrength);

            return new StagePalette(
                IsLightGlass: true,
                GlassStart: glassStart,
                GlassEnd: glassEnd,
                RimStart: Color.FromArgb(rimA1, rimBase.R, rimBase.G, rimBase.B),
                RimEnd: Color.FromArgb(rimA2, rimBase.R, rimBase.G, rimBase.B),
                DividerColor: Color.FromArgb(divA, 20, 24, 32),
                AccentColor: accent,
                HoverColor: Color.FromArgb(34, 18, 22, 30),
                CardPrimaryInk: primaryInk,
                CardSecondaryInk: secondaryInk,
                CardMutedInk: mutedInk,
                CardAlphaBoost: alphaBoost,
                ClockShadowOpacity: clockShadow,
                ClockUseDarkInk: clockDarkInk,
                RailShadowOpacity: railShadow,
                RailUseDarkInk: railDarkInk,
                GlassAlphaScale: glassAlphaScale,
                BorderStrength: effectiveBorderStrength,
                CardShadowOpacity: cardShadow);
        }
        else
        {
            double satMult = isVivid ? (0.48 + 0.68 * tintStrength) : (0.30 + 0.58 * tintStrength);
            double satCap = isVivid ? 0.74 : 0.56;
            double gSatStart = hasAmb ? Math.Clamp(ambS * satMult, 0.14 * tintStrength, satCap) : 0.03;
            double gSatEnd = hasAmb ? Math.Clamp((hasSec ? (ambS + secS) * 0.5 : ambS) * satMult * 0.90, 0.10 * tintStrength, satCap * 0.92) : 0.03;
            double lumStart = isVivid ? 0.26 : 0.22;
            double lumEnd = isVivid ? 0.16 : 0.13;

            var glassStart = HslToRgb(ambHue, gSatStart, lumStart);
            var glassEnd = HslToRgb(endHue, gSatEnd, lumEnd);
            var accent = hasAcc && tintStrength > 0.02
                ? HslToRgb(accHue, Math.Clamp(accS * (0.60 + 0.40 * tintStrength), 0.42, isVivid ? 0.88 : 0.78), isVivid ? 0.68 : 0.72)
                : Color.FromRgb(196, 206, 224);

            var primaryInk = Color.FromArgb(248, 255, 255, 255);
            var secondaryInk = Color.FromArgb(212, 246, 248, 255);
            var mutedInk = Color.FromArgb(168, 236, 240, 250);
            double alphaBoost = 0.0;
            double cardShadow = Math.Clamp(0.66 + effectiveLum * 0.24 + sampledCardStd * 0.25, 0.64, 0.95);

            var midGlass = BlendRgb(glassStart, glassEnd, 0.5);
            if (boxOpacity > 0.001)
            {
                double testAlpha = Math.Clamp(baseCardAlpha, 0.04, 0.78);
                var composited = AlphaComposite(midGlass, testAlpha, sampledCardBg);
                if (ContrastRatio(primaryInk, midGlass) < 4.5)
                {
                    glassStart = HslToRgb(ambHue, Math.Min(gSatStart, isVivid ? 0.52 : 0.36), 0.18);
                    glassEnd = HslToRgb(endHue, Math.Min(gSatEnd, isVivid ? 0.46 : 0.30), 0.11);
                    midGlass = BlendRgb(glassStart, glassEnd, 0.5);
                    composited = AlphaComposite(midGlass, testAlpha, sampledCardBg);
                }
                if (ContrastRatio(primaryInk, composited) < 4.5)
                {
                    primaryInk = Color.FromArgb(255, 255, 255, 255);
                    cardShadow = Math.Min(0.95, cardShadow + 0.14);
                    if (!isMinimal)
                        alphaBoost = Math.Clamp((0.52 - testAlpha) * 0.45, 0.0, 0.22);
                }
            }

            var rimTint = BlendRgb(Colors.White, accent, (isVivid ? 0.50 : 0.30) * tintStrength);
            var hoverTint = BlendRgb(Colors.White, accent, (isVivid ? 0.34 : 0.22) * tintStrength);
            byte rimA1 = ScaleAlpha(isVivid ? 124 : 104, effectiveBorderStrength);
            byte rimA2 = ScaleAlpha(isVivid ? 48 : 36, effectiveBorderStrength);
            byte divA = ScaleAlpha(44, effectiveBorderStrength);

            return new StagePalette(
                IsLightGlass: false,
                GlassStart: glassStart,
                GlassEnd: glassEnd,
                RimStart: Color.FromArgb(rimA1, rimTint.R, rimTint.G, rimTint.B),
                RimEnd: Color.FromArgb(rimA2, rimTint.R, rimTint.G, rimTint.B),
                DividerColor: Color.FromArgb(divA, rimTint.R, rimTint.G, rimTint.B),
                AccentColor: accent,
                HoverColor: Color.FromArgb(42, hoverTint.R, hoverTint.G, hoverTint.B),
                CardPrimaryInk: primaryInk,
                CardSecondaryInk: secondaryInk,
                CardMutedInk: mutedInk,
                CardAlphaBoost: alphaBoost,
                ClockShadowOpacity: clockShadow,
                ClockUseDarkInk: clockDarkInk,
                RailShadowOpacity: railShadow,
                RailUseDarkInk: railDarkInk,
                GlassAlphaScale: glassAlphaScale,
                BorderStrength: effectiveBorderStrength,
                CardShadowOpacity: cardShadow);
        }
    }

    private static StagePalette BuildCustomPalette(
        Color baseColor,
        Color accentColor,
        double boxOpacity,
        double borderStrength,
        Color sampledCardBg,
        double sampledCardStd,
        double clockShadow,
        bool clockDarkInk,
        double railShadow,
        bool railDarkInk)
    {
        double lum = RelativeLuminance(baseColor.R / 255.0, baseColor.G / 255.0, baseColor.B / 255.0);
        bool isLight = lum >= 0.46;
        RgbToHsl(baseColor.R / 255.0, baseColor.G / 255.0, baseColor.B / 255.0, out double h, out double s, out double l);
        var glassStart = HslToRgb(h, s, Math.Clamp(l + (isLight ? 0.04 : 0.05), 0.04, 0.96));
        var glassEnd = HslToRgb(h, s, Math.Clamp(l - (isLight ? 0.05 : 0.04), 0.03, 0.92));

        var primaryInk = isLight ? Color.FromArgb(244, 18, 20, 26) : Color.FromArgb(248, 255, 255, 255);
        var secondaryInk = isLight ? Color.FromArgb(196, 30, 34, 42) : Color.FromArgb(212, 246, 248, 255);
        var mutedInk = isLight ? Color.FromArgb(156, 46, 52, 62) : Color.FromArgb(168, 236, 240, 250);

        double alphaBoost = 0.0;
        var midGlass = BlendRgb(glassStart, glassEnd, 0.5);
        if (boxOpacity > 0.001)
        {
            double alpha = Math.Clamp(0.08 + boxOpacity * 0.88, 0.08, 0.68);
            var composited = AlphaComposite(midGlass, alpha, sampledCardBg);
            if (ContrastRatio(primaryInk, composited) < 4.5)
                alphaBoost = isLight ? 0.14 : 0.12;
        }

        var rimTint = BlendRgb(isLight ? Color.FromRgb(80, 90, 108) : Colors.White, accentColor, 0.36);
        byte rimA1 = ScaleAlpha(isLight ? 128 : 112, borderStrength);
        byte rimA2 = ScaleAlpha(isLight ? 54 : 42, borderStrength);
        byte divA = ScaleAlpha(44, borderStrength);

        return new StagePalette(
            IsLightGlass: isLight,
            GlassStart: glassStart,
            GlassEnd: glassEnd,
            RimStart: Color.FromArgb(rimA1, rimTint.R, rimTint.G, rimTint.B),
            RimEnd: Color.FromArgb(rimA2, rimTint.R, rimTint.G, rimTint.B),
            DividerColor: Color.FromArgb(divA, rimTint.R, rimTint.G, rimTint.B),
            AccentColor: accentColor,
            HoverColor: isLight ? Color.FromArgb(32, 18, 22, 30) : Color.FromArgb(42, rimTint.R, rimTint.G, rimTint.B),
            CardPrimaryInk: primaryInk,
            CardSecondaryInk: secondaryInk,
            CardMutedInk: mutedInk,
            CardAlphaBoost: alphaBoost,
            ClockShadowOpacity: clockShadow,
            ClockUseDarkInk: clockDarkInk,
            RailShadowOpacity: railShadow,
            RailUseDarkInk: railDarkInk,
            GlassAlphaScale: 1.0,
            BorderStrength: borderStrength,
            CardShadowOpacity: isLight ? Math.Clamp(0.24 + sampledCardStd * 0.7, 0.18, 0.55) : 0.82);
    }

    internal static StagePalette ExtractPreviewPalette(
        DecodedWallpaperImage? image,
        DesktopThemeMode mode,
        double boxOpacity,
        double tintStrength,
        double borderStrength,
        Color? customGlass = null,
        Color? customAccent = null)
    {
        var fallbackImg = image ?? FromSolidColor(
            new WallpaperDecodeKey(WallpaperSourceKind.SolidColor, "", 0, 0, Color.FromRgb(42, 74, 118), Color.FromRgb(42, 74, 118)),
            Color.FromRgb(42, 74, 118));
        var ctx = new WallpaperSamplingContext(
            MonitorRectPx: new PixelRect(0, 0, 1920, 1080),
            WorkAreaRectPx: new PixelRect(0, 0, 1920, 1040),
            DpiScale: 1.0,
            Position: WallpaperPositionMode.Fill,
            ThemeMode: mode,
            ClockWorkRectDip: new DipRect(760, 120, 400, 120),
            RailWorkRectDip: new DipRect(24, 30, 220, 900),
            CenterCardWorkRectDip: new DipRect(760, 320, 396, 396),
            RightStageWorkRectDip: new DipRect(1420, 160, 440, 420),
            BoxOpacity: boxOpacity,
            TintStrength: tintStrength,
            BorderStrength: borderStrength,
            CustomGlassColor: customGlass,
            CustomAccentColor: customAccent);
        return Extract(fallbackImg, ctx, previousLightGlass: false);
    }

    internal static Color AlphaComposite(Color fg, double alpha, Color bg)
    {
        double a = Math.Clamp(alpha, 0, 1);
        return Color.FromRgb(
            (byte)Math.Clamp(Math.Round(fg.R * a + bg.R * (1 - a)), 0, 255),
            (byte)Math.Clamp(Math.Round(fg.G * a + bg.G * (1 - a)), 0, 255),
            (byte)Math.Clamp(Math.Round(fg.B * a + bg.B * (1 - a)), 0, 255));
    }

    private static byte ScaleAlpha(int baseAlpha, double strength)
    {
        if (strength <= 0.001) return 0;
        return (byte)Math.Clamp(Math.Round(baseAlpha * (strength / 0.65)), 0, 255);
    }

    private static double BlendHue(double h1, double h2, double t)
    {
        double diff = h2 - h1;
        if (diff > 0.5) diff -= 1.0;
        if (diff < -0.5) diff += 1.0;
        double res = h1 + diff * t;
        if (res < 0) res += 1.0;
        if (res >= 1.0) res -= 1.0;
        return res;
    }

    internal static DipRect WorkDipToMonitorNorm(
        DipRect workDip, PixelRect workPx, PixelRect monitorPx, double dpiScale)
    {
        double scale = dpiScale > 0.1 ? dpiScale : 1.0;
        double leftPx = workPx.Left + workDip.X * scale;
        double topPx = workPx.Top + workDip.Y * scale;
        double wPx = workDip.Width * scale;
        double hPx = workDip.Height * scale;

        double monW = monitorPx.Width;
        double monH = monitorPx.Height;
        double nx = Math.Clamp((leftPx - monitorPx.Left) / monW, 0, 1);
        double ny = Math.Clamp((topPx - monitorPx.Top) / monH, 0, 1);
        double nw = Math.Clamp(wPx / monW, 0.01, 1.0 - nx);
        double nh = Math.Clamp(hPx / monH, 0.01, 1.0 - ny);
        return new DipRect(nx, ny, nw, nh);
    }

    /// <summary>
    /// Maps a normalized monitor rectangle [0..1] into image-space sampling according to WallpaperPositionMode.
    /// Returns mean luminance, stdDev, and mean RGB for real composited contrast calculation.
    /// </summary>
    internal static (double MeanLum, double StdDev, Color MeanRgb) SampleRegionStats(
        DecodedWallpaperImage img,
        DipRect screenNorm,
        PixelRect monitorPx,
        WallpaperPositionMode position)
    {
        int w = img.PixelWidth, h = img.PixelHeight;
        double monW = monitorPx.Width, monH = monitorPx.Height;
        double imgW = img.OrigWidth, imgH = img.OrigHeight;
        double fbR = img.FallbackColor.R / 255.0, fbG = img.FallbackColor.G / 255.0, fbB = img.FallbackColor.B / 255.0;
        double fallbackLum = RelativeLuminance(fbR, fbG, fbB);

        const int Grid = 10;
        double sum = 0, sumSq = 0, rSum = 0, gSum = 0, bSum = 0;
        int n = 0;

        for (int gy = 0; gy < Grid; gy++)
        {
            double sy = screenNorm.Y + (gy + 0.5) / Grid * screenNorm.Height;
            for (int gx = 0; gx < Grid; gx++)
            {
                double sx = screenNorm.X + (gx + 0.5) / Grid * screenNorm.Width;
                double r, g, b, lum;
                if (TryMapScreenToImageNorm(sx, sy, monW, monH, imgW, imgH, position, out double ix, out double iy))
                {
                    int px = Math.Clamp((int)Math.Floor(ix * w), 0, w - 1);
                    int py = Math.Clamp((int)Math.Floor(iy * h), 0, h - 1);
                    int idx = (py * w + px) * 4;
                    r = img.BgraPixels[idx + 2] / 255.0;
                    g = img.BgraPixels[idx + 1] / 255.0;
                    b = img.BgraPixels[idx] / 255.0;
                    lum = RelativeLuminance(r, g, b);
                }
                else
                {
                    r = fbR; g = fbG; b = fbB;
                    lum = fallbackLum;
                }
                sum += lum;
                sumSq += lum * lum;
                rSum += r; gSum += g; bSum += b;
                n++;
            }
        }

        if (n == 0) return (0.3, 0.2, img.FallbackColor);
        double mean = sum / n;
        double variance = Math.Max(0, sumSq / n - mean * mean);
        var meanRgb = Color.FromRgb(
            (byte)Math.Clamp(Math.Round(rSum / n * 255), 0, 255),
            (byte)Math.Clamp(Math.Round(gSum / n * 255), 0, 255),
            (byte)Math.Clamp(Math.Round(bSum / n * 255), 0, 255));
        return (mean, Math.Sqrt(variance), meanRgb);
    }

    internal static (double MeanLum, double StdDev) SampleRegionLuminance(
        DecodedWallpaperImage img,
        DipRect screenNorm,
        PixelRect monitorPx,
        WallpaperPositionMode position)
    {
        var (mean, std, _) = SampleRegionStats(img, screenNorm, monitorPx, position);
        return (mean, std);
    }

    internal static bool TryMapScreenToImageNorm(
        double sx, double sy,
        double monW, double monH,
        double imgW, double imgH,
        WallpaperPositionMode position,
        out double ix, out double iy)
    {
        switch (position)
        {
            case WallpaperPositionMode.Fill:
            {
                double scale = Math.Max(monW / imgW, monH / imgH);
                double drawnW = imgW * scale;
                double drawnH = imgH * scale;
                double ox = (monW - drawnW) / 2.0;
                double oy = (monH - drawnH) / 2.0;
                ix = Math.Clamp((sx * monW - ox) / drawnW, 0, 1);
                iy = Math.Clamp((sy * monH - oy) / drawnH, 0, 1);
                return true;
            }
            case WallpaperPositionMode.Fit:
            {
                double scale = Math.Min(monW / imgW, monH / imgH);
                double drawnW = imgW * scale;
                double drawnH = imgH * scale;
                double ox = (monW - drawnW) / 2.0;
                double oy = (monH - drawnH) / 2.0;
                double u = (sx * monW - ox) / drawnW;
                double v = (sy * monH - oy) / drawnH;
                if (u is < 0 or > 1 || v is < 0 or > 1) { ix = iy = 0; return false; }
                ix = u; iy = v;
                return true;
            }
            case WallpaperPositionMode.Center:
            {
                double ox = (monW - imgW) / 2.0;
                double oy = (monH - imgH) / 2.0;
                double u = (sx * monW - ox) / imgW;
                double v = (sy * monH - oy) / imgH;
                if (u is < 0 or > 1 || v is < 0 or > 1) { ix = iy = 0; return false; }
                ix = u; iy = v;
                return true;
            }
            case WallpaperPositionMode.Tile:
            {
                ix = ((sx * monW) % imgW) / imgW;
                iy = ((sy * monH) % imgH) / imgH;
                if (ix < 0) ix += 1;
                if (iy < 0) iy += 1;
                return true;
            }
            default: // Stretch / Span
                ix = Math.Clamp(sx, 0, 1);
                iy = Math.Clamp(sy, 0, 1);
                return true;
        }
    }

    private static (double Hue, double Sat, bool Found, int BestBin) PickDominantBinWithIndex(
        double[] weight, double[] sinSum, double[] cosSum, double[] satSum, double minTotalWeight)
    {
        int bins = weight.Length;
        double total = 0;
        for (int i = 0; i < bins; i++) total += weight[i];
        if (total < Math.Max(0.5, minTotalWeight)) return (0, 0, false, -1);

        int best = 0;
        double bestScore = -1;
        for (int i = 0; i < bins; i++)
        {
            double score = weight[i] + 0.45 * weight[(i + bins - 1) % bins] + 0.45 * weight[(i + 1) % bins];
            if (score > bestScore) { bestScore = score; best = i; }
        }

        double s = 0, c = 0, sat = 0, w = 0;
        for (int d = -1; d <= 1; d++)
        {
            int idx = (best + d + bins) % bins;
            double factor = d == 0 ? 1.0 : 0.45;
            s += sinSum[idx] * factor;
            c += cosSum[idx] * factor;
            sat += satSum[idx] * factor;
            w += weight[idx] * factor;
        }

        if (w <= 1e-6) return (0, 0, false, -1);
        double angle = Math.Atan2(s, c) / (Math.PI * 2.0);
        if (angle < 0) angle += 1.0;
        return (angle, Math.Clamp(sat / w, 0, 1), true, best);
    }

    private static (double Hue, double Sat, bool Found) PickSecondaryBin(
        double[] weight, double[] sinSum, double[] cosSum, double[] satSum, int primaryBin, double minTotalWeight)
    {
        int bins = weight.Length;
        int best = -1;
        double bestScore = -1;
        for (int i = 0; i < bins; i++)
        {
            int dist = Math.Min(Math.Abs(i - primaryBin), bins - Math.Abs(i - primaryBin));
            if (dist < 2) continue; // Require >= 30 deg separation from primary hue
            double score = weight[i] + 0.40 * weight[(i + bins - 1) % bins] + 0.40 * weight[(i + 1) % bins];
            if (score > bestScore) { bestScore = score; best = i; }
        }
        if (best < 0 || bestScore < Math.Max(0.4, minTotalWeight)) return (0, 0, false);

        double s = 0, c = 0, sat = 0, w = 0;
        for (int d = -1; d <= 1; d++)
        {
            int idx = (best + d + bins) % bins;
            double factor = d == 0 ? 1.0 : 0.40;
            s += sinSum[idx] * factor;
            c += cosSum[idx] * factor;
            sat += satSum[idx] * factor;
            w += weight[idx] * factor;
        }
        if (w <= 1e-6) return (0, 0, false);
        double angle = Math.Atan2(s, c) / (Math.PI * 2.0);
        if (angle < 0) angle += 1.0;
        return (angle, Math.Clamp(sat / w, 0, 1), true);
    }

    internal static double RelativeLuminance(double r, double g, double b)
    {
        static double Linear(double c) => c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        return 0.2126 * Linear(r) + 0.7152 * Linear(g) + 0.0722 * Linear(b);
    }

    internal static double ContrastRatio(Color fg, Color bg)
    {
        double a = fg.A / 255.0;
        double r = (fg.R * a + bg.R * (1 - a)) / 255.0;
        double g = (fg.G * a + bg.G * (1 - a)) / 255.0;
        double b = (fg.B * a + bg.B * (1 - a)) / 255.0;
        double l1 = RelativeLuminance(r, g, b);
        double l2 = RelativeLuminance(bg.R / 255.0, bg.G / 255.0, bg.B / 255.0);
        double hi = Math.Max(l1, l2), lo = Math.Min(l1, l2);
        return (hi + 0.05) / (lo + 0.05);
    }

    internal static Color BlendRgb(Color a, Color b, double t) => Color.FromRgb(
        (byte)Math.Clamp(Math.Round(a.R + (b.R - a.R) * t), 0, 255),
        (byte)Math.Clamp(Math.Round(a.G + (b.G - a.G) * t), 0, 255),
        (byte)Math.Clamp(Math.Round(a.B + (b.B - a.B) * t), 0, 255));

    internal static void RgbToHsl(double r, double g, double b, out double h, out double s, out double l)
    {
        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        l = (max + min) / 2.0;
        double d = max - min;
        if (d < 1e-6) { h = 0; s = 0; return; }
        s = l > 0.5 ? d / (2.0 - max - min) : d / (max + min);
        if (Math.Abs(max - r) < 1e-6) h = ((g - b) / d + (g < b ? 6 : 0)) / 6.0;
        else if (Math.Abs(max - g) < 1e-6) h = ((b - r) / d + 2) / 6.0;
        else h = ((r - g) / d + 4) / 6.0;
    }

    internal static Color HslToRgb(double h, double s, double l)
    {
        static double Hue2Rgb(double p, double q, double t)
        {
            if (t < 0) t += 1;
            if (t > 1) t -= 1;
            if (t < 1.0 / 6.0) return p + (q - p) * 6 * t;
            if (t < 1.0 / 2.0) return q;
            if (t < 2.0 / 3.0) return p + (q - p) * (2.0 / 3.0 - t) * 6;
            return p;
        }
        double q = l < 0.5 ? l * (1 + s) : l + s - l * s;
        double p = 2 * l - q;
        byte r = (byte)Math.Round(Math.Clamp(Hue2Rgb(p, q, h + 1.0 / 3.0), 0, 1) * 255);
        byte g = (byte)Math.Round(Math.Clamp(Hue2Rgb(p, q, h), 0, 1) * 255);
        byte b = (byte)Math.Round(Math.Clamp(Hue2Rgb(p, q, h - 1.0 / 3.0), 0, 1) * 255);
        return Color.FromRgb(r, g, b);
    }
}

/// <summary>
/// Event-driven desktop wallpaper theme coordinator.
/// - Dedicated top-level hidden HwndSource listens to WM_SETTINGCHANGE & WM_DWMCOLORIZATIONCOLORCHANGED.
/// - FileSystemWatcher observes %APPDATA%\Microsoft\Windows\Themes with 350ms debounce + Error self-healing + 60s fallback.
/// - Dual-layer cache separates disk image decoding from pure in-memory region/mode resampling.
/// </summary>
internal sealed class WallpaperThemeService : IDisposable
{
    private const int WmSettingChange = 0x001A;
    private const int WmDwmColorizationColorChanged = 0x0320;
    private const int SpiSetDeskWallpaper = 0x0014;

    private readonly Dispatcher dispatcher;
    private readonly IWallpaperSource source;
    private readonly Func<WallpaperSamplingContext> contextProvider;
    private readonly string themesDir;
    private readonly HwndSource? messageWindow;
    private readonly DispatcherTimer debounceTimer;
    private readonly DispatcherTimer fallbackTimer;
    private readonly object cacheLock = new();

    private FileSystemWatcher? watcher;
    private DecodedWallpaperImage? decodedCache;
    private WallpaperSamplingKey? lastSamplingKey;
    private StagePalette current = StagePalette.NeutralDark;
    private long generation;
    private CancellationTokenSource? activeCts;
    private bool disposed;

    internal event Action<StagePalette>? PaletteChanged;
    internal StagePalette Current { get { lock (cacheLock) return current; } }
    internal DecodedWallpaperImage? DecodedImage { get { lock (cacheLock) return decodedCache; } }
    internal int DecodeCount { get; private set; }
    internal bool UsingFallbackTimer => fallbackTimer.IsEnabled;

    internal WallpaperThemeService(
        Dispatcher dispatcher,
        Func<WallpaperSamplingContext> contextProvider,
        IWallpaperSource? customSource = null,
        string? customThemesDir = null,
        bool enableSystemListeners = true)
    {
        this.dispatcher = dispatcher;
        this.contextProvider = contextProvider;
        source = customSource ?? new Win32WallpaperSource();
        themesDir = customThemesDir ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Microsoft", "Windows", "Themes");

        debounceTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(350)
        };
        debounceTimer.Tick += (_, _) =>
        {
            debounceTimer.Stop();
            _ = RefreshAsync(forceRequerySource: true);
        };

        fallbackTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
        {
            Interval = TimeSpan.FromSeconds(60)
        };
        fallbackTimer.Tick += (_, _) => _ = RefreshAsync(forceRequerySource: true);

        if (enableSystemListeners)
        {
            var parameters = new HwndSourceParameters("DeskFlow.ThemeMonitor")
            {
                ParentWindow = 0, // Top-level hidden window (NOT HWND_MESSAGE) so broadcast WM_SETTINGCHANGE arrives
                Width = 0,
                Height = 0,
                WindowStyle = unchecked((int)0x80000000),
                ExtendedWindowStyle = NativeMethods.ToolWindow
            };
            messageWindow = new HwndSource(parameters);
            messageWindow.AddHook(WndProc);
            TryAttachWatcher();
        }
    }

    internal void Start()
    {
        if (disposed) return;
        _ = RefreshAsync(forceRequerySource: true);
    }

    internal void RequestDebouncedRefresh()
    {
        if (disposed || dispatcher.HasShutdownStarted) return;
        dispatcher.InvokeAsync(() =>
        {
            if (disposed) return;
            debounceTimer.Stop();
            debounceTimer.Start();
        });
    }

    internal Task RefreshAsync(bool forceRequerySource)
    {
        if (disposed) return Task.CompletedTask;
        long myGen = Interlocked.Increment(ref generation);
        CancellationToken ct;
        WallpaperSamplingContext ctx;
        DecodedWallpaperImage? existingDecoded;
        bool prevLight;

        lock (cacheLock)
        {
            try { activeCts?.Cancel(); } catch { }
            try { activeCts?.Dispose(); } catch { }
            activeCts = new CancellationTokenSource();
            ct = activeCts.Token;
            existingDecoded = decodedCache;
            prevLight = current.IsLightGlass;
        }

        try { ctx = contextProvider(); }
        catch { return Task.CompletedTask; }

        // Fast path: pure in-memory resampling when layout/mode/position changed without disk I/O
        if (!forceRequerySource && existingDecoded is not null)
        {
            return Task.Run(() => ApplyFromDecoded(existingDecoded, ctx, prevLight, myGen, ct), CancellationToken.None);
        }

        return Task.Run(async () =>
        {
            try
            {
                if (ct.IsCancellationRequested || disposed) return;
                var info = source.QueryPrimary(ctx.MonitorRectPx);
                if (ct.IsCancellationRequested || disposed || Volatile.Read(ref generation) != myGen) return;

                var effectiveCtx = ctx with
                {
                    Position = info.Position,
                    MonitorRectPx = info.MonitorRectPx.Right > info.MonitorRectPx.Left ? info.MonitorRectPx : ctx.MonitorRectPx
                };
                var decodeKey = info.ToDecodeKey();

                DecodedWallpaperImage? decoded;
                lock (cacheLock)
                {
                    decoded = decodedCache is { } cached && cached.Key == decodeKey ? cached : null;
                }

                if (decoded is null)
                {
                    decoded = await DecodeWithRetryAsync(info, decodeKey, ct);
                    if (decoded is null || ct.IsCancellationRequested || disposed || Volatile.Read(ref generation) != myGen)
                        return;
                    DecodeCount++;
                    lock (cacheLock) decodedCache = decoded;
                }

                ApplyFromDecoded(decoded, effectiveCtx, prevLight, myGen, ct);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
        }, CancellationToken.None);
    }

    private void ApplyFromDecoded(
        DecodedWallpaperImage decoded,
        WallpaperSamplingContext ctx,
        bool prevLight,
        long myGen,
        CancellationToken ct)
    {
        if (ct.IsCancellationRequested || disposed || Volatile.Read(ref generation) != myGen) return;

        var samplingKey = new WallpaperSamplingKey(decoded.Key, ctx);
        lock (cacheLock)
        {
            if (lastSamplingKey == samplingKey) return;
        }

        var next = WallpaperPaletteExtractor.Extract(decoded, ctx, prevLight);
        if (ct.IsCancellationRequested || disposed || Volatile.Read(ref generation) != myGen) return;

        bool changed;
        lock (cacheLock)
        {
            if (Volatile.Read(ref generation) != myGen) return;
            lastSamplingKey = samplingKey;
            changed = current != next;
            current = next;
        }

        if (changed)
            PaletteChanged?.Invoke(next);
    }

    private static async Task<DecodedWallpaperImage?> DecodeWithRetryAsync(
        WallpaperSourceInfo info, WallpaperDecodeKey decodeKey, CancellationToken ct)
    {
        if (info.Kind != WallpaperSourceKind.ImageFile || string.IsNullOrWhiteSpace(info.FilePath))
        {
            var solid = info.Kind == WallpaperSourceKind.DwmAccent ? info.DwmAccentColor : info.SolidColor;
            return WallpaperPaletteExtractor.FromSolidColor(decodeKey, solid);
        }

        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (ct.IsCancellationRequested) return null;
            try
            {
                using var fs = File.Open(info.FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                return WallpaperPaletteExtractor.DecodeImageStream(fs, decodeKey, info.SolidColor);
            }
            catch (IOException) when (attempt == 0)
            {
                await Task.Delay(300, ct);
            }
            catch
            {
                return null;
            }
        }
        return null;
    }

    internal void SimulateWatcherErrorForTest() => OnWatcherError(null!, new ErrorEventArgs(new IOException("simulated overflow")));

    private void TryAttachWatcher()
    {
        DisposeWatcher();
        if (disposed) return;
        try
        {
            if (!Directory.Exists(themesDir))
            {
                fallbackTimer.Start();
                return;
            }
            var fsw = new FileSystemWatcher(themesDir)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                EnableRaisingEvents = true
            };
            fsw.Changed += OnThemeFileEvent;
            fsw.Created += OnThemeFileEvent;
            fsw.Renamed += OnThemeFileEvent;
            fsw.Error += OnWatcherError;
            watcher = fsw;
            fallbackTimer.Stop();
        }
        catch
        {
            DisposeWatcher();
            fallbackTimer.Start();
        }
    }

    private void OnThemeFileEvent(object sender, FileSystemEventArgs e)
    {
        if (disposed) return;
        string name = e.FullPath ?? e.Name ?? "";
        if (name.Contains("TranscodedWallpaper", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("CachedFiles", StringComparison.OrdinalIgnoreCase))
        {
            RequestDebouncedRefresh();
        }
    }

    private void OnWatcherError(object sender, ErrorEventArgs e)
    {
        if (disposed || dispatcher.HasShutdownStarted) return;
        dispatcher.InvokeAsync(() =>
        {
            if (disposed) return;
            TryAttachWatcher();
            RequestDebouncedRefresh();
        });
    }

    private void DisposeWatcher()
    {
        if (watcher is null) return;
        try
        {
            watcher.EnableRaisingEvents = false;
            watcher.Changed -= OnThemeFileEvent;
            watcher.Created -= OnThemeFileEvent;
            watcher.Renamed -= OnThemeFileEvent;
            watcher.Error -= OnWatcherError;
            watcher.Dispose();
        }
        catch { }
        watcher = null;
    }

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (disposed) return 0;
        if (msg == WmDwmColorizationColorChanged)
        {
            RequestDebouncedRefresh();
        }
        else if (msg == WmSettingChange)
        {
            if ((int)wParam == SpiSetDeskWallpaper)
            {
                RequestDebouncedRefresh();
            }
            else if (lParam != 0)
            {
                string? area = Marshal.PtrToStringUni(lParam);
                if (string.Equals(area, "WindowsThemeElement", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(area, "ImmersiveColorSet", StringComparison.OrdinalIgnoreCase))
                {
                    RequestDebouncedRefresh();
                }
            }
        }
        return 0;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Interlocked.Increment(ref generation);
        lock (cacheLock)
        {
            try { activeCts?.Cancel(); } catch { }
            try { activeCts?.Dispose(); } catch { }
            activeCts = null;
        }
        debounceTimer.Stop();
        fallbackTimer.Stop();
        DisposeWatcher();
        if (messageWindow is not null)
        {
            messageWindow.RemoveHook(WndProc);
            messageWindow.Dispose();
        }
    }
}
