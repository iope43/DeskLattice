using System.Text.Json.Serialization;

namespace DeskFlow.Models;

public sealed class LayoutDocument
{
    public int Version { get; set; } = 3;
    public List<string> Inbox { get; set; } = [];
    public List<string> RecentItems { get; set; } = [];
    public bool SmartGrouping { get; set; }
    public bool PreviewPending { get; set; }
    public Dictionary<string,string> CategoryRules { get; set; } = [];
    public bool RecommendFavorites { get; set; }
    public HashSet<string> SuggestedKeys { get; set; } = [];
    public HashSet<string> HiddenSuggestions { get; set; } = [];
    public Dictionary<string,List<DateTime>> LaunchHistory { get; set; } = [];
    public Settings Settings { get; set; } = new();
    public StageConfig Stage { get; set; } = new();
    public Dictionary<string, ItemRecord> Items { get; set; } = [];
    public List<FenceRecord> Fences { get; set; } = [];
    public Dictionary<string, BundleRecord> Bundles { get; set; } = [];
    public List<LayoutProfile> Profiles { get; set; } = [];
    public string? ActiveProfileId { get; set; }
}

public enum DesktopThemeMode
{
    WallpaperAuto = 0,
    WallpaperDark = 1,
    WallpaperLight = 2,
    NeutralClassic = 3,
    WallpaperVivid = 4,
    MinimalTransparent = 5,
    Custom = 6
}

