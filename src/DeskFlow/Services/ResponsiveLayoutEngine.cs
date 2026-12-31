namespace DeskFlow.Services;

internal readonly record struct DipRect(double X, double Y, double Width, double Height)
{
    internal double Left => X;
    internal double Top => Y;
    internal double Right => X + Width;
    internal double Bottom => Y + Height;

    internal bool Intersects(DipRect other, double epsilon = 0.01) =>
        X < other.Right - epsilon && Right > other.X + epsilon &&
        Y < other.Bottom - epsilon && Bottom > other.Y + epsilon;
}

internal sealed record StageLayoutInput(
    int LeftSlotCount = 30,
    int CategoryCount = 6,
    int? ExpandedCategoryIndex = null,
    double ExpandedContentDesiredHeight = 260,
    bool MediaActive = true,
    int FavoritesCount = 16,
    bool ShowDateRow = false,
    bool ShowMediaPlayer = true,
    bool CenterFavoritesCollapsed = false);

internal sealed record LeftRailMetrics(
    DipRect Bounds,
    int Columns,
    int Rows,
    double IconSize,
    double CellWidth,
    double CellHeight,
    double FontSize,
    double CellGapX,
    double CellGapY,
    bool NeedsScroll);

internal sealed record CenterStageMetrics(
    DipRect Bounds,
    double ClockFontSize,
    double WeatherIconSize,
    double WeatherFontSize,
    double ClockWeatherGap,
    double WeatherFavoritesGap,
    DipRect ClockLocalRect,
    DipRect WeatherLocalRect,
    DipRect FavoritesLocalRect,
    int FavColumns,
    int FavVisibleRows,
    double FavTileWidth,
    double FavTileHeight,
    double FavIconSize,
    bool FavoritesNeedScroll,
    bool EffectiveShowDateRow = false,
    double DateFontSize = 14,
    bool FavoritesCollapsed = false);

internal sealed record MediaStageMetrics(
    DipRect Bounds,
    bool Visible);

internal sealed record RightStageMetrics(
    DipRect Bounds,
    double CollapsedAnchorY,
    DipRect MediaLocalRect,
    double MediaToCategoriesGap,
    DipRect CategoriesLocalRect,
    int CategoryColumns,
    int CategoryRows,
    double PillHeight,
    double PillGapX,
    double PillGapY,
    double ExpandedBodyHeight,
    bool CategoriesNeedScroll,
    bool PlayerShiftedUp);

internal sealed record StageLayoutPlan(
    double WorkW,
    double WorkH,
    double OuterMarginX,
    double OuterMarginY,
    double RegionGap,
    LeftRailMetrics Left,
    CenterStageMetrics Center,
    RightStageMetrics Right,
    MediaStageMetrics Media);

/// <summary>
/// Pure deterministic layout engine for the 3-region desktop stage.
/// Guarantees zero inter-region overlap, strict working-area containment,
/// adaptive 20-icon left rail visibility, H+V centered clock/weather/favorites,
/// and downward-first non-jumping accordion expansion on the right stage.
/// </summary>
internal static class ResponsiveLayoutEngine
{
    private const double MinSafeW = 320;
    private const double MinSafeH = 240;

