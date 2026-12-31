using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using DeskFlow.Services;
using static DeskFlow.UI.SurfaceKit;

namespace DeskFlow.UI;

internal sealed class TranslationConfigWindow : Flyout
{
    private const string EyeOpenPath =
        "M2,12 C4.8,7.2 8.2,5 12,5 C15.8,5 19.2,7.2 22,12 C19.2,16.8 15.8,19 12,19 C8.2,19 4.8,16.8 2,12 Z M12,9 A3,3 0 1 0 12,15 A3,3 0 1 0 12,9 Z";

    private const string EyeOffPath =
        "M3,3 L21,21 M10.6,5.2 C11.1,5.1 11.5,5 12,5 C15.8,5 19.2,7.2 22,12 C21.1,13.5 20,14.8 18.8,15.8 M14.8,18.4 C13.9,18.8 13,19 12,19 C8.2,19 4.8,16.8 2,12 C3.1,10.1 4.5,8.5 6.1,7.3 M9.9,9.9 A3,3 0 0 0 14.1,14.1";

    private sealed record ProviderItem(TranslationProviderKind Kind, string Label);
    private sealed record TargetLangItem(string Code, string Label);

    private readonly TranslationSettingsData settings;
    private readonly ComboBox providerBox;
    private readonly ComboBox targetLangBox;
    private readonly TextBlock baseUrlLabel;
    private readonly TextBox baseUrlBox;
    private readonly TextBlock modelLabel;
    private readonly TextBox modelBox;
    private readonly TextBlock apiKeyLabel;
    private readonly Grid apiKeyRow;
    private readonly PasswordBox apiKeyBox;
    private readonly TextBox apiKeyPlainBox;
    private readonly Button toggleKeyBtn;
    private readonly TextBlock keyHintText;
    private readonly TextBlock modeHintText;
    private readonly TextBlock statusText;
    private readonly Button testBtn;
    private readonly Button deleteBtn;
    private readonly Button saveBtn;
    private readonly Button saveEnableBtn;
    private bool isApiKeyVisible;
    private CancellationTokenSource? testCts;

    internal bool Changed { get; private set; }
    internal bool ActivatedNow { get; private set; }

