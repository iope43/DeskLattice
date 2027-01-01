using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Interop;

namespace DeskFlow.UI;

internal static class SurfaceKit
{
    internal static bool IsLight => (Application.Current as App)?.Options.LightFlyouts == true;

    internal static Brush Surface => ColorBrush(IsLight ? "#FAFBFBFD" : "#FA19191B");
    internal static Brush SurfaceElevated => ColorBrush(IsLight ? "#FFF0F0F3" : "#FF232326");
    internal static Brush Ink => ColorBrush(IsLight ? "#FF141416" : "#FFF5F5F7");
    internal static Brush Muted => ColorBrush(IsLight ? "#FF6E6E73" : "#FF8E8E93");
    internal static Brush Placeholder => ColorBrush(IsLight ? "#FF8E8E93" : "#FF636366");
    internal static Brush Edge => ColorBrush(IsLight ? "#1F000000" : "#22FFFFFF");
    internal static Brush Divider => ColorBrush(IsLight ? "#14000000" : "#16FFFFFF");
    internal static Brush Over => ColorBrush(IsLight ? "#0F000000" : "#14FFFFFF");
    internal static Brush Accent => ColorBrush(IsLight ? "#FF141416" : "#FFF5F5F7");
    internal static Brush AccentInk => ColorBrush(IsLight ? "#FFF5F5F7" : "#FF141416");
    internal static Brush HighlightBlue => ColorBrush(IsLight ? "#FF2563EB" : "#FF6AA9FF");
    internal static Brush PrimaryBg => ColorBrush(IsLight ? "#FF2563EB" : "#FF2F6FED");
    internal static Brush PrimaryInk => Brushes.White;
    internal static Brush DangerInk => ColorBrush(IsLight ? "#FFDC2626" : "#FFEF5350");
    internal static Brush DangerBg => ColorBrush(IsLight ? "#18DC2626" : "#24EF5350");
    internal static Brush DangerBorder => ColorBrush(IsLight ? "#55DC2626" : "#66EF5350");

    internal static void SyncMenuResources()
    {
        if (Application.Current is not { Resources: { } res }) return;
        bool light = IsLight;
        res["MenuBg"] = ColorBrush(light ? "#FAFBFBFD" : "#FA1B1B1E");
        res["MenuBorder"] = ColorBrush(light ? "#22000000" : "#26FFFFFF");
        res["MenuInk"] = ColorBrush(light ? "#FF141416" : "#FFF5F5F7");
        res["MenuMuted"] = ColorBrush(light ? "#FF6E6E73" : "#FF98989D");
        res["MenuHover"] = ColorBrush(light ? "#12000000" : "#1AFFFFFF");
        res["MenuPressed"] = ColorBrush(light ? "#1E000000" : "#28FFFFFF");
        res["MenuDivider"] = ColorBrush(light ? "#16000000" : "#1AFFFFFF");
        res["MenuAccent"] = ColorBrush(light ? "#FF2563EB" : "#FF6AA9FF");
        res["MenuPrimaryBg"] = ColorBrush(light ? "#FF2563EB" : "#FF2F6FED");
        res["MenuBadgeBg"] = ColorBrush(light ? "#14000000" : "#22FFFFFF");
    }

