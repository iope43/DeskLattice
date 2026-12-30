using System.Drawing;
using System.Windows.Forms;
using DeskFlow.Services;

namespace DeskFlow.UI;

/// <summary>
/// System tray host retaining WinForms NotifyIcon for left-click Spotlight, Explorer-restart reattach,
/// and balloon notifications, while presenting the unified modern WPF popup menu on right-click.
/// </summary>
internal sealed class TrayHost : IDisposable
{
    private readonly NotifyIcon tray;
    private readonly Icon trayIcon;
    private SettingsWindow? dialog;
    private UnifiedMenuWindow? activeMenu;
    private readonly App app;

    internal TrayHost(App app)
    {
        this.app = app;
        trayIcon = CreateIcon();
        tray = new NotifyIcon { Icon = trayIcon, Text = I18n.T("app.title"), Visible = true };
        tray.MouseUp += OnTrayMouseUp;
    }

    private void OnTrayMouseUp(object? sender, MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            CloseActiveMenu();
            app.ShowSearch();
        }
        else if (e.Button == MouseButtons.Right)
        {
            var cursorPx = Cursor.Position;
            app.Dispatcher.InvokeAsync(() => ShowTrayMenuAt(cursorPx));
        }
    }

    internal void ShowTrayMenuAt(Point screenPx)
    {
        CloseActiveMenu();
        var specs = BuildTrayMenuSpecs(app, Open);
        var menu = new UnifiedMenuWindow(specs);
        menu.Closed += (_, _) => { if (ReferenceEquals(activeMenu, menu)) activeMenu = null; };
        activeMenu = menu;
        menu.ShowAtScreenPixel(screenPx);
    }

    internal void CloseActiveMenu()
    {
        if (activeMenu is null) return;
        var m = activeMenu;
        activeMenu = null;
        m.CloseTree();
    }

    internal static IReadOnlyList<UnifiedMenuItemSpec> BuildTrayMenuSpecs(App app, Action<int?> openSettingsPage)
    {
        var settings = app.Options;
        bool isStage = settings.WorkspaceMode == WorkspaceMode.ThreeColumnStage;
        int inboxCount = app.Document.Inbox.Count(app.Active.ContainsKey);

        var list = new List<UnifiedMenuItemSpec>
        {
            new()
            {
                Title = I18n.T("tray.search"),
                IconPath = "M11,4 A7,7 0 1,0 11,18 A7,7 0 1,0 11,4 Z M16.5,16.5 L21,21",
                TrailingText = app.ActiveKey ?? "",
                OnClick = () => app.ShowSearch()
            },
            new()
            {
                Title = I18n.T("tray.inbox"),
                IconPath = "M4,6 H20 V18 H4 Z M4,13 H8.5 L10,15.5 H14 L15.5,13 H20",
                BadgeText = inboxCount > 0 ? inboxCount.ToString() : null,
                OnClick = () => app.OpenInbox()
            },
            UnifiedMenuItemSpec.Separator(),
            new()
            {
                Title = I18n.T("tray.layout"),
                TrailingText = ProfileService.LayoutName(app.Document),
                IconPath = "M4,5 H20 V19 H4 Z M10,5 V19 M16,5 V19",
                Children = BuildLayoutSubmenu(app, isStage)
            },
            new()
            {
                Title = I18n.T("tray.appearance"),
                IconPath = "M12,3 A9,9 0 1,0 21,12 C21,10.5 19.8,9.5 18.2,9.5 H16 A2,2 0 0,1 14,7.5 V5.2 C14,4 13.1,3 12,3 Z",
                Children = BuildAppearanceSubmenu(app, openSettingsPage)
            }
        };

        if (isStage)
        {
            list.Add(new UnifiedMenuItemSpec
            {
                Title = I18n.T("tray.widgets"),
                IconPath = "M4,4 H11 V11 H4 Z M14,4 H20 V11 H14 Z M4,14 H11 V20 H4 Z M14,14 H20 V20 H14 Z",
                Children = [
                    new() { Title = I18n.T("tray.weather_city"), OnClick = app.OpenWeatherCityPicker },
                    new() { Title = I18n.T("tray.show_media"), IsChecked = app.Document.Stage.ShowMediaPlayer,
                        OnClick = () => app.SetShowMediaPlayer(!app.Document.Stage.ShowMediaPlayer) },
                    UnifiedMenuItemSpec.Separator(),
                    new() { Title = I18n.T("tray.widget_settings"), OnClick = () => openSettingsPage(3) }
                ]
            });
            list.Add(new UnifiedMenuItemSpec
            {
                Title = I18n.T("tray.lock_positions"),
                IconPath = "M7,11 V8 A5,5 0 0,1 17,8 V11 M5,11 H19 V20 H5 Z",
                IsChecked = app.Document.Stage.LockPositions,
                OnClick = () => app.TogglePositionLock()
            });
        }

        list.Add(UnifiedMenuItemSpec.Separator());

        list.Add(new UnifiedMenuItemSpec
        {
            Title = I18n.T("tray.refresh_desktop"),
            IconPath = "M20,12 A8,8 0 1,1 17.5,6.2 M20,4 V9 H15",
            IsEnabled = app.CanRefreshDisplay,
            OnClick = () => app.RefreshDisplay()
        });
        list.Add(new UnifiedMenuItemSpec
        {
            Title = I18n.T("tray.audit"),
            IconPath = "M12,3 L19,6 V12 C19,16.5 16,19.8 12,21 C8,19.8 5,16.5 5,12 V6 Z M9,12 L11,14 L15.5,9.5",
            OnClick = () => app.Audit()
        });
        list.Add(new UnifiedMenuItemSpec
        {
            Title = I18n.T("tray.settings"),
            IconPath = "M12,8.5 A3.5,3.5 0 1,0 12,15.5 A3.5,3.5 0 1,0 12,8.5 Z M12,3 V5.5 M12,18.5 V21 M3,12 H5.5 M18.5,12 H21 M5.6,5.6 L7.4,7.4 M16.6,16.6 L18.4,18.4 M18.4,5.6 L16.6,7.4 M7.4,16.6 L5.6,18.4",
            OnClick = () => openSettingsPage(null)
        });

        list.Add(UnifiedMenuItemSpec.Separator());

        list.Add(new UnifiedMenuItemSpec
        {
            Title = I18n.T("tray.desktop_bottom"),
            IconPath = "M4,15 L12,19 L20,15 M4,10 L12,14 L20,10",
            IsChecked = settings.HostMode == HostMode.DesktopZOrder,
            OnClick = () => app.SetMode(settings.HostMode != HostMode.DesktopZOrder)
        });
        list.Add(new UnifiedMenuItemSpec
        {
            Title = app.IsTakeoverActive ? I18n.T("tray.restore_native") : I18n.T("tray.takeover_native"),
            IconPath = "M4,5 H20 V16 H4 Z M9,20 H15 M12,16 V20",
            OnClick = () => app.SetNative(!app.IsTakeoverActive)
        });
        list.Add(new UnifiedMenuItemSpec
        {
            Title = I18n.T("tray.exit"),
            IconPath = "M15,4 H19 V20 H15 M10,17 L15,12 L10,7 M15,12 H4",
            IsDanger = true,
            OnClick = () => _ = app.RequestExitAsync()
        });

        return list;
    }

    private static IReadOnlyList<UnifiedMenuItemSpec> BuildLayoutSubmenu(App app, bool isStage)
    {
        var items = new List<UnifiedMenuItemSpec>
        {
            new()
            {
                Title = I18n.T("layout.sidebar"),
                IsChecked = isStage && app.Sidebar,
                IsRadio = true,
                OnClick = () => app.SelectStage(true)
            },
            new()
            {
                Title = I18n.T("layout.columns"),
                IsChecked = isStage && !app.Sidebar,
                IsRadio = true,
                OnClick = () => app.SelectStage(false)
            },
            new()
            {
                Title = ProfileService.FreeLayoutName,
                IsChecked = !isStage,
                IsRadio = true,
                OnClick = () => app.SetWorkspaceMode(WorkspaceMode.ClassicFences)
            },
            UnifiedMenuItemSpec.Separator(),
            new()
            {
                Title = I18n.T("tray.preview_categories"),
                OnClick = app.PreviewCategories
            },
        };
        if (isStage && !app.Sidebar)
            items.Add(new()
            {
                Title = I18n.T("tray.manage_left_rail"),
                IconPath = "M5,5 H9 V9 H5 Z M5,11 H9 V15 H5 Z M11,5 H15 V9 H11 Z M11,11 H15 V15 H11 Z",
                OnClick = () => app.ManageLeftRailInteractive()
            });
        if (isStage)
            items.Add(new()
            {
                Title = I18n.T("tray.manage_favorites"),
                IconPath = "M12,4 L14.5,9.2 L20,10 L16,14 L17,19.5 L12,16.8 L7,19.5 L8,14 L4,10 L9.5,9.2 Z",
                OnClick = () => app.ManageFavoritesInteractive()
            });
        items.AddRange([
            new()
            {
                Title = I18n.T("tray.new_category"),
                IconPath = "M12,5 V19 M5,12 H19",
                OnClick = () => app.AddFence()
            },
            new()
            {
                Title = I18n.T("tray.profiles"),
                IconPath = "M5,4 H16 L19,7 V20 H5 Z M8,4 V9 H15 V4 M8,20 V14 H16 V20",
                Children = BuildProfilesSubmenu(app, isStage)
            },
            new()
            {
                Title = isStage ? I18n.T("tray.reset_stage_pos") : I18n.T("tray.reset_fence_pos"),
                IconPath = "M4,12 A8,8 0 1,1 7,18.2 M4,6 V12 H10",
                IsEnabled = !isStage || !app.Document.Stage.LockPositions,
                OnClick = () => app.ResetPositions()
            }
        ]);
        return items;
    }

    private static IReadOnlyList<UnifiedMenuItemSpec> BuildProfilesSubmenu(App app, bool isStage)
    {
        var visible = ProfileService.Visible(app.Document).ToArray();
        string? active = app.Document.ActiveProfileId;
        var list = new List<UnifiedMenuItemSpec>();

        if (!isStage)
        {
            list.Add(new UnifiedMenuItemSpec
            {
                Title = I18n.T("layout.gallery_preset"),
                IsChecked = active == ProfileService.BuiltInGalleryId,
                IsRadio = true,
                OnClick = () => app.ApplyProfile(ProfileService.BuiltInGalleryId)
            });
            list.Add(new UnifiedMenuItemSpec
            {
                Title = I18n.T("layout.ribbon_preset"),
                IsChecked = active == ProfileService.BuiltInRibbonId,
                IsRadio = true,
                OnClick = () => app.ApplyProfile(ProfileService.BuiltInRibbonId)
            });
            if (visible.Length > 0)
                list.Add(UnifiedMenuItemSpec.Separator());
        }

        foreach (var p in visible)
        {
            var id = p.Id;
            list.Add(new UnifiedMenuItemSpec
            {
                Title = p.Name,
                IsEnabled = !isStage || !app.Document.Stage.LockPositions,
                IsChecked = active == id,
                IsRadio = true,
                OnClick = () => app.ApplyProfile(id)
            });
        }

        if (list.Count > 0) list.Add(UnifiedMenuItemSpec.Separator());

        list.Add(new UnifiedMenuItemSpec
        {
            Title = I18n.T("tray.save_profile_as"),
            OnClick = () => app.SaveProfileAs()
        });
        if (active is not null && visible.Any(p => p.Id == active))
        {
            list.Add(new UnifiedMenuItemSpec
            {
                Title = I18n.T("tray.overwrite_profile"),
                OnClick = () => app.OverwriteActiveProfile()
            });
        }
        list.Add(new UnifiedMenuItemSpec
        {
            Title = I18n.T("tray.manage_profiles"),
            OnClick = () => app.OpenProfiles()
        });

        return list;
    }

    private static IReadOnlyList<UnifiedMenuItemSpec> BuildAppearanceSubmenu(App app, Action<int?> openSettingsPage)
    {
        var mode = app.Options.ThemeMode;
        var list = new List<UnifiedMenuItemSpec>
        {
            ModeItem(app, DesktopThemeMode.WallpaperAuto, I18n.T("theme.auto"), mode),
            ModeItem(app, DesktopThemeMode.WallpaperDark, I18n.T("theme.dark"), mode),
            ModeItem(app, DesktopThemeMode.WallpaperLight, I18n.T("theme.light"), mode),
            ModeItem(app, DesktopThemeMode.WallpaperVivid, I18n.T("theme.vivid"), mode),
            ModeItem(app, DesktopThemeMode.MinimalTransparent, I18n.T("theme.minimal"), mode),
            ModeItem(app, DesktopThemeMode.Custom, I18n.T("theme.custom"), mode)
        };

        if (mode == DesktopThemeMode.NeutralClassic)
            list.Add(ModeItem(app, DesktopThemeMode.NeutralClassic, I18n.T("theme.neutral_compat"), mode));

        list.Add(UnifiedMenuItemSpec.Separator());
        list.Add(new UnifiedMenuItemSpec
        {
            Title = I18n.T("tray.thin_borders"),
            IsChecked = app.Options.ShowBorders,
            OnClick = () =>
            {
                app.Options.ShowBorders = !app.Options.ShowBorders;
                app.Apply();
                app.RefreshWallpaperTheme(forceRequerySource: false);
            }
        });
        list.Add(new UnifiedMenuItemSpec
        {
            Title = I18n.T("tray.appearance_settings"),
            OnClick = () => openSettingsPage(0)
        });
        return list;
    }

    private static UnifiedMenuItemSpec ModeItem(App app, DesktopThemeMode target, string label, DesktopThemeMode current) => new()
    {
        Title = label,
        IsChecked = current == target,
        IsRadio = true,
        OnClick = () => app.SetThemeMode(target)
    };

    private static Icon CreateIcon()
    {
        return Icon.ExtractIcon(Environment.ProcessPath!, 0, SystemInformation.SmallIconSize.Width)
            ?? (Icon)SystemIcons.Application.Clone();
    }

    internal void Open(int? pageIndex = null)
    {
        CloseActiveMenu();
        if (dialog is null)
        {
            dialog = new SettingsWindow(app);
            dialog.Closed += (_, _) => dialog = null;
            if (pageIndex is { } idx) dialog.SelectPage(idx);
            dialog.Show();
        }
        else if (pageIndex is { } idx)
        {
            dialog.SelectPage(idx);
        }
        if (dialog.WindowState == System.Windows.WindowState.Minimized)
            dialog.WindowState = System.Windows.WindowState.Normal;
        dialog.Activate();
    }

    internal void RebuildForLanguage()
    {
        CloseActiveMenu();
        tray.Text = I18n.T("app.title");
        if (dialog is null) return;
        var prev = dialog;
        int page = prev.SelectedPageIndex;
        var origDraft = prev.OriginalDraft;
        var currDraft = prev.CurrentDraft;
        double left = prev.Left, top = prev.Top;
        dialog = null;
        prev.CloseForLanguageRebuild();

        var next = new SettingsWindow(app, origDraft, currDraft);
        next.WindowStartupLocation = System.Windows.WindowStartupLocation.Manual;
        next.Left = left;
        next.Top = top;
        next.Closed += (_, _) => { if (ReferenceEquals(dialog, next)) dialog = null; };
        dialog = next;
        next.SelectPage(page);
        next.Show();
        next.Activate();
    }

    internal void Refresh() => dialog?.Refresh(app.Options);
    internal void Notify(string message) => tray.ShowBalloonTip(3500, I18n.T("app.title"), message, ToolTipIcon.Warning);

    internal void ReattachAfterExplorerRestart()
    {
        try
        {
            tray.Visible = false;
            tray.Visible = true;
        }
        catch { }
    }

    public void Dispose()
    {
        CloseActiveMenu();
        tray.MouseUp -= OnTrayMouseUp;
        tray.Visible = false;
        tray.Dispose();
        trayIcon.Dispose();
    }
}