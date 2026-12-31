namespace Unifus.Core.Models;

public sealed class PartitionEntryInfo
{
    public int Index { get; set; }
    public string Name { get; set; } = string.Empty;
    public string TypeDescription { get; set; } = string.Empty;
    public string FileSystem { get; set; } = string.Empty;
    public string DriveLetter { get; set; } = string.Empty;
    public ulong StartLba { get; set; }
    public ulong SectorCount { get; set; }
    public ulong SizeBytes { get; set; }
    public bool IsBootable { get; set; }
    public bool IsEfiSystem { get; set; }

    public string SizeFormatted => FormatBytes(SizeBytes);

    public static string FormatBytes(ulong bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return $"{value:0.##} {units[unit]}";
    }
}

public sealed class UsbDriveInfo
{
    public int PhysicalDriveNumber { get; set; }
    public string DevicePath => $@"\\.\PhysicalDrive{PhysicalDriveNumber}";
    public string Model { get; set; } = "USB Flash Drive";
    public string FriendlyName { get; set; } = string.Empty;
    public string SerialNumber { get; set; } = string.Empty;
    public string VendorId { get; set; } = string.Empty;
    public string ProductId { get; set; } = string.Empty;
    public string InterfaceType { get; set; } = "USB";
    public string MediaType { get; set; } = string.Empty;
    public ulong SizeBytes { get; set; }
    public uint SectorSize { get; set; } = 512;
    public bool IsRemovable { get; set; }
    public bool IsUsbHardDrive { get; set; }
    public bool IsSystemOrBootDisk { get; set; }
    public string PartitionStyle { get; set; } = "Unknown";
    public List<string> DriveLetters { get; set; } = [];
    public string VolumeLabel { get; set; } = string.Empty;
    public string FileSystem { get; set; } = string.Empty;

    // MultiBoot (Ventoy / Unifus) detection
    public bool IsUnifusMultiBoot { get; set; }
    public bool IsVentoyCompatible { get; set; }
    public string MultiBootVersion { get; set; } = string.Empty;
    public string MultiBootPartitionStyle { get; set; } = string.Empty;
    public bool SecureBootConfigured { get; set; }
    public string DataDriveLetter { get; set; } = string.Empty;
    public string EfiDriveLetter { get; set; } = string.Empty;

    public List<PartitionEntryInfo> Partitions { get; set; } = [];

    public string PrimaryDriveLetter => DriveLetters.FirstOrDefault() ?? string.Empty;
    public string SizeFormatted => PartitionEntryInfo.FormatBytes(SizeBytes);

    public string DisplayTitle
    {
        get
        {
            string letters = DriveLetters.Count > 0 ? $"[{string.Join(", ", DriveLetters)}] " : "[No Letter] ";
            string label = string.IsNullOrWhiteSpace(VolumeLabel) ? Model : $"{VolumeLabel} ({Model})";
            string mbTag = IsUnifusMultiBoot ? " • MultiBoot" : (IsVentoyCompatible ? " • Ventoy" : "");
            return $"{letters}{label} — {SizeFormatted}{mbTag}";
        }
    }

    public override string ToString() => DisplayTitle;
}
