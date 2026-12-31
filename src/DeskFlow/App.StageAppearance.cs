using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using DeskFlow.Native;
using DeskFlow.Services;
using DeskFlow.UI;

namespace DeskFlow;

internal sealed record AppearanceDraft(
    DesktopThemeMode ThemeMode,
    double BoxOpacity,
    double TintStrength,
    double BorderStrength,
    bool ShowBorders,
    string? CustomGlassHex,
    string? CustomAccentHex,
    bool LightFlyouts)
{
    internal static AppearanceDraft FromSettings(Settings s) => new(
        s.ThemeMode, s.BoxOpacity, s.TintStrength, s.BorderStrength,
        s.ShowBorders, s.CustomGlassHex, s.CustomAccentHex, s.LightFlyouts);

    internal static AppearanceDraft Defaults => new(
        DesktopThemeMode.WallpaperAuto, 0.08, 0.68, 0.65, true, "#1C2436", "#7AA6F7", false);
}

internal enum StageRegion
{
    Center,
    Right,
    Media
}

public partial class App
{
    private WallpaperThemeService? wallpaperTheme;
    private AppearanceDraft? activePreviewDraft;
    private DispatcherTimer? previewCoalesceTimer;
    private SnapGuideWindow? snapGuideWindow;
    private readonly Stack<(StagePosition? Center, StagePosition? Right, StagePosition? Media)> layoutUndoStack = new();

    internal DecodedWallpaperImage? CurrentDecodedWallpaper => wallpaperTheme?.DecodedImage;
    internal bool CanUndoLayout => layoutUndoStack.Count > 0 && !layout.Stage.LockPositions;

    internal static StageLayoutPlan PositionStage(StageLayoutPlan plan, StageConfig config)
    {
        DipRect Move(DipRect rect, StagePosition? pos) => pos is null ? rect : rect with
        {
            X = Math.Clamp(pos.X * plan.WorkW, 0, Math.Max(0, plan.WorkW - rect.Width)),
            Y = Math.Clamp(pos.Y * plan.WorkH, 0, Math.Max(0, plan.WorkH - rect.Height))
        };
        return plan with
        {
            Center = plan.Center with { Bounds = Move(plan.Center.Bounds, config.CenterPosition) },
            Right = plan.Right with { Bounds = Move(plan.Right.Bounds, config.RightPosition) },
            Media = plan.Media with { Bounds = Move(plan.Media.Bounds, config.MediaPosition) }
        };
    }

    private StagePosition? GetStagePosition(StageRegion region) => region switch
    {
        StageRegion.Center => layout.Stage.CenterPosition,
        StageRegion.Right => layout.Stage.RightPosition,
        StageRegion.Media => layout.Stage.MediaPosition,
        _ => null
    };

    private void SetStagePosition(StageRegion region, StagePosition? pos)
    {
        switch (region)
        {
            case StageRegion.Center: layout.Stage.CenterPosition = pos; break;
            case StageRegion.Right: layout.Stage.RightPosition = pos; break;
            case StageRegion.Media: layout.Stage.MediaPosition = pos; break;
        }
    }

    private static DipRect GetStageBounds(StageLayoutPlan plan, StageRegion region) => region switch
    {
        StageRegion.Center => plan.Center.Bounds,
        StageRegion.Right => plan.Right.Bounds,
        StageRegion.Media => plan.Media.Bounds,
        _ => plan.Right.Bounds
    };

    internal void EnableStageDrag(FrameworkElement grip, Window window, bool right) =>
        EnableStageDrag(grip, window, right ? StageRegion.Right : StageRegion.Center, preserveCursor: false);

    internal void EnableStageDrag(FrameworkElement grip, Window window, StageRegion region, bool preserveCursor = false)
    {
        if (!preserveCursor)
            grip.Cursor = Cursors.SizeAll;
        Point start = default;
        DipRect origin = default;
        MonitorLayoutService.DisplayInfo? dragDisplay = null;
        bool moved = false;
        StagePosition? undoSnapshot = null;
        grip.MouseLeftButtonDown += (_, e) =>
        {
            if (lastStagePlan is not { } plan || e.Handled || layout.Stage.LockPositions) return;
            dragDisplay = MonitorLayoutService.PrimaryDisplay();
            moved = false;
            undoSnapshot = GetStagePosition(region);
            start = window.PointToScreen(e.GetPosition(window));
            origin = GetStageBounds(plan, region);
            if (grip.CaptureMouse() && !preserveCursor)
                e.Handled = true;
        };
        grip.MouseMove += (_, e) =>
        {
            if (!grip.IsMouseCaptured || lastStagePlan is not { } plan || dragDisplay is not { } display) return;
            if (e.LeftButton != MouseButtonState.Pressed) { grip.ReleaseMouseCapture(); return; }
            var delta = window.PointToScreen(e.GetPosition(window)) - start;
            if (!moved && Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance * display.Scale &&
                Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance * display.Scale) return;
            var rect = GetStageBounds(plan, region);
            double x = Math.Clamp(origin.X + delta.X / display.Scale, 0, Math.Max(0, plan.WorkW - rect.Width));
            double y = Math.Clamp(origin.Y + delta.Y / display.Scale, 0, Math.Max(0, plan.WorkH - rect.Height));
            if (Options.SnapAlign && !Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
                (x, y) = SnapStagePositionWithGuides(plan, region, x, y, rect.Width, rect.Height, display);
            else
                HideStageSnapGuides();

            if (Math.Abs(rect.X - x) < 0.1 && Math.Abs(rect.Y - y) < 0.1) return;
            moved = true;
            var pos = new StagePosition(x / plan.WorkW, y / plan.WorkH);
            SetStagePosition(region, pos);
            lastStagePlan = PositionStage(plan, layout.Stage);
            switch (region)
            {
                case StageRegion.Center: centerWindow?.Place(lastStagePlan.Center, display); break;
                case StageRegion.Right: rightWindow?.Place(lastStagePlan.Right, display); break;
                case StageRegion.Media: mediaWindow?.Place(lastStagePlan.Media, display); break;
            }
        };
        grip.LostMouseCapture += (_, _) =>
        {
            HideStageSnapGuides();
            dragDisplay = null;
            if (moved)
            {
                RecordLayoutUndo(region, undoSnapshot);
                QueueSave();
                // M5-2: Resample local wallpaper luminance in-memory (zero disk I/O) after moving any stage panel!
                RefreshWallpaperTheme(forceRequerySource: false);
            }
            moved = false;
        };
        if (!preserveCursor)
            grip.MouseEnter += (_, _) => grip.Cursor = layout.Stage.LockPositions ? Cursors.Arrow : Cursors.SizeAll;
        grip.MouseLeftButtonUp += (_, e) =>
        {
            bool wasMoved = moved;
            if (grip.IsMouseCaptured) grip.ReleaseMouseCapture();
            if (wasMoved) e.Handled = true;
        };
    }

    private (double X, double Y) SnapStagePositionWithGuides(
        StageLayoutPlan plan, StageRegion region, double x, double y, double w, double h, MonitorLayoutService.DisplayInfo display)
    {
        var snapped = ComputeStageSnap(plan, region, x, y, w, h, out var gx, out var gy);
        if (gx is not null || gy is not null)
        {
            snapGuideWindow ??= new SnapGuideWindow();
            snapGuideWindow.UpdateGuides(display, gx, gy);
        }
        else
        {
            snapGuideWindow?.HideGuides();
        }
        return snapped;
    }

    private void HideStageSnapGuides() => snapGuideWindow?.HideGuides();

    private void RecordLayoutUndo(StageRegion region, StagePosition? prior)
    {
        var c = region == StageRegion.Center ? prior : layout.Stage.CenterPosition;
        var r = region == StageRegion.Right ? prior : layout.Stage.RightPosition;
        var m = region == StageRegion.Media ? prior : layout.Stage.MediaPosition;
        PushLayoutUndoSnapshot(c, r, m);
    }

    internal void PushLayoutUndoSnapshot(StagePosition? center, StagePosition? right, StagePosition? media = null)
    {
        if (layoutUndoStack.Count >= 12)
        {
            var kept = layoutUndoStack.Take(11).Reverse().ToList();
            layoutUndoStack.Clear();
            foreach (var item in kept) layoutUndoStack.Push(item);
        }
        layoutUndoStack.Push((center, right, media));
    }

    internal bool UndoLastLayoutOperation()
    {
        if (layout.Stage.LockPositions || layoutUndoStack.Count == 0) return false;
        var (prevCenter, prevRight, prevMedia) = layoutUndoStack.Pop();
        layout.Stage.CenterPosition = prevCenter;
        layout.Stage.RightPosition = prevRight;
        layout.Stage.MediaPosition = prevMedia;
        LayoutAndRenderStage(rerenderContent: false);
        RefreshWallpaperTheme(forceRequerySource: false);
        QueueSave();
        return true;
    }

    internal void ResetCenterPosition()
    {
        if (layout.Stage.LockPositions || layout.Stage.CenterPosition is null) return;
        PushLayoutUndoSnapshot(layout.Stage.CenterPosition, layout.Stage.RightPosition, layout.Stage.MediaPosition);
        layout.Stage.CenterPosition = null;
        LayoutAndRenderStage(rerenderContent: false);
        RefreshWallpaperTheme(forceRequerySource: false);
        QueueSave();
    }

    internal void ResetRightPosition()
    {
        if (layout.Stage.LockPositions || layout.Stage.RightPosition is null) return;
        PushLayoutUndoSnapshot(layout.Stage.CenterPosition, layout.Stage.RightPosition, layout.Stage.MediaPosition);
        layout.Stage.RightPosition = null;
        LayoutAndRenderStage(rerenderContent: false);
        RefreshWallpaperTheme(forceRequerySource: false);
        QueueSave();
    }

    internal void ResetMediaPosition()
    {
        if (layout.Stage.LockPositions || layout.Stage.MediaPosition is null) return;
        PushLayoutUndoSnapshot(layout.Stage.CenterPosition, layout.Stage.RightPosition, layout.Stage.MediaPosition);
        layout.Stage.MediaPosition = null;
        LayoutAndRenderStage(rerenderContent: false);
        RefreshWallpaperTheme(forceRequerySource: false);
        QueueSave();
    }

    internal void HandleScopedLayoutUndoKey(KeyEventArgs e)
    {
        if (e.Handled || e.Key != Key.Z || Keyboard.Modifiers != ModifierKeys.Control) return;
        if (Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase) return;
        if (Options.WorkspaceMode != WorkspaceMode.ThreeColumnStage || layout.Stage.LockPositions) return;
        if (UndoLastLayoutOperation())
            e.Handled = true;
    }

    internal static (double X, double Y) ComputeStageSnap(
        StageLayoutPlan plan, bool right, double x, double y, double w, double h,
        out double? guideX, out double? guideY) =>
        ComputeStageSnap(plan, right ? StageRegion.Right : StageRegion.Center, x, y, w, h, out guideX, out guideY);

    internal static (double X, double Y) ComputeStageSnap(
        StageLayoutPlan plan, StageRegion region, double x, double y, double w, double h,
        out double? guideX, out double? guideY)
    {
        const double Tol = 10.0;
        const double StackGap = 12.0;
        double? gx = null;
        double? gy = null;

        double bestX = x, bestDx = Tol + 1;
        void TryX(double target, double line)
        {
            double d = Math.Abs(x - target);
            if (d < bestDx) { bestDx = d; bestX = target; gx = line; }
        }

        double bestY = y, bestDy = Tol + 1;
        void TryY(double target, double line)
        {
            double d = Math.Abs(y - target);
            if (d < bestDy) { bestDy = d; bestY = target; gy = line; }
        }

        // Outer margins & center line
        TryX(plan.OuterMarginX, plan.OuterMarginX);
        TryX(plan.WorkW - plan.OuterMarginX - w, plan.WorkW - plan.OuterMarginX);
        TryX((plan.WorkW - w) / 2.0, plan.WorkW / 2.0);

        TryY(plan.OuterMarginY, plan.OuterMarginY);
        TryY(plan.WorkH - plan.OuterMarginY - h, plan.WorkH - plan.OuterMarginY);
        TryY((plan.WorkH - h) / 2.0, plan.WorkH / 2.0);

        // Snap to all other visible stage panels (edges + clean 12 DIP vertical stacking gap)
        void SnapToSibling(DipRect other)
        {
            if (other.Width <= 1 || other.Height <= 1) return;
            TryX(other.Left, other.Left);
            TryX(other.Right - w, other.Right);
            TryY(other.Top, other.Top);
            TryY(other.Bottom - h, other.Bottom);
            TryY(other.Bottom + StackGap, other.Bottom + StackGap);
            TryY(other.Top - StackGap - h, other.Top - StackGap);
        }

        if (region != StageRegion.Center) SnapToSibling(plan.Center.Bounds);
        if (region != StageRegion.Right) SnapToSibling(plan.Right.Bounds);
        if (region != StageRegion.Media && plan.Media.Visible) SnapToSibling(plan.Media.Bounds);

        guideX = gx;
        guideY = gy;
        return (Math.Clamp(bestX, 0, Math.Max(0, plan.WorkW - w)),
                Math.Clamp(bestY, 0, Math.Max(0, plan.WorkH - h)));
    }

    internal void StartWallpaperTheme()
    {
        if (wallpaperTheme is not null) return;
        wallpaperTheme = new WallpaperThemeService(Dispatcher, BuildWallpaperSamplingContext);
        wallpaperTheme.PaletteChanged += palette => OnUi(() => ApplyStagePalette(palette, animate: activePreviewDraft is null));
        wallpaperTheme.Start();
    }

    internal void RefreshWallpaperTheme(bool forceRequerySource)
    {
        if (!running || wallpaperTheme is null) return;
        _ = wallpaperTheme.RefreshAsync(forceRequerySource);
    }

    internal void SetThemeMode(DesktopThemeMode mode)
    {
        if (Options.ThemeMode == mode) return;
        Options.ThemeMode = mode;
        ApplyThemeImmediate(animate: true, persist: true);
        tray?.Refresh();
    }

    internal void ApplyAppearanceDraftPreview(AppearanceDraft draft, bool coalesce = false)
    {
        activePreviewDraft = draft;
        ApplyDraftToSettingsObject(draft);
        if (coalesce)
        {
            previewCoalesceTimer ??= CreatePreviewCoalesceTimer();
            previewCoalesceTimer.Stop();
            previewCoalesceTimer.Start();
            // Still update glass opacity/border instantaneously on UI for smooth slider tracking
            ApplyCurrentSettingsToWindows(animate: false);
            return;
        }
        previewCoalesceTimer?.Stop();
        ApplyThemeImmediate(animate: false, persist: false);
    }

    internal void CommitAppearanceDraft(AppearanceDraft draft)
    {
        previewCoalesceTimer?.Stop();
        activePreviewDraft = null;
        ApplyDraftToSettingsObject(draft);
        ApplyThemeImmediate(animate: true, persist: true);
        tray?.Refresh();
    }

    internal void CancelAppearanceDraft(AppearanceDraft original)
    {
        previewCoalesceTimer?.Stop();
        activePreviewDraft = null;
        ApplyDraftToSettingsObject(original);
        ApplyThemeImmediate(animate: true, persist: false);
        tray?.Refresh();
    }

    private DispatcherTimer CreatePreviewCoalesceTimer()
    {
        var t = new DispatcherTimer(DispatcherPriority.Render, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(32)
        };
        t.Tick += (_, _) =>
        {
            t.Stop();
            ApplyThemeImmediate(animate: false, persist: false);
        };
        return t;
    }

    private void ApplyDraftToSettingsObject(AppearanceDraft draft)
    {
        Options.ThemeMode = draft.ThemeMode;
        Options.BoxOpacity = Math.Clamp(draft.BoxOpacity, 0, 0.65);
        Options.TintStrength = Math.Clamp(draft.TintStrength, 0, 1.0);
        Options.BorderStrength = Math.Clamp(draft.BorderStrength, 0, 1.0);
        Options.ShowBorders = draft.ShowBorders;
        Options.CustomGlassHex = draft.CustomGlassHex;
        Options.CustomAccentHex = draft.CustomAccentHex;
        Options.LightFlyouts = draft.LightFlyouts;
    }

    private void ApplyThemeImmediate(bool animate, bool persist)
    {
        if (!running) return;
        var decoded = wallpaperTheme?.DecodedImage;
        if (decoded is not null)
        {
            var ctx = BuildWallpaperSamplingContext();
            var next = WallpaperPaletteExtractor.Extract(decoded, ctx, TileVisuals.Palette.IsLightGlass);
            ApplyStagePalette(next, animate: animate, persistCache: persist);
        }
        else if (Options.ThemeMode == DesktopThemeMode.NeutralClassic)
        {
            var next = TileVisuals.Palette with
            {
                IsLightGlass = false,
                GlassStart = StagePalette.NeutralDark.GlassStart,
                GlassEnd = StagePalette.NeutralDark.GlassEnd,
                RimStart = StagePalette.NeutralDark.RimStart,
                RimEnd = StagePalette.NeutralDark.RimEnd,
                DividerColor = StagePalette.NeutralDark.DividerColor,
                AccentColor = StagePalette.NeutralDark.AccentColor,
                HoverColor = StagePalette.NeutralDark.HoverColor,
                CardPrimaryInk = StagePalette.NeutralDark.CardPrimaryInk,
                CardSecondaryInk = StagePalette.NeutralDark.CardSecondaryInk,
                CardMutedInk = StagePalette.NeutralDark.CardMutedInk,
                CardAlphaBoost = 0.0,
                GlassAlphaScale = 1.0,
                BorderStrength = Options.BorderStrength
            };
            ApplyStagePalette(next, animate: animate, persistCache: persist);
        }
        else if (Options.ThemeMode == DesktopThemeMode.Custom)
        {
            var next = WallpaperPaletteExtractor.ExtractPreviewPalette(
                null, DesktopThemeMode.Custom, Options.BoxOpacity, Options.TintStrength, Options.BorderStrength,
                TryParseHexColor(Options.CustomGlassHex), TryParseHexColor(Options.CustomAccentHex));
            ApplyStagePalette(next, animate: animate, persistCache: persist);
        }
        else
        {
            ApplyCurrentSettingsToWindows(animate);
            RefreshWallpaperTheme(forceRequerySource: false);
        }

        if (persist) QueueSave();
    }

    private void ApplyCurrentSettingsToWindows(bool animate)
    {
        centerWindow?.ApplySettings(animate);
        rightWindow?.ApplySettings(animate);
        mediaWindow?.ApplySettings(animate);
        foreach (var w in windows) w.ApplySettings();
    }

    internal void StopWallpaperTheme()
    {
        previewCoalesceTimer?.Stop();
        previewCoalesceTimer = null;
        try { snapGuideWindow?.Close(); } catch { }
        snapGuideWindow = null;
        wallpaperTheme?.Dispose();
        wallpaperTheme = null;
    }

    private WallpaperSamplingContext BuildWallpaperSamplingContext()
    {
        var display = MonitorLayoutService.PrimaryDisplay();
        var mon = display.Screen.Bounds;
        var work = display.Screen.WorkingArea;
        var plan = lastStagePlan ?? PositionStage(
            ResponsiveLayoutEngine.Compute(display.Width, display.Height),
            layout.Stage);

        var clockWorkRect = new DipRect(
            plan.Center.Bounds.X + plan.Center.ClockLocalRect.X,
            plan.Center.Bounds.Y + plan.Center.ClockLocalRect.Y,
            plan.Center.ClockLocalRect.Width,
            plan.Center.ClockLocalRect.Height);

        var centerCardWorkRect = new DipRect(
            plan.Center.Bounds.X + plan.Center.FavoritesLocalRect.X,
            plan.Center.Bounds.Y + plan.Center.FavoritesLocalRect.Y,
            plan.Center.FavoritesLocalRect.Width,
            plan.Center.FavoritesLocalRect.Height);

        return new WallpaperSamplingContext(
            MonitorRectPx: new PixelRect(mon.Left, mon.Top, mon.Right, mon.Bottom),
            WorkAreaRectPx: new PixelRect(work.Left, work.Top, work.Right, work.Bottom),
            DpiScale: display.Scale,
            Position: WallpaperPositionMode.Fill,
            ThemeMode: Options.ThemeMode,
            ClockWorkRectDip: clockWorkRect,
            RailWorkRectDip: plan.Left.Bounds,
            CenterCardWorkRectDip: centerCardWorkRect,
            RightStageWorkRectDip: plan.Right.Bounds,
            BoxOpacity: Options.BoxOpacity,
            TintStrength: Options.TintStrength,
            BorderStrength: Options.ShowBorders ? Options.BorderStrength : 0.0,
            CustomGlassColor: TryParseHexColor(Options.CustomGlassHex),
            CustomAccentColor: TryParseHexColor(Options.CustomAccentHex));
    }

    internal static Color? TryParseHexColor(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return null;
        try { return (Color)ColorConverter.ConvertFromString(hex.Trim()); }
        catch { return null; }
    }

    internal void RestoreCachedStagePalette()
    {
        if (layout?.Stage?.LastPalette is not { } rec) return;
        try
        {
            static Color ParseColor(string hex, Color fallback)
            {
                try { return (Color)ColorConverter.ConvertFromString(hex); }
                catch { return fallback; }
            }
            var d = StagePalette.NeutralDark;
            TileVisuals.Palette = new StagePalette(
                IsLightGlass: rec.IsLightGlass,
                GlassStart: ParseColor(rec.GlassStartHex, d.GlassStart),
                GlassEnd: ParseColor(rec.GlassEndHex, d.GlassEnd),
                RimStart: ParseColor(rec.RimStartHex, d.RimStart),
                RimEnd: ParseColor(rec.RimEndHex, d.RimEnd),
                DividerColor: ParseColor(rec.DividerHex, d.DividerColor),
                AccentColor: ParseColor(rec.AccentHex, d.AccentColor),
                HoverColor: ParseColor(rec.HoverHex, d.HoverColor),
                CardPrimaryInk: ParseColor(rec.PrimaryInkHex, d.CardPrimaryInk),
                CardSecondaryInk: ParseColor(rec.SecondaryInkHex, d.CardSecondaryInk),
                CardMutedInk: ParseColor(rec.MutedInkHex, d.CardMutedInk),
                CardAlphaBoost: rec.CardAlphaBoost,
                ClockShadowOpacity: rec.ClockShadowOpacity,
                ClockUseDarkInk: rec.ClockUseDarkInk,
                RailShadowOpacity: rec.RailShadowOpacity,
                RailUseDarkInk: rec.RailUseDarkInk,
                GlassAlphaScale: Options.ThemeMode == DesktopThemeMode.MinimalTransparent ? 0.36 : 1.0,
                BorderStrength: Options.ShowBorders ? Options.BorderStrength : 0.0);
        }
        catch { }
    }

    private void PersistCachedStagePalette(StagePalette p)
    {
        static string Hex(Color c) => $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";
        layout.Stage.LastPalette = new CachedPaletteRecord
        {
            IsLightGlass = p.IsLightGlass,
            GlassStartHex = Hex(p.GlassStart),
            GlassEndHex = Hex(p.GlassEnd),
            RimStartHex = Hex(p.RimStart),
            RimEndHex = Hex(p.RimEnd),
            DividerHex = Hex(p.DividerColor),
            AccentHex = Hex(p.AccentColor),
            HoverHex = Hex(p.HoverColor),
            PrimaryInkHex = Hex(p.CardPrimaryInk),
            SecondaryInkHex = Hex(p.CardSecondaryInk),
            MutedInkHex = Hex(p.CardMutedInk),
            CardAlphaBoost = p.CardAlphaBoost,
            ClockShadowOpacity = p.ClockShadowOpacity,
            ClockUseDarkInk = p.ClockUseDarkInk,
            RailShadowOpacity = p.RailShadowOpacity,
            RailUseDarkInk = p.RailUseDarkInk
        };
        QueueSave();
    }

    private void ApplyStagePalette(StagePalette palette, bool animate, bool persistCache = true)
    {
        if (!running) return;
        bool railChanged = TileVisuals.Palette.RailUseDarkInk != palette.RailUseDarkInk ||
                           Math.Abs(TileVisuals.Palette.RailShadowOpacity - palette.RailShadowOpacity) > 0.04;
        TileVisuals.Palette = palette;
        if (persistCache && activePreviewDraft is null)
            PersistCachedStagePalette(palette);
        ApplyCurrentSettingsToWindows(animate);
        if (railChanged) railWindow?.ApplyPalette();
    }
}
