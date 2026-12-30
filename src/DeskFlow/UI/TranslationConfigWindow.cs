using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DeskFlow.Services;
using static DeskFlow.UI.SurfaceKit;

namespace DeskFlow.UI;

internal sealed class TranslationConfigWindow : Flyout
{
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
    private readonly PasswordBox apiKeyBox;
    private readonly TextBlock keyHintText;
    private readonly TextBlock modeHintText;
    private readonly TextBlock statusText;
    private readonly Button testBtn;
    private readonly Button deleteBtn;
    private readonly Button saveBtn;
    private readonly Button saveEnableBtn;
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
            Padding = new Thickness(10, 7, 10, 7),
            FontSize = 13.5,
            MaxLength = 512,
            Margin = new Thickness(0, 4, 0, 4)
        };
        keyHintText = Text("", 11.5, Muted);
        keyHintText.TextWrapping = TextWrapping.Wrap;
        keyHintText.Margin = new Thickness(0, 0, 0, 10);
        Panel.Children.Add(apiKeyLabel);
        Panel.Children.Add(apiKeyBox);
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
            apiKeyBox.Clear();
        };
    }

    private TranslationProviderKind SelectedKind =>
        providerBox.SelectedValue is TranslationProviderKind k ? k : TranslationProviderKind.DeepSeek;

    private string SelectedTargetCode =>
        targetLangBox.SelectedValue as string ?? I18n.AutoCode;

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
        apiKeyBox.Visibility = isLocal ? Visibility.Collapsed : Visibility.Visible;
        keyHintText.Visibility = isLocal ? Visibility.Collapsed : Visibility.Visible;
        apiKeyBox.Clear();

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
                string key = apiKeyBox.Password.Trim();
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
            TranslationConfigStore.UpsertProfile(settings, kind, baseUrlBox.Text, modelBox.Text, apiKeyBox.Password);
            if (enableNow)
                settings.ActiveProvider = kind.ToString();
            TranslationConfigStore.Save(settings);
            apiKeyBox.Clear();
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