using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace DeskFlow.Native;

internal sealed record LocalMediaSession(
    string SessionKey,
    string SourceAppId,
    string SourceDisplayName,
    string Title,
    string Artist,
    MediaPlaybackState PlaybackState,
    bool IsBrowser);

internal interface ILocalMediaProbe
{
    IReadOnlyList<LocalMediaSession> Snapshot();
}

/// <summary>
/// Read-only local process + Windows Core Audio (WASAPI) + top-level window title probe.
/// Used as a safe fallback ONLY for apps that are not currently publishing a Windows GSMTC session
/// (for example NetEase Cloud Music 3.x when SMTC is disabled, or browsers playing non-SMTC Web Audio).
/// Never injects global media keys or cross-routes commands to other players.
/// </summary>
internal sealed class WindowsLocalMediaProbe : ILocalMediaProbe
{
    private static readonly Guid ClsidMMDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid IidIAudioSessionManager2 = new("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");

    private const int DataFlowRender = 0;
    private const int RoleMultimedia = 1;
    private const uint ClsCtxAll = 23;
    private const int AudioSessionStateActive = 1;
    private static readonly TimeSpan BrowserGraceWindow = TimeSpan.FromSeconds(12);

    private static readonly HashSet<string> MusicProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "cloudmusic", "qqmusic", "kugou", "kwmusic", "sodamusic", "qishuimusic", "migumusic"
    };

    private static readonly HashSet<string> BrowserProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "msedge", "chrome", "firefox", "brave", "opera", "vivaldi", "arc",
        "waterfox", "zen", "360chrome", "360se", "qqbrowser", "quark"
    };

    private static readonly HashSet<string> GenericWindowTitles = new(StringComparer.OrdinalIgnoreCase)
    {
        "网易云音乐", "桌面歌词", "迷你播放器", "QQ音乐", "QQ 音乐", "酷狗音乐", "酷我音乐",
        "汽水音乐", "咪咕音乐", "MSCTFIME UI", "Default IME", "Program Manager"
    };

    private readonly Dictionary<string, (DateTime LastActiveUtc, string LastTitle)> recentBrowsers =
        new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<LocalMediaSession> Snapshot()
    {
        var results = new List<LocalMediaSession>();
        try
        {
            var audioByProc = QueryWasapiActiveProcesses();
            var pidToProc = new Dictionary<int, string>();
            var runningMusic = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var runningBrowsers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var proc in Process.GetProcesses())
            {
                try
                {
                    string name = proc.ProcessName;
                    if (MusicProcessNames.Contains(name))
                    {
                        runningMusic.Add(name);
                        pidToProc[proc.Id] = name;
                    }
                    else if (BrowserProcessNames.Contains(name))
                    {
                        runningBrowsers.Add(name);
                        pidToProc[proc.Id] = name;
                    }
                }
                catch { }
                finally { proc.Dispose(); }
            }

            if (runningMusic.Count == 0 && runningBrowsers.Count == 0)
            {
                recentBrowsers.Clear();
                return results;
            }

            var windowsByProc = CollectWindowTitles(pidToProc);
            var now = DateTime.UtcNow;

            // 1. Local desktop music players (detected when playing OR when a track title is loaded)
            foreach (string procName in runningMusic.OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
            {
                bool isActive = audioByProc.TryGetValue(procName, out bool act) && act;
                windowsByProc.TryGetValue(procName, out var wins);
                string? rawTitle = PickBestMusicTitle(procName, wins);
                if (string.IsNullOrWhiteSpace(rawTitle) && !isActive) continue;

                string appId = procName + ".exe";
                string displayName = MediaSessionService.FriendlySourceName(appId);
                var (title, artist) = MediaSessionService.NormalizeTrack(appId, rawTitle ?? displayName, "");
                results.Add(new LocalMediaSession(
                    SessionKey: $"local:{procName.ToLowerInvariant()}",
                    SourceAppId: appId,
                    SourceDisplayName: displayName,
                    Title: string.IsNullOrWhiteSpace(title) ? displayName : title.Trim(),
                    Artist: artist.Trim(),
                    PlaybackState: isActive ? MediaPlaybackState.Playing : MediaPlaybackState.Paused,
                    IsBrowser: false));
            }

            // 2. Browsers (detected when WASAPI audio is active, plus brief grace window after pause)
            foreach (string procName in runningBrowsers.OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
            {
                bool isActive = audioByProc.TryGetValue(procName, out bool act) && act;
                bool inGrace = !isActive &&
                               recentBrowsers.TryGetValue(procName, out var prev) &&
                               now - prev.LastActiveUtc <= BrowserGraceWindow;
                if (!isActive && !inGrace) continue;

                windowsByProc.TryGetValue(procName, out var wins);
                string rawTitle = PickBestBrowserTitle(wins) ??
                                  (recentBrowsers.TryGetValue(procName, out var cached) ? cached.LastTitle : "");
                string cleaned = CleanBrowserWindowTitle(rawTitle);
                if (string.IsNullOrWhiteSpace(cleaned)) cleaned = DeskFlow.Services.I18n.T("media.web_audio");

                if (isActive)
                    recentBrowsers[procName] = (now, cleaned);

                string appId = procName + ".exe";
                results.Add(new LocalMediaSession(
                    SessionKey: $"local:{procName.ToLowerInvariant()}",
                    SourceAppId: appId,
                    SourceDisplayName: MediaSessionService.FriendlySourceName(appId),
                    Title: cleaned,
                    Artist: "",
                    PlaybackState: isActive ? MediaPlaybackState.Playing : MediaPlaybackState.Paused,
                    IsBrowser: true));
            }

            foreach (var stale in recentBrowsers.Keys.Where(k => !runningBrowsers.Contains(k) || now - recentBrowsers[k].LastActiveUtc > BrowserGraceWindow).ToArray())
                recentBrowsers.Remove(stale);
        }
        catch { }
        return results;
    }

    internal static string CleanBrowserWindowTitle(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        string s = raw.Replace("\u200B", "").Replace("\u200E", "").Replace("\uFEFF", "").Trim();
        string[] suffixes =
        [
            " - Microsoft Edge",
            " - Microsoft​ Edge",
            " - Google Chrome",
            " - Mozilla Firefox",
            " — Mozilla Firefox",
            " - Brave",
            " - Opera",
            " - Vivaldi",
            " - Arc",
            " - Waterfox",
            " - Zen Browser",
            " - 360安全浏览器",
            " - 360极速浏览器",
            " - QQ浏览器",
            " - 夸克浏览器"
        ];
        bool stripped = true;
        while (stripped)
        {
            stripped = false;
            foreach (string suffix in suffixes)
            {
                if (s.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                {
                    s = s[..^suffix.Length].Trim();
                    stripped = true;
                }
            }
            // Strip Edge/Chrome profile tags such as " - 个人", " - 工作", " - Profile 1", " - Personal"
            int dash = s.LastIndexOf(" - ", StringComparison.Ordinal);
            if (dash > 0)
            {
                string tail = s[(dash + 3)..].Trim();
                if (tail is "个人" or "工作" or "来宾" or "Personal" or "Work" or "Guest" or "InPrivate" ||
                    tail.StartsWith("Profile ", StringComparison.OrdinalIgnoreCase) ||
                    tail.StartsWith("配置文件", StringComparison.OrdinalIgnoreCase))
                {
                    s = s[..dash].Trim();
                    stripped = true;
                }
            }
            // Strip Edge multi-tab indicator: " 和另外 26 个页面" / " and 5 more pages"
            int moreZh = s.LastIndexOf(" 和另外 ", StringComparison.Ordinal);
            if (moreZh > 0 && s.EndsWith("个页面", StringComparison.Ordinal))
            {
                s = s[..moreZh].Trim();
                stripped = true;
            }
            int moreEn = s.LastIndexOf(" and ", StringComparison.OrdinalIgnoreCase);
            if (moreEn > 0 && (s.EndsWith(" more pages", StringComparison.OrdinalIgnoreCase) ||
                               s.EndsWith(" more page", StringComparison.OrdinalIgnoreCase)))
            {
                s = s[..moreEn].Trim();
                stripped = true;
            }
        }
        return s;
    }

    private static string? PickBestMusicTitle(string procName, List<(string ClassName, string Title, bool Visible)>? wins)
    {
        if (wins is null || wins.Count == 0) return null;
        string lower = procName.ToLowerInvariant();
        var filtered = wins.Where(w =>
            !string.IsNullOrWhiteSpace(w.Title) &&
            !GenericWindowTitles.Contains(w.Title) &&
            !w.Title.StartsWith("GDI+ Window", StringComparison.OrdinalIgnoreCase)).ToList();
        if (filtered.Count == 0) return null;

        if (lower == "cloudmusic")
        {
            var host = filtered.FirstOrDefault(w => w.ClassName.Equals("OrpheusBrowserHost", StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrWhiteSpace(host.Title)) return host.Title;
            var icon = filtered.FirstOrDefault(w => w.ClassName.Equals("icon", StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrWhiteSpace(icon.Title)) return icon.Title;
        }
        else if (lower == "qqmusic")
        {
            var qq = filtered.FirstOrDefault(w => w.ClassName.Equals("TXGuiFoundation", StringComparison.OrdinalIgnoreCase) && w.Title.Contains(" - "));
            if (!string.IsNullOrWhiteSpace(qq.Title)) return qq.Title;
        }

        var withArtist = filtered.FirstOrDefault(w => w.Title.Contains(" - "));
        if (!string.IsNullOrWhiteSpace(withArtist.Title)) return withArtist.Title;

        var vis = filtered.FirstOrDefault(w => w.Visible);
        return string.IsNullOrWhiteSpace(vis.Title) ? null : vis.Title;
    }

    private static string? PickBestBrowserTitle(List<(string ClassName, string Title, bool Visible)>? wins)
    {
        if (wins is null || wins.Count == 0) return null;
        var vis = wins.Where(w => w.Visible && !string.IsNullOrWhiteSpace(w.Title) &&
                                  !w.Title.StartsWith("GDI+ Window", StringComparison.OrdinalIgnoreCase)).ToList();
        if (vis.Count == 0) return null;
        var main = vis.FirstOrDefault(w =>
            w.ClassName.StartsWith("Chrome_WidgetWin", StringComparison.OrdinalIgnoreCase) ||
            w.ClassName.Equals("MozillaWindowClass", StringComparison.OrdinalIgnoreCase));
        return !string.IsNullOrWhiteSpace(main.Title) ? main.Title : vis[0].Title;
    }

    private static Dictionary<string, List<(string ClassName, string Title, bool Visible)>> CollectWindowTitles(
        Dictionary<int, string> pidToProc)
    {
        var map = new Dictionary<string, List<(string, string, bool)>>(StringComparer.OrdinalIgnoreCase);
        if (pidToProc.Count == 0) return map;

        var titleBuf = new StringBuilder(256);
        var classBuf = new StringBuilder(128);
        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (!pidToProc.TryGetValue((int)pid, out string? procName)) return true;

            titleBuf.Clear();
            int tLen = GetWindowText(hwnd, titleBuf, titleBuf.Capacity);
            if (tLen <= 0) return true;

            classBuf.Clear();
            GetClassName(hwnd, classBuf, classBuf.Capacity);
            bool visible = IsWindowVisible(hwnd);

            if (!map.TryGetValue(procName, out var list))
            {
                list = [];
                map[procName] = list;
            }
            list.Add((classBuf.ToString(), titleBuf.ToString().Trim(), visible));
            return true;
        }, 0);
        return map;
    }

    private static Dictionary<string, bool> QueryWasapiActiveProcesses()
    {
        var active = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        IAudioSessionManager2? sessionManager = null;
        IAudioSessionEnumerator? sessionEnum = null;
        try
        {
            var type = Type.GetTypeFromCLSID(ClsidMMDeviceEnumerator);
            if (type is null || Activator.CreateInstance(type) is not IMMDeviceEnumerator en)
                return active;
            enumerator = en;
            if (enumerator.GetDefaultAudioEndpoint(DataFlowRender, RoleMultimedia, out device) < 0 || device is null)
                return active;
            Guid iid = IidIAudioSessionManager2;
            if (device.Activate(in iid, ClsCtxAll, 0, out object? mgrObj) < 0 || mgrObj is not IAudioSessionManager2 mgr)
                return active;
            sessionManager = mgr;
            if (sessionManager.GetSessionEnumerator(out sessionEnum) < 0 || sessionEnum is null)
                return active;
            if (sessionEnum.GetCount(out int count) < 0 || count <= 0)
                return active;

            for (int i = 0; i < count; i++)
            {
                IAudioSessionControl? ctrl = null;
                try
                {
                    if (sessionEnum.GetSession(i, out ctrl) < 0 || ctrl is null) continue;
                    if (ctrl.GetState(out int state) < 0) continue;
                    if (ctrl is not IAudioSessionControl2 ctrl2) continue;
                    if (ctrl2.GetProcessId(out uint pid) < 0 || pid == 0) continue;

                    string? procName = null;
                    try
                    {
                        using var p = Process.GetProcessById((int)pid);
                        procName = p.ProcessName;
                    }
                    catch { continue; }

                    if (string.IsNullOrWhiteSpace(procName)) continue;
                    bool isNowActive = state == AudioSessionStateActive;
                    if (active.TryGetValue(procName, out bool prev))
                        active[procName] = prev || isNowActive;
                    else
                        active[procName] = isNowActive;
                }
                catch { }
                finally
                {
                    if (ctrl is not null && Marshal.IsComObject(ctrl)) Marshal.ReleaseComObject(ctrl);
                }
            }
        }
        catch { }
        finally
        {
            if (sessionEnum is not null && Marshal.IsComObject(sessionEnum)) Marshal.ReleaseComObject(sessionEnum);
            if (sessionManager is not null && Marshal.IsComObject(sessionManager)) Marshal.ReleaseComObject(sessionManager);
            if (device is not null && Marshal.IsComObject(device)) Marshal.ReleaseComObject(device);
            if (enumerator is not null && Marshal.IsComObject(enumerator)) Marshal.ReleaseComObject(enumerator);
        }
        return active;
    }

    private delegate bool EnumWindowsProc(nint hWnd, nint lParam);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, nint lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint hWnd, StringBuilder lpString, int nMaxCount);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint hWnd, StringBuilder lpClassName, int nMaxCount);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hWnd, out uint lpdwProcessId);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hWnd);

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, uint stateMask, out nint devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice? endpoint);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(in Guid iid, uint clsCtx, nint activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object? obj);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        [PreserveSig] int GetAudioSessionControl(nint audioSessionGuid, uint streamFlags, out nint sessionControl);
        [PreserveSig] int GetSimpleAudioVolume(nint audioSessionGuid, uint streamFlags, out nint audioVolume);
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator? sessionEnum);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int sessionCount);
        [PreserveSig] int GetSession(int sessionIndex, out IAudioSessionControl? session);
    }

    [ComImport, Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl
    {
        [PreserveSig] int GetState(out int retVal);
    }

    [ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        [PreserveSig] int GetState(out int retVal);
        [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string retVal);
        [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string value, in Guid eventContext);
        [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string retVal);
        [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string value, in Guid eventContext);
        [PreserveSig] int GetGroupingParam(out Guid retVal);
        [PreserveSig] int SetGroupingParam(in Guid @override, in Guid eventContext);
        [PreserveSig] int RegisterAudioSessionNotification(nint newNotifications);
        [PreserveSig] int UnregisterAudioSessionNotification(nint newNotifications);
        [PreserveSig] int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string retVal);
        [PreserveSig] int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string retVal);
        [PreserveSig] int GetProcessId(out uint retVal);
        [PreserveSig] int IsSystemSoundsSession();
    }
}
