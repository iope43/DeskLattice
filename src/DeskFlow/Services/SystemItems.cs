namespace DeskFlow.Services;

internal sealed record SystemItemSpec(string Id, string DisplayName, string ParsingPath)
{
    internal string LocalizedName => Id switch
    {
        SystemItems.RecycleBinId => I18n.T("sys.recycle_bin"),
        SystemItems.ThisPcId => I18n.T("sys.this_pc"),
        SystemItems.UserFilesId => I18n.T("sys.user_files"),
        SystemItems.ControlPanelId => I18n.T("sys.control_panel"),
        SystemItems.NetworkId => I18n.T("sys.network"),
        _ => DisplayName
    };
}

internal static class SystemItems
{
    internal const string RecycleBinId = "sys:recycle_bin";
    internal const string ThisPcId = "sys:this_pc";
    internal const string UserFilesId = "sys:user_files";
    internal const string ControlPanelId = "sys:control_panel";
    internal const string NetworkId = "sys:network";

    internal static readonly IReadOnlyList<SystemItemSpec> All =
    [
        new(RecycleBinId, "回收站", "shell:::{645FF040-5081-101B-9F08-00AA002F954E}"),
        new(ThisPcId, "此电脑", "shell:::{20D04FE0-3AEA-1069-A2D8-08002B30309D}"),
        new(UserFilesId, "用户文件", "shell:::{59031a47-3f72-44a7-89c5-5595fe6b30ee}"),
        new(ControlPanelId, "控制面板", "shell:::{5399E694-6CE5-4D6C-8FCE-1D8870FDCBA0}"),
        new(NetworkId, "网络", "shell:::{F02C1A0D-BE21-4350-88B0-7367FC96EF3C}")
    ];

    private static readonly Dictionary<string, SystemItemSpec> ById =
        All.ToDictionary(s => s.Id, StringComparer.OrdinalIgnoreCase);

    internal static bool TryGet(string? id, out SystemItemSpec spec)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            spec = null!;
            return false;
        }
        return ById.TryGetValue(id, out spec!);
    }
}
