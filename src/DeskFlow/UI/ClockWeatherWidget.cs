using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using DeskFlow.Services;

namespace DeskFlow.UI;

/// <summary>
/// Completely transparent digital clock (HH:mm), optional date/weekday line, and centered
/// crisp vector weather indicator with city name + on-demand compact detail popup.
/// Zero outer card, zero borders, zero background on empty areas (P0-4).
/// </summary>
internal sealed class ClockWeatherWidget : StackPanel, IDisposable
{
    private static readonly CultureInfo ZhCulture = CultureInfo.GetCultureInfo("zh-CN");

    private readonly TextBlock clockText;
    private readonly TextBlock dateText;
    private readonly Border weatherPill;
    private readonly TextBlock cityText;
    private readonly Viewbox weatherIconBox;
    private readonly TextBlock weatherText;
    private readonly DispatcherTimer timer;
    private readonly Popup detailPopup;
    private readonly Border detailFrame;
    private readonly StackPanel detailBody;

    private string lastMinuteText = "";
    private string lastDateText = "";
    private WeatherSnapshot? lastSnapshot;
    private WeatherStateKind lastState = WeatherStateKind.Unconfigured;
    private bool hasConfiguredCity;
    private bool autoLocateEnabled;
    private bool showCityName = true;
    private bool showDate = true;
    private bool showWeekday = true;
    private bool allowDateLineByMetrics = true;
    private double currentIconSize = 22;
    private bool systemEventsHooked;

    internal event Action? PickCityRequested;
    internal event Action? RefreshRequested;
    internal event Action<bool>? AutoLocateToggled;

    internal string DisplayedClockText => clockText.Text;
    internal string DisplayedDateText => dateText.Visibility == Visibility.Visible ? dateText.Text : "";
    internal string DisplayedCityText => cityText.Visibility == Visibility.Visible ? cityText.Text : "";
    internal string DisplayedWeatherText => weatherText.Text;
    internal bool IsCityVisible => cityText.Visibility == Visibility.Visible;
    internal bool IsDateVisible => dateText.Visibility == Visibility.Visible;
    internal bool IsDetailOpen => detailPopup.IsOpen;
    internal Border WeatherPillElement => weatherPill;
    internal TextBlock ClockGrip => clockText;

    internal ClockWeatherWidget(bool startTimer = true)
    {
        Background = null; // Strict P0-4: transparent non-hit-testable container
        Orientation = Orientation.Vertical;
        HorizontalAlignment = HorizontalAlignment.Center;

        clockText = new TextBlock
        {
            FontFamily = TileVisuals.DisplayClockFont,
            FontWeight = FontWeight.FromOpenTypeWeight(350),
            FontSize = 100,
            Foreground = TileVisuals.ClockInkBrush(),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            Effect = TileVisuals.ClockShadowEffect(),
            IsHitTestVisible = false,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight
        };
        Typography.SetNumeralAlignment(clockText, FontNumeralAlignment.Tabular);
        Children.Add(clockText);

        dateText = new TextBlock
        {
            FontFamily = TileVisuals.StageTextFont,
            FontWeight = FontWeights.Normal,
            FontSize = 14.5,
            Foreground = TileVisuals.WeatherInkBrush(),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            Effect = TileVisuals.WeatherShadowEffect(),
            IsHitTestVisible = false,
            Margin = new Thickness(0, 1, 0, 1),
            Visibility = Visibility.Collapsed
        };
        Children.Add(dateText);

        cityText = new TextBlock
        {
            FontFamily = TileVisuals.StageTextFont,
            FontWeight = FontWeights.Medium,
            FontSize = 16,
            Foreground = TileVisuals.WeatherInkBrush(),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 0, 8, 0),
            Effect = TileVisuals.WeatherShadowEffect(),
            Visibility = Visibility.Collapsed
        };

