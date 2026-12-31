using System.Text.Json.Serialization;

namespace Unifus.Core.Models;

public sealed class MultiBootInstallOptions
{
    public required UsbDriveInfo TargetDrive { get; set; }
    public PartitionScheme PartitionScheme { get; set; } = PartitionScheme.Gpt;
    public FileSystemType DataFileSystem { get; set; } = FileSystemType.ExFat;
    public string DataVolumeLabel { get; set; } = "UNIFUS";
    public bool EnableSecureBoot { get; set; } = true;
    public uint ReservedSpaceMb { get; set; } = 0;
    public uint EfiPartitionSizeMb { get; set; } = 64; // 64 MB FAT32 ESP holds GRUB2 + UEFI:NTFS + wimboot + OpenCore + themes
    public bool NonDestructiveUpdate { get; set; }
    public bool InstallWindowsBypassTemplates { get; set; } = true;
    public bool IncludeOpenCoreStub { get; set; } = true;
    public string ThemeName { get; set; } = "AngkorGold";
}

public sealed class MultiBootIsoItem
{
    public string RelativePath { get; set; } = string.Empty;
    public string FullPath { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public ulong SizeBytes { get; set; }
    public OsFamily OsFamily { get; set; } = OsFamily.Unknown;
    public string OsBadge { get; set; } = "ISO";
    public string Alias { get; set; } = string.Empty;
    public string? PersistenceFile { get; set; }
    public string? AutoInstallTemplate { get; set; }
    public DateTime LastModified { get; set; }

    public string SizeFormatted => PartitionEntryInfo.FormatBytes(SizeBytes);
}

public sealed class MultiBootPluginConfig
{
    [JsonPropertyName("control")]
    public List<MultiBootKeyValue> Control { get; set; } =
    [
        new() { Key = "VTOY_DEFAULT_MENU_MODE", Value = "0" },
        new() { Key = "VTOY_TREE_VIEW_MENU_STYLE", Value = "0" },
        new() { Key = "VTOY_MENU_TIMEOUT", Value = "10" },
        new() { Key = "VTOY_DEFAULT_IMAGE", Value = "" },
        new() { Key = "VTOY_WIN11_BYPASS_CHECK", Value = "1" },
        new() { Key = "VTOY_WIN11_BYPASS_NRO", Value = "1" },
        new() { Key = "VTOY_SECONDARY_BOOT_MENU", Value = "1" },
        new() { Key = "VTOY_LINUX_REMOUNT", Value = "1" }
    ];

    [JsonPropertyName("theme")]
    public MultiBootThemeConfig Theme { get; set; } = new();

    [JsonPropertyName("persistence")]
    public List<MultiBootPersistenceRule> Persistence { get; set; } = [];

    [JsonPropertyName("auto_install")]
    public List<MultiBootAutoInstallRule> AutoInstall { get; set; } = [];

    [JsonPropertyName("menu_alias")]
    public List<MultiBootMenuAlias> MenuAliases { get; set; } = [];

    [JsonPropertyName("image_blacklist")]
    public List<string> ImageBlacklist { get; set; } = [];
}

public sealed class MultiBootKeyValue
{
    [JsonPropertyName("VTOY_KEY")]
    public string Key { get; set; } = string.Empty;

    [JsonPropertyName("VTOY_VAL")]
    public string Value { get; set; } = string.Empty;
}

public sealed class MultiBootThemeConfig
{
    [JsonPropertyName("file")]
    public string File { get; set; } = "/unifus/themes/angkor-gold/theme.txt";

    [JsonPropertyName("gfxmode")]
    public string GfxMode { get; set; } = "1920x1080";

    [JsonPropertyName("display_mode")]
    public string DisplayMode { get; set; } = "GUI";

    [JsonPropertyName("ventoy_left")]
    public string LeftOffset { get; set; } = "5%";

    [JsonPropertyName("ventoy_top")]
    public string TopOffset { get; set; } = "92%";

    [JsonPropertyName("ventoy_color")]
    public string AccentColor { get; set; } = "#E5B84B";
}

public sealed class MultiBootPersistenceRule
{
    [JsonPropertyName("image")]
    public string Image { get; set; } = string.Empty;

    [JsonPropertyName("backend")]
    public string Backend { get; set; } = string.Empty;

    [JsonPropertyName("autosel")]
    public int AutoSelect { get; set; } = 1;
}

public sealed class MultiBootAutoInstallRule
{
    [JsonPropertyName("image")]
    public string Image { get; set; } = string.Empty;

    [JsonPropertyName("template")]
    public string Template { get; set; } = string.Empty;

    [JsonPropertyName("autosel")]
    public int AutoSelect { get; set; } = 1;
}

public sealed class MultiBootMenuAlias
{
    [JsonPropertyName("image")]
    public string Image { get; set; } = string.Empty;

    [JsonPropertyName("alias")]
    public string Alias { get; set; } = string.Empty;
}
