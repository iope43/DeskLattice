using System.Text.Json.Serialization;

namespace DeskFlow.Models;

[JsonConverter(typeof(JsonStringEnumConverter<HostMode>))]
public enum HostMode { DesktopZOrder, NormalNonTopmost }

[JsonConverter(typeof(JsonStringEnumConverter<WorkspaceMode>))]
public enum WorkspaceMode { ThreeColumnStage, ClassicFences }

public enum SessionPhase
{
    Bootstrapping,
    WaitingForShell,
    DetectingBaseline,
    AcquiringTakeover,
    ActiveManaged,
    RecoveryPending,
    FallbackNative,
    ShuttingDown
}

internal sealed record ScannedDesktopEntry(ItemRecord Item, long LastWriteTicks);
internal sealed record ShortcutInfo(string Target, string Arguments = "", string WorkingDir = "");

public sealed record SessionState(
    bool DidHideNativeIcons,
    int MainPid,
    long MainStartTicks = 0,
    bool UserOriginallyVisible = true);