        weatherIconBox = new Viewbox
        {
            Width = 22,
            Height = 22,
            Stretch = Stretch.Uniform,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0)
        };

        weatherText = new TextBlock
        {
            FontFamily = TileVisuals.StageTextFont,
            FontWeight = FontWeights.Normal,
            FontSize = 16,
            Foreground = TileVisuals.WeatherInkBrush(),
            VerticalAlignment = VerticalAlignment.Center,
            Effect = TileVisuals.WeatherShadowEffect()
        };

        // DockPanel with LastChildFill ensures weatherText & weatherIconBox NEVER truncate,
        // while cityText on the left truncates cleanly with ellipsis if the city name is very long.
        var row = new DockPanel
        {
            LastChildFill = true,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(weatherText, Dock.Right);
        DockPanel.SetDock(weatherIconBox, Dock.Right);
        row.Children.Add(weatherText);
        row.Children.Add(weatherIconBox);
        row.Children.Add(cityText);

        weatherPill = new Border
        {
            Child = row,
            HorizontalAlignment = HorizontalAlignment.Center,
            MinHeight = 30,
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(11, 4, 11, 4),
            Background = TileVisuals.HitSurface,
            Cursor = Cursors.Hand,
            MaxWidth = 380
        };
        weatherPill.MouseEnter += (_, _) => weatherPill.Background = TileVisuals.DynamicHoverBg();
        weatherPill.MouseLeave += (_, _) => weatherPill.Background = TileVisuals.HitSurface;
        weatherPill.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            if (lastSnapshot is not null)
                ToggleDetailsPopup();
            else
                PickCityRequested?.Invoke();
        };
        weatherPill.ContextMenuOpening += (_, _) => weatherPill.ContextMenu = BuildContextMenu();
        weatherPill.ContextMenu = BuildContextMenu();

        detailBody = new StackPanel();
        detailFrame = new Border
        {
            Child = detailBody,
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(14, 12, 14, 12),
            Margin = new Thickness(10),
            MinWidth = 236,
            MaxWidth = 316,
            Effect = new DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = 18,
                ShadowDepth = 5,
                Direction = 270,
                Opacity = 0.34
            }
        };
        detailPopup = new Popup
        {
            Child = detailFrame,
            Placement = PlacementMode.Bottom,
            PlacementTarget = weatherPill,
            VerticalOffset = 4,
            StaysOpen = false,
            AllowsTransparency = true,
            PopupAnimation = PopupAnimation.Fade
        };

        Children.Add(weatherPill);

        UpdateClock(DateTime.Now);
        RenderWeather(null, hasCity: false, cityName: "", autoLocate: false, state: WeatherStateKind.Unconfigured);

        timer = new DispatcherTimer(DispatcherPriority.Background);
        timer.Tick += (_, _) => SyncClock();
        if (startTimer)
        {
            IsVisibleChanged += OnClockVisibilityChanged;
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
            SystemEvents.TimeChanged += OnTimeChanged;
            systemEventsHooked = true;
        }
    }

    private void OnClockVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!IsVisible) { timer.Stop(); detailPopup.IsOpen = false; return; }
        SyncClock();
        timer.Start();
    }

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume)
            Dispatcher.InvokeAsync(SyncClock, DispatcherPriority.Background);
    }

    private void OnTimeChanged(object? sender, EventArgs e) =>
        Dispatcher.InvokeAsync(SyncClock, DispatcherPriority.Background);

    internal void SyncClock()
    {
        var now = DateTime.Now;
        UpdateClock(now);
        timer.Interval = TimeSpan.FromMilliseconds(Math.Max(250, 60030 - now.Second * 1000 - now.Millisecond));
    }

    internal void ApplyPalette()
    {
        clockText.Foreground = TileVisuals.ClockInkBrush();
        clockText.Effect = TileVisuals.ClockShadowEffect();
        var wInk = TileVisuals.WeatherInkBrush();
        var wShadow = TileVisuals.WeatherShadowEffect();
        dateText.Foreground = wInk;
        dateText.Effect = wShadow;
        cityText.Foreground = wInk;
        cityText.Effect = wShadow;
        weatherText.Foreground = wInk;
        weatherText.Effect = wShadow;
    }

    internal void ApplyMetrics(CenterStageMetrics m)
    {
        clockText.FontSize = m.ClockFontSize;
        clockText.LineHeight = Math.Ceiling(m.ClockFontSize * 1.06);
        allowDateLineByMetrics = m.EffectiveShowDateRow;
        dateText.FontSize = m.DateFontSize;
        dateText.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        dateText.LineHeight = Math.Ceiling(m.DateFontSize * 1.32);
        currentIconSize = m.WeatherIconSize;
        weatherIconBox.Width = m.WeatherIconSize;
        weatherIconBox.Height = m.WeatherIconSize;
        cityText.FontSize = m.WeatherFontSize;
        weatherText.FontSize = m.WeatherFontSize;
        weatherPill.MinHeight = Math.Max(28, Math.Ceiling(m.WeatherIconSize + 8));
        weatherPill.MaxWidth = Math.Max(180, m.Bounds.Width - 12);
        weatherPill.Padding = new Thickness(HorizontalAlignment == HorizontalAlignment.Left ? 0 : 11,4,11,4);
        weatherPill.Margin = new Thickness(0, m.ClockWeatherGap, 0, 0);
        UpdateDateVisibility();
    }

    internal void ApplyDisplayPreferences(bool showCity, bool showDateLine, bool showWeekdayText)
    {
        showCityName = showCity;
        showDate = showDateLine;
        showWeekday = showWeekdayText;
        UpdateClock(DateTime.Now, forceDateRefresh: true);
        RenderWeather(lastSnapshot, hasConfiguredCity, lastSnapshot?.CityName ?? "", autoLocateEnabled, lastState);
    }

    internal void UpdateClock(DateTime now, bool forceDateRefresh = false)
    {
        string formatted = now.ToString("HH:mm");
        if (formatted != lastMinuteText)
        {
            lastMinuteText = formatted;
            clockText.Text = formatted;
        }

        string dateFormatted = FormatDateLine(now, showDate, showWeekday);
        if (forceDateRefresh || dateFormatted != lastDateText)
        {
            lastDateText = dateFormatted;
            dateText.Text = dateFormatted;
        }
        UpdateDateVisibility();
    }

    private void UpdateDateVisibility()
    {
        bool visible = allowDateLineByMetrics && (showDate || showWeekday) && !string.IsNullOrEmpty(dateText.Text);
        dateText.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    }

    internal void ApplyLanguage()
    {
        UpdateClock(DateTime.Now, forceDateRefresh: true);
        RenderWeather(lastSnapshot, hasConfiguredCity, lastSnapshot?.CityName ?? "", autoLocateEnabled, lastState);
    }

    internal static string FormatDateLine(DateTime now, bool includeDate, bool includeWeekday)
    {
        var culture = I18n.CurrentCulture;
        string code = I18n.CurrentCode;
        if (includeDate && includeWeekday)
        {
            return code switch
            {
                "zh-CN" or "zh-TW" => now.ToString("M月d日 dddd", culture),
                "ja-JP" => now.ToString("M月d日 (ddd)", culture),
                "ko-KR" => now.ToString("M월 d일 dddd", culture),
                "en-US" => now.ToString("MMM d, dddd", culture),
                _ => now.ToString("ddd, d MMM", culture)
            };
        }
        if (includeDate)
        {
            return code switch
            {
                "zh-CN" or "zh-TW" or "ja-JP" => now.ToString("M月d日", culture),
                "ko-KR" => now.ToString("M월 d일", culture),
                "en-US" => now.ToString("MMM d", culture),
                _ => now.ToString("d MMM", culture)
            };
        }
        if (includeWeekday) return now.ToString("dddd", culture);
        return "";
    }

    internal void RenderWeather(
        WeatherSnapshot? snapshot,
        bool hasCity,
        string cityName,
        bool autoLocate,
        WeatherStateKind state = WeatherStateKind.Unconfigured)
    {
        lastSnapshot = snapshot;
        hasConfiguredCity = hasCity;
        autoLocateEnabled = autoLocate;
        lastState = snapshot is not null ? WeatherStateKind.Ready : state;

        if (snapshot is not null)
        {
            string displayCity = WeatherService.NormalizeCityDisplayName(snapshot.CityName, snapshot.Latitude, snapshot.Longitude);
            bool hasDisplayCity = showCityName && !string.IsNullOrWhiteSpace(displayCity);
            cityText.Text = displayCity;
            cityText.Visibility = hasDisplayCity ? Visibility.Visible : Visibility.Collapsed;

            weatherIconBox.Child = BuildVectorIcon(snapshot.IconKind);
            weatherText.Text = $"{snapshot.ConditionText} {Math.Round(snapshot.TemperatureC):0}°C";

            var localTime = snapshot.FetchedAtUtc.ToLocalTime().ToString("HH:mm");
            string freshness = snapshot.IsStale ? I18n.F("weather.cached_at", localTime) : I18n.F("weather.updated_at", localTime);
            weatherPill.ToolTip =
                $"{displayCity}  {snapshot.ConditionText} {Math.Round(snapshot.TemperatureC):0}°C\n" +
                $"{I18n.T("weather.feels_like")} {Math.Round(snapshot.ApparentC):0}°C  ·  {I18n.T("weather.humidity")} {snapshot.HumidityPercent}%  ·  {I18n.T("weather.wind")} {Math.Round(snapshot.WindKmh):0} km/h\n" +
                freshness;

            if (detailPopup.IsOpen) PopulateDetailPopup(snapshot);
        }
        else if (state == WeatherStateKind.Loading && (hasCity || autoLocate))
        {
            bool showLoadingCity = showCityName && !string.IsNullOrWhiteSpace(cityName);
            cityText.Text = showLoadingCity ? cityName : "";
            cityText.Visibility = showLoadingCity ? Visibility.Visible : Visibility.Collapsed;
            weatherIconBox.Child = BuildVectorIcon(WeatherIconKind.Cloudy);
            weatherText.Text = showLoadingCity ? "--°C" : I18n.T("weather.locating");
            weatherPill.ToolTip = autoLocate
                ? I18n.T("weather.tip_loading_auto")
                : I18n.T("weather.tip_loading");
            detailPopup.IsOpen = false;
        }
        else if (state == WeatherStateKind.Failed)
        {
            cityText.Text = "";
            cityText.Visibility = Visibility.Collapsed;
            weatherIconBox.Child = BuildVectorIcon(WeatherIconKind.PartlyCloudyDay);
            weatherText.Text = I18n.T("weather.choose_city");
            weatherPill.ToolTip = autoLocate
                ? I18n.T("weather.tip_failed_auto")
                : I18n.T("weather.tip_failed");
            detailPopup.IsOpen = false;
        }
        else
        {
            cityText.Text = "";
            cityText.Visibility = Visibility.Collapsed;
            weatherIconBox.Child = BuildVectorIcon(WeatherIconKind.PartlyCloudyDay);
            weatherText.Text = I18n.T("weather.choose_city");
            weatherPill.ToolTip = I18n.T("weather.tip_click_choose");
            detailPopup.IsOpen = false;
        }
    }

    internal void ToggleDetailsPopup()
    {
        if (lastSnapshot is null) { detailPopup.IsOpen = false; return; }
        if (detailPopup.IsOpen) { detailPopup.IsOpen = false; return; }
        PopulateDetailPopup(lastSnapshot);
        detailPopup.IsOpen = true;
    }

    private void PopulateDetailPopup(WeatherSnapshot snapshot)
    {
        detailFrame.Background = SurfaceKit.Surface;
        detailFrame.BorderBrush = SurfaceKit.Edge;
        detailBody.Children.Clear();

        string displayCity = WeatherService.NormalizeCityDisplayName(snapshot.CityName, snapshot.Latitude, snapshot.Longitude);
        var headerDock = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var tempLabel = new TextBlock
        {
            Text = $"{Math.Round(snapshot.TemperatureC):0}°C",
            FontFamily = TileVisuals.StageTextFont,
            FontSize = 20,
            FontWeight = FontWeights.SemiBold,
            Foreground = SurfaceKit.Ink,
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(tempLabel, Dock.Right);
        headerDock.Children.Add(tempLabel);

        var titleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        titleStack.Children.Add(new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(displayCity) ? I18n.T("weather.current_location") : displayCity,
            FontFamily = TileVisuals.StageTextFont,
            FontSize = 14.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = SurfaceKit.Ink,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        titleStack.Children.Add(new TextBlock
        {
            Text = snapshot.ConditionText,
            FontFamily = TileVisuals.StageTextFont,
            FontSize = 12,
            Foreground = SurfaceKit.Muted,
            Margin = new Thickness(0, 1, 0, 0)
        });
        headerDock.Children.Add(titleStack);
        detailBody.Children.Add(headerDock);

        var metricsGrid = new UniformGrid { Columns = 3, Margin = new Thickness(0, 2, 0, 8) };
        metricsGrid.Children.Add(BuildMetricCell(I18n.T("weather.feels_like"), $"{Math.Round(snapshot.ApparentC):0}°C"));
        metricsGrid.Children.Add(BuildMetricCell(I18n.T("weather.humidity"), $"{snapshot.HumidityPercent}%"));
        metricsGrid.Children.Add(BuildMetricCell(I18n.T("weather.wind"), $"{Math.Round(snapshot.WindKmh):0} km/h"));
        detailBody.Children.Add(metricsGrid);

        detailBody.Children.Add(new Border
        {
            Height = 1,
            Background = SurfaceKit.Divider,
            Margin = new Thickness(0, 0, 0, 7)
        });

        var localTime = snapshot.FetchedAtUtc.ToLocalTime().ToString("HH:mm");
        string statusLine = snapshot.IsStale
            ? I18n.F("weather.cached_data_at", localTime)
            : I18n.F("weather.updated_at", localTime);
        if (autoLocateEnabled) statusLine += " · " + I18n.T("weather.windows_location_tag");
        detailBody.Children.Add(new TextBlock
        {
            Text = statusLine,
            FontFamily = TileVisuals.StageTextFont,
            FontSize = 11,
            Foreground = SurfaceKit.Muted,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 9)
        });

        var actions = new UniformGrid { Columns = 2 };
        var switchBtn = SurfaceKit.Button(I18n.T("weather.switch_city"), () =>
        {
            detailPopup.IsOpen = false;
            PickCityRequested?.Invoke();
        });
        switchBtn.HorizontalContentAlignment = HorizontalAlignment.Center;
        switchBtn.Padding = new Thickness(8, 5, 8, 5);
        var refreshBtn = SurfaceKit.Button(I18n.T("app.refresh"), () =>
        {
            detailPopup.IsOpen = false;
            RefreshRequested?.Invoke();
        });
        refreshBtn.HorizontalContentAlignment = HorizontalAlignment.Center;
        refreshBtn.Padding = new Thickness(8, 5, 8, 5);
        actions.Children.Add(switchBtn);
        actions.Children.Add(refreshBtn);
        detailBody.Children.Add(actions);
    }

    private static StackPanel BuildMetricCell(string label, string value)
    {
        var cell = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        cell.Children.Add(new TextBlock
        {
            Text = label,
            FontFamily = TileVisuals.StageTextFont,
            FontSize = 11,
            Foreground = SurfaceKit.Muted,
            HorizontalAlignment = HorizontalAlignment.Center
        });
        cell.Children.Add(new TextBlock
        {
            Text = value,
            FontFamily = TileVisuals.StageTextFont,
            FontSize = 13,
            FontWeight = FontWeights.Medium,
            Foreground = SurfaceKit.Ink,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 2, 0, 0)
        });
        return cell;
    }

    private ContextMenu BuildContextMenu()
    {
        var menu = new ContextMenu();
        var city = new MenuItem { Header = I18n.T("weather.switch_city_menu") };
        city.Click += (_, _) => PickCityRequested?.Invoke();
        menu.Items.Add(city);

        var refresh = new MenuItem { Header = I18n.T("weather.refresh_weather"), IsEnabled = hasConfiguredCity || autoLocateEnabled };
        refresh.Click += (_, _) => RefreshRequested?.Invoke();
        menu.Items.Add(refresh);

        menu.Items.Add(new Separator());

        var auto = new MenuItem { Header = I18n.T("settings.auto_locate"), IsCheckable = true, IsChecked = autoLocateEnabled };
        auto.Click += (_, _) => AutoLocateToggled?.Invoke(auto.IsChecked);
        menu.Items.Add(auto);

        return menu;
    }

    internal static Canvas BuildVectorIcon(WeatherIconKind kind)
    {
        var canvas = new Canvas { Width = 24, Height = 24 };
        var white = new SolidColorBrush(Color.FromArgb(245, 255, 255, 255));
        var softWhite = new SolidColorBrush(Color.FromArgb(215, 238, 244, 255));
        var warmSun = new SolidColorBrush(Color.FromRgb(255, 214, 102));
        var rainBlue = new SolidColorBrush(Color.FromRgb(138, 206, 255));
        var boltGold = new SolidColorBrush(Color.FromRgb(255, 218, 92));

        void AddPath(string geom, Brush? fill = null, Brush? stroke = null, double thickness = 1.8)
        {
            canvas.Children.Add(new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(geom),
                Fill = fill,
                Stroke = stroke,
                StrokeThickness = thickness,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round
            });
        }

        switch (kind)
        {
            case WeatherIconKind.ClearDay:
                AddPath("M12,7 A5,5 0 1,0 12,17 A5,5 0 1,0 12,7 Z", fill: warmSun);
                AddPath("M12,2 V4.2 M12,19.8 V22 M2,12 H4.2 M19.8,12 H22 M4.9,4.9 L6.5,6.5 M17.5,17.5 L19.1,19.1 M19.1,4.9 L17.5,6.5 M6.5,17.5 L4.9,19.1", stroke: warmSun, thickness: 1.7);
                break;

            case WeatherIconKind.ClearNight:
                AddPath("M18.8,14.8 A6.8,6.8 0 0,1 9.2,5.2 A7.2,7.2 0 1,0 18.8,14.8 Z", fill: softWhite);
                break;

            case WeatherIconKind.PartlyCloudyDay:
                AddPath("M9.2,6.2 A3.6,3.6 0 1,0 9.2,13.4 A3.6,3.6 0 1,0 9.2,6.2 Z", fill: warmSun);
                AddPath("M9.2,2.5 V4 M3.8,9.8 H5.2 M5.2,5.6 L6.3,6.7 M13.2,5.6 L12.1,6.7", stroke: warmSun, thickness: 1.5);
                AddPath("M7.2,18.6 H18.2 A3.4,3.4 0 0,0 18.5,11.9 A4.7,4.7 0 0,0 9.5,10.6 A3.6,3.6 0 0,0 7.2,18.6 Z", fill: white);
                break;

            case WeatherIconKind.PartlyCloudyNight:
                AddPath("M11.6,8.4 A4.2,4.2 0 0,1 7.2,3.4 A4.6,4.6 0 1,0 11.6,8.4 Z", fill: softWhite);
                AddPath("M7.4,18.8 H18.2 A3.3,3.3 0 0,0 18.4,12.3 A4.5,4.5 0 0,0 9.8,11.1 A3.5,3.5 0 0,0 7.4,18.8 Z", fill: white);
                break;

            case WeatherIconKind.Cloudy:
                AddPath("M6.5,18.2 H18.0 A3.8,3.8 0 0,0 18.3,10.7 A5.3,5.3 0 0,0 8.1,9.3 A4.1,4.1 0 0,0 6.5,18.2 Z", fill: softWhite);
                break;

            case WeatherIconKind.Fog:
                AddPath("M6.5,13.2 H18.2 A3.2,3.2 0 0,0 18.4,7.0 A4.7,4.7 0 0,0 9.4,5.8 A3.4,3.4 0 0,0 6.5,13.2 Z", fill: softWhite);
                AddPath("M4.5,16.5 H19.5 M6.5,19.8 H17.5", stroke: white, thickness: 1.7);
                break;

            case WeatherIconKind.Rain:
                AddPath("M6.4,14.5 H18.0 A3.4,3.4 0 0,0 18.2,7.8 A4.8,4.8 0 0,0 9.0,6.6 A3.6,3.6 0 0,0 6.4,14.5 Z", fill: softWhite);
                AddPath("M8.4,17.2 L7.2,20.4 M12.4,17.2 L11.2,20.4 M16.4,17.2 L15.2,20.4", stroke: rainBlue, thickness: 1.8);
                break;

            case WeatherIconKind.Snow:
                AddPath("M6.4,14.2 H18.0 A3.4,3.4 0 0,0 18.2,7.6 A4.8,4.8 0 0,0 9.0,6.4 A3.6,3.6 0 0,0 6.4,14.2 Z", fill: softWhite);
                AddPath("M8.2,17.6 A1,1 0 1,0 8.2,19.6 A1,1 0 1,0 8.2,17.6 Z M12.2,18.6 A1,1 0 1,0 12.2,20.6 A1,1 0 1,0 12.2,18.6 Z M16.2,17.6 A1,1 0 1,0 16.2,19.6 A1,1 0 1,0 16.2,17.6 Z", fill: white);
                break;

            case WeatherIconKind.Thunder:
                AddPath("M6.2,14.2 H18.0 A3.4,3.4 0 0,0 18.2,7.6 A4.8,4.8 0 0,0 9.0,6.4 A3.6,3.6 0 0,0 6.2,14.2 Z", fill: softWhite);
                AddPath("M12.8,14.2 L10.0,18.4 H12.4 L11.2,22.0 L15.0,17.2 H12.5 Z", fill: boltGold);
                break;

            default:
                AddPath("M6.5,17.8 H18.0 A3.6,3.6 0 0,0 18.2,10.6 A5.1,5.1 0 0,0 8.3,9.3 A3.9,3.9 0 0,0 6.5,17.8 Z", fill: softWhite);
                break;
        }

        return canvas;
    }

    public void Dispose()
    {
        IsVisibleChanged -= OnClockVisibilityChanged;
        if (systemEventsHooked)
        {
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            SystemEvents.TimeChanged -= OnTimeChanged;
            systemEventsHooked = false;
        }
        detailPopup.IsOpen = false;
        timer.Stop();
    }
}