    internal TranslationConfigWindow(TranslationProviderKind? initialProvider = null)
        : base(500, I18n.T("trans.dialog.title"))
    {
        settings = TranslationConfigStore.Load();
        Heading(I18n.T("trans.dialog.title"));

        // Provider row
        var providerItems = TranslationProviderCatalog.All
            .Select(s => new ProviderItem(s.Kind, TranslationProviderCatalog.DisplayName(s.Kind)))
            .ToList();
        providerBox = new ComboBox
        {
            ItemsSource = providerItems,
            DisplayMemberPath = nameof(ProviderItem.Label),
            SelectedValuePath = nameof(ProviderItem.Kind),
            Margin = new Thickness(0, 4, 0, 10),
            Height = 32
        };

        // Target language row
        var targetItems = new List<TargetLangItem>
        {
            new(I18n.AutoCode, I18n.F("trans.follow_app_lang", I18n.CurrentLanguage.NativeName))
        };
        foreach (var lang in I18n.SupportedLanguages)
            targetItems.Add(new TargetLangItem(lang.Code, lang.NativeName));
        targetLangBox = new ComboBox
        {
            ItemsSource = targetItems,
            DisplayMemberPath = nameof(TargetLangItem.Label),
            SelectedValuePath = nameof(TargetLangItem.Code),
            SelectedValue = I18n.NormalizeExactCode(settings.TargetLanguage) ?? I18n.AutoCode,
            Margin = new Thickness(0, 4, 0, 10),
            Height = 32
        };

        var topGrid = new Grid { Margin = new Thickness(0, 2, 0, 4) };
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var leftCol = new StackPanel();
        leftCol.Children.Add(Text(I18n.T("trans.dialog.provider"), 12.5, Muted));
        leftCol.Children.Add(providerBox);
        Grid.SetColumn(leftCol, 0);

        var rightCol = new StackPanel();
        rightCol.Children.Add(Text(I18n.T("trans.dialog.target"), 12.5, Muted));
        rightCol.Children.Add(targetLangBox);
        Grid.SetColumn(rightCol, 2);

        topGrid.Children.Add(leftCol);
        topGrid.Children.Add(rightCol);
        Panel.Children.Add(topGrid);

        // Base URL
        baseUrlLabel = Text(I18n.T("trans.dialog.base_url"), 12.5, Muted);
        baseUrlBox = Input();
        baseUrlBox.Margin = new Thickness(0, 4, 0, 10);
        Panel.Children.Add(baseUrlLabel);
        Panel.Children.Add(baseUrlBox);

        // Model Name
        modelLabel = Text(I18n.T("trans.dialog.model"), 12.5, Muted);
        modelBox = Input();
        modelBox.Margin = new Thickness(0, 4, 0, 10);
        Panel.Children.Add(modelLabel);
        Panel.Children.Add(modelBox);

        // API Key (DPAPI encrypted)
        apiKeyLabel = Text(I18n.T("trans.dialog.api_key"), 12.5, Muted);
        apiKeyBox = new PasswordBox
        {
            BorderThickness = new Thickness(1),
            BorderBrush = Edge,
            Background = Over,
            Foreground = Ink,
            CaretBrush = Ink,
            VerticalContentAlignment = VerticalAlignment.Center,
            Padding = new Thickness(10, 7, 10, 7),
            FontSize = 13.5,
            MaxLength = 512
        };
        apiKeyPlainBox = Input();
        apiKeyPlainBox.MaxLength = 512;
        apiKeyPlainBox.Visibility = Visibility.Collapsed;

        toggleKeyBtn = new Button
        {
            Style = (Style)Application.Current.FindResource("SoftButton"),
            Background = Over,
            BorderBrush = Edge,
            BorderThickness = new Thickness(1),
            Width = 36,
            Padding = new Thickness(0),
            Margin = new Thickness(6, 0, 0, 0),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Stretch
        };
        toggleKeyBtn.Click += (_, _) => SetApiKeyVisible(!isApiKeyVisible, focusInput: true);
        UpdateKeyVisibilityButton();

        apiKeyRow = new Grid { Margin = new Thickness(0, 4, 0, 4) };
        apiKeyRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        apiKeyRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(apiKeyBox, 0);
        Grid.SetColumn(apiKeyPlainBox, 0);
        Grid.SetColumn(toggleKeyBtn, 1);
        apiKeyRow.Children.Add(apiKeyBox);
        apiKeyRow.Children.Add(apiKeyPlainBox);
        apiKeyRow.Children.Add(toggleKeyBtn);

        keyHintText = Text("", 11.5, Muted);
        keyHintText.TextWrapping = TextWrapping.Wrap;
        keyHintText.Margin = new Thickness(0, 0, 0, 10);
        Panel.Children.Add(apiKeyLabel);
        Panel.Children.Add(apiKeyRow);
        Panel.Children.Add(keyHintText);

        // Hint card (Local LibreTranslate model requirement OR Cloud DPAPI/privacy notice)
        modeHintText = Text("", 12, Muted);
        modeHintText.TextWrapping = TextWrapping.Wrap;
        Panel.Children.Add(new Border
        {
            Background = SurfaceElevated,
            BorderBrush = Divider,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 9, 12, 9),
            Margin = new Thickness(0, 0, 0, 10),
            Child = modeHintText
        });

        // Inline test/action status text
        statusText = Text("", 12, HighlightBlue);
        statusText.TextWrapping = TextWrapping.Wrap;
        statusText.Margin = new Thickness(0, 0, 0, 10);
        statusText.Visibility = Visibility.Collapsed;
        Panel.Children.Add(statusText);

        // Action bar
        testBtn = Button(I18n.T("trans.dialog.test"), () => _ = TestConnectionAsync());
        deleteBtn = Button(I18n.T("trans.dialog.delete"), DeleteCurrentProfile);
        deleteBtn.Margin = new Thickness(8, 0, 0, 0);

        var cancelBtn = Button(I18n.T("app.cancel"), Close);
        cancelBtn.IsCancel = true;
        saveBtn = Button(I18n.T("trans.dialog.save"), () => SaveAndClose(enableNow: false));
        saveBtn.Margin = new Thickness(8, 0, 0, 0);
        saveEnableBtn = Button(I18n.T("trans.dialog.save_enable"), () => SaveAndClose(enableNow: true), primary: true);
        saveEnableBtn.Margin = new Thickness(8, 0, 0, 0);

        var leftActions = Row(testBtn, deleteBtn);
        var rightActions = Row(cancelBtn, saveBtn, saveEnableBtn);
        var footer = Line(leftActions, rightActions);
        footer.Margin = new Thickness(0, 6, 0, 0);
        Panel.Children.Add(footer);

        var startKind = initialProvider is { } p && p != TranslationProviderKind.None
            ? p
            : (settings.ActiveKind != TranslationProviderKind.None ? settings.ActiveKind : TranslationProviderKind.DeepSeek);

        providerBox.SelectionChanged += (_, _) => LoadSelectedProviderFields();
        providerBox.SelectedValue = startKind;
        LoadSelectedProviderFields();

        Closed += (_, _) =>
        {
            testCts?.Cancel();
            testCts?.Dispose();
            ClearApiKeyInput();
        };
    }

    private TranslationProviderKind SelectedKind =>
        providerBox.SelectedValue is TranslationProviderKind k ? k : TranslationProviderKind.DeepSeek;

    private string SelectedTargetCode =>
        targetLangBox.SelectedValue as string ?? I18n.AutoCode;

    private string CurrentApiKeyInput =>
        isApiKeyVisible ? apiKeyPlainBox.Text : apiKeyBox.Password;

    private void UpdateKeyVisibilityButton()
    {
        string label = I18n.T(isApiKeyVisible ? "trans.dialog.hide_key" : "trans.dialog.show_key");
        toggleKeyBtn.Content = VectorIcon(isApiKeyVisible ? EyeOffPath : EyeOpenPath, 15, Muted, 1.75);
        toggleKeyBtn.ToolTip = label;
        AutomationProperties.SetName(toggleKeyBtn, label);
    }

    private void SetApiKeyVisible(bool visible, bool focusInput)
    {
        if (isApiKeyVisible == visible)
            return;

        isApiKeyVisible = visible;
        if (visible)
        {
            apiKeyPlainBox.Text = apiKeyBox.Password;
            apiKeyBox.Visibility = Visibility.Collapsed;
            apiKeyPlainBox.Visibility = Visibility.Visible;
            if (focusInput)
            {
                apiKeyPlainBox.Focus();
                apiKeyPlainBox.CaretIndex = apiKeyPlainBox.Text.Length;
            }
        }
        else
        {
            apiKeyBox.Password = apiKeyPlainBox.Text;
            apiKeyPlainBox.Clear();
            apiKeyPlainBox.Visibility = Visibility.Collapsed;
            apiKeyBox.Visibility = Visibility.Visible;
            if (focusInput)
                apiKeyBox.Focus();
        }
        UpdateKeyVisibilityButton();
    }

    private void ClearApiKeyInput()
    {
        apiKeyBox.Clear();
        apiKeyPlainBox.Clear();
        SetApiKeyVisible(false, focusInput: false);
    }

    private void LoadSelectedProviderFields()
    {
        var kind = SelectedKind;
        var spec = TranslationProviderCatalog.Get(kind);
        var saved = settings.GetProfile(kind);
        bool isLocal = kind == TranslationProviderKind.LocalLibreTranslate;

        baseUrlBox.Text = !string.IsNullOrWhiteSpace(saved?.BaseUrl) ? saved.BaseUrl : spec.DefaultBaseUrl;
        baseUrlBox.IsReadOnly = !spec.EditableBaseUrl;
        baseUrlBox.Opacity = spec.EditableBaseUrl ? 1.0 : 0.72;

        modelLabel.Visibility = spec.SupportsModel ? Visibility.Visible : Visibility.Collapsed;
        modelBox.Visibility = spec.SupportsModel ? Visibility.Visible : Visibility.Collapsed;
        modelBox.Text = !string.IsNullOrWhiteSpace(saved?.Model) ? saved.Model : spec.DefaultModel;

        apiKeyLabel.Visibility = isLocal ? Visibility.Collapsed : Visibility.Visible;
        apiKeyRow.Visibility = isLocal ? Visibility.Collapsed : Visibility.Visible;
        keyHintText.Visibility = isLocal ? Visibility.Collapsed : Visibility.Visible;
        ClearApiKeyInput();

        if (!isLocal)
        {
            bool hasSavedKey = settings.HasSavedKey(kind);
            keyHintText.Text = hasSavedKey
                ? I18n.T("trans.dialog.key_saved_hint")
                : (kind == TranslationProviderKind.CustomOpenAi ? I18n.T("trans.dialog.key_optional_local") : "");
        }

        modeHintText.Text = isLocal
            ? I18n.T("trans.dialog.local_hint")
            : I18n.T("trans.dialog.cloud_hint");

        deleteBtn.IsEnabled = settings.GetProfile(kind) is not null;
        SetStatus("", isError: false);
    }

    private void SetStatus(string message, bool isError)
    {
        statusText.Text = message;
        statusText.Foreground = isError ? ColorBrush("#FFE06C75") : HighlightBlue;
        statusText.Visibility = string.IsNullOrWhiteSpace(message) ? Visibility.Collapsed : Visibility.Visible;
    }

    private async Task TestConnectionAsync()
    {
        testCts?.Cancel();
        testCts?.Dispose();
        var cancelCts = new CancellationTokenSource();
        testCts = cancelCts;
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancelCts.Token);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(25));
        var ct = timeoutCts.Token;

        var kind = SelectedKind;
        string targetLang = I18n.GetLanguageInfo(SelectedTargetCode).Code;
        testBtn.IsEnabled = false;
        SetStatus(I18n.T("trans.dialog.testing"), isError: false);

        try
        {
            if (kind == TranslationProviderKind.LocalLibreTranslate)
            {
                var check = await Lyrics.TestLocalLibreTranslateAsync(baseUrlBox.Text, targetLang, ct);
                if (check.HasTargetLanguage)
                    SetStatus(I18n.F("trans.dialog.test_local_ok", check.InstalledCount), isError: false);
                else
                    SetStatus(I18n.F("trans.dialog.test_local_no_model", I18n.GetLanguageInfo(targetLang).NativeName), isError: true);
            }
            else
            {
                string key = TranslationProviderCatalog.NormalizeAndValidateApiKey(CurrentApiKeyInput, allowEmpty: true);
                if (key.Length == 0)
                    key = TranslationConfigStore.DecryptApiKey(settings, kind);
                var service = new CloudTranslation(kind, baseUrlBox.Text, modelBox.Text, key, targetLang);
                string sample = await service.TestConnectionAsync(ct);
                SetStatus(I18n.F("trans.dialog.test_ok", sample), isError: false);
            }
        }
        catch (Exception ex)
        {
            if (cancelCts.IsCancellationRequested) return;
            SetStatus(CloudTranslation.DescribeError(ex, kind == TranslationProviderKind.LocalLibreTranslate, baseUrlBox.Text), isError: true);
        }
        finally
        {
            if (ReferenceEquals(testCts, cancelCts))
                testBtn.IsEnabled = true;
        }
    }

    private void DeleteCurrentProfile()
    {
        var kind = SelectedKind;
        string name = TranslationProviderCatalog.DisplayName(kind);
        if (MessageBox.Show(this, I18n.F("trans.dialog.delete_confirm", name),
                I18n.T("app.title"), MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        TranslationConfigStore.DeleteProfile(settings, kind);
        Changed = true;
        LoadSelectedProviderFields();
        SetStatus(I18n.F("trans.dialog.deleted", name), isError: false);
    }

    private void SaveAndClose(bool enableNow)
    {
        var kind = SelectedKind;
        try
        {
            if (enableNow && TranslationProviderCatalog.IsOnline(kind) && !settings.OnlinePrivacyAccepted)
            {
                string name = TranslationProviderCatalog.DisplayName(kind);
                if (MessageBox.Show(this, I18n.F("trans.dialog.privacy_prompt", name),
                        I18n.T("trans.dialog.privacy_title"), MessageBoxButton.YesNo, MessageBoxImage.Information, MessageBoxResult.No) != MessageBoxResult.Yes)
                    return;
                settings.OnlinePrivacyAccepted = true;
            }

            settings.TargetLanguage = SelectedTargetCode;
            TranslationConfigStore.UpsertProfile(settings, kind, baseUrlBox.Text, modelBox.Text, CurrentApiKeyInput);
            if (enableNow)
                settings.ActiveProvider = kind.ToString();
            TranslationConfigStore.Save(settings);
            ClearApiKeyInput();
            Changed = true;
            ActivatedNow = enableNow;
            DialogResult = true;
            Close();
        }
        catch (Exception ex)
        {
            SetStatus(ex.Message, isError: true);
        }
    }
}