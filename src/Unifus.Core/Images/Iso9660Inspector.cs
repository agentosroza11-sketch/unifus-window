using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Unifus.Core.Models;

namespace Unifus.Core.Images;

/// <summary>
/// Pure-C# binary boot image inspector supporting ISO-9660, El Torito, ISOHybrid MBR,
/// Apple UDIF DMG, OpenCore macOS packages, WIM/ESD, VHD/VHDX, IMG/RAW, and compressed archives.
/// Also computes MD5, SHA-1, SHA-256, and SHA-512 checksums in a single streaming pass.
/// </summary>
public sealed class Iso9660Inspector
{
    public Task<BootImageInfo> InspectAsync(string filePath, CancellationToken ct = default)
    {
        return Task.Run(() => Inspect(filePath, ct), ct);
    }

    public BootImageInfo Inspect(string filePath, CancellationToken ct = default)
    {
        if (!File.Exists(filePath))
            throw new FileNotFoundException("Boot image file not found.", filePath);

        var fi = new FileInfo(filePath);
        string ext = fi.Extension.ToLowerInvariant();

        var info = new BootImageInfo
        {
            FilePath = filePath,
            FileName = fi.Name,
            Extension = ext,
            SizeBytes = (ulong)fi.Length
        };

        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);

        if (ext == ".iso")
        {
            InspectIso9660(fs, info, ct);
        }
        else if (ext == ".dmg")
        {
            InspectDmg(fs, info);
        }
        else if (ext is ".wim" or ".esd")
        {
            info.DetectedOs = OsFamily.Windows;
            info.OsDisplayName = ext == ".esd" ? "Windows Electronic Software Download (.esd)" : "Windows Imaging Format (.wim)";
            info.HasUefiBoot = true;
            info.HasBiosBoot = true;
            info.SupportsWindowsCustomize = true;
            info.RecommendedScheme = PartitionScheme.Gpt;
            info.RecommendedTarget = TargetSystem.UefiNonCsm;
            info.RecommendedFileSystem = fi.Length > 4L * 1024 * 1024 * 1024 ? FileSystemType.Ntfs : FileSystemType.Fat32;
            info.RecommendedWriteMode = WriteMode.IsoExtract;
            info.Notes = "Bootable in Unifus MultiBoot (via wimboot) or Windows To Go deployment.";
        }
        else if (ext is ".img" or ".raw" or ".vhd" or ".vhdx" or ".gz" or ".xz" or ".bz2")
        {
            InspectRawDiskImage(fs, info);
        }
        else if (ext == ".efi")
        {
            info.DetectedOs = OsFamily.Utility;
            info.OsDisplayName = "UEFI Executable / Shell (.efi)";
            info.HasUefiBoot = true;
            info.RecommendedScheme = PartitionScheme.Gpt;
            info.RecommendedTarget = TargetSystem.UefiNonCsm;
            info.RecommendedFileSystem = FileSystemType.Fat32;
            info.RecommendedWriteMode = WriteMode.IsoExtract;
        }
        else
        {
            ApplyFilenameHeuristics(info);
        }

        FinalizeRecommendations(info);
        return info;
    }

    private static void InspectIso9660(FileStream fs, BootImageInfo info, CancellationToken ct)
    {
        // 1. Check for ISOHybrid MBR at offset 0 (0x55AA + at least one non-empty partition)
        if (fs.Length >= 512)
        {
            byte[] sector0 = new byte[512];
            fs.Position = 0;
            fs.ReadExactly(sector0);
            if (sector0[510] == 0x55 && sector0[511] == 0xAA)
            {
                for (int i = 0; i < 4; i++)
                {
                    if (sector0[446 + (i * 16) + 4] != 0)
                    {
                        info.IsIsoHybrid = true;
                        break;
                    }
                }
            }
        }

        // 2. Scan ISO-9660 Volume Descriptors starting at sector 16 (offset 32768)
        byte[] sector = new byte[2048];
        uint rootExtentLba = 0;
        uint rootDataLen = 0;
        uint jolietRootLba = 0;
        uint jolietRootLen = 0;

        for (long lba = 16; lba < 32; lba++)
        {
            ct.ThrowIfCancellationRequested();
            long offset = lba * 2048;
            if (offset + 2048 > fs.Length) break;

            fs.Position = offset;
            if (!ReadExactOrFalse(fs, sector)) break;

            string ident = Encoding.ASCII.GetString(sector, 1, 5);
            if (ident != "CD001") break;

            byte type = sector[0];
            if (type == 0xFF) break; // Terminator

            if (type == 0x01) // Primary Volume Descriptor
            {
                info.VolumeId = Encoding.ASCII.GetString(sector, 40, 32).Trim();
                // Root directory record starts at byte 156
                rootExtentLba = BinaryPrimitives.ReadUInt32LittleEndian(sector.AsSpan(156 + 2, 4));
                rootDataLen = BinaryPrimitives.ReadUInt32LittleEndian(sector.AsSpan(156 + 10, 4));
            }
            else if (type == 0x02) // Supplemental Volume Descriptor (Joliet UTF-16BE)
            {
                // Joliet escape sequences at bytes 88..90: %/@, %/C, or %/E
                if (sector[88] == 0x25 && sector[89] == 0x2F && (sector[90] == 0x40 || sector[90] == 0x43 || sector[90] == 0x45))
                {
                    jolietRootLba = BinaryPrimitives.ReadUInt32LittleEndian(sector.AsSpan(156 + 2, 4));
                    jolietRootLen = BinaryPrimitives.ReadUInt32LittleEndian(sector.AsSpan(156 + 10, 4));
                }
            }
            else if (type == 0x00) // El Torito Boot Record
            {
                string bootSys = Encoding.ASCII.GetString(sector, 7, 23).TrimEnd('\0');
                if (bootSys.StartsWith("EL TORITO SPECIFICATION", StringComparison.OrdinalIgnoreCase))
                {
                    uint catalogLba = BinaryPrimitives.ReadUInt32LittleEndian(sector.AsSpan(71, 4));
                    InspectElToritoCatalog(fs, catalogLba, info);
                }
            }
        }

        // 3. Walk ISO-9660 directory tree (depth <= 3) to detect OS & >4GB install.wim
        // Scan PVD and Joliet SVD into separate size maps so dual-tree ISOs never double-count file sizes.
        var foundPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pvdFileSizes = new Dictionary<string, ulong>(StringComparer.OrdinalIgnoreCase);
        var jolietFileSizes = new Dictionary<string, ulong>(StringComparer.OrdinalIgnoreCase);
        var visitedDirs = new HashSet<uint>();
        if (rootExtentLba > 0 && rootDataLen > 0)
        {
            ScanIsoDirectory(fs, rootExtentLba, rootDataLen, "", 0, isJoliet: false, foundPaths, pvdFileSizes, visitedDirs, info, ct);
        }
        if (jolietRootLba > 0 && jolietRootLen > 0)
        {
            var jolietVisited = new HashSet<uint>();
            ScanIsoDirectory(fs, jolietRootLba, jolietRootLen, "", 0, isJoliet: true, foundPaths, jolietFileSizes, jolietVisited, info, ct);
        }

        var fileSizes = new Dictionary<string, ulong>(pvdFileSizes, StringComparer.OrdinalIgnoreCase);
        foreach (var kv in jolietFileSizes)
        {
            if (fileSizes.TryGetValue(kv.Key, out ulong existing))
                fileSizes[kv.Key] = Math.Max(existing, kv.Value);
            else
                fileSizes[kv.Key] = kv.Value;
        }

        foreach (var kv in fileSizes)
        {
            if (kv.Value > info.LargestFileBytes)
                info.LargestFileBytes = kv.Value;

            if ((kv.Key.EndsWith("/install.wim", StringComparison.OrdinalIgnoreCase) ||
                 kv.Key.Equals("install.wim", StringComparison.OrdinalIgnoreCase) ||
                 kv.Key.EndsWith("/install.esd", StringComparison.OrdinalIgnoreCase) ||
                 kv.Key.Equals("install.esd", StringComparison.OrdinalIgnoreCase)) &&
                kv.Value >= 4_294_967_295UL)
            {
                info.HasLargeInstallWim = true;
            }
        }

        ClassifyFromIsoContents(foundPaths, info);
    }

    private static bool ReadExactOrFalse(Stream stream, byte[] buffer)
    {
        int totalRead = 0;
        while (totalRead < buffer.Length)
        {
            int r = stream.Read(buffer, totalRead, buffer.Length - totalRead);
            if (r == 0) return false;
            totalRead += r;
        }
        return true;
    }

    private static void InspectElToritoCatalog(FileStream fs, uint catalogLba, BootImageInfo info)
    {
        long offset = (long)catalogLba * 2048;
        if (offset + 2048 > fs.Length) return;

        byte[] cat = new byte[2048];
        fs.Position = offset;
        if (!ReadExactOrFalse(fs, cat)) return;

        // Validation Entry (bytes 0..31): Header ID = 0x01, Key = 0x55 0xAA
        if (cat[0] != 0x01 || cat[30] != 0x55 || cat[31] != 0xAA) return;

        byte defaultPlatform = cat[1];
        if (defaultPlatform == 0x00) info.HasBiosBoot = true;
        else if (defaultPlatform == 0xEF) info.HasUefiBoot = true;

        // Scan subsequent 32-byte catalog entries for Section Headers (0x90 / 0x91)
        for (int pos = 64; pos + 32 <= cat.Length; pos += 32)
        {
            byte indicator = cat[pos];
            if (indicator == 0x90 || indicator == 0x91)
            {
                byte plat = cat[pos + 1];
                if (plat == 0x00) info.HasBiosBoot = true;
                else if (plat == 0xEF) info.HasUefiBoot = true;
            }
        }
    }

    private static void ScanIsoDirectory(
        FileStream fs,
        uint extentLba,
        uint dataLen,
        string prefix,
        int depth,
        bool isJoliet,
        HashSet<string> foundPaths,
        Dictionary<string, ulong> fileSizes,
        HashSet<uint> visitedDirs,
        BootImageInfo info,
        CancellationToken ct)
    {
        if (depth > 3 || dataLen == 0 || dataLen > 4 * 1024 * 1024) return;
        if (!visitedDirs.Add(extentLba) || visitedDirs.Count > 256) return;

        long offset = (long)extentLba * 2048;
        if (offset < 0 || offset + dataLen > fs.Length) return;

        byte[] buf = new byte[dataLen];
        fs.Position = offset;
        if (!ReadExactOrFalse(fs, buf)) return;

        int pos = 0;
        while (pos < buf.Length)
        {
            ct.ThrowIfCancellationRequested();
            byte recordLen = buf[pos];
            if (recordLen == 0)
            {
                // Advance to next 2048-byte sector boundary
                pos = ((pos / 2048) + 1) * 2048;
                continue;
            }
            if (pos + recordLen > buf.Length || recordLen < 34) break;

            uint childLba = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(pos + 2, 4));
            uint childLen = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(pos + 10, 4));
            byte flags = buf[pos + 25];
            byte nameLen = buf[pos + 32];

            if (nameLen > 0 && pos + 33 + nameLen <= buf.Length)
            {
                bool isDot = nameLen == 1 && (buf[pos + 33] == 0x00 || buf[pos + 33] == 0x01);
                if (!isDot)
                {
                    string rawName = isJoliet && nameLen >= 2
                        ? Encoding.BigEndianUnicode.GetString(buf, pos + 33, nameLen & ~1)
                        : Encoding.ASCII.GetString(buf, pos + 33, nameLen);
                    int semi = rawName.IndexOf(';');
                    if (semi >= 0) rawName = rawName[..semi];
                    rawName = rawName.TrimEnd('.');

                    string fullRel = string.IsNullOrEmpty(prefix) ? rawName : $"{prefix}/{rawName}";
                    foundPaths.Add(fullRel);

                    bool isDir = (flags & 0x02) != 0;
                    if (!isDir)
                    {
                        // Accumulate multi-extent ISO-9660 files (used for >4GB files like install.wim)
                        bool isMultiExtent = (flags & 0x80) != 0;
                        if (fileSizes.TryGetValue(fullRel, out ulong prevLen))
                            fileSizes[fullRel] = isMultiExtent || prevLen > 0 ? prevLen + childLen : childLen;
                        else
                            fileSizes[fullRel] = childLen;
                    }
                    else if (depth < 3)
                    {
                        ScanIsoDirectory(fs, childLba, childLen, fullRel, depth + 1, isJoliet, foundPaths, fileSizes, visitedDirs, info, ct);
                    }
                }
            }

            pos += recordLen;
        }
    }

    private static void ClassifyFromIsoContents(HashSet<string> paths, BootImageInfo info)
    {
        bool Has(string fragment) => paths.Any(p => p.Contains(fragment, StringComparison.OrdinalIgnoreCase));

        if (Has("efi/boot/bootx64.efi")) { info.HasUefiBoot = true; info.DetectedBootFiles.Add("EFI/BOOT/BOOTX64.EFI"); }
        if (Has("efi/boot/bootaa64.efi")) { info.HasUefiArm64 = true; info.DetectedBootFiles.Add("EFI/BOOT/BOOTAA64.EFI"); }
        if (Has("efi/boot/bootia32.efi")) { info.HasUefiIa32 = true; info.DetectedBootFiles.Add("EFI/BOOT/BOOTIA32.EFI"); }
        if (Has("bootmgr")) info.DetectedBootFiles.Add("bootmgr");
        if (Has("isolinux")) { info.HasBiosBoot = true; info.DetectedBootFiles.Add("isolinux"); }
        if (Has("boot/grub")) info.DetectedBootFiles.Add("boot/grub");
        if (Has("efi/oc/opencore.efi") || Has("opencore"))
        {
            info.HasOpenCoreEfi = true;
            info.DetectedBootFiles.Add("EFI/OC/OpenCore.efi");
        }

        // 1. Windows detection
        if (Has("sources/boot.wim") || Has("sources/install.wim") || Has("sources/install.esd") || Has("bootmgr.efi"))
        {
            info.DetectedOs = OsFamily.Windows;
            info.SupportsWindowsCustomize = true;
            string name = info.FileName.ToLowerInvariant() + " " + info.VolumeId.ToLowerInvariant();
            if (name.Contains("win11") || name.Contains("windows_11") || name.Contains("windows 11") || name.Contains("24h2") || name.Contains("25h2") || name.Contains("26h"))
                info.OsDisplayName = "Windows 11 Installer";
            else if (name.Contains("win10") || name.Contains("windows_10") || name.Contains("windows 10"))
                info.OsDisplayName = "Windows 10 Installer";
            else if (name.Contains("server"))
                info.OsDisplayName = "Windows Server Installer";
            else if (name.Contains("pe") || !Has("sources/install"))
                info.OsDisplayName = "Windows PE / Recovery Environment";
            else
                info.OsDisplayName = "Microsoft Windows Installer";

            if (info.SizeBytes > 4_400_000_000UL && !info.HasLargeInstallWim && Has("sources/install.wim"))
                info.HasLargeInstallWim = true;
            return;
        }

        // 2. macOS detection
        if (Has("System/Library/CoreServices") || Has("InstallESD") || Has("BaseSystem") || info.HasOpenCoreEfi ||
            info.VolumeId.Contains("macOS", StringComparison.OrdinalIgnoreCase) ||
            info.VolumeId.Contains("OS X", StringComparison.OrdinalIgnoreCase) ||
            info.FileName.Contains("macos", StringComparison.OrdinalIgnoreCase))
        {
            info.DetectedOs = OsFamily.MacOs;
            info.OsDisplayName = "macOS Installer / Recovery";
            info.SupportsMacOpenCore = true;
            info.HasUefiBoot = true;
            return;
        }

        // 3. Linux detection
        if (Has("casper") || Has("live/vmlinuz") || Has("isolinux") || Has("arch") || Has("LiveOS") || Has("images/pxeboot") || Has("boot/grub"))
        {
            info.DetectedOs = OsFamily.Linux;
            info.SupportsLinuxPersistence = Has("casper") || Has("live");
            info.OsDisplayName = DetectLinuxDistroName(info.FileName + " " + info.VolumeId);
            return;
        }

        // 4. Fallback to filename/volume heuristics
        ApplyFilenameHeuristics(info);
    }

    private static void InspectDmg(FileStream fs, BootImageInfo info)
    {
        info.DetectedOs = OsFamily.MacOs;
        info.IsAppleDmg = true;
        info.HasUefiBoot = true;
        info.SupportsMacOpenCore = true;
        info.OsDisplayName = "macOS Disk Image (.dmg)";

        // Check Apple UDIF trailer ("koly") in last 512 bytes
        if (fs.Length >= 512)
        {
            byte[] tail = new byte[512];
            fs.Position = fs.Length - 512;
            fs.ReadExactly(tail);
            if (Encoding.ASCII.GetString(tail, 0, 4) == "koly")
            {
                info.DetectedBootFiles.Add("UDIF koly header");
                info.Notes = "Valid Apple UDIF DMG detected. Supports direct raw/HFS+ write + OpenCore EFI injection.";
            }
            else
            {
                info.Notes = "Raw HFS+/APFS DMG image. Use macOS OpenCore mode or DD Raw Image write.";
            }
        }
    }

    private static void InspectRawDiskImage(FileStream fs, BootImageInfo info)
    {
        int toRead = (int)Math.Min(fs.Length, 34 * 512);
        if (toRead >= 512)
        {
            byte[] head = new byte[toRead];
            fs.Position = 0;
            fs.ReadExactly(head);
            var (style, parts) = Disk.MbrGptBuilder.InspectPartitionTable(head);
            if (style != "RAW")
            {
                info.DetectedBootFiles.Add($"{style} ({parts.Count} partitions)");
                if (style.Contains("GPT")) info.HasUefiBoot = true;
                if (style.Contains("MBR")) info.HasBiosBoot = true;
            }
        }

        ApplyFilenameHeuristics(info);
        info.RecommendedWriteMode = WriteMode.DdRawImage;
        if (info.DetectedOs == OsFamily.Unknown)
            info.OsDisplayName = $"Raw Disk Image ({info.Extension.ToUpperInvariant()})";
    }

    private static void ApplyFilenameHeuristics(BootImageInfo info)
    {
        string s = (info.FileName + " " + info.VolumeId).ToLowerInvariant();
        if (s.Contains("win11") || s.Contains("win10") || s.Contains("windows"))
        {
            info.DetectedOs = OsFamily.Windows;
            info.OsDisplayName = s.Contains("11") ? "Windows 11 Image" : "Windows Image";
            info.SupportsWindowsCustomize = true;
        }
        else if (s.Contains("macos") || s.Contains("sequoia") || s.Contains("sonoma") || s.Contains("ventura") || s.Contains("monterey") || s.Contains("opencore"))
        {
            info.DetectedOs = OsFamily.MacOs;
            info.OsDisplayName = "macOS / OpenCore Image";
            info.SupportsMacOpenCore = true;
        }
        else if (s.Contains("ubuntu") || s.Contains("debian") || s.Contains("fedora") || s.Contains("arch") ||
                 s.Contains("kali") || s.Contains("mint") || s.Contains("manjaro") || s.Contains("proxmox") ||
                 s.Contains("nixos") || s.Contains("alpine") || s.Contains("suse") || s.Contains("pop-os") || s.Contains("linux"))
        {
            info.DetectedOs = OsFamily.Linux;
            info.OsDisplayName = DetectLinuxDistroName(s);
            info.SupportsLinuxPersistence = s.Contains("ubuntu") || s.Contains("debian") || s.Contains("kali") || s.Contains("mint");
        }
        else if (s.Contains("freebsd") || s.Contains("openbsd") || s.Contains("pfsense") || s.Contains("truenas") || s.Contains("opnsense"))
        {
            info.DetectedOs = OsFamily.Bsd;
            info.OsDisplayName = "BSD Operating System";
        }
        else if (s.Contains("hiren") || s.Contains("gparted") || s.Contains("clonezilla") || s.Contains("memtest") || s.Contains("rescue") || s.Contains("ventoy"))
        {
            info.DetectedOs = OsFamily.Utility;
            info.OsDisplayName = "Bootable Rescue / Diagnostic Utility";
        }
        else if (s.Contains("freedos") || s.Contains("dos"))
        {
            info.DetectedOs = OsFamily.Dos;
            info.OsDisplayName = "FreeDOS Boot Image";
        }
    }

    private static string DetectLinuxDistroName(string text)
    {
        string s = text.ToLowerInvariant();
        if (s.Contains("ubuntu")) return "Ubuntu Linux";
        if (s.Contains("kali")) return "Kali Linux";
        if (s.Contains("debian")) return "Debian GNU/Linux";
        if (s.Contains("fedora")) return "Fedora Workstation / Server";
        if (s.Contains("arch")) return "Arch Linux";
        if (s.Contains("mint")) return "Linux Mint";
        if (s.Contains("manjaro")) return "Manjaro Linux";
        if (s.Contains("proxmox")) return "Proxmox VE";
        if (s.Contains("nixos")) return "NixOS";
        if (s.Contains("alpine")) return "Alpine Linux";
        if (s.Contains("opensuse") || s.Contains("suse")) return "openSUSE Linux";
        if (s.Contains("pop")) return "Pop!_OS Linux";
        if (s.Contains("endeavour")) return "EndeavourOS Linux";
        if (s.Contains("cachy")) return "CachyOS Linux";
        if (s.Contains("bazzite")) return "Bazzite Linux";
        return "Linux Distribution";
    }

    private static void FinalizeRecommendations(BootImageInfo info)
    {
        bool isRawDiskExt = info.Extension is ".img" or ".raw" or ".vhd" or ".vhdx" or ".gz" or ".xz" or ".bz2";

        if (info.DetectedOs == OsFamily.MacOs)
        {
            info.RecommendedScheme = PartitionScheme.Gpt;
            info.RecommendedTarget = TargetSystem.UefiNonCsm;
            info.RecommendedFileSystem = FileSystemType.ExFat;
            info.RecommendedWriteMode = isRawDiskExt ? WriteMode.DdRawImage : WriteMode.MacOsOpenCore;
            return;
        }

        if (info.DetectedOs == OsFamily.Windows)
        {
            info.RecommendedScheme = PartitionScheme.Gpt;
            info.RecommendedTarget = TargetSystem.UefiNonCsm;
            info.RecommendedFileSystem = info.HasLargeInstallWim ? FileSystemType.Ntfs : FileSystemType.Fat32;
            info.RecommendedWriteMode = isRawDiskExt ? WriteMode.DdRawImage : WriteMode.IsoExtract;
            return;
        }

        if (info.DetectedOs == OsFamily.Linux)
        {
            info.RecommendedScheme = info.HasUefiBoot ? PartitionScheme.Gpt : PartitionScheme.Mbr;
            info.RecommendedTarget = (info.HasUefiBoot && info.HasBiosBoot)
                ? TargetSystem.BiosAndUefiDual
                : (info.HasUefiBoot ? TargetSystem.UefiNonCsm : TargetSystem.BiosOrUefiCsm);
            info.RecommendedFileSystem = FileSystemType.Fat32;
            info.RecommendedWriteMode = isRawDiskExt ? WriteMode.DdRawImage : WriteMode.IsoExtract;
            return;
        }

        if (isRawDiskExt)
        {
            info.RecommendedWriteMode = WriteMode.DdRawImage;
        }
    }

    public async Task<ChecksumResult> ComputeChecksumsAsync(
        string filePath,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        using var sha1 = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        using var sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var sha512 = IncrementalHash.CreateHash(HashAlgorithmName.SHA512);

        await using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1024 * 1024, useAsync: true);
        long total = fs.Length;
        long processed = 0;
        byte[] buffer = new byte[1024 * 1024];

        int read;
        while ((read = await fs.ReadAsync(buffer, ct)) > 0)
        {
            md5.AppendData(buffer, 0, read);
            sha1.AppendData(buffer, 0, read);
            sha256.AppendData(buffer, 0, read);
            sha512.AppendData(buffer, 0, read);
            processed += read;
            if (total > 0) progress?.Report((double)processed / total * 100.0);
        }

        progress?.Report(100.0);
        sw.Stop();
        return new ChecksumResult
        {
            FilePath = filePath,
            Md5 = Convert.ToHexStringLower(md5.GetHashAndReset()),
            Sha1 = Convert.ToHexStringLower(sha1.GetHashAndReset()),
            Sha256 = Convert.ToHexStringLower(sha256.GetHashAndReset()),
            Sha512 = Convert.ToHexStringLower(sha512.GetHashAndReset()),
            Elapsed = sw.Elapsed
        };
    }
}
