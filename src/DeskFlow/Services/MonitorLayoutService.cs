using System.Runtime.InteropServices;
using System.Windows.Forms;
using static DeskFlow.Native.NativeMethods;

namespace DeskFlow.Services;

internal static class MonitorLayoutService
{
    internal const double Header = 40;
    internal const int MinWidth = 200, MinHeight = 136;
    internal const double MarginX = 24, MarginTop = 20, MarginBottom = 24, SnapThreshold = 12, SnapGap = 16;

    internal sealed record DisplayInfo(Screen Screen, string Key, double Scale)
    {
        internal double Width => Screen.WorkingArea.Width / Scale;
        internal double Height => Screen.WorkingArea.Height / Scale;
    }

    internal static DisplayInfo Describe(Screen screen)
    {
        var device = new DisplayDevice { Size = Marshal.SizeOf<DisplayDevice>() };
        var key = EnumDisplayDevicesW(screen.DeviceName, 0, ref device, 1) && !string.IsNullOrEmpty(device.Id)
            ? device.Id : screen.DeviceName;
        var area = screen.Bounds;
        var rect = new Rect { Left = area.Left, Top = area.Top, Right = area.Right, Bottom = area.Bottom };
        double scale = GetDpiForMonitor(MonitorFromRect(ref rect, 2), 0, out var dpi, out _) == 0 ? dpi / 96d : 1;
        return new(screen, key, scale);
    }

    internal static DisplayInfo PrimaryDisplay() => Describe(Screen.PrimaryScreen!);

    internal static DisplayInfo ResolveDisplay(string? monitorKey)
    {
        var screens = Screen.AllScreens.Select(Describe).ToArray();
        return screens.FirstOrDefault(s => s.Key == monitorKey) ?? screens.First(s => s.Screen.Primary);
    }

    internal static void FindSpace(FenceRecord added, IEnumerable<FenceRecord> existing)
    {
        var main = PrimaryDisplay();
        var others = existing.Where(x => x != added && (x.MonitorKey == main.Key || x.MonitorKey == "PRIMARY")).ToArray();
        added.MonitorKey = main.Key;
        var lefts = others.Select(x => x.RelX + x.Width + 14).Prepend(MarginX).Distinct().Order().ToArray();
        var tops = others.Select(x => x.RelY + (x.Collapsed ? Header : x.Height) + 14).Prepend(MarginTop).Distinct().Order();
        foreach (var y in tops)
        foreach (var x in lefts)
        {
            var w = Math.Min(added.Width, main.Width - x - MarginX);
            var h = Math.Min(added.Height, main.Height - y - MarginBottom);
            if (w < MinWidth || h < MinHeight) continue;
            if (others.Any(o => x < o.RelX + o.Width && x + w > o.RelX &&
                y < o.RelY + (o.Collapsed ? Header : o.Height) && y + h > o.RelY)) continue;
            added.Width = w;
            added.Height = h;
            added.RelX = x;
            added.RelY = y;
            return;
        }
        added.RelX = Math.Max(0, main.Width - added.Width - MarginX);
        added.RelY = Math.Max(0, main.Height - Header - MarginBottom);
        added.Collapsed = true;
    }

    /// <summary>
    /// Default gallery-framing layout: 3 aligned columns on top + open wallpaper showcase in the middle + 3 aligned columns on bottom.
    /// </summary>
    internal static void Reset(List<FenceRecord> fences)
    {
        var main = PrimaryDisplay();
        ApplyGalleryFraming(fences, main.Key, main.Width, main.Height);
    }