public sealed class Settings
{
    public WorkspaceMode WorkspaceMode { get; set; } = WorkspaceMode.ThreeColumnStage;
    public DesktopThemeMode ThemeMode { get; set; } = DesktopThemeMode.WallpaperAuto;
    public bool ShowInbox { get; set; } = true;
    public bool HideNativeDesktopIcons { get; set; }
    public bool RestoreNativeOnExit { get; set; } = true;
    public double BoxOpacity { get; set; } = .08;
    public double TintStrength { get; set; } = .68;
    public double BorderStrength { get; set; } = .65;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CustomGlassHex { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CustomAccentHex { get; set; }
    public bool ShowBorders { get; set; } = true;
    public bool SnapAlign { get; set; } = true;
    public bool LightFlyouts { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? UiLanguage { get; set; }
    public HostMode HostMode { get; set; } = HostMode.DesktopZOrder;
    public string SpotlightHotkey { get; set; } = "Alt+Space";
    public string? SpotlightMonitorKey { get; set; }
    public double? SpotlightRelX { get; set; }
    public double? SpotlightRelY { get; set; }

    // Legacy pre-M3 fields accepted on v2 load for lossless migration, omitted once null.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? LeftPins { get; set; }
}

public sealed record StagePosition(double X, double Y);

public sealed class CachedPaletteRecord
{
    public bool IsLightGlass { get; set; }
    public string GlassStartHex { get; set; } = "#1A1A1E";
    public string GlassEndHex { get; set; } = "#0E0E12";
    public string RimStartHex { get; set; } = "#56FFFFFF";
    public string RimEndHex { get; set; } = "#1EFFFFFF";
    public string DividerHex { get; set; } = "#22FFFFFF";
    public string AccentHex { get; set; } = "#C4CEE0";
    public string HoverHex { get; set; } = "#26FFFFFF";
    public string PrimaryInkHex { get; set; } = "#F8FFFFFF";
    public string SecondaryInkHex { get; set; } = "#CCFFFFFF";
    public string MutedInkHex { get; set; } = "#A2FFFFFF";
    public double CardAlphaBoost { get; set; }
    public double ClockShadowOpacity { get; set; } = 0.62;
    public bool ClockUseDarkInk { get; set; }
    public double RailShadowOpacity { get; set; } = 0.90;
    public bool RailUseDarkInk { get; set; }
}

public sealed class StageConfig
{
    public bool? Sidebar { get; set; }
    public StagePosition? OtherClock { get; set; }
    public StagePosition? OtherPanel { get; set; }
    public StagePosition? OtherMedia { get; set; }
    public bool LockPositions { get; set; }
    public StagePosition? CenterPosition { get; set; }
    public StagePosition? RightPosition { get; set; }
    public StagePosition? MediaPosition { get; set; }
    public bool SidebarIconsCollapsed { get; set; }
    public bool CenterFavoritesCollapsed { get; set; }
    public bool LeftRailInitialized { get; set; }
    public bool FavoritesInitialized { get; set; }
    public List<RailSlotRef> LeftRailSlots { get; set; } = [];
    public List<FavoriteRef> Favorites { get; set; } = [];
    public WeatherConfig Weather { get; set; } = new();
    public bool ShowMediaPlayer { get; set; } = true;
    public bool AccordionSingleExpand { get; set; } = true;
    public string? ExpandedCategoryId { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CachedPaletteRecord? LastPalette { get; set; }
}

public sealed class RailSlotRef
{
    // "system" (targetId = "sys:recycle_bin" etc.) or "item" (targetId = ItemRecord.Id)
    public string Kind { get; set; } = "item";
    public string TargetId { get; set; } = "";
}

public sealed class FavoriteRef
{
    // "item" (ItemRecord.Id) or "bundle" (BundleRecord.Id for paired games / suites)
    public string RefType { get; set; } = "item";
    public string RefId { get; set; } = "";
}

public sealed class WeatherConfig
{
    public string CityName { get; set; } = "";
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    // Off by default per privacy requirement (P1-8): user opts in explicitly.
    public bool AutoLocate { get; set; }
    public bool WindowsLocation { get; set; }
    // M5-1A: Persist last auto-located city separately from manual CityName.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LastAutoCityName { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? LastAutoLatitude { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? LastAutoLongitude { get; set; }
    public bool ShowCityName { get; set; } = true;
    public bool ShowDate { get; set; } = true;
    public bool ShowWeekday { get; set; } = true;
}

public sealed class LayoutProfile
{
    // Older profiles only captured classic fence geometry.
    public bool? Sidebar { get; set; }
    public StagePosition? CenterPosition { get; set; }
    public StagePosition? RightPosition { get; set; }
    public StagePosition? MediaPosition { get; set; }
    public bool SidebarIconsCollapsed { get; set; }
    public bool CenterFavoritesCollapsed { get; set; }
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string Name { get; set; } = "";
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
    public double BoxOpacity { get; set; } = .08;
    public bool ShowBorders { get; set; } = true;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DesktopThemeMode? ThemeMode { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? TintStrength { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? BorderStrength { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CustomGlassHex { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CustomAccentHex { get; set; }
    public List<FenceSnapshot> Fences { get; set; } = [];
}

public sealed class FenceSnapshot
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string MonitorKey { get; set; } = "PRIMARY";
    public double RelX { get; set; }
    public double RelY { get; set; }
    public double Width { get; set; } = 400;
    public double Height { get; set; } = 300;
    public bool Collapsed { get; set; }
}

public sealed class ItemRecord
{
    [JsonIgnore] public string ProductInfo { get; set; } = "";
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string DisplayName { get; set; } = "";
    public string FilePath { get; set; } = "";
    public string Source { get; set; } = "";
    public bool IsExternal { get; set; }
    public string Kind { get; set; } = "";
    public string TargetPath { get; set; } = "";
    public string Arguments { get; set; } = "";
    public string WorkingDir { get; set; } = "";
    public string Fingerprint { get; set; } = "";
    public string? FileIdentity { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public long LastWriteTicks { get; set; }
}

public sealed class FenceRecord
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string MonitorKey { get; set; } = "PRIMARY";
    public double RelX { get; set; }
    public double RelY { get; set; }
    public double Width { get; set; } = 400;
    public double Height { get; set; } = 300;
    public bool Collapsed { get; set; }
    public List<string> DockItemIds { get; set; } = [];
    public List<string> OrderedBundleIds { get; set; } = [];
}

public sealed class BundleRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string Mode { get; set; } = "single";
    public string? Title { get; set; }
    public string PrimaryItemId { get; set; } = "";
    public List<string> CompanionItemIds { get; set; } = [];
    public List<LaunchStep> LaunchChain { get; set; } = [];
}

public sealed record LaunchStep(string ItemId, int DelayMs, string Wait = "delay");
