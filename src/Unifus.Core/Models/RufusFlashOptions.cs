namespace Unifus.Core.Models;

public sealed class WindowsCustomizeOptions
{
    public bool Enabled { get; set; }
    public bool BypassTpmSecureBootRam { get; set; } = true;
    public bool BypassMicrosoftAccount { get; set; } = true;
    public bool CreateLocalAccount { get; set; }
    public string LocalAccountUsername { get; set; } = "User";
    public bool UseSameRegionalOptions { get; set; } = true;
    public bool DisableDataCollection { get; set; } = true;
    public bool DisableBitLockerAutoEncryption { get; set; } = true;
}

public sealed class RufusFlashOptions
{
    public required UsbDriveInfo TargetDrive { get; set; }
    public BootImageInfo? SourceImage { get; set; }
    public WriteMode WriteMode { get; set; } = WriteMode.IsoExtract;
    public PartitionScheme PartitionScheme { get; set; } = PartitionScheme.Gpt;
    public TargetSystem TargetSystem { get; set; } = TargetSystem.UefiNonCsm;
    public FileSystemType FileSystem { get; set; } = FileSystemType.Fat32;
    public uint ClusterSizeBytes { get; set; } = 0; // 0 = Default
    public string VolumeLabel { get; set; } = "UNIFUS_BOOT";

    // Rufus Advanced Options
    public bool QuickFormat { get; set; } = true;
    public bool CreateExtendedLabelAndIcon { get; set; } = true;
    public bool AddOldBiosFixes { get; set; }
    public bool UseUefiNtfsCompanion { get; set; } = true;
    public bool SplitLargeWimForFat32 { get; set; }
    public bool CheckBadBlocks { get; set; }
    public int BadBlockPasses { get; set; } = 1;
    public bool VerifyAfterWrite { get; set; }

    // Linux Persistence (MB, 0 = disabled)
    public ulong PersistenceSizeMb { get; set; }

    // Windows 11/10 Experience Customization
    public WindowsCustomizeOptions WindowsCustomize { get; set; } = new();

    // macOS OpenCore EFI folder (optional custom EFI folder to inject into ESP)
    public string? CustomOpenCoreEfiFolder { get; set; }
}

public sealed class FlashProgressReport
{
    public UnifusOperationStage Stage { get; set; }
    public double Percent { get; set; }
    public string Message { get; set; } = string.Empty;
    public ulong BytesProcessed { get; set; }
    public ulong TotalBytes { get; set; }
    public double SpeedBytesPerSecond { get; set; }
    public TimeSpan? EstimatedRemaining { get; set; }

    public string SpeedFormatted => SpeedBytesPerSecond > 0
        ? $"{PartitionEntryInfo.FormatBytes((ulong)SpeedBytesPerSecond)}/s"
        : string.Empty;
}

public sealed class OperationLogEntry
{
    public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.Now;
    public LogSeverity Severity { get; set; } = LogSeverity.Info;
    public string Category { get; set; } = "Unifus";
    public string Message { get; set; } = string.Empty;

    public string FormattedLine => $"[{Timestamp:HH:mm:ss}] [{Severity.ToString().ToUpperInvariant()}] [{Category}] {Message}";
}
