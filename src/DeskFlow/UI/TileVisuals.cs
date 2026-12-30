using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using DeskFlow.Services;

namespace DeskFlow.UI;

/// <summary>
/// Shared visual primitives, adaptive wallpaper palette helpers, and layered opacity contracts.
/// Enforces wallpaper-first transparency hierarchy (Astra M3/M4 visual & P1-6 zero-opacity specs).
/// </summary>
internal static class TileVisuals
{
    internal static readonly FontFamily DisplayClockFont = new("Segoe UI Variable Display, Segoe UI Light, Segoe UI");
    internal static readonly FontFamily StageTextFont = new("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI");

    internal static readonly DropShadowEffect TextShadow = Freeze(new DropShadowEffect
    {
        Color = Colors.Black,
        BlurRadius = 4,
        ShadowDepth = 1,
        Direction = 270,
        Opacity = 0.92
    });

    internal static readonly DropShadowEffect LightCardTextShadow = Freeze(new DropShadowEffect
    {
        Color = Colors.White,
        BlurRadius = 3,
        ShadowDepth = 0,
        Direction = 270,
        Opacity = 0.35
    });

    internal static readonly DropShadowEffect ClockShadow = Freeze(new DropShadowEffect
    {
        Color = Colors.Black,
        BlurRadius = 18,
        ShadowDepth = 2,
        Direction = 270,
        Opacity = 0.62
    });

    internal static readonly DropShadowEffect SubtleShadow = Freeze(new DropShadowEffect
    {
        Color = Colors.Black,
        BlurRadius = 10,
        ShadowDepth = 1,
        Direction = 270,
        Opacity = 0.78
    });

    internal static readonly SolidColorBrush TileHoverBg = Freeze(new SolidColorBrush(Color.FromArgb(36, 255, 255, 255)));
    internal static readonly SolidColorBrush TileHoverRim = Freeze(new SolidColorBrush(Color.FromArgb(58, 255, 255, 255)));
    internal static readonly SolidColorBrush DropHighlightBg = Freeze(new SolidColorBrush(Color.FromArgb(48, 255, 255, 255)));
    internal static readonly SolidColorBrush DropHighlightRim = Freeze(new SolidColorBrush(Color.FromArgb(156, 255, 255, 255)));
    internal static readonly SolidColorBrush CardBorderBrush = Freeze(new SolidColorBrush(Color.FromArgb(58, 255, 255, 255)));
    internal static readonly SolidColorBrush CardSoftBorderBrush = Freeze(new SolidColorBrush(Color.FromArgb(24, 255, 255, 255)));
    internal static readonly SolidColorBrush CardDividerBrush = Freeze(new SolidColorBrush(Color.FromArgb(32, 255, 255, 255)));
    internal static readonly SolidColorBrush SuitePlateBg = Freeze(new SolidColorBrush(Color.FromArgb(34, 255, 255, 255)));
    internal static readonly SolidColorBrush SuitePlateRim = Freeze(new SolidColorBrush(Color.FromArgb(52, 255, 255, 255)));
    internal static readonly SolidColorBrush CompanionPillBg = Freeze(new SolidColorBrush(Color.FromArgb(172, 16, 16, 20)));
    internal static readonly SolidColorBrush LightningBg = Freeze(new SolidColorBrush(Color.FromArgb(204, 18, 18, 22)));
    internal static readonly SolidColorBrush LightningGold = Freeze(new SolidColorBrush(Color.FromRgb(255, 214, 102)));

    // Layered default opacity hierarchy (Astra M3 Section III.4 + M4 P1-6 zero-opacity + M5-2 0..65% contract):
    //   All glass alpha helpers strictly return 0.0 when boxOpacity <= 0.001!
    internal static double FavoritesCardAlpha(double boxOpacity) =>
        boxOpacity <= 0.001 ? 0.0 : Math.Clamp(0.08 + boxOpacity * 0.88, 0.08, 0.68);

    internal static double CollapsedCategoryAlpha(double boxOpacity) =>
        boxOpacity <= 0.001 ? 0.0 : Math.Clamp(0.11 + boxOpacity * 0.92, 0.11, 0.72);

    internal static double ExpandedCategoryAlpha(double boxOpacity) =>
        boxOpacity <= 0.001 ? 0.0 : Math.Clamp(0.15 + boxOpacity * 0.95, 0.15, 0.76);

