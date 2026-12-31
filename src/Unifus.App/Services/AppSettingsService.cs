using System.Text.Json;
using Microsoft.UI.Xaml;
using Unifus.Core.Models;

namespace Unifus_App.Services;

public enum AppLanguage
{
    Khmer,
    English
}

public enum AppThemeMode
{
    System,
    Dark,
    Light
}

public sealed class UnifusSettings
{
    public const string DefaultPrimaryFont = "Segoe UI";
    public const string DefaultKhmerFont = "AgentosUI";
    public const double DefaultFontSize = 11.0;
    public const double DefaultLineHeightMultiplier = 1.25;

    public AppLanguage Language { get; set; } = AppLanguage.Khmer;
    public AppThemeMode ThemeMode { get; set; } = AppThemeMode.System;
    public string PrimaryFont { get; set; } = DefaultPrimaryFont;
    public string KhmerFont { get; set; } = DefaultKhmerFont;
    public double FontSize { get; set; } = DefaultFontSize;
    public double LineHeightMultiplier { get; set; } = DefaultLineHeightMultiplier;
    public bool ShowShortcutHintsBar { get; set; } = true;
    public bool ListUsbHardDrives { get; set; } = false;
    public PartitionScheme DefaultPartitionScheme { get; set; } = PartitionScheme.Gpt;
    public bool EnableWin11BypassByDefault { get; set; } = true;
    public bool VerifyRawWritesByDefault { get; set; } = false;

    public string BuildFontFamilyString()
    {
        string primary = string.IsNullOrWhiteSpace(PrimaryFont) ? DefaultPrimaryFont : PrimaryFont.Trim();
        string khmer = string.IsNullOrWhiteSpace(KhmerFont) ? DefaultKhmerFont : KhmerFont.Trim();
        return string.Equals(primary, khmer, StringComparison.OrdinalIgnoreCase)
            ? primary
            : $"{primary}, {khmer}";
    }

    public double GetComputedLineHeight(double? sizeOverride = null)
    {
        double size = sizeOverride ?? (FontSize > 0 ? FontSize : DefaultFontSize);
        double mult = LineHeightMultiplier > 0 ? LineHeightMultiplier : DefaultLineHeightMultiplier;
        return Math.Round(size * mult, 2);
    }

    public void NormalizeTypography()
    {
        if (string.IsNullOrWhiteSpace(PrimaryFont)) PrimaryFont = DefaultPrimaryFont;
        if (string.IsNullOrWhiteSpace(KhmerFont)) KhmerFont = DefaultKhmerFont;
        if (FontSize < 8 || FontSize > 24 || double.IsNaN(FontSize)) FontSize = DefaultFontSize;
        if (LineHeightMultiplier < 1.0 || LineHeightMultiplier > 2.2 || double.IsNaN(LineHeightMultiplier))
            LineHeightMultiplier = DefaultLineHeightMultiplier;
    }

    public void ResetTypographyDefaults()
    {
        PrimaryFont = DefaultPrimaryFont;
        KhmerFont = DefaultKhmerFont;
        FontSize = DefaultFontSize;
        LineHeightMultiplier = DefaultLineHeightMultiplier;
    }
}

public sealed class AppSettingsService
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public string SettingsFilePath { get; }
    public UnifusSettings Current { get; private set; }

    public event EventHandler? SettingsChanged;

    public AppSettingsService(string? customSettingsPath = null)
    {
        if (!string.IsNullOrWhiteSpace(customSettingsPath))
        {
            string? dir = Path.GetDirectoryName(customSettingsPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            SettingsFilePath = customSettingsPath;
        }
        else
        {
            string appDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Unifus");
            Directory.CreateDirectory(appDir);
            SettingsFilePath = Path.Combine(appDir, "settings.json");
        }
        Current = Load();
    }

    private UnifusSettings Load()
    {
        try
        {
            if (File.Exists(SettingsFilePath))
            {
                string json = File.ReadAllText(SettingsFilePath);
                var loaded = JsonSerializer.Deserialize<UnifusSettings>(json, JsonOpts);
                if (loaded is not null)
                {
                    loaded.NormalizeTypography();
                    return loaded;
                }
            }
        }
        catch { }
        return new UnifusSettings();
    }

    public void Save()
    {
        try
        {
            string json = JsonSerializer.Serialize(Current, JsonOpts);
            File.WriteAllText(SettingsFilePath, json);
        }
        catch { }
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ToggleLanguage()
    {
        Current.Language = Current.Language == AppLanguage.Khmer ? AppLanguage.English : AppLanguage.Khmer;
        Save();
    }

    public void CycleTheme()
    {
        Current.ThemeMode = Current.ThemeMode switch
        {
            AppThemeMode.System => AppThemeMode.Dark,
            AppThemeMode.Dark => AppThemeMode.Light,
            _ => AppThemeMode.System
        };
        Save();
    }

    public ElementTheme ResolveElementTheme() => Current.ThemeMode switch
    {
        AppThemeMode.Dark => ElementTheme.Dark,
        AppThemeMode.Light => ElementTheme.Light,
        _ => ElementTheme.Default
    };
}