    internal static void ApplyGalleryFraming(List<FenceRecord> fences, string monitorKey, double workW, double workH)
    {
        if (fences.Count == 0) return;

        // Order standard 6 fences deterministically for top-3 / bottom-3 framing while preserving extra custom fences.
        string[] preferred = ["game", "media", "study", "daily", "tools", "files"];
        var ordered = fences
            .OrderBy(f =>
            {
                int idx = Array.IndexOf(preferred, f.Id);
                return idx >= 0 ? idx : preferred.Length + fences.IndexOf(f);
            })
            .ToList();

        int columns = workW >= 860 ? 3 : 2;
        double mx = Math.Min(MarginX, Math.Max(10, workW * 0.018));
        double mt = Math.Min(MarginTop, Math.Max(10, workH * 0.02));
        double mb = Math.Min(MarginBottom, Math.Max(12, workH * 0.025));

        double gapX = columns == 3
            ? Math.Clamp(workW * 0.055, 24, 96)
            : Math.Clamp(workW * 0.04, 18, 48);

        double colW = Math.Floor((workW - mx * 2 - gapX * (columns - 1)) / columns);
        colW = Math.Clamp(colW, Math.Min(MinWidth, workW - mx * 2), 460);

        // Spread exact even gaps across [mx, workW - mx] so left, center, and right columns align strictly.
        double actualGapX = columns > 1
            ? Math.Max(14, (workW - mx * 2 - colW * columns) / (columns - 1))
            : 0;

        double usableH = Math.Max(MinHeight * 2 + 24, workH - mt - mb);
        double topH = Math.Floor(Math.Clamp(usableH * 0.375, MinHeight, 356));
        double botH = Math.Floor(Math.Clamp(usableH * 0.345, MinHeight, 316));

        // Ensure at least a subtle breathing gap even on very compact displays.
        if (topH + botH + 24 > usableH)
        {
            double scale = (usableH - 24) / (topH + botH);
            topH = Math.Max(MinHeight, Math.Floor(topH * scale));
            botH = Math.Max(MinHeight, Math.Floor(botH * scale));
        }

        double bottomY = Math.Max(mt + topH + 16, Math.Floor(workH - mb - botH));

        int primarySlots = columns * 2;
        for (int i = 0; i < Math.Min(ordered.Count, primarySlots); i++)
        {
            var f = ordered[i];
            int col = i % columns;
            bool isTop = i < columns;
            f.MonitorKey = monitorKey;
            f.Width = colW;
            f.Height = isTop ? topH : botH;
            f.RelX = Math.Round(mx + col * (colW + actualGapX));
            f.RelY = isTop ? Math.Round(mt) : Math.Round(bottomY);
            f.Collapsed = false;
        }

        // Extra custom fences beyond the 6 primary slots find open space cleanly.
        for (int i = primarySlots; i < ordered.Count; i++)
        {
            var f = ordered[i];
            f.Width = Math.Min(colW, 340);
            f.Height = Math.Min(botH, 240);
            f.Collapsed = false;
            FindSpace(f, ordered.Take(i));
        }
    }

    internal static void ApplyTopRibbonCollapsed(List<FenceRecord> fences)
    {
        var main = PrimaryDisplay();
        ApplyTopRibbonCollapsed(fences, main.Key, main.Width);
    }

    internal static void ApplyTopRibbonCollapsed(List<FenceRecord> fences, string monitorKey, double workW)
    {
        if (fences.Count == 0) return;
        double mx = MarginX;
        double gap = 12;
        int n = fences.Count;
        double w = Math.Clamp(Math.Floor((workW - mx * 2 - gap * (n - 1)) / n), 140, 260);
        double totalW = w * n + gap * (n - 1);
        double startX = Math.Max(mx, Math.Floor((workW - totalW) / 2));
        for (int i = 0; i < n; i++)
        {
            var f = fences[i];
            f.MonitorKey = monitorKey;
            f.Width = w;
            f.RelX = startX + i * (w + gap);
            f.RelY = MarginTop;
            f.Collapsed = true;
        }
    }

    internal static (double X, double Y) SnapPosition(
        FenceRecord moving, double x, double y, double width, double height,
        IEnumerable<FenceRecord> others, double workW, double workH, double threshold = SnapThreshold)
    {
        double bestDx = double.MaxValue, bestDy = double.MaxValue;
        double snappedX = x, snappedY = y;

        void TryX(double candidate)
        {
            double d = Math.Abs(candidate - x);
            if (d <= threshold && d < bestDx) { bestDx = d; snappedX = candidate; }
        }
        void TryY(double candidate)
        {
            double d = Math.Abs(candidate - y);
            if (d <= threshold && d < bestDy) { bestDy = d; snappedY = candidate; }
        }

        // Screen edges, standard margins, and horizontal center.
        TryX(0);
        TryX(MarginX);
        TryX(workW - width);
        TryX(workW - MarginX - width);
        TryX(Math.Round((workW - width) / 2));

        TryY(0);
        TryY(MarginTop);
        TryY(workH - height);
        TryY(workH - MarginBottom - height);

        foreach (var o in others)
        {
            if (ReferenceEquals(o, moving) || o.MonitorKey != moving.MonitorKey) continue;
            double oh = o.Collapsed ? Header : o.Height;
            // Align edges with sibling fences.
            TryX(o.RelX);
            TryX(o.RelX + o.Width - width);
            TryX(o.RelX + o.Width + SnapGap);
            TryX(o.RelX - width - SnapGap);

            TryY(o.RelY);
            TryY(o.RelY + oh - height);
            TryY(o.RelY + oh + SnapGap);
            TryY(o.RelY - height - SnapGap);
        }

        return (
            Math.Clamp(Math.Round(snappedX), 0, Math.Max(0, workW - width)),
            Math.Clamp(Math.Round(snappedY), 0, Math.Max(0, workH - height))
        );
    }

