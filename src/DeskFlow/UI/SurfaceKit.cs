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

    internal static Button Button(string title, Action click, bool primary = false)
    {
        var button = new Button
        {
            Content = title,
            Style = (Style)Application.Current.FindResource("SoftButton"),
            Foreground = primary ? AccentInk : Ink,
            Background = primary ? Accent : Over,
            BorderBrush = primary ? Brushes.Transparent : Edge,
            BorderThickness = new(primary ? 0 : 1)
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

    internal static TextBox Input(string value = "") => new()
    {
        Text = value,
        BorderThickness = new(1),
        BorderBrush = Edge,
        Background = Over,
        Foreground = Ink,
        CaretBrush = Ink,
        SelectionBrush = ColorBrush(IsLight ? "#30000000" : "#38FFFFFF"),
        VerticalContentAlignment = VerticalAlignment.Center,
        Padding = new(10, 7, 10, 7),
        FontSize = 13.5
    };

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

internal class Flyout : Window
{
    protected readonly StackPanel Panel = new();
    protected readonly Border FrameBorder;
    protected bool SuppressDeactivate;

    protected Flyout(double width, string title, bool dismiss = false, Thickness? padding = null)
    {
        Title = title;
        FontFamily = new FontFamily("Segoe UI, Microsoft YaHei UI");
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
                ShadowDepth = 8,
                Direction = 270,
                BlurRadius = 26,
                Opacity = SurfaceKit.IsLight ? .18 : .48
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
            shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(5, 0, TimeSpan.FromMilliseconds(140))
                { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            FrameBorder.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120)));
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
