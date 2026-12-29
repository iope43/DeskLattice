using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using DeskFlow.Native;
using DeskFlow.Services;

namespace DeskFlow.UI;

/// <summary>
/// Ephemeral, strictly click-through (WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW)
/// alignment guide overlay shown ONLY during active stage panel dragging.
/// Never intercepts input and never joins the desktop Z-order group.
/// </summary>
internal sealed class SnapGuideWindow : Window
{
    private const int GwlExStyle = -20;
    private const int WsExTransparent = 0x00000020;
    private const int WsExNoActivate = 0x08000000;

    private readonly Canvas canvas = new() { Background = null, IsHitTestVisible = false };
    private readonly Line verticalLine;
    private readonly Line horizontalLine;
    private nint hwnd;

    internal SnapGuideWindow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        IsHitTestVisible = false;
        ResizeMode = ResizeMode.NoResize;
        Topmost = true;

        var stroke = new SolidColorBrush(Color.FromArgb(170, 122, 180, 255));
        stroke.Freeze();
        var dash = new DoubleCollection { 4, 4 };
        dash.Freeze();

        verticalLine = new Line
        {
            Stroke = stroke,
            StrokeThickness = 1.2,
            StrokeDashArray = dash,
            Visibility = Visibility.Collapsed
        };
        horizontalLine = new Line
        {
            Stroke = stroke,
            StrokeThickness = 1.2,
            StrokeDashArray = dash,
            Visibility = Visibility.Collapsed
        };
        canvas.Children.Add(verticalLine);
        canvas.Children.Add(horizontalLine);
        Content = canvas;

        SourceInitialized += (_, _) =>
        {
            hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != 0)
            {
                int ex = GetWindowLong(hwnd, GwlExStyle);
                SetWindowLong(hwnd, GwlExStyle, ex | NativeMethods.ToolWindow | WsExTransparent | WsExNoActivate);
            }
        };
    }

    internal void UpdateGuides(MonitorLayoutService.DisplayInfo display, double? guideXDip, double? guideYDip)
    {
        if (guideXDip is null && guideYDip is null)
        {
            if (IsVisible) Hide();
            return;
        }

        double w = display.Width;
        double h = display.Height;
        Width = w;
        Height = h;
        canvas.Width = w;
        canvas.Height = h;

        if (guideXDip is { } gx)
        {
            verticalLine.X1 = verticalLine.X2 = Math.Round(gx);
            verticalLine.Y1 = 0;
            verticalLine.Y2 = h;
            verticalLine.Visibility = Visibility.Visible;
        }
        else verticalLine.Visibility = Visibility.Collapsed;

        if (guideYDip is { } gy)
        {
            horizontalLine.Y1 = horizontalLine.Y2 = Math.Round(gy);
            horizontalLine.X1 = 0;
            horizontalLine.X2 = w;
            horizontalLine.Visibility = Visibility.Visible;
        }
        else horizontalLine.Visibility = Visibility.Collapsed;

        if (!IsVisible) Show();
        if (hwnd != 0)
            MonitorLayoutService.PlaceStageRect(hwnd, new DipRect(0, 0, w, h), display);
    }

    internal void HideGuides()
    {
        verticalLine.Visibility = Visibility.Collapsed;
        horizontalLine.Visibility = Visibility.Collapsed;
        if (IsVisible) Hide();
    }

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(nint hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(nint hWnd, int nIndex, int dwNewLong);
}
