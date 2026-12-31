using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Unifus.Core.Models;
using Unifus_App.Services;

namespace Unifus_App.Dialogs;

public sealed partial class SettingsDialog : ContentDialog
{
    private readonly AppSettingsService _settings;
    private bool _initializing = true;

    public SettingsDialog(AppSettingsService settings)
    {
        _settings = settings;
        InitializeComponent();
        LoadValues();
        ApplyLocalizedText();
        UpdateTypographyPreview();
        _initializing = false;
    }

    private void LoadValues()
    {
        _settings.Current.NormalizeTypography();

        LanguageCombo.SelectedIndex = _settings.Current.Language == AppLanguage.Khmer ? 0 : 1;
        AppThemeCombo.SelectedIndex = _settings.Current.ThemeMode switch
        {
            AppThemeMode.System => 0,
            AppThemeMode.Dark => 1,
            AppThemeMode.Light => 2,
            _ => 0
        };

        SetComboTextOrSelection(PrimaryFontCombo, _settings.Current.PrimaryFont);
        SetComboTextOrSelection(KhmerFontCombo, _settings.Current.KhmerFont);
        FontSizeBox.Value = _settings.Current.FontSize;
        LineHeightBox.Value = _settings.Current.LineHeightMultiplier;

        HintsBarToggle.IsOn = _settings.Current.ShowShortcutHintsBar;
        ListUsbHddToggle.IsOn = _settings.Current.ListUsbHardDrives;
        DefaultSchemeCombo.SelectedIndex = _settings.Current.DefaultPartitionScheme switch
        {
            PartitionScheme.Gpt => 0,
            PartitionScheme.Mbr => 1,
            _ => 2
        };
        DefaultWin11BypassToggle.IsOn = _settings.Current.EnableWin11BypassByDefault;
        DefaultVerifyRawToggle.IsOn = _settings.Current.VerifyRawWritesByDefault;
    }

    private static void SetComboTextOrSelection(ComboBox combo, string value)
    {
        for (int i = 0; i < combo.Items.Count; i++)
        {
            if (combo.Items[i] is ComboBoxItem item &&
                string.Equals(item.Content?.ToString(), value, StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedIndex = i;
                combo.Text = value;
                return;
            }
        }
        combo.SelectedIndex = -1;
        combo.Text = value;
    }

    private static string ReadComboText(ComboBox combo, string fallback)
    {
        if (!string.IsNullOrWhiteSpace(combo.Text)) return combo.Text.Trim();
        if (combo.SelectedItem is ComboBoxItem item && !string.IsNullOrWhiteSpace(item.Content?.ToString()))
            return item.Content.ToString()!.Trim();
        return fallback;
    }

    private void ApplyLocalizedText()
    {
        var lang = LanguageCombo.SelectedIndex == 0 ? AppLanguage.Khmer : AppLanguage.English;
        DialogTitleText.Text = LocalizationService.Get("Settings", lang);
        PrimaryButtonText = LocalizationService.Get("Apply", lang);
        CloseButtonText = LocalizationService.Get("Cancel", lang);
        TabAppearanceItem.Text = LocalizationService.Get("SettingsAppearance", lang);
        TabFlashItem.Text = LocalizationService.Get("SettingsFlash", lang);
        TabAboutItem.Text = LocalizationService.Get("SettingsAbout", lang);
        TypographySectionTitle.Text = LocalizationService.Get("TypographySection", lang);
        PrimaryFontLabel.Text = LocalizationService.Get("PrimaryFontLabel", lang);
        KhmerFontLabel.Text = LocalizationService.Get("KhmerFontLabel", lang);
        FontSizeLabel.Text = LocalizationService.Get("FontSizeLabel", lang);
        LineHeightLabel.Text = LocalizationService.Get("LineHeightLabel", lang);
        ResetTypographyButton.Content = LocalizationService.Get("ResetTypographyBtn", lang);
        CopyrightLine1Text.Text = LocalizationService.Get("CopyrightLine1", lang);
        CopyrightLine2Text.Text = LocalizationService.Get("CopyrightLine2", lang);
    }

    private void UpdateTypographyPreview()
    {
        string primary = ReadComboText(PrimaryFontCombo, UnifusSettings.DefaultPrimaryFont);
        string khmer = ReadComboText(KhmerFontCombo, UnifusSettings.DefaultKhmerFont);
        double size = double.IsNaN(FontSizeBox.Value) ? UnifusSettings.DefaultFontSize : Math.Clamp(FontSizeBox.Value, 8, 24);
        double mult = double.IsNaN(LineHeightBox.Value) ? UnifusSettings.DefaultLineHeightMultiplier : Math.Clamp(LineHeightBox.Value, 1.0, 2.2);
        double lineHeight = Math.Round(size * mult, 2);

        string familyStr = string.Equals(primary, khmer, StringComparison.OrdinalIgnoreCase)
            ? primary
            : $"{primary}, {khmer}";

        TypographyPreviewText.FontFamily = new FontFamily(familyStr);
        TypographyPreviewText.FontSize = size;
        TypographyPreviewText.LineHeight = lineHeight;
        TypographySummaryText.Text = $"Primary: {primary} • Khmer: {khmer} • Size: {size:0.#} • Line Height: {mult:0.##} ({lineHeight:0.##}px)";
    }

    private void SettingsSelectorBar_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (AppearancePanel is null) return;
        var selected = sender.SelectedItem;
        AppearancePanel.Visibility = selected == TabAppearanceItem ? Visibility.Visible : Visibility.Collapsed;
        FlashPanel.Visibility = selected == TabFlashItem ? Visibility.Visible : Visibility.Collapsed;
        AboutPanel.Visibility = selected == TabAboutItem ? Visibility.Visible : Visibility.Collapsed;
    }