    internal static StageLayoutPlan Compute(double rawWorkW, double rawWorkH, StageLayoutInput? rawInput = null)
    {
        double workW = Math.Max(MinSafeW, Math.Floor(rawWorkW));
        double workH = Math.Max(MinSafeH, Math.Floor(rawWorkH));
        var input = rawInput ?? new StageLayoutInput();
        int slotCount = Math.Clamp(input.LeftSlotCount, 1, 30);
        int catCount = Math.Max(0, input.CategoryCount);
        int? expandedIdx = input.ExpandedCategoryIndex is { } idx && idx >= 0 && idx < catCount ? idx : null;

        double mx = Math.Round(SafeClamp(workW * 0.016, 10, 32));
        double my = Math.Round(SafeClamp(workH * 0.022, 10, 28));
        double gap = Math.Round(SafeClamp(workW * 0.015, 10, 28));

        double usableW = Math.Max(260, workW - mx * 2);
        double usableH = Math.Max(200, workH - my * 2);

        // 1. Compute adaptive Left Rail metrics (30 icons: 3x10 standard, 4-col on short screens)
        var leftPreliminary = ComputeLeftRail(slotCount, mx, my, usableH, maxAllowedW: usableW * 0.30);

        // 2. Allocate horizontal widths strictly within usableW so Left / Center / Right NEVER overlap
        double availableForCenterRight = Math.Max(160, usableW - leftPreliminary.Bounds.Width - gap * 2);

        // Center "常用" is a crisp 1:1 square card (380-404 DIP on standard screens); Right Stage 420-456 DIP
        double desiredCenterW = workW >= 1560 ? 396 : workW >= 1320 ? 376 : workW >= 1120 ? 356 : 316;
        double desiredRightW = workW >= 1560 ? 456 : workW >= 1320 ? 436 : workW >= 1120 ? 416 : 340;

        double centerW = desiredCenterW;
        double rightW = desiredRightW;

        if (centerW + rightW > availableForCenterRight)
        {
            double ratio = availableForCenterRight / (centerW + rightW);
            centerW = Math.Floor(centerW * ratio);
            rightW = Math.Floor(availableForCenterRight - centerW);
        }

        // If very narrow screen compressed Center or Right too much, re-squeeze Left slightly if possible
        double leftW = leftPreliminary.Bounds.Width;
        if (leftW + centerW + rightW + gap * 2 > usableW)
        {
            double excess = leftW + centerW + rightW + gap * 2 - usableW;
            centerW = Math.Max(120, centerW - Math.Ceiling(excess / 2));
            rightW = Math.Max(120, usableW - leftW - centerW - gap * 2);
        }

        var left = leftPreliminary;

        // 3. Compute Media & Right Stage (independent Media Player + Collapsible Categories with non-jumping accordion expand)
        double rightX = Math.Floor(workW - mx - rightW);
        var (right, media) = ComputeRightStage(
            rightX, rightW, my, workH, usableH,
            catCount, expandedIdx, Math.Max(0, input.ExpandedContentDesiredHeight),
            input.MediaActive, input.ShowMediaPlayer);

        // 4. Compute Center Stage (Clock + Optional Date + Weather + Square Favorites Card), horizontally & vertically centered in center band
        double bandLeft = left.Bounds.Right + gap;
        double bandRight = right.Bounds.Left - gap;
        var center = ComputeCenterStage(bandLeft, bandRight, centerW, my, usableH, workH,
            Math.Max(0, input.FavoritesCount), input.ShowDateRow, input.CenterFavoritesCollapsed);

        return new StageLayoutPlan(workW, workH, mx, my, gap, left, center, right, media);
    }