    internal static void PlaceStageRect(nint hwnd, DipRect rect, DisplayInfo? display = null)
    {
        if (hwnd == 0) return;
        var d = display ?? PrimaryDisplay();
        var work = d.Screen.WorkingArea;
        int Px(double dip) => (int)Math.Round(dip * d.Scale);
        SetWindowPos(
            hwnd, 0,
            work.X + Px(rect.X),
            work.Y + Px(rect.Y),
            Math.Max(1, Px(rect.Width)),
            Math.Max(1, Px(rect.Height)),
            NoActivate | NoZOrder);
    }

    internal static void Place(nint hwnd, FenceRecord f)
    {
        var screens = Screen.AllScreens.Select(Describe).ToArray();
        var d = screens.FirstOrDefault(s => s.Key == f.MonitorKey) ?? screens.First(s => s.Screen.Primary);
        if (!d.Screen.Primary && (f.RelX < 0 || f.RelY < 0 || f.RelX + f.Width > d.Width + 1 ||
            f.RelY + (f.Collapsed ? Header : f.Height) > d.Height + 1))
            d = screens.First(s => s.Screen.Primary);
        f.MonitorKey = d.Key;
        f.Width = Math.Clamp(f.Width, Math.Min(MinWidth, d.Width), d.Width);
        f.Height = Math.Clamp(f.Height, Math.Min(MinHeight, d.Height), d.Height);
        double height = f.Collapsed ? Header : f.Height;
        f.RelX = Math.Clamp(f.RelX, 0, Math.Max(0, d.Width - f.Width));
        f.RelY = Math.Clamp(f.RelY, 0, Math.Max(0, d.Height - height));
        int Px(double dip) => (int)Math.Round(dip * d.Scale);
        var work = d.Screen.WorkingArea;
        SetWindowPos(hwnd, 0, work.X + Px(f.RelX), work.Y + Px(f.RelY), Px(f.Width), Px(height), NoActivate | NoZOrder);
    }

    internal static void Capture(nint hwnd, FenceRecord f, IEnumerable<FenceRecord>? snapPeers = null)
    {
        if (!GetWindowRect(hwnd, out var rect)) return;
        var d = Describe(Screen.FromHandle(hwnd));
        var work = d.Screen.WorkingArea;
        f.MonitorKey = d.Key;
        double x = (rect.Left - work.Left) / d.Scale;
        double y = (rect.Top - work.Top) / d.Scale;
        f.Width = (rect.Right - rect.Left) / d.Scale;
        if (!f.Collapsed) f.Height = (rect.Bottom - rect.Top) / d.Scale;
        double h = f.Collapsed ? Header : f.Height;
        if (snapPeers is not null)
            (x, y) = SnapPosition(f, x, y, f.Width, h, snapPeers, d.Width, d.Height);
        f.RelX = Math.Clamp(x, 0, Math.Max(0, d.Width - f.Width));
        f.RelY = Math.Clamp(y, 0, Math.Max(0, d.Height - h));
        Place(hwnd, f);
    }

    internal static void PlaceFlyout(nint hwnd, Settings settings, double widthDip, double heightDip)
    {
        if (hwnd == 0) return;
        DisplayInfo d;
        double relX, relY;
        if (settings.SpotlightRelX is { } sx && settings.SpotlightRelY is { } sy)
        {
            d = ResolveDisplay(settings.SpotlightMonitorKey);
            relX = Math.Clamp(sx, 0, Math.Max(0, d.Width - widthDip));
            relY = Math.Clamp(sy, 0, Math.Max(0, d.Height - heightDip));
        }
        else
        {
            d = Describe(Screen.FromPoint(Cursor.Position));
            relX = Math.Max(0, Math.Round((d.Width - widthDip) / 2));
            relY = Math.Max(0, Math.Round((d.Height - heightDip) * 0.28));
        }
        var work = d.Screen.WorkingArea;
        int x = work.X + (int)Math.Round(relX * d.Scale);
        int y = work.Y + (int)Math.Round(relY * d.Scale);
        SetWindowPos(hwnd, 0, x, y, 0, 0, NoSize | NoZOrder);
    }

    internal static void CaptureFlyout(nint hwnd, Settings settings)
    {
        if (hwnd == 0 || !GetWindowRect(hwnd, out var rect)) return;
        var d = Describe(Screen.FromHandle(hwnd));
        var work = d.Screen.WorkingArea;
        double w = (rect.Right - rect.Left) / d.Scale;
        double h = (rect.Bottom - rect.Top) / d.Scale;
        settings.SpotlightMonitorKey = d.Key;
        settings.SpotlightRelX = Math.Clamp(Math.Round((rect.Left - work.Left) / d.Scale), 0, Math.Max(0, d.Width - w));
        settings.SpotlightRelY = Math.Clamp(Math.Round((rect.Top - work.Top) / d.Scale), 0, Math.Max(0, d.Height - h));
    }
}
