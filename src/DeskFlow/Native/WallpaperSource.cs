using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Media;
using Microsoft.Win32;

namespace DeskFlow.Native;

internal enum WallpaperSourceKind
{
    None = 0,
    ImageFile = 1,
    SolidColor = 2,
    DwmAccent = 3
}

internal enum WallpaperPositionMode
{
    Center = 0,
    Tile = 1,
    Stretch = 2,
    Fit = 3,
    Fill = 4,
    Span = 5
}

internal readonly record struct PixelRect(int Left, int Top, int Right, int Bottom)
{
    internal int Width => Math.Max(1, Right - Left);
    internal int Height => Math.Max(1, Bottom - Top);
}

internal sealed record WallpaperSourceInfo(
    WallpaperSourceKind Kind,
    string FilePath,
    long FileLength,
    long LastWriteUtcTicks,
    Color SolidColor,
    Color DwmAccentColor,
    WallpaperPositionMode Position,
    PixelRect MonitorRectPx)
{
    internal WallpaperDecodeKey ToDecodeKey() =>
        new(Kind, FilePath, FileLength, LastWriteUtcTicks, SolidColor, DwmAccentColor);
}

internal readonly record struct WallpaperDecodeKey(
    WallpaperSourceKind Kind,
    string FilePath,
    long FileLength,
    long LastWriteUtcTicks,
    Color SolidColor,
    Color DwmAccentColor);

internal interface IWallpaperSource
{
    WallpaperSourceInfo QueryPrimary(PixelRect primaryMonitorRectPx);
}

/// <summary>
/// Multi-source Windows desktop wallpaper resolver executed strictly off the UI thread.
/// Priority:
///   1. IDesktopWallpaper COM (exact primary-monitor image / Windows Spotlight / slideshow / solid color + position)
///   2. SystemParametersInfoW(SPI_GETDESKWALLPAPER)
///   3. %APPDATA%\Microsoft\Windows\Themes\TranscodedWallpaper
///   4. HKCU\Control Panel\Colors\Background (solid color) -> DWM AccentColor fallback
/// </summary>
internal sealed class Win32WallpaperSource : IWallpaperSource
{
    private static readonly Guid ClsidDesktopWallpaper = new("C2CF3110-460E-4FC1-B9D0-8A1C0C9CC4BD");
    private const uint SpiGetDeskWallpaper = 0x0073;

    public WallpaperSourceInfo QueryPrimary(PixelRect primaryMonitorRectPx)
    {
        var accent = ReadDwmAccentColor();
        var regBg = ReadRegistryBackgroundColor();
        var regPos = ReadRegistryPosition();

        // Priority 1: IDesktopWallpaper COM on a short-lived STA call (never blocks WPF UI thread)
        if (TryQueryComDesktopWallpaper(primaryMonitorRectPx, out var comPath, out var comSolid, out var comPos, out var comMonRect))
        {
            var effectiveMon = comMonRect.Right > comMonRect.Left && comMonRect.Bottom > comMonRect.Top
                ? comMonRect : primaryMonitorRectPx;
            if (!string.IsNullOrWhiteSpace(comPath) && TryStatFile(comPath, out long len, out long ticks))
            {
                return new WallpaperSourceInfo(
                    WallpaperSourceKind.ImageFile, comPath, len, ticks, comSolid, accent, comPos, effectiveMon);
            }
            if (string.IsNullOrWhiteSpace(comPath))
            {
                return new WallpaperSourceInfo(
                    WallpaperSourceKind.SolidColor, "", 0, 0, comSolid, accent, comPos, effectiveMon);
            }
        }

        // Priority 2: SystemParametersInfoW(SPI_GETDESKWALLPAPER)
        string spiPath = ReadSpiWallpaperPath();
        if (!string.IsNullOrWhiteSpace(spiPath) && TryStatFile(spiPath, out long spiLen, out long spiTicks))
        {
            return new WallpaperSourceInfo(
                WallpaperSourceKind.ImageFile, spiPath, spiLen, spiTicks, regBg, accent, regPos, primaryMonitorRectPx);
        }

        // Priority 3: TranscodedWallpaper
        string transcoded = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Microsoft", "Windows", "Themes", "TranscodedWallpaper");
        if (TryStatFile(transcoded, out long tcLen, out long tcTicks))
        {
            return new WallpaperSourceInfo(
                WallpaperSourceKind.ImageFile, transcoded, tcLen, tcTicks, regBg, accent, WallpaperPositionMode.Fill, primaryMonitorRectPx);
        }

        // Priority 4: Solid color or DWM accent fallback
        if (regBg != default)
        {
            return new WallpaperSourceInfo(
                WallpaperSourceKind.SolidColor, "", 0, 0, regBg, accent, regPos, primaryMonitorRectPx);
        }

        return new WallpaperSourceInfo(
            WallpaperSourceKind.DwmAccent, "", 0, 0, accent, accent, WallpaperPositionMode.Fill, primaryMonitorRectPx);
    }