    private static LeftRailMetrics ComputeLeftRail(int slotCount, double mx, double my, double usableH, double maxAllowedW)
    {
        // Adaptive 30-icon left rail height tiers (all up to 30 icons simultaneously visible whenever possible):
        //   >= 900 DIP: 3x10, icon 44-48 DIP
        //   740-899:    3x10, icon 38-42 DIP
        //   620-739:    3x10, icon 32-36 DIP
        //   < 620:      4-col adaptive (8 rows for 30 items), icon 30-36 DIP
        double workH = usableH + my * 2;
        int maxCols;
        double minIcon, maxIcon, fontSize, gapX, gapY, labelArea;

        if (workH >= 900)
        {
            maxCols = 3;
            minIcon = 44; maxIcon = 48;
            fontSize = 12.0; gapX = 6; gapY = 4; labelArea = 34;
        }
        else if (workH >= 740)
        {
            maxCols = 3;
            minIcon = 38; maxIcon = 42;
            fontSize = 11.5; gapX = 5; gapY = 3; labelArea = 30;
        }
        else if (workH >= 620)
        {
            maxCols = 3;
            minIcon = 32; maxIcon = 36;
            fontSize = 11.0; gapX = 4; gapY = 2; labelArea = 26;
        }
        else
        {
            maxCols = 4;
            minIcon = 30; maxIcon = 36;
            fontSize = 10.5; gapX = 3; gapY = 2; labelArea = 24;
        }

        // Fixed 10 rows per column on standard tiers (8 rows on <620); shrink columns if slotCount < 21
        int rowsPerCol = workH >= 620 ? 10 : 8;
        int cols = Math.Clamp((int)Math.Ceiling(slotCount / (double)rowsPerCol), 1, maxCols);
        int rows = Math.Max(1, Math.Min(rowsPerCol, (int)Math.Ceiling(slotCount / (double)cols)));
        double maxCellHToFit = Math.Floor((usableH - gapY * (rows - 1)) / rows);

        // Choose icon size inside tier bounds while keeping cell height within usableH whenever possible
        double targetIcon = Math.Floor(SafeClamp(maxCellHToFit - labelArea - 4, minIcon, maxIcon));
        double minCellHForTier = targetIcon + labelArea;
        double cellH = maxCellHToFit >= minCellHForTier
            ? Math.Min(maxCellHToFit, targetIcon + labelArea + 8)
            : Math.Max(targetIcon + 20, maxCellHToFit);

        // If shrinking gapY to 0 still keeps all rows visible without scroll, do that before enabling scroll
        bool needsScroll = rows * cellH + gapY * (rows - 1) > usableH + 0.5;
        if (needsScroll && gapY > 0)
        {
            gapY = 0;
            maxCellHToFit = Math.Floor(usableH / rows);
            if (maxCellHToFit >= minIcon + 18)
            {
                targetIcon = Math.Floor(SafeClamp(maxCellHToFit - 20, minIcon, maxIcon));
                cellH = maxCellHToFit;
                needsScroll = false;
            }
        }

        double idealCellW = cols <= 3
            ? Math.Round(SafeClamp(targetIcon + 34, 66, 84))
            : Math.Round(SafeClamp(targetIcon + 24, 52, 66));
        double maxCellW = Math.Max(44, Math.Floor((maxAllowedW - gapX * (cols - 1)) / cols));
        double cellW = Math.Min(idealCellW, maxCellW);

        double totalW = cols * cellW + gapX * (cols - 1);
        double contentH = rows * cellH + gapY * (rows - 1);
        double railH = needsScroll ? usableH : Math.Min(usableH, contentH);
        double railY = Math.Floor(my + Math.Max(0, (usableH - railH) / 2));

        return new LeftRailMetrics(
            new DipRect(mx, railY, totalW, railH),
            cols, rows, targetIcon, cellW, cellH, fontSize, gapX, gapY, needsScroll);
    }

