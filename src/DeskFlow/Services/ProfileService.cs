namespace DeskFlow.Services;

internal static class ProfileService
{
    internal static string FreeLayoutName => I18n.T("layout.free");
    internal const string BuiltInGalleryId = "__builtin_gallery__";
    internal const string BuiltInRibbonId = "__builtin_ribbon__";

    internal static bool? Scope(LayoutDocument doc) =>
        doc.Settings.WorkspaceMode == WorkspaceMode.ClassicFences ? null : doc.Stage.Sidebar == true;

    internal static string LayoutName(LayoutDocument doc) => Scope(doc) switch
    {
        true => I18n.T("layout.sidebar"), false => I18n.T("layout.columns"), null => FreeLayoutName
    };

    internal static IEnumerable<LayoutProfile> Visible(LayoutDocument doc) =>
        doc.Profiles.Where(p => p.Sidebar == Scope(doc));

    private static void CapturePositions(LayoutDocument doc, LayoutProfile profile)
    {
        profile.Sidebar = Scope(doc);
        if (profile.Sidebar is null) profile.Fences = SnapshotFences(doc.Fences);
        else
        {
            profile.CenterPosition = doc.Stage.CenterPosition;
            profile.RightPosition = doc.Stage.RightPosition;
            profile.MediaPosition = doc.Stage.MediaPosition;
            profile.SidebarIconsCollapsed = doc.Stage.SidebarIconsCollapsed;
            profile.CenterFavoritesCollapsed = doc.Stage.CenterFavoritesCollapsed;
        }
    }

    internal static LayoutProfile CaptureCurrent(LayoutDocument doc, string name)
    {
        var profile = new LayoutProfile
        {
            Name = name.Trim(),
            UpdatedAtUtc = DateTime.UtcNow,
            BoxOpacity = doc.Settings.BoxOpacity,
            ShowBorders = doc.Settings.ShowBorders,
            ThemeMode = doc.Settings.ThemeMode,
            TintStrength = doc.Settings.TintStrength,
            BorderStrength = doc.Settings.BorderStrength,
            CustomGlassHex = doc.Settings.CustomGlassHex,
            CustomAccentHex = doc.Settings.CustomAccentHex
        };
        CapturePositions(doc, profile);
        doc.Profiles.Add(profile);
        doc.ActiveProfileId = profile.Id;
        return profile;
    }

    internal static bool Overwrite(LayoutDocument doc, string profileId)
    {
        var profile = Visible(doc).FirstOrDefault(p => p.Id == profileId);
        if (profile is null) return false;
        profile.UpdatedAtUtc = DateTime.UtcNow;
        profile.BoxOpacity = doc.Settings.BoxOpacity;
        profile.ShowBorders = doc.Settings.ShowBorders;
        profile.ThemeMode = doc.Settings.ThemeMode;
        profile.TintStrength = doc.Settings.TintStrength;
        profile.BorderStrength = doc.Settings.BorderStrength;
        profile.CustomGlassHex = doc.Settings.CustomGlassHex;
        profile.CustomAccentHex = doc.Settings.CustomAccentHex;
        CapturePositions(doc, profile);
        doc.ActiveProfileId = profile.Id;
        return true;
    }

    internal static bool Rename(LayoutDocument doc, string profileId, string newName)
    {
        var profile = Visible(doc).FirstOrDefault(p => p.Id == profileId);
        if (profile is null || string.IsNullOrWhiteSpace(newName)) return false;
        profile.Name = newName.Trim();
        profile.UpdatedAtUtc = DateTime.UtcNow;
        return true;
    }

    internal static bool Delete(LayoutDocument doc, string profileId)
    {
        int removed = doc.Profiles.RemoveAll(p => p.Sidebar == Scope(doc) && p.Id == profileId);
        if (removed == 0) return false;
        if (doc.ActiveProfileId == profileId) doc.ActiveProfileId = null;
        return true;
    }

    internal static bool Apply(LayoutDocument doc, string profileId)
    {
        if (Scope(doc) != null && (doc.Stage.LockPositions || profileId is BuiltInGalleryId or BuiltInRibbonId)) return false;
        if (profileId == BuiltInGalleryId)
        {
            MonitorLayoutService.Reset(doc.Fences);
            doc.ActiveProfileId = BuiltInGalleryId;
            return true;
        }
        if (profileId == BuiltInRibbonId)
        {
            MonitorLayoutService.ApplyTopRibbonCollapsed(doc.Fences);
            doc.ActiveProfileId = BuiltInRibbonId;
            return true;
        }

        var profile = Visible(doc).FirstOrDefault(p => p.Id == profileId);
        if (profile is null) return false;

        doc.Settings.BoxOpacity = Math.Clamp(profile.BoxOpacity, 0, .65);
        doc.Settings.ShowBorders = profile.ShowBorders;
        if (profile.ThemeMode is { } mode) doc.Settings.ThemeMode = mode;
        if (profile.TintStrength is { } tint) doc.Settings.TintStrength = Math.Clamp(tint, 0, 1.0);
        if (profile.BorderStrength is { } border) doc.Settings.BorderStrength = Math.Clamp(border, 0, 1.0);
        if (profile.CustomGlassHex is not null) doc.Settings.CustomGlassHex = profile.CustomGlassHex;
        if (profile.CustomAccentHex is not null) doc.Settings.CustomAccentHex = profile.CustomAccentHex;

        if (profile.Sidebar is not null)
        {
            doc.Stage.CenterPosition = profile.CenterPosition;
            doc.Stage.RightPosition = profile.RightPosition;
            doc.Stage.MediaPosition = profile.MediaPosition;
            doc.Stage.SidebarIconsCollapsed = profile.SidebarIconsCollapsed;
            doc.Stage.CenterFavoritesCollapsed = profile.CenterFavoritesCollapsed;
            doc.ActiveProfileId = profile.Id;
            return true;
        }

        var byId = profile.Fences.Where(s => !string.IsNullOrEmpty(s.Id)).GroupBy(s => s.Id).ToDictionary(g => g.Key, g => g.First());
        var byTitle = profile.Fences.Where(s => !string.IsNullOrEmpty(s.Title)).GroupBy(s => s.Title).ToDictionary(g => g.Key, g => g.First());

        foreach (var fence in doc.Fences)
        {
            if (!byId.TryGetValue(fence.Id, out var snap) && !byTitle.TryGetValue(fence.Title, out snap))
                continue;
            fence.MonitorKey = snap.MonitorKey;
            fence.RelX = snap.RelX;
            fence.RelY = snap.RelY;
            fence.Width = snap.Width;
            fence.Height = snap.Height;
            fence.Collapsed = snap.Collapsed;
        }
        doc.ActiveProfileId = profile.Id;
        return true;
    }

    private static List<FenceSnapshot> SnapshotFences(IEnumerable<FenceRecord> fences) =>
        fences.Select(f => new FenceSnapshot
        {
            Id = f.Id,
            Title = f.Title,
            MonitorKey = f.MonitorKey,
            RelX = f.RelX,
            RelY = f.RelY,
            Width = f.Width,
            Height = f.Height,
            Collapsed = f.Collapsed
        }).ToList();
}