    internal static double MediaPlayerAlpha(double boxOpacity) =>
        boxOpacity <= 0.001 ? 0.0 : Math.Clamp(0.36 + boxOpacity * 0.62, 0.32, 0.78);

    internal static StagePalette Palette { get; set; } = StagePalette.NeutralDark;

    internal static Color GlassTint
    {
        get => Palette.GlassEnd;
        set => Palette = Palette with
        {
            GlassStart = Color.FromRgb(
                (byte)Math.Min(255, value.R + 12),
                (byte)Math.Min(255, value.G + 12),
                (byte)Math.Min(255, value.B + 12)),
            GlassEnd = value
        };
    }

    internal static readonly SolidColorBrush HitSurface = Freeze(new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)));
    internal static readonly LinearGradientBrush GlassRim = Freeze(new LinearGradientBrush(
        Color.FromArgb(86, 255, 255, 255), Color.FromArgb(30, 255, 255, 255), new Point(0, 0), new Point(.36, 1)));

    internal static Brush DynamicGlassRim(bool showBorders = true)
    {
        if (!showBorders || Palette.BorderStrength <= 0.001 || (Palette.RimStart.A == 0 && Palette.RimEnd.A == 0))
            return Brushes.Transparent;
        return Freeze(new LinearGradientBrush(
            Palette.RimStart, Palette.RimEnd, new Point(0, 0), new Point(.36, 1)));
    }

    internal static Brush DynamicSoftBorder(bool showBorders = false) =>
        showBorders ? DynamicCardBorder(true) : Brushes.Transparent;

    internal static Brush DynamicCardBorder(bool showBorders = true)
    {
        if (!showBorders || Palette.BorderStrength <= 0.001) return Brushes.Transparent;
        byte a = (byte)Math.Clamp(Math.Round((Palette.IsLightGlass ? 108 : 66) * (Palette.BorderStrength / 0.65)), 0, 255);
        if (a == 0) return Brushes.Transparent;
        return Freeze(new SolidColorBrush(Color.FromArgb(a, Palette.RimStart.R, Palette.RimStart.G, Palette.RimStart.B)));
    }

    internal static SolidColorBrush DynamicAccentBorder() => Freeze(new SolidColorBrush(
        Color.FromArgb((byte)(Palette.IsLightGlass ? 156 : 140), Palette.AccentColor.R, Palette.AccentColor.G, Palette.AccentColor.B)));

    internal static Brush DynamicDivider(bool showBorders = true)
    {
        if (!showBorders || Palette.BorderStrength <= 0.001 || Palette.DividerColor.A == 0)
            return Brushes.Transparent;
        return Freeze(new SolidColorBrush(Palette.DividerColor));
    }

    internal static SolidColorBrush DynamicPrimaryInk() => Freeze(new SolidColorBrush(Palette.CardPrimaryInk));
    internal static SolidColorBrush DynamicSecondaryInk() => Freeze(new SolidColorBrush(Palette.CardSecondaryInk));
    internal static SolidColorBrush DynamicMutedInk() => Freeze(new SolidColorBrush(Palette.CardMutedInk));
    internal static SolidColorBrush DynamicAccentBrush() => Freeze(new SolidColorBrush(Palette.AccentColor));
    internal static SolidColorBrush DynamicHoverBg() => Freeze(new SolidColorBrush(Palette.HoverColor));
    internal static SolidColorBrush DynamicHoverRim() => Freeze(new SolidColorBrush(
        Palette.IsLightGlass ? Color.FromArgb(48, 20, 24, 32) : Color.FromArgb(64, Palette.RimStart.R, Palette.RimStart.G, Palette.RimStart.B)));

    internal static Brush CardTextShadowEffect() => Brushes.Transparent; // helper marker; see CardLabelShadow()
    internal static Effect? CardLabelShadow()
    {
        if (Palette.IsLightGlass)
            return Palette.CardShadowOpacity > 0.42 ? LightCardTextShadow : null;
        return Freeze(new DropShadowEffect
        {
            Color = Colors.Black,
            BlurRadius = 4,
            ShadowDepth = 1,
            Direction = 270,
            Opacity = Math.Clamp(Palette.CardShadowOpacity, 0.55, 0.95)
        });
    }

    internal static SolidColorBrush RailInkBrush() => Freeze(new SolidColorBrush(
        Palette.RailUseDarkInk ? Color.FromArgb(236, 24, 26, 31) : Colors.White));

    internal static DropShadowEffect RailShadowEffect() => Freeze(new DropShadowEffect
    {
        Color = Palette.RailUseDarkInk ? Colors.White : Colors.Black,
        BlurRadius = Palette.RailUseDarkInk ? 6 : 4,
        ShadowDepth = Palette.RailUseDarkInk ? 0 : 1,
        Direction = 270,
        Opacity = Palette.RailUseDarkInk ? 0.68 : Palette.RailShadowOpacity
    });

    internal static SolidColorBrush ClockInkBrush() => Freeze(new SolidColorBrush(
        Palette.ClockUseDarkInk ? Color.FromArgb(236, 24, 26, 31) : Color.FromArgb(252, 255, 255, 255)));

    internal static SolidColorBrush WeatherInkBrush() => Freeze(new SolidColorBrush(
        Palette.ClockUseDarkInk ? Color.FromArgb(224, 30, 34, 42) : Color.FromArgb(238, 255, 255, 255)));

    internal static DropShadowEffect ClockShadowEffect() => Freeze(new DropShadowEffect
    {
        Color = Palette.ClockUseDarkInk ? Colors.White : Colors.Black,
        BlurRadius = Palette.ClockUseDarkInk ? 12 : 18,
        ShadowDepth = Palette.ClockUseDarkInk ? 0 : 2,
        Direction = 270,
        Opacity = Palette.ClockUseDarkInk ? 0.62 : Palette.ClockShadowOpacity
    });

    internal static DropShadowEffect WeatherShadowEffect() => Freeze(new DropShadowEffect
    {
        Color = Palette.ClockUseDarkInk ? Colors.White : Colors.Black,
        BlurRadius = Palette.ClockUseDarkInk ? 8 : 10,
        ShadowDepth = Palette.ClockUseDarkInk ? 0 : 1,
        Direction = 270,
        Opacity = Palette.ClockUseDarkInk ? 0.60 : Math.Min(0.92, Palette.ClockShadowOpacity + 0.14)
    });

    /// <summary>
    /// Returns a palette-tinted glass brush, or strictly HitSurface (A=1) when alpha <= 0.001 (P1-6).
    /// </summary>
    internal static Brush PanelGlass(double alpha)
    {
        if (alpha <= 0.001) return HitSurface;
        var p = Palette;
        double scaled = alpha * Math.Clamp(p.GlassAlphaScale, 0.25, 1.0);
        double effective = Math.Clamp(scaled + p.CardAlphaBoost, 0.03, 0.84);
        byte a1 = (byte)Math.Clamp(Math.Round(255 * effective * 0.94), 1, 255);
        byte a2 = (byte)Math.Clamp(Math.Round(255 * effective * 1.08), 1, 255);
        var c1 = Color.FromArgb(a1, p.GlassStart.R, p.GlassStart.G, p.GlassStart.B);
        var c2 = Color.FromArgb(a2, p.GlassEnd.R, p.GlassEnd.G, p.GlassEnd.B);
        return Freeze(new LinearGradientBrush(c1, c2, new Point(0, 0), new Point(0.5, 1)));
    }

    /// <summary>
    /// Smoothly crossfades a glass Border's LinearGradientBrush over 320ms, replacing with the Frozen
    /// target brush on completion to eliminate ongoing animation clock overhead.
    /// Never animates into or out of zero-opacity HitSurface (P1-6).
    /// </summary>
    internal static void ApplyAnimatedGlass(Border target, Brush nextBrush, bool allowAnimation)
    {
        if (!allowAnimation || !SystemParameters.ClientAreaAnimation || !target.IsLoaded ||
            target.Background is not LinearGradientBrush curGrad || curGrad.GradientStops.Count < 2 ||
            nextBrush is not LinearGradientBrush nextGrad || nextGrad.GradientStops.Count < 2)
        {
            target.Background = nextBrush;
            return;
        }

        Color from0 = curGrad.GradientStops[0].Color;
        Color from1 = curGrad.GradientStops[1].Color;
        Color to0 = nextGrad.GradientStops[0].Color;
        Color to1 = nextGrad.GradientStops[1].Color;
        if (from0 == to0 && from1 == to1)
        {
            target.Background = nextBrush;
            return;
        }

        var stop0 = new GradientStop(from0, 0);
        var stop1 = new GradientStop(from1, 1);
        var animBrush = new LinearGradientBrush(new GradientStopCollection { stop0, stop1 },
            nextGrad.StartPoint, nextGrad.EndPoint);
        target.Background = animBrush;

        var dur = TimeSpan.FromMilliseconds(320);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var a0 = new ColorAnimation(from0, to0, dur) { EasingFunction = ease };
        var a1 = new ColorAnimation(from1, to1, dur) { EasingFunction = ease };
        a1.Completed += (_, _) =>
        {
            if (ReferenceEquals(target.Background, animBrush))
                target.Background = nextBrush;
        };
        stop0.BeginAnimation(GradientStop.ColorProperty, a0);
        stop1.BeginAnimation(GradientStop.ColorProperty, a1);
    }

    internal static SolidColorBrush DarkGlassBrush(double alpha)
    {
        if (alpha <= 0.001) return HitSurface;
        byte a = (byte)Math.Round(Math.Clamp(alpha, 0, 1) * 255);
        var brush = new SolidColorBrush(Color.FromArgb(a, Palette.GlassEnd.R, Palette.GlassEnd.G, Palette.GlassEnd.B));
        brush.Freeze();
        return brush;
    }

    internal static FrameworkElement FavoriteIcons(ResolvedFavorite entry, double size, double width,
        IReadOnlyDictionary<string, Task<BitmapSource?>> images, Func<string, string> name, Action<string> launch)
    {
        images.TryGetValue(entry.PrimaryItemId, out var primary);
        var ids = entry.Bundle?.Mode == "paired" ? LayoutEditor.OrderedTools(entry.Bundle)
            .Where(id => id != entry.PrimaryItemId && entry.LiveMemberIds.Contains(id)).ToArray() : [];
        if (ids.Length == 0) return CreateAsyncIcon(primary, size);

        // Keep the two-row tool area inside the tile even on compact layouts.
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center, SnapsToDevicePixels = true };
        double mini = Math.Min(20, Math.Floor((size + 4) / 2));
        int columns = ids.Length > 2 ? 2 : 1;
        if (columns == 2) mini = Math.Clamp(Math.Floor((width - size - 7) / 2), 12, mini);
        double toolsWidth = columns * mini + (columns - 1) * 2;
        double gap = Math.Clamp(Math.Floor((width - size - toolsWidth - 1) / 2), 2, 5);
        double main = Math.Min(size, Math.Max(1, width - toolsWidth - 2 * gap - 1));
        row.Children.Add(CreateAsyncIcon(primary, main));
        row.Children.Add(new Border
        {
            Width = 1, Height = main * .8, Background = CardBorderBrush,
            Margin = new Thickness(gap, 0, gap, 0), VerticalAlignment = VerticalAlignment.Center
        });
        var column = new UniformGrid { Rows = Math.Min(2, ids.Length), Columns = columns,
            VerticalAlignment = VerticalAlignment.Center, Width = toolsWidth,
            Height = ids.Length == 1 ? mini : 2 * mini + 2 };
        int visible = ids.Length > 4 ? 3 : ids.Length;
        foreach (var id in ids.Take(visible))
        {
            images.TryGetValue(id, out var image);
            bool linked = entry.Bundle!.LaunchChain.Any(step => step.ItemId == id);
            var button = new Border
            {
                Child = CreateAsyncIcon(image, mini), ToolTip = name(id), Cursor = Cursors.Hand,
                Background = Brushes.Transparent, CornerRadius = new CornerRadius(4),
                Opacity = linked ? 1 : .55
            };
            button.MouseEnter += (_, _) => button.Background = TileHoverBg;
            button.MouseLeave += (_, _) => button.Background = Brushes.Transparent;
            button.MouseLeftButtonDown += (_, e) =>
            {
                e.Handled = true;
                if (e.ClickCount == 2) launch(id);
            };
            column.Children.Add(button);
        }
        if (visible < ids.Length)
        {
            var more = new ContextMenu();
            foreach (var id in ids.Skip(visible))
            {
                images.TryGetValue(id, out var image);
                var item = new MenuItem { Header = name(id), Icon = CreateAsyncIcon(image, 20) };
                item.Click += (_, _) => launch(id);
                more.Items.Add(item);
            }
            var overflow = new Border { Background = Brushes.Transparent, Cursor = Cursors.Hand,
                ToolTip = "更多配套工具", Child = new Viewbox { StretchDirection = StretchDirection.DownOnly,
                    Child = CreateIconLabel("+" + (ids.Length - visible), 11, 48, 1, true) } };
            overflow.MouseLeftButtonDown += (_, e) =>
            {
                e.Handled = true;
                more.PlacementTarget = overflow;
                more.Placement = PlacementMode.Bottom;
                more.IsOpen = true;
            };
            column.Children.Add(overflow);
        }
        row.Children.Add(column);
        return row;
    }

    internal static Grid CreateAsyncIcon(Task<BitmapSource?>? iconTask, double size)
    {
        var grid = new Grid { Width = size, Height = size };
        var image = new Image { Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        var fallback = new TextBlock
        {
            Text = "◇",
            FontSize = Math.Max(10, size * 0.52),
            Foreground = DynamicMutedInk(),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        grid.Children.Add(fallback);
        grid.Children.Add(image);

        if (iconTask is not null)
        {
            if (iconTask.IsCompletedSuccessfully && iconTask.Result is { } ready)
            {
                image.Source = ready;
                fallback.Visibility = Visibility.Hidden;
            }
            else
            {
                _ = PopulateAsync(iconTask, image, fallback);
            }
        }
        return grid;
    }

    private static async Task PopulateAsync(Task<BitmapSource?> task, Image image, UIElement fallback)
    {
        try
        {
            if (await task is { } bmp)
            {
                image.Source = bmp;
                fallback.Visibility = Visibility.Hidden;
            }
        }
        catch { }
    }

    internal static Border CreateSuiteThumbnail(IEnumerable<Task<BitmapSource?>?> memberTasks, double size)
    {
        double innerPad = Math.Max(2, Math.Floor(size * 0.08));
        double mini = Math.Max(10, Math.Floor((size - innerPad * 2 - 2) / 2));
        var grid = new UniformGrid { Rows = 2, Columns = 2 };
        foreach (var t in memberTasks.Take(4))
        {
            var icon = CreateAsyncIcon(t, mini);
            icon.Margin = new Thickness(0.5);
            grid.Children.Add(icon);
        }
        return new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(Math.Round(size * 0.22)),
            Background = Palette.IsLightGlass
                ? Freeze(new SolidColorBrush(Color.FromArgb(28, 18, 22, 30)))
                : SuitePlateBg,
            BorderBrush = Palette.IsLightGlass
                ? Freeze(new SolidColorBrush(Color.FromArgb(44, 18, 22, 30)))
                : SuitePlateRim,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(innerPad),
            Child = grid
        };
    }

    internal static TextBlock CreateIconLabel(string text, double fontSize, double maxWidth, int maxLines = 2, bool forCard = false)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontFamily = StageTextFont,
            FontSize = fontSize,
            Foreground = forCard ? DynamicPrimaryInk() : RailInkBrush(),
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = maxLines > 1 ? TextWrapping.Wrap : TextWrapping.NoWrap,
            MaxWidth = maxWidth,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            LineHeight = Math.Round(fontSize * 1.24),
            MaxHeight = Math.Round(fontSize * 1.24 * maxLines) + 1,
            Effect = forCard ? CardLabelShadow() : RailShadowEffect()
        };
        return tb;
    }

    internal static void AttachHoverLift(Border tile, Brush? normalBg = null, Brush? normalBorder = null)
    {
        var bg = normalBg ?? Brushes.Transparent;
        var rim = normalBorder ?? Brushes.Transparent;
        tile.Background = bg;
        tile.BorderBrush = rim;
        tile.BorderThickness = new Thickness(1);
        var shift = new TranslateTransform();
        tile.RenderTransform = shift;

        tile.MouseEnter += (_, _) =>
        {
            tile.Background = DynamicHoverBg();
            tile.BorderBrush = DynamicHoverRim();
            if (SystemParameters.ClientAreaAnimation)
            {
                shift.BeginAnimation(TranslateTransform.YProperty,
                    new DoubleAnimation(-1.5, TimeSpan.FromMilliseconds(140))
                    { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            }
        };
        tile.MouseLeave += (_, _) =>
        {
            tile.Background = bg;
            tile.BorderBrush = rim;
            if (SystemParameters.ClientAreaAnimation)
            {
                shift.BeginAnimation(TranslateTransform.YProperty,
                    new DoubleAnimation(0, TimeSpan.FromMilliseconds(160))
                    { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            }
            else
            {
                shift.Y = 0;
            }
        };
    }

    private static T Freeze<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}