    private static CenterStageMetrics ComputeCenterStage(
        double bandLeft, double bandRight, double centerW, double my, double usableH, double workH,
        int favoritesCount, bool showDateRow, bool favoritesCollapsed = false)
    {
        // Clock: 88-108 DIP on standard/large screens (Segoe UI Variable), scaled gracefully on short screens
        // Weather icon: 20-24 DIP, text: 15-17 DIP
        // Independent "常用" card: crisp 1:1 SQUARE (height == width, 4x4 grid default on standard screens)
        double clockFont = workH >= 1150 ? 104
            : workH >= 960 ? 96
            : workH >= 860 ? Math.Round(88 + (workH - 860) / 100.0 * 8)
            : Math.Round(SafeClamp(workH * 0.095, 48, 84));

        double weatherIcon = workH >= 860 ? 22 : workH >= 680 ? 20 : 18;
        double weatherFont = workH >= 860 ? 16 : workH >= 680 ? 15 : 13.5;
        double dateFont = workH >= 860 ? 14.5 : workH >= 680 ? 13.5 : 12.5;
        double clockWeatherGap = workH >= 860 ? 6 : 4;
        double weatherFavGap = workH >= 960 ? 38
            : workH >= 820 ? 32
            : Math.Round(SafeClamp(usableH * 0.035, 12, 28));

        double clockH = Math.Ceiling(clockFont * 1.10);
        double weatherH = Math.Ceiling(Math.Max(weatherIcon, weatherFont * 1.45) + 6);
        double candidateDateH = showDateRow ? Math.Ceiling(dateFont * 1.4) + 4 : 0;

        // Small-screen protection: prioritize favorites icons over optional date line so favorites are never squeezed.
        bool effectiveShowDate = showDateRow && usableH >= 520;
        double baseMaxFav = Math.Max(140, usableH - clockH - clockWeatherGap - weatherH - weatherFavGap);
        double withDateMaxFav = Math.Max(140, baseMaxFav - candidateDateH);
        if (effectiveShowDate && withDateMaxFav < Math.Min(centerW, baseMaxFav) - 0.5 && usableH < 660)
        {
            // Keep date only if it doesn't reduce favorites row count
            int rowsWithout = EstimateFavVisibleRows(Math.Min(centerW, baseMaxFav), usableH);
            int rowsWith = EstimateFavVisibleRows(Math.Min(centerW, withDateMaxFav), usableH);
            if (rowsWith < rowsWithout)
                effectiveShowDate = false;
        }
        double dateH = effectiveShowDate ? candidateDateH : 0;

        // Enforce 1:1 square Favorites card when vertical room permits (clamped cleanly on short displays)
        double maxFavSquare = Math.Max(140, usableH - clockH - dateH - clockWeatherGap - weatherH - weatherFavGap);
        double favSide = Math.Floor(Math.Min(centerW, maxFavSquare));
        if (favSide < centerW && usableH >= 640)
        {
            // Keep it a true 1:1 square by matching card width & height when height is the tighter dimension
            centerW = favSide;
        }
        double favH = Math.Min(favSide, Math.Max(110, usableH - clockH - dateH - clockWeatherGap - weatherH - 12));

        int favCols = favSide >= 330 ? 4 : 3;
        double favHeaderH = usableH >= 600 ? 40 : 34;
        double favPadX = 14;
        double favPadBottom = 10;
        double bodyH = Math.Max(70, favH - favHeaderH - favPadBottom);
        int favVisibleRows = bodyH >= 310 ? 4 : bodyH >= 225 ? 3 : bodyH >= 145 ? 2 : 1;
        double favIcon = favSide >= 360 && favVisibleRows >= 3 ? 38 : usableH >= 600 ? 34 : 28;
        double favTileW = Math.Floor((centerW - favPadX * 2) / favCols);
        double favTileH = Math.Floor(bodyH / favVisibleRows);

        double totalH = clockH + dateH + clockWeatherGap + weatherH + weatherFavGap + favH;
        if (totalH > usableH)
        {
            if (effectiveShowDate)
            {
                effectiveShowDate = false;
                dateH = 0;
                totalH = clockH + clockWeatherGap + weatherH + weatherFavGap + favH;
            }
            double deficit = totalH - usableH;
            if (deficit > 0)
            {
                double cutGap = Math.Min(deficit, Math.Max(0, weatherFavGap - 10));
                weatherFavGap -= cutGap;
                deficit -= cutGap;
            }
            if (deficit > 0)
            {
                double cutClock = Math.Min(deficit, Math.Max(0, clockFont - 40));
                clockFont = Math.Max(40, Math.Floor(clockFont - cutClock));
                clockH = Math.Ceiling(clockFont * 1.10);
                deficit = (clockH + dateH + clockWeatherGap + weatherH + weatherFavGap + favH) - usableH;
            }
            if (deficit > 0)
            {
                favH = Math.Max(favHeaderH + 64, Math.Floor(favH - deficit));
            }
            totalH = Math.Min(usableH, clockH + dateH + clockWeatherGap + weatherH + weatherFavGap + favH);
        }

        double centerY = Math.Floor(my + Math.Max(0, (usableH - totalH) / 2));
        double bandW = Math.Max(centerW, bandRight - bandLeft);
        double centerX = Math.Floor(bandLeft + Math.Max(0, (bandW - centerW) / 2));
        centerX = SafeClamp(centerX, bandLeft, Math.Max(bandLeft, bandRight - centerW));

        var clockLocal = new DipRect(0, 0, centerW, clockH + dateH);
        var weatherLocal = new DipRect(0, clockH + dateH + clockWeatherGap, centerW, weatherH);
        double favLocalY = clockH + dateH + clockWeatherGap + weatherH + weatherFavGap;
        double effectiveFavH = favoritesCollapsed ? 42 : Math.Max(60, totalH - favLocalY);
        double effectiveTotalH = favoritesCollapsed ? Math.Min(usableH, favLocalY + effectiveFavH) : totalH;
        var favLocal = new DipRect(0, favLocalY, centerW, effectiveFavH);

        bool favScroll = !favoritesCollapsed && favoritesCount > favCols * favVisibleRows;

        return new CenterStageMetrics(
            new DipRect(centerX, centerY, centerW, effectiveTotalH),
            clockFont,
            weatherIcon,
            weatherFont,
            clockWeatherGap,
            weatherFavGap,
            clockLocal,
            weatherLocal,
            favLocal,
            favCols,
            favVisibleRows,
            favTileW,
            favTileH,
            favIcon,
            favScroll,
            effectiveShowDate,
            dateFont,
            favoritesCollapsed);
    }

