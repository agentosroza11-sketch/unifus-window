namespace Unifus.Core.Models;

public sealed class BootImageInfo
{
    public string FilePath { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string Extension { get; set; } = string.Empty;
    public ulong SizeBytes { get; set; }
    public OsFamily DetectedOs { get; set; } = OsFamily.Unknown;
    public string OsDisplayName { get; set; } = "Unknown Image";
    public string VolumeId { get; set; } = string.Empty;
    public string Architecture { get; set; } = "x64";

    public bool HasBiosBoot { get; set; }
    public bool HasUefiBoot { get; set; }
    public bool HasUefiIa32 { get; set; }
    public bool HasUefiArm64 { get; set; }
    public bool IsIsoHybrid { get; set; }
    public bool IsAppleDmg { get; set; }
    public bool HasOpenCoreEfi { get; set; }
    public bool HasLargeInstallWim { get; set; }
    public ulong LargestFileBytes { get; set; }

    public PartitionScheme RecommendedScheme { get; set; } = PartitionScheme.Gpt;
    public TargetSystem RecommendedTarget { get; set; } = TargetSystem.UefiNonCsm;
    public FileSystemType RecommendedFileSystem { get; set; } = FileSystemType.Fat32;
    public WriteMode RecommendedWriteMode { get; set; } = WriteMode.IsoExtract;

    public bool SupportsWindowsCustomize { get; set; }
    public bool SupportsLinuxPersistence { get; set; }
    public bool SupportsMacOpenCore { get; set; }
    public bool SupportsMultiBoot { get; set; } = true;

    public List<string> DetectedBootFiles { get; set; } = [];
    public string Notes { get; set; } = string.Empty;

    public string SizeFormatted => PartitionEntryInfo.FormatBytes(SizeBytes);

    public string BootCapabilitiesSummary
    {
        get
        {
            var caps = new List<string>();
            if (HasUefiBoot) caps.Add("UEFI x64");
            if (HasUefiArm64) caps.Add("UEFI ARM64");
            if (HasUefiIa32) caps.Add("UEFI IA32");
            if (HasBiosBoot) caps.Add("Legacy BIOS");
            if (IsIsoHybrid) caps.Add("ISOHybrid");
            if (HasOpenCoreEfi) caps.Add("OpenCore EFI");
            if (IsAppleDmg) caps.Add("Apple UDIF DMG");
            return caps.Count > 0 ? string.Join(" • ", caps) : "Raw / Custom Image";
        }
    }
}

public sealed class ChecksumResult
{
    public string FilePath { get; set; } = string.Empty;
    public string Md5 { get; set; } = string.Empty;
    public string Sha1 { get; set; } = string.Empty;
    public string Sha256 { get; set; } = string.Empty;
    public string Sha512 { get; set; } = string.Empty;
    public TimeSpan Elapsed { get; set; }
}