    internal static FrameworkElement VectorIcon(string pathData, double size = 14, Brush? stroke = null, double thickness = 1.65)
    {
        var path = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse(pathData),
            Stroke = stroke ?? Ink,
            StrokeThickness = thickness,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round
        };
        var canvas = new Canvas { Width = 24, Height = 24 };
        canvas.Children.Add(path);
        return new Viewbox
        {
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = canvas
        };
    }

    internal static Brush ColorBrush(string hex) => new BrushConverter().ConvertFromString(hex) as Brush ?? Brushes.Transparent;

    internal static TextBlock Text(string value, double size = 13, Brush? brush = null) => new()
    {
        Text = value,
        FontSize = size,
        Foreground = brush ?? Ink,
        TextTrimming = TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center
    };

    internal static Button Button(string title, Action click, bool primary = false, bool danger = false)
    {
        var button = new Button
        {
            Content = title,
            Style = Application.Current?.TryFindResource("SoftButton") as Style,
            Foreground = danger ? DangerInk : (primary ? PrimaryInk : Ink),
            Background = danger ? DangerBg : (primary ? PrimaryBg : Over),
            BorderBrush = danger ? DangerBorder : (primary ? Brushes.Transparent : Edge),
            BorderThickness = new(primary && !danger ? 0 : 1)
        };
        button.Click += (_, _) => click();
        return button;
    }

    internal static StackPanel Row(params UIElement[] children)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var c in children) row.Children.Add(c);
        return row;
    }

    internal static DockPanel Line(UIElement left, UIElement right)
    {
        var line = new DockPanel { Margin = new(0, 4, 0, 4) };
        DockPanel.SetDock(right, Dock.Right);
        line.Children.Add(right);
        line.Children.Add(left);
        return line;
    }

    internal static TextBox Input(string value = "")
    {
        var style = Application.Current?.TryFindResource("SoftInput") as Style;
        var box = new TextBox
        {
            Text = value,
            SelectionBrush = ColorBrush(IsLight ? "#30000000" : "#38FFFFFF")
        };
        if (style is not null)
        {
            box.Style = style;
        }
        else
        {
            box.BorderThickness = new(1);
            box.BorderBrush = Edge;
            box.Background = Over;
            box.Foreground = Ink;
            box.CaretBrush = Ink;
            box.VerticalContentAlignment = VerticalAlignment.Center;
            box.Padding = new(10, 6, 10, 6);
            box.FontSize = 13;
        }
        return box;
    }

    internal static PasswordBox PasswordInput(int maxLength = 512)
    {
        var style = Application.Current?.TryFindResource("SoftPasswordBox") as Style;
        var box = new PasswordBox
        {
            MaxLength = maxLength,
            SelectionBrush = ColorBrush(IsLight ? "#30000000" : "#38FFFFFF")
        };
        if (style is not null)
        {
            box.Style = style;
        }
        else
        {
            box.BorderThickness = new(1);
            box.BorderBrush = Edge;
            box.Background = Over;
            box.Foreground = Ink;
            box.CaretBrush = Ink;
            box.VerticalContentAlignment = VerticalAlignment.Center;
            box.Padding = new(10, 6, 10, 6);
            box.FontSize = 13;
        }
        return box;
    }

    internal static GlassDialog CreateConfirmDialog(
        Window? owner,
        string message,
        string title,
        string? confirmLabel = null,
        string? cancelLabel = null,
        bool isDanger = false) =>
        new(owner, message, title, isConfirm: true, confirmLabel, cancelLabel, isDanger);

    internal static GlassDialog CreateAlertDialog(Window? owner, string message, string title) =>
        new(owner, message, title, isConfirm: false, confirmLabel: null, cancelLabel: null, isDanger: false);

    internal static bool Confirm(
        Window? owner,
        string message,
        string title,
        string? confirmLabel = null,
        string? cancelLabel = null,
        bool isDanger = false)
    {
        try
        {
            SyncMenuResources();
            var dlg = CreateConfirmDialog(owner, message, title, confirmLabel, cancelLabel, isDanger);
            return dlg.ShowDialog() == true;
        }
        catch
        {
            var icon = isDanger ? MessageBoxImage.Warning : MessageBoxImage.Question;
            return owner is { IsLoaded: true, IsVisible: true }
                ? MessageBox.Show(owner, message, title, MessageBoxButton.YesNo, icon, MessageBoxResult.No) == MessageBoxResult.Yes
                : MessageBox.Show(message, title, MessageBoxButton.YesNo, icon, MessageBoxResult.No) == MessageBoxResult.Yes;
        }
    }

    internal static void Alert(Window? owner, string message, string? title = null)
    {
        string caption = string.IsNullOrWhiteSpace(title) ? Services.I18n.T("app.title") : title;
        try
        {
            SyncMenuResources();
            var dlg = CreateAlertDialog(owner, message, caption);
            dlg.ShowDialog();
        }
        catch
        {
            if (owner is { IsLoaded: true, IsVisible: true })
                MessageBox.Show(owner, message, caption, MessageBoxButton.OK, MessageBoxImage.Information);
            else
                MessageBox.Show(message, caption, MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    internal static Image Icon(App app, string id, double size)
    {
        var image = new Image { Width = size, Height = size, Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        if (app.Images.TryGetValue(id, out var task)) _ = Fill();
        async Task Fill() => image.Source = await task;
        return image;
    }

    internal static ScrollViewer Scroll(UIElement content, double max) => new()
    {
        MaxHeight = max,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        Content = content
    };
}

internal sealed class GlassDialog : Flyout
{
    internal Button ConfirmButton { get; }
    internal Button? CancelButton { get; }
    internal bool IsDanger { get; }

    internal GlassDialog(
        Window? owner,
        string message,
        string title,
        bool isConfirm,
        string? confirmLabel,
        string? cancelLabel,
        bool isDanger)
        : base(420, title)
    {
        IsDanger = isDanger;
        if (owner is { IsLoaded: true, IsVisible: true })
        {
            Owner = owner;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else
        {
            Topmost = true;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        Heading(title);

        var bodyText = new TextBlock
        {
            Text = message,
            FontSize = 13,
            LineHeight = 20,
            Foreground = SurfaceKit.Ink,
            TextWrapping = TextWrapping.Wrap
        };
        var bodyScroll = SurfaceKit.Scroll(bodyText, 280);
        bodyScroll.Margin = new Thickness(0, 0, 0, 14);
        Panel.Children.Add(bodyScroll);

        if (isConfirm)
        {
            var cancelBtn = SurfaceKit.Button(
                cancelLabel ?? Services.I18n.T("app.cancel"),
                () => { DialogResult = false; Close(); });
            cancelBtn.IsCancel = true;
            cancelBtn.Padding = new Thickness(14, 5, 14, 5);
            CancelButton = cancelBtn;

            var confirmBtn = SurfaceKit.Button(
                confirmLabel ?? Services.I18n.T("app.done"),
                () => { DialogResult = true; Close(); },
                primary: !isDanger,
                danger: isDanger);
            confirmBtn.IsDefault = false; // Never default-confirm on Enter for safety
            confirmBtn.Padding = new Thickness(14, 5, 14, 5);
            confirmBtn.Margin = new Thickness(8, 0, 0, 0);
            ConfirmButton = confirmBtn;

            var bar = SurfaceKit.Row(cancelBtn, confirmBtn);
            bar.HorizontalAlignment = HorizontalAlignment.Right;
            Panel.Children.Add(bar);

            Loaded += (_, _) => cancelBtn.Focus();
        }
        else
        {
            var okBtn = SurfaceKit.Button(
                confirmLabel ?? Services.I18n.T("app.done"),
                () => { DialogResult = true; Close(); },
                primary: true);
            okBtn.IsDefault = true;
            okBtn.IsCancel = true;
            okBtn.Padding = new Thickness(18, 5, 18, 5);
            ConfirmButton = okBtn;

            var bar = SurfaceKit.Row(okBtn);
            bar.HorizontalAlignment = HorizontalAlignment.Right;
            Panel.Children.Add(bar);

            Loaded += (_, _) => okBtn.Focus();
        }
    }
}

internal class Flyout : Window
{
    protected readonly StackPanel Panel = new();
    protected readonly Border FrameBorder;
    protected bool SuppressDeactivate;

    protected Flyout(double width, string title, bool dismiss = false, Thickness? padding = null)
    {
        Title = title;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI");
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.Height;
        Width = width;
        ShowInTaskbar = false;
        Topmost = dismiss;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FrameBorder = new Border
        {
            Child = Panel,
            CornerRadius = new(14),
            BorderThickness = new(1),
            BorderBrush = SurfaceKit.Edge,
            Background = SurfaceKit.Surface,
            Padding = padding ?? new Thickness(16, 14, 16, 15),
            Margin = new(14),
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                Color = Colors.Black,
                ShadowDepth = 5,
                Direction = 270,
                BlurRadius = 20,
                Opacity = SurfaceKit.IsLight ? .14 : .34
            }
        };
        Content = FrameBorder;
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        if (dismiss)
            Deactivated += (_, _) => Dispatcher.InvokeAsync(() =>
            {
                if (!SuppressDeactivate && IsVisible && !IsActive) Close();
            });
        Loaded += (_, _) =>
        {
            if (!SystemParameters.ClientAreaAnimation) return;
            var shift = new TranslateTransform();
            FrameBorder.RenderTransform = shift;
            shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(4, 0, TimeSpan.FromMilliseconds(120))
                { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            FrameBorder.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(110)));
        };
    }

    protected void Heading(string name)
    {
        var label = SurfaceKit.Text(name, 15.5);
        label.FontWeight = FontWeights.SemiBold;
        var close = SurfaceKit.Button("×", Close);
        close.Padding = new(8, 3, 8, 3);
        close.Background = Brushes.Transparent;
        close.BorderThickness = new(0);
        var header = SurfaceKit.Line(label, close);
        header.Background = Brushes.Transparent;
        header.Cursor = Cursors.SizeAll;
        header.Margin = new(0, 0, 0, 10);
        header.MouseLeftButtonDown += (_, e) =>
        {
            if (e.LeftButton == MouseButtonState.Pressed) SafeDrag();
        };
        Panel.Children.Add(header);
    }

    protected void SafeDrag(Action? onMoved = null)
    {
        SuppressDeactivate = true;
        try
        {
            DragMove();
            onMoved?.Invoke();
        }
        catch (InvalidOperationException) { }
        finally { SuppressDeactivate = false; }
    }

    protected void Anchor(Point? point = null)
    {
        WindowStartupLocation = WindowStartupLocation.Manual;
        void Position()
        {
            var mouse = System.Windows.Forms.Cursor.Position;
            var work = System.Windows.Forms.Screen.FromPoint(point is { } p ? new((int)p.X, (int)p.Y) : mouse).WorkingArea;
            var handle = new WindowInteropHelper(this).Handle;
            if (!Native.NativeMethods.GetWindowRect(handle, out var r)) return;
            int w = r.Right - r.Left, h = r.Bottom - r.Top;
            int x = point is null ? work.Right - w - 6 : (int)point.Value.X - w / 2;
            int y = point is null ? work.Bottom - h - 6 : (int)point.Value.Y + 6;
            if (point.HasValue && y + h > work.Bottom) y = (int)point.Value.Y - h - 40;
            Native.NativeMethods.SetWindowPos(handle, 0, Math.Clamp(x, work.Left, Math.Max(work.Left, work.Right - w)),
                Math.Clamp(y, work.Top, Math.Max(work.Top, work.Bottom - h)), 0, 0, 0x15);
        }
        Loaded += (_, _) => Position();
        SizeChanged += (_, _) => { if (IsLoaded) Position(); };
    }
}
