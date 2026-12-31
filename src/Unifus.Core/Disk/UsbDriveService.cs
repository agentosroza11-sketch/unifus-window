using System.Management;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Unifus.Core.Models;
using Unifus.Core.Native;

namespace Unifus.Core.Disk;

/// <summary>
/// Enumerates physical USB drives on Windows safely, protects internal OS/system disks,
/// detects Unifus MultiBoot & Ventoy installations, and raises hot-plug change events.
/// </summary>
public sealed class UsbDriveService : IDisposable
{
    private ManagementEventWatcher? _arrivalWatcher;
    private ManagementEventWatcher? _removalWatcher;

    public event EventHandler? DrivesChanged;

    public void StartMonitoring()
    {
        if (!OperatingSystem.IsWindows()) return;
        StopMonitoring();
        try
        {
            _arrivalWatcher = new ManagementEventWatcher(new WqlEventQuery("SELECT * FROM Win32_VolumeChangeEvent WHERE EventType = 2"));
            _arrivalWatcher.EventArrived += (_, _) => DrivesChanged?.Invoke(this, EventArgs.Empty);
            _arrivalWatcher.Start();

            _removalWatcher = new ManagementEventWatcher(new WqlEventQuery("SELECT * FROM Win32_VolumeChangeEvent WHERE EventType = 3"));
            _removalWatcher.EventArrived += (_, _) => DrivesChanged?.Invoke(this, EventArgs.Empty);
            _removalWatcher.Start();
        }
        catch
        {
            // WMI event subscription may be restricted in non-elevated/sandboxed sessions; manual Refresh still works.
        }
    }

    private void StopMonitoring()
    {
        if (!OperatingSystem.IsWindows()) return;
        try { _arrivalWatcher?.Stop(); _arrivalWatcher?.Dispose(); } catch { }
        try { _removalWatcher?.Stop(); _removalWatcher?.Dispose(); } catch { }
        _arrivalWatcher = null;
        _removalWatcher = null;
    }

    [SupportedOSPlatform("windows")]
    public Task<List<UsbDriveInfo>> GetUsbDrivesAsync(bool includeUsbHardDrives = false, CancellationToken ct = default)
    {
        return Task.Run(() => EnumerateDrives(includeUsbHardDrives), ct);
    }

    [SupportedOSPlatform("windows")]
    private List<UsbDriveInfo> EnumerateDrives(bool includeUsbHardDrives)
    {
        var drives = new List<UsbDriveInfo>();
        string systemDriveLetter = Path.GetPathRoot(Environment.SystemDirectory)?.TrimEnd('\\') ?? "C:";

        try
        {
            using var diskSearcher = new ManagementObjectSearcher("SELECT * FROM Win32_DiskDrive");
            using var diskCollection = diskSearcher.Get();
            foreach (ManagementBaseObject rawDisk in diskCollection)
            {
                using var disk = (ManagementObject)rawDisk;
                string interfaceType = disk["InterfaceType"]?.ToString() ?? string.Empty;
                string mediaType = disk["MediaType"]?.ToString() ?? string.Empty;
                string pnpId = disk["PNPDeviceID"]?.ToString() ?? string.Empty;
                string deviceId = disk["DeviceID"]?.ToString() ?? string.Empty;

                bool isUsbBus = interfaceType.Equals("USB", StringComparison.OrdinalIgnoreCase) ||
                                pnpId.StartsWith("USBSTOR", StringComparison.OrdinalIgnoreCase) ||
                                pnpId.Contains("USB", StringComparison.OrdinalIgnoreCase);

                if (!isUsbBus) continue;

                bool isRemovable = mediaType.Contains("Removable", StringComparison.OrdinalIgnoreCase);
                bool isExternalHdd = mediaType.Contains("External hard disk", StringComparison.OrdinalIgnoreCase) ||
                                     (!isRemovable && isUsbBus);

                if (!isRemovable && !includeUsbHardDrives) continue;

                int driveIndex = Convert.ToInt32(disk["Index"] ?? -1);
                if (driveIndex < 0) continue;

                ulong sizeBytes = Convert.ToUInt64(disk["Size"] ?? 0UL);
                if (sizeBytes == 0) continue;

                uint sectorSize = Convert.ToUInt32(disk["BytesPerSector"] ?? 512U);
                if (sectorSize == 0) sectorSize = 512;

                var (vid, pid) = ParseVidPid(pnpId);

                var info = new UsbDriveInfo
                {
                    PhysicalDriveNumber = driveIndex,
                    Model = (disk["Model"]?.ToString() ?? "USB Flash Drive").Trim(),
                    FriendlyName = (disk["Caption"]?.ToString() ?? "USB Drive").Trim(),
                    SerialNumber = (disk["SerialNumber"]?.ToString() ?? string.Empty).Trim(),
                    VendorId = vid,
                    ProductId = pid,
                    InterfaceType = string.IsNullOrWhiteSpace(interfaceType) ? "USB" : interfaceType,
                    MediaType = mediaType,
                    SizeBytes = sizeBytes,
                    SectorSize = sectorSize,
                    IsRemovable = isRemovable,
                    IsUsbHardDrive = isExternalHdd
                };

                PopulatePartitionsAndVolumes(disk, info, systemDriveLetter);

                // Strictly exclude any disk hosting the running Windows OS volume!
                if (info.IsSystemOrBootDisk) continue;

                DetectMultiBootStatus(info);
                drives.Add(info);
            }
        }
        catch
        {
            // Fallback to DriveInfo removable enumeration if WMI query fails
            foreach (var d in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Removable && d.IsReady))
            {
                drives.Add(new UsbDriveInfo
                {
                    PhysicalDriveNumber = -1,
                    Model = string.IsNullOrWhiteSpace(d.VolumeLabel) ? "Removable USB" : d.VolumeLabel,
                    FriendlyName = d.Name,
                    SizeBytes = (ulong)d.TotalSize,
                    IsRemovable = true,
                    VolumeLabel = d.VolumeLabel,
                    FileSystem = d.DriveFormat,
                    DriveLetters = [d.Name.TrimEnd('\\')]
                });
            }
        }

        return drives.OrderBy(d => d.PhysicalDriveNumber).ToList();
    }

    [SupportedOSPlatform("windows")]
    private static void PopulatePartitionsAndVolumes(ManagementObject disk, UsbDriveInfo info, string systemDriveLetter)
    {
        try
        {
            using var partCollection = disk.GetRelated("Win32_DiskPartition");
            foreach (ManagementBaseObject rawPart in partCollection)
            {
                using var part = (ManagementObject)rawPart;
                string partType = part["Type"]?.ToString() ?? string.Empty;
                ulong startOffset = Convert.ToUInt64(part["StartingOffset"] ?? 0UL);
                ulong partSize = Convert.ToUInt64(part["Size"] ?? 0UL);
                bool bootable = Convert.ToBoolean(part["Bootable"] ?? false);
                bool bootPartition = Convert.ToBoolean(part["BootPartition"] ?? false);

                if (partType.Contains("GPT", StringComparison.OrdinalIgnoreCase))
                    info.PartitionStyle = "GPT";
                else if (info.PartitionStyle == "Unknown" && !string.IsNullOrWhiteSpace(partType))
                    info.PartitionStyle = "MBR";

                var pInfo = new PartitionEntryInfo
                {
                    Index = info.Partitions.Count + 1,
                    Name = part["Name"]?.ToString() ?? $"Partition {info.Partitions.Count + 1}",
                    TypeDescription = partType,
                    StartLba = startOffset / info.SectorSize,
                    SectorCount = partSize / info.SectorSize,
                    SizeBytes = partSize,
                    IsBootable = bootable || bootPartition,
                    IsEfiSystem = partType.Contains("System", StringComparison.OrdinalIgnoreCase) ||
                                  partType.Contains("EFI", StringComparison.OrdinalIgnoreCase)
                };

                using var logicalCollection = part.GetRelated("Win32_LogicalDisk");
                foreach (ManagementBaseObject rawLogical in logicalCollection)
                {
                    using var logical = (ManagementObject)rawLogical;
                    string letter = logical["DeviceID"]?.ToString() ?? string.Empty;
                    string label = logical["VolumeName"]?.ToString() ?? string.Empty;
                    string fs = logical["FileSystem"]?.ToString() ?? string.Empty;

                    if (letter.Equals(systemDriveLetter, StringComparison.OrdinalIgnoreCase))
                        info.IsSystemOrBootDisk = true;

                    if (!string.IsNullOrWhiteSpace(letter))
                    {
                        info.DriveLetters.Add(letter);
                        pInfo.DriveLetter = letter;
                        pInfo.FileSystem = fs;
                        if (!string.IsNullOrWhiteSpace(label)) pInfo.Name = label;

                        if (label.Equals("UNIFUS_EFI", StringComparison.OrdinalIgnoreCase) ||
                            label.Equals("VTOYEFI", StringComparison.OrdinalIgnoreCase))
                        {
                            info.EfiDriveLetter = letter;
                        }
                        else if (string.IsNullOrEmpty(info.DataDriveLetter))
                        {
                            info.DataDriveLetter = letter;
                            info.VolumeLabel = label;
                            info.FileSystem = fs;
                        }
                    }
                }

                info.Partitions.Add(pInfo);
            }
        }
        catch
        {
            // Ignore partial partition queries on RAW / unformatted drives
        }
    }

    internal static void DetectMultiBootStatus(UsbDriveInfo info)
    {
        foreach (string letter in info.DriveLetters)
        {
            string root = letter.EndsWith('\\') ? letter : letter + "\\";
            try
            {
                string unifusMarker = Path.Combine(root, "unifus", "version.txt");
                if (File.Exists(unifusMarker))
                {
                    info.IsUnifusMultiBoot = true;
                    info.IsVentoyCompatible = true;
                    info.MultiBootVersion = File.ReadAllText(unifusMarker).Trim();
                    info.MultiBootPartitionStyle = info.PartitionStyle;
                    info.SecureBootConfigured = File.Exists(Path.Combine(root, "unifus", "secureboot.flag"));
                    info.DataDriveLetter = letter;
                    return;
                }

                string ventoyMarker = Path.Combine(root, "ventoy", "ventoy.json");
                if (File.Exists(ventoyMarker))
                {
                    info.IsVentoyCompatible = true;
                    info.MultiBootVersion = "Ventoy-Compatible";
                    info.MultiBootPartitionStyle = info.PartitionStyle;
                    info.DataDriveLetter = letter;
                }
            }
            catch
            {
                // Volume might be unmounted or unreadable
            }
        }

        // Also inspect partition labels for UNIFUS_EFI or VTOYEFI
        if (info.Partitions.Any(p => p.Name.Equals("UNIFUS_EFI", StringComparison.OrdinalIgnoreCase)))
        {
            info.IsUnifusMultiBoot = true;
            info.IsVentoyCompatible = true;
            if (string.IsNullOrEmpty(info.MultiBootVersion)) info.MultiBootVersion = "Unifus 1.1";
        }
        else if (info.Partitions.Any(p => p.Name.Equals("VTOYEFI", StringComparison.OrdinalIgnoreCase)))
        {
            info.IsVentoyCompatible = true;
            if (string.IsNullOrEmpty(info.MultiBootVersion)) info.MultiBootVersion = "Ventoy";
        }
    }

    /// <summary>
    /// Reads live raw MBR/GPT sectors from a physical drive (requires Administrator privileges).
    /// </summary>
    public static (string Style, List<PartitionEntryInfo> Partitions) ReadRawPartitionTable(int physicalDriveNumber, uint sectorSize = 512)
    {
        using var handle = Win32DiskInterop.OpenPhysicalDrive(physicalDriveNumber, writeAccess: false);
        byte[] firstSectors = Win32DiskInterop.ReadSectors(handle, 0, 34, sectorSize);
        return MbrGptBuilder.InspectPartitionTable(firstSectors, sectorSize);
    }

    /// <summary>
    /// Safety guardrail verifying that a target drive is eligible for destructive flashing.
    /// </summary>
    public static (bool IsSafe, string Reason) ValidateTargetSafety(UsbDriveInfo? drive)
    {
        if (drive is null)
            return (false, "No USB drive selected.");
        if (drive.IsSystemOrBootDisk)
            return (false, "SAFETY BLOCK: Selected drive contains the active Windows system partition.");
        if (drive.PhysicalDriveNumber < 0)
            return (false, "Cannot determine physical disk index for this drive.");
        if (drive.SectorSize < 512)
            return (false, "Invalid disk sector size (< 512 bytes).");
        if (drive.SizeBytes < 64UL * 1024 * 1024)
            return (false, "Drive capacity is too small (< 64 MB).");
        if ((drive.InterfaceType?.Contains("USB", StringComparison.OrdinalIgnoreCase) != true) && !drive.IsRemovable)
            return (false, "SAFETY BLOCK: Drive is not reported as USB or Removable media.");

        return (true, "Drive passed hardware safety checks.");
    }

    internal static (string Vid, string Pid) ParseVidPid(string? pnpId)
    {
        if (string.IsNullOrEmpty(pnpId)) return (string.Empty, string.Empty);
        var vidMatch = Regex.Match(pnpId, @"VID_([0-9A-Fa-f]{4})");
        var pidMatch = Regex.Match(pnpId, @"PID_([0-9A-Fa-f]{4})");
        return (
            vidMatch.Success ? vidMatch.Groups[1].Value.ToUpperInvariant() : string.Empty,
            pidMatch.Success ? pidMatch.Groups[1].Value.ToUpperInvariant() : string.Empty);
    }

    public void Dispose()
    {
        StopMonitoring();
    }
}