    private static bool TryQueryComDesktopWallpaper(
        PixelRect primaryRect,
        out string path,
        out Color solidColor,
        out WallpaperPositionMode position,
        out PixelRect matchedMonitorRect)
    {
        string outPath = "";
        Color outSolid = Color.FromRgb(20, 22, 28);
        WallpaperPositionMode outPos = WallpaperPositionMode.Fill;
        PixelRect outRect = primaryRect;
        bool succeeded = false;

        void RunCom()
        {
            object? comObj = null;
            try
            {
                var type = Type.GetTypeFromCLSID(ClsidDesktopWallpaper);
                if (type is null) return;
                comObj = Activator.CreateInstance(type);
                if (comObj is not IDesktopWallpaper wp) return;

                if (wp.GetBackgroundColor(out uint colorRef) == 0)
                    outSolid = FromColorRef(colorRef);
                if (wp.GetPosition(out int posVal) == 0 && posVal is >= 0 and <= 5)
                    outPos = (WallpaperPositionMode)posVal;

                string? bestId = null;
                PixelRect bestRect = primaryRect;
                if (wp.GetMonitorDevicePathCount(out uint count) == 0 && count > 0)
                {
                    for (uint i = 0; i < count; i++)
                    {
                        if (wp.GetMonitorDevicePathAt(i, out string id) != 0 || string.IsNullOrWhiteSpace(id))
                            continue;
                        if (wp.GetMonitorRECT(id, out var r) == 0)
                        {
                            var pr = new PixelRect(r.Left, r.Top, r.Right, r.Bottom);
                            bool exactMatch = pr.Left == primaryRect.Left && pr.Top == primaryRect.Top &&
                                              pr.Right == primaryRect.Right && pr.Bottom == primaryRect.Bottom;
                            bool originMatch = pr.Left == 0 && pr.Top == 0;
                            if (exactMatch)
                            {
                                bestId = id;
                                bestRect = pr;
                                break;
                            }
                            if (bestId is null || originMatch)
                            {
                                bestId = id;
                                bestRect = pr;
                            }
                        }
                        else if (bestId is null)
                        {
                            bestId = id;
                        }
                    }
                }

                if (wp.GetWallpaper(bestId, out string wpPath) == 0)
                {
                    outPath = wpPath ?? "";
                    outRect = bestRect;
                    succeeded = true;
                }
            }
            catch { }
            finally
            {
                if (comObj is not null)
                {
                    try { Marshal.ReleaseComObject(comObj); } catch { }
                }
            }
        }

        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
        {
            RunCom();
        }
        else
        {
            var thread = new Thread(RunCom) { IsBackground = true, Name = "DeskFlow.WallpaperCom" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join(TimeSpan.FromSeconds(2));
        }

        path = outPath;
        solidColor = outSolid;
        position = outPos;
        matchedMonitorRect = outRect;
        return succeeded;
    }

    private static bool TryStatFile(string path, out long length, out long lastWriteUtcTicks)
    {
        length = 0;
        lastWriteUtcTicks = 0;
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists || fi.Length <= 0) return false;
            length = fi.Length;
            lastWriteUtcTicks = fi.LastWriteTimeUtc.Ticks;
            return true;
        }
        catch { return false; }
    }

    private static string ReadSpiWallpaperPath()
    {
        try
        {
            var buf = new char[1024];
            if (SystemParametersInfoW(SpiGetDeskWallpaper, (uint)buf.Length, buf, 0))
            {
                int zero = Array.IndexOf(buf, '\0');
                return (zero >= 0 ? new string(buf, 0, zero) : new string(buf)).Trim();
            }
        }
        catch { }
        return "";
    }

    private static WallpaperPositionMode ReadRegistryPosition()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop");
            string style = key?.GetValue("WallpaperStyle")?.ToString() ?? "10";
            string tile = key?.GetValue("TileWallpaper")?.ToString() ?? "0";
            if (tile == "1") return WallpaperPositionMode.Tile;
            return style switch
            {
                "0" => WallpaperPositionMode.Center,
                "2" => WallpaperPositionMode.Stretch,
                "6" => WallpaperPositionMode.Fit,
                "10" => WallpaperPositionMode.Fill,
                "22" => WallpaperPositionMode.Span,
                _ => WallpaperPositionMode.Fill
            };
        }
        catch { return WallpaperPositionMode.Fill; }
    }

    private static Color ReadRegistryBackgroundColor()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Control Panel\Colors");
            string? raw = key?.GetValue("Background")?.ToString();
            if (!string.IsNullOrWhiteSpace(raw))
            {
                var parts = raw.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 3 &&
                    byte.TryParse(parts[0], out byte r) &&
                    byte.TryParse(parts[1], out byte g) &&
                    byte.TryParse(parts[2], out byte b))
                    return Color.FromRgb(r, g, b);
            }
        }
        catch { }
        return Color.FromRgb(20, 22, 28);
    }

    internal static Color ReadDwmAccentColor()
    {
        try
        {
            if (DwmGetColorizationColor(out uint argb, out _) == 0)
            {
                byte r = (byte)((argb >> 16) & 0xFF);
                byte g = (byte)((argb >> 8) & 0xFF);
                byte b = (byte)(argb & 0xFF);
                return Color.FromRgb(r, g, b);
            }
        }
        catch { }
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM");
            if (key?.GetValue("AccentColor") is int abgr)
            {
                byte r = (byte)(abgr & 0xFF);
                byte g = (byte)((abgr >> 8) & 0xFF);
                byte b = (byte)((abgr >> 16) & 0xFF);
                return Color.FromRgb(r, g, b);
            }
        }
        catch { }
        return Color.FromRgb(42, 92, 168);
    }

    private static Color FromColorRef(uint colorRef) =>
        Color.FromRgb((byte)(colorRef & 0xFF), (byte)((colorRef >> 8) & 0xFF), (byte)((colorRef >> 16) & 0xFF));

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool SystemParametersInfoW(uint uiAction, uint uiParam, [Out] char[] pvParam, uint fWinIni);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetColorizationColor(out uint pcrColorization, [MarshalAs(UnmanagedType.Bool)] out bool pfOpaqueBlend);

    [ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDesktopWallpaper
    {
        [PreserveSig] int SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitorId, [MarshalAs(UnmanagedType.LPWStr)] string wallpaper);
        [PreserveSig] int GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitorId, [MarshalAs(UnmanagedType.LPWStr)] out string wallpaper);
        [PreserveSig] int GetMonitorDevicePathAt(uint monitorIndex, [MarshalAs(UnmanagedType.LPWStr)] out string monitorId);
        [PreserveSig] int GetMonitorDevicePathCount(out uint count);
        [PreserveSig] int GetMonitorRECT([MarshalAs(UnmanagedType.LPWStr)] string monitorId, out NativeMethods.Rect displayRect);
        [PreserveSig] int SetBackgroundColor(uint color);
        [PreserveSig] int GetBackgroundColor(out uint color);
        [PreserveSig] int SetPosition(int position);
        [PreserveSig] int GetPosition(out int position);
    }
}