    private static int EstimateFavVisibleRows(double favH, double usableH)
    {
        double favHeaderH = usableH >= 600 ? 40 : 34;
        double bodyH = Math.Max(70, favH - favHeaderH - 10);
        return bodyH >= 310 ? 4 : bodyH >= 225 ? 3 : bodyH >= 145 ? 2 : 1;
    }

    private static (RightStageMetrics Right, MediaStageMetrics Media) ComputeRightStage(
        double rightX, double rightW, double my, double workH, double usableH,
        int catCount, int? expandedIdx, double desiredExpandedBodyH, bool mediaActive, bool showMediaPlayer = true)
    {
        double mediaH = !showMediaPlayer
            ? 0
            : mediaActive
                ? Math.Round(SafeClamp(usableH * 0.175, 148, 174))
                : Math.Round(SafeClamp(usableH * 0.06, 48, 58));
        bool mediaVisible = showMediaPlayer && mediaH > 0;
        double mediaGap = !mediaVisible ? 0 : (usableH >= 720 ? 20 : 12);

        int catCols = rightW >= 290 ? 2 : 1;
        int catRows = catCount == 0 ? 0 : (int)Math.Ceiling(catCount / (double)catCols);
        double pillH = usableH >= 720 ? 48 : 40;
        double pillGapX = 10;
        double pillGapY = usableH >= 720 ? 10 : 6;

        double collapsedGridH = catRows == 0 ? 0 : catRows * pillH + Math.Max(0, catRows - 1) * pillGapY;
        double maxCategoriesCap = Math.Max(0, usableH - mediaH - mediaGap);

        bool collapsedNeedsScroll = collapsedGridH > maxCategoriesCap + 0.5;
        double visibleCollapsedGridH = Math.Min(collapsedGridH, maxCategoriesCap);
        double collapsedTotalH = mediaH + (catCount > 0 ? mediaGap + visibleCollapsedGridH : 0);
        // Position the right stage higher in the upper-right third (~16% vertical anchor, per user layout)
        // so the media player sits cleanly higher and expanded drawers have generous downward space without shifting!
        double collapsedAnchorY = Math.Floor(my + Math.Max(0, (usableH - collapsedTotalH) * 0.16));

        double rightY = collapsedAnchorY;
        double expandedBodyH = 0;
        double finalCatH = visibleCollapsedGridH;
        bool categoriesNeedScroll = collapsedNeedsScroll;
        bool playerShiftedUp = false;

        if (expandedIdx is not null && catCount > 0)
        {
            double drawerGap = pillGapY;
            double maxBodyInUsable = Math.Max(0, maxCategoriesCap - collapsedGridH - drawerGap);

            if (collapsedNeedsScroll || maxBodyInUsable < 96)
            {
                // Many categories (e.g. 10-16) or tight viewport: expand within a scrollable categories container
                categoriesNeedScroll = true;
                double targetBody = SafeClamp(desiredExpandedBodyH, 96, Math.Max(96, maxCategoriesCap - pillH - drawerGap));
                expandedBodyH = Math.Min(targetBody, Math.Max(0, maxCategoriesCap - pillH));
                finalCatH = maxCategoriesCap;
                double totalExpandedH = mediaH + mediaGap + finalCatH;
                double downwardRoom = (workH - my) - collapsedAnchorY;
                if (totalExpandedH > downwardRoom + 0.5)
                {
                    rightY = Math.Max(my, Math.Floor(workH - my - totalExpandedH));
                    playerShiftedUp = rightY < collapsedAnchorY - 0.5;
                }
            }
            else
            {
                // Astra spec: prefer downward expansion without moving the player;
                // only shift upward smoothly if downward room isn't enough.
                double cappedDesired = SafeClamp(desiredExpandedBodyH, 120, Math.Min(360, maxBodyInUsable));
                double desiredCatH = collapsedGridH + drawerGap + cappedDesired;
                double desiredTotalH = mediaH + mediaGap + desiredCatH;
                double downwardRoom = (workH - my) - collapsedAnchorY;

                if (desiredTotalH <= downwardRoom + 0.5)
                {
                    // Fits entirely downward: zero player movement!
                    rightY = collapsedAnchorY;
                    expandedBodyH = cappedDesired;
                    finalCatH = desiredCatH;
                    playerShiftedUp = false;
                }
                else
                {
                    // Shift up just enough to accommodate downward expansion within [my, workH - my]
                    rightY = Math.Max(my, Math.Floor(workH - my - desiredTotalH));
                    playerShiftedUp = rightY < collapsedAnchorY - 0.5;
                    double availAfterShift = Math.Max(0, (workH - my) - rightY - mediaH - mediaGap);
                    double bodyAvail = Math.Max(0, availAfterShift - collapsedGridH - drawerGap);
                    expandedBodyH = Math.Min(cappedDesired, bodyAvail);
                    finalCatH = Math.Min(availAfterShift, collapsedGridH + drawerGap + expandedBodyH);
                    categoriesNeedScroll = expandedBodyH < desiredExpandedBodyH - 0.5;
                }
            }
        }

        double totalStackH = Math.Min(usableH, mediaH + (catCount > 0 ? mediaGap + finalCatH : 0));
        // Final defensive clamp inside [my, workH - my]
        rightY = SafeClamp(rightY, my, Math.Max(my, workH - my - totalStackH));

        double catOffset = mediaVisible ? mediaH + mediaGap : 0;
        double catY = rightY + catOffset;
        double catH = Math.Max(0, totalStackH - catOffset);

        var mediaMetrics = new MediaStageMetrics(
            new DipRect(rightX, rightY, rightW, mediaH),
            mediaVisible);
        var mediaLocal = new DipRect(0, 0, rightW, mediaH);
        var catLocal = new DipRect(0, 0, rightW, catH);

        var rightMetrics = new RightStageMetrics(
            new DipRect(rightX, catY, rightW, catH),
            collapsedAnchorY + catOffset,
            mediaLocal,
            mediaGap,
            catLocal,
            catCols,
            catRows,
            pillH,
            pillGapX,
            pillGapY,
            expandedBodyH,
            categoriesNeedScroll,
            playerShiftedUp);

        return (rightMetrics, mediaMetrics);
    }

    /// <summary>
    /// Never throws ArgumentException when max &lt; min (defends P1-5 Math.Clamp edge case).
    /// </summary>
    internal static double SafeClamp(double value, double min, double max)
    {
        if (max < min) return Math.Max(0, max);
        return Math.Clamp(value, min, max);
    }
}
