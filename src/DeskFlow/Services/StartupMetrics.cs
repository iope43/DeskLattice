using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace DeskFlow.Services;

/// <summary>
/// High-resolution startup milestone telemetry (Stopwatch-based, privacy-safe: never records
/// filenames, city names, or media titles). Rotates startup.log at 128 KB.
/// </summary>
internal sealed class StartupMetrics
{
    private readonly Stopwatch sw = Stopwatch.StartNew();
    private readonly object sync = new();
    private readonly Dictionary<string, double> marks = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> notes = new(StringComparer.Ordinal);

    internal double? LogonToProcessStartMs { get; }
    internal string StartupSourceSummary { get; }

    internal StartupMetrics()
    {
        LogonToProcessStartMs = TryMeasureLogonToProcessStartMs();
        string? configured = StartupService.GetConfiguredExecutablePath();
        bool hasEntry = !string.IsNullOrWhiteSpace(configured);
        StartupSourceSummary = hasEntry ? "configured" : "unconfigured";
    }

    internal double ElapsedMs => Math.Round(sw.Elapsed.TotalMilliseconds, 1);

    internal double Mark(string stage, string? note = null)
    {
        double ms = Math.Round(sw.Elapsed.TotalMilliseconds, 1);
        lock (sync)
        {
            marks[stage] = ms;
            if (!string.IsNullOrWhiteSpace(note)) notes[stage] = note;
        }
        return ms;
    }

    internal double? GetMark(string stage)
    {
        lock (sync) return marks.TryGetValue(stage, out var v) ? v : null;
    }

    internal string BuildSummaryLine()
    {
        lock (sync)
        {
            var sb = new StringBuilder();
            sb.Append($"Metrics(autorun={StartupSourceSummary}");
            if (LogonToProcessStartMs is { } logonMs)
                sb.Append($", logonToProc={logonMs:0}ms");
            else
                sb.Append(", logonToProc=unknown");
            foreach (var key in OrderedStages)
            {
                if (marks.TryGetValue(key, out var val))
                    sb.Append($", {key}={val:0.0}ms");
            }
            if (notes.TryGetValue("scan", out var scanNote))
                sb.Append($", scanInfo={scanNote}");
            sb.Append(')');
            return sb.ToString();
        }
    }

    internal string BuildDiagnosticsReport()
    {
        lock (sync)
        {
            var sb = new StringBuilder();
            sb.AppendLine(I18n.F("diag.header", StartupService.IsEnabled() ? I18n.T("diag.enabled") : I18n.T("diag.disabled")));
            sb.AppendLine(LogonToProcessStartMs is { } lm
                ? I18n.F("diag.logon_ms", $"{lm:0}")
                : I18n.T("diag.logon_unknown"));
            foreach (var (key, localeKey) in StageLabels)
            {
                if (marks.TryGetValue(key, out var val))
                {
                    string extra = notes.TryGetValue(key, out var n) ? $" ({n})" : "";
                    sb.AppendLine($"{I18n.T(localeKey)}: {val:0.0} ms{extra}");
                }
            }
            return sb.ToString().TrimEnd();
        }
    }

    private static readonly string[] OrderedStages =
    [
        "config", "tray", "windows", "shell", "scan", "prepare", "takeover", "firstInteractive",
        "bgIcons", "bgWallpaper", "bgWeather", "bgMedia", "bgAudio"
    ];

    private static readonly (string Key, string LocaleKey)[] StageLabels =
    [
        ("config", "diag.stage.config"),
        ("tray", "diag.stage.tray"),
        ("windows", "diag.stage.windows"),
        ("scan", "diag.stage.scan"),
        ("prepare", "diag.stage.prepare"),
        ("takeover", "diag.stage.takeover"),
        ("firstInteractive", "diag.stage.firstInteractive"),
        ("bgIcons", "diag.stage.bgIcons"),
        ("bgWallpaper", "diag.stage.bgWallpaper"),
        ("bgWeather", "diag.stage.bgWeather"),
        ("bgMedia", "diag.stage.bgMedia"),
        ("bgAudio", "diag.stage.bgAudio")
    ];

    /// <summary>
    /// Reads the current interactive Windows session's logon timestamp via WTSQuerySessionInformation
    /// (WTSSessionInfo). Returns null ("unknown") if unavailable or if process started long after logon.
    /// </summary>
    private static double? TryMeasureLogonToProcessStartMs()
    {
        nint buffer = 0;
        try
        {
            const int WtsCurrentServerHandle = 0;
            const int WtsCurrentSession = -1;
            const int WtsSessionInfo = 24;
            if (!WTSQuerySessionInformationW(WtsCurrentServerHandle, WtsCurrentSession, WtsSessionInfo, out buffer, out uint infoBytes) ||
                buffer == 0 || infoBytes < Marshal.SizeOf<WtsInfoW>())
                return null;

            var info = Marshal.PtrToStructure<WtsInfoW>(buffer);
            if (info.LogonTime <= 0) return null;

            var logonUtc = DateTime.FromFileTimeUtc(info.LogonTime);
            using var process = Process.GetCurrentProcess();
            var procStartUtc = process.StartTime.ToUniversalTime();
            double deltaMs = (procStartUtc - logonUtc).TotalMilliseconds;
            // Only meaningful when process started within 5 minutes of interactive logon (cold logon)
            if (deltaMs is < 0 or > 300_000) return null;
            return Math.Round(deltaMs, 1);
        }
        catch { return null; }
        finally
        {
            if (buffer != 0) WTSFreeMemory(buffer);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WtsInfoW
    {
        public int State;
        public int SessionId;
        public int IncomingBytes;
        public int OutgoingBytes;
        public int IncomingFrames;
        public int OutgoingFrames;
        public int IncomingCompressedBytes;
        public int OutgoingCompressedBytes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string WinStationName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 17)] public string Domain;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 21)] public string UserName;
        public long ConnectTime;
        public long DisconnectTime;
        public long LastInputTime;
        public long LogonTime;
        public long CurrentTime;
    }

    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool WTSQuerySessionInformationW(
        nint hServer, int sessionId, int wtsInfoClass, out nint ppBuffer, out uint pBytesReturned);

    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(nint pMemory);
}