    private void TypographyControl_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing) return;
        UpdateTypographyPreview();
    }

    private void PrimaryFontCombo_TextSubmitted(ComboBox sender, ComboBoxTextSubmittedEventArgs args)
    {
        if (!_initializing) UpdateTypographyPreview();
    }

    private void KhmerFontCombo_TextSubmitted(ComboBox sender, ComboBoxTextSubmittedEventArgs args)
    {
        if (!_initializing) UpdateTypographyPreview();
    }

    private void TypographyNumber_Changed(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_initializing) return;
        UpdateTypographyPreview();
    }

    private void ResetTypographyButton_Click(object sender, RoutedEventArgs e)
    {
        _initializing = true;
        SetComboTextOrSelection(PrimaryFontCombo, UnifusSettings.DefaultPrimaryFont);
        SetComboTextOrSelection(KhmerFontCombo, UnifusSettings.DefaultKhmerFont);
        FontSizeBox.Value = UnifusSettings.DefaultFontSize;
        LineHeightBox.Value = UnifusSettings.DefaultLineHeightMultiplier;
        _initializing = false;
        UpdateTypographyPreview();
    }

    private void LanguageCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing) return;
        ApplyLocalizedText();
    }

    private void AppThemeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing) return;
        RequestedTheme = AppThemeCombo.SelectedIndex switch
        {
            1 => ElementTheme.Dark,
            2 => ElementTheme.Light,
            _ => ElementTheme.Default
        };
    }

    private void SettingsDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        _settings.Current.Language = LanguageCombo.SelectedIndex == 0 ? AppLanguage.Khmer : AppLanguage.English;
        _settings.Current.ThemeMode = AppThemeCombo.SelectedIndex switch
        {
            1 => AppThemeMode.Dark,
            2 => AppThemeMode.Light,
            _ => AppThemeMode.System
        };

        _settings.Current.PrimaryFont = ReadComboText(PrimaryFontCombo, UnifusSettings.DefaultPrimaryFont);
        _settings.Current.KhmerFont = ReadComboText(KhmerFontCombo, UnifusSettings.DefaultKhmerFont);
        _settings.Current.FontSize = double.IsNaN(FontSizeBox.Value) ? UnifusSettings.DefaultFontSize : FontSizeBox.Value;
        _settings.Current.LineHeightMultiplier = double.IsNaN(LineHeightBox.Value) ? UnifusSettings.DefaultLineHeightMultiplier : LineHeightBox.Value;
        _settings.Current.NormalizeTypography();

        _settings.Current.ShowShortcutHintsBar = HintsBarToggle.IsOn;
        _settings.Current.ListUsbHardDrives = ListUsbHddToggle.IsOn;
        _settings.Current.DefaultPartitionScheme = DefaultSchemeCombo.SelectedIndex switch
        {
            0 => PartitionScheme.Gpt,
            1 => PartitionScheme.Mbr,
            _ => PartitionScheme.HybridMbrGpt
        };
        _settings.Current.EnableWin11BypassByDefault = DefaultWin11BypassToggle.IsOn;
        _settings.Current.VerifyRawWritesByDefault = DefaultVerifyRawToggle.IsOn;
        AppStateService.Instance.WindowsCustomize.Enabled = _settings.Current.EnableWin11BypassByDefault;
        _settings.Save();
    }

    private void ModalCloseButton_Click(object sender, RoutedEventArgs e) => Hide();
}
