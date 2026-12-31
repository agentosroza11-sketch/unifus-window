using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Xml.Linq;
using Microsoft.Win32.SafeHandles;
using Unifus.Core.Disk;
using Unifus.Core.Engines;
using Unifus.Core.Images;
using Unifus.Core.Models;
using Unifus.Core.Native;

namespace Unifus.Tests;

public sealed class UnifusCoreTests
{
    private static string CreateTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"unifus_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    // =========================================================================
    // 1. Crc32 Tests
    // =========================================================================

    [Fact]
    public void Crc32_Compute_MatchesIeee8023TestVectors()
    {
        Assert.Equal(0x00000000u, Crc32.Compute(ReadOnlySpan<byte>.Empty));
        Assert.Equal(0xCBF43926u, Crc32.Compute(Encoding.ASCII.GetBytes("123456789")));
        Assert.Equal(0xD202EF8Du, Crc32.Compute(new byte[] { 0x00 }));
    }

    // =========================================================================
    // 2. MbrGptBuilder Tests
    // =========================================================================

    [Fact]
    public void BuildMbr_GeneratesValidBootSignatureAndRoundTrips()
    {
        var specs = new[]
        {
            new MbrPartitionSpec(MbrGptBuilder.MbrTypeNtfsExFat, 2048, 60_000_000, true),
            new MbrPartitionSpec(MbrGptBuilder.MbrTypeEfiSystem, 60_002_048, 131_072, false)
        };

        byte[] mbr = MbrGptBuilder.BuildMbr(specs, diskSignature: 0x12345678, includeBootCode: true, addOldBiosFix: true);

        Assert.Equal(512, mbr.Length);
        Assert.Equal(0x55, mbr[510]);
        Assert.Equal(0xAA, mbr[511]);
        Assert.Equal(0x12345678u, BinaryPrimitives.ReadUInt32LittleEndian(mbr.AsSpan(440, 4)));
        Assert.NotEqual(0, mbr[0]); // Minimal boot code present

        var (style, parsed) = MbrGptBuilder.InspectPartitionTable(mbr);
        Assert.Equal("MBR", style);
        Assert.Equal(2, parsed.Count);
        Assert.True(parsed[0].IsBootable);
        Assert.Equal(2048UL, parsed[0].StartLba);
        Assert.Equal(60_000_000UL, parsed[0].SectorCount);
        Assert.True(parsed[1].IsEfiSystem);
    }

    [Fact]
    public void BuildMbr_HandlesEdgeCasesAndValidation()
    {
        Assert.Throws<ArgumentNullException>(() => MbrGptBuilder.BuildMbr(null!));
        Assert.Throws<ArgumentException>(() => MbrGptBuilder.BuildMbr(new MbrPartitionSpec[5]));

        // Without boot code & with high LBA near uint.MaxValue (must not overflow)
        var highSpec = new[]
        {
            new MbrPartitionSpec(MbrGptBuilder.MbrTypeFat32Lba, uint.MaxValue - 10, 100, false)
        };
        byte[] mbr = MbrGptBuilder.BuildMbr(highSpec, includeBootCode: false);
        Assert.Equal(0, mbr[0]);
        Assert.Equal(0xFE, mbr[446 + 5]); // Clamped CHS
        Assert.Equal(0xFF, mbr[446 + 6]);
        Assert.Equal(0xFF, mbr[446 + 7]);
    }

    [Fact]
    public void BuildGpt_GeneratesValidCrc32HeadersAndRoundTrips()
    {
        ulong totalSectors = 62_914_560; // ~30 GB
        var partitions = new[]
        {
            new GptPartitionSpec(MbrGptBuilder.GptTypeEfiSystem, Guid.NewGuid(), 2048, 133_119, 0, "UNIFUS_EFI"),
            new GptPartitionSpec(MbrGptBuilder.GptTypeBasicData, Guid.Empty, 133_120, totalSectors - 2048, 0, "UNIFUS_DATA_WITH_VERY_LONG_NAME_OVER_35_CHARS")
        };

        var layout = MbrGptBuilder.BuildGpt(totalSectors, partitions);

        // Verify Protective MBR
        Assert.Equal(0x55, layout.ProtectiveMbr[510]);
        Assert.Equal(0xAA, layout.ProtectiveMbr[511]);
        Assert.Equal(MbrGptBuilder.MbrTypeGptProtective, layout.ProtectiveMbr[446 + 4]);

        // Verify Primary & Backup GPT Header signature & IEEE CRC32
        foreach (byte[] hdr in new[] { layout.PrimaryHeader, layout.BackupHeader })
        {
            Assert.Equal("EFI PART", Encoding.ASCII.GetString(hdr, 0, 8));
            uint storedCrc = BinaryPrimitives.ReadUInt32LittleEndian(hdr.AsSpan(16, 4));
            byte[] copy = (byte[])hdr.Clone();
            BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(16, 4), 0);
            Assert.Equal(Crc32.Compute(copy.AsSpan(0, 92)), storedCrc);
            Assert.Equal(Crc32.Compute(layout.PartitionEntries), BinaryPrimitives.ReadUInt32LittleEndian(hdr.AsSpan(88, 4)));
        }

        Assert.Equal(totalSectors - 1, layout.BackupHeaderLba);
        Assert.Equal(totalSectors - 33, layout.BackupEntriesStartLba);

        // Combine LBA 0..33 and verify parser round-trip
        byte[] first34 = new byte[34 * 512];
        Array.Copy(layout.ProtectiveMbr, 0, first34, 0, 512);
        Array.Copy(layout.PrimaryHeader, 0, first34, 512, 512);
        Array.Copy(layout.PartitionEntries, 0, first34, 1024, layout.PartitionEntries.Length);

        var (style, parsed) = MbrGptBuilder.InspectPartitionTable(first34);
        Assert.Equal("GPT", style);
        Assert.Equal(2, parsed.Count);
        Assert.Equal("UNIFUS_EFI", parsed[0].Name);
        Assert.True(parsed[0].IsEfiSystem);
        Assert.Equal(35, parsed[1].Name.Length);
    }

    [Fact]
    public void BuildGpt_Supports4096ByteSectorsAndValidation()
    {
        ulong totalSectors = 100_000;
        var partitions = new[]
        {
            new GptPartitionSpec(MbrGptBuilder.GptTypeLinuxFilesystem, Guid.NewGuid(), 100, 50_000, 0, "ROOTFS")
        };

        var layout = MbrGptBuilder.BuildGpt(totalSectors, partitions, sectorSize: 4096);
        Assert.Equal(4096, layout.PrimaryHeader.Length);

        byte[] first6 = new byte[6 * 4096];
        Array.Copy(layout.ProtectiveMbr, 0, first6, 0, 512);
        Array.Copy(layout.PrimaryHeader, 0, first6, 4096, 4096);
        Array.Copy(layout.PartitionEntries, 0, first6, 8192, layout.PartitionEntries.Length);

        var (style, parsed) = MbrGptBuilder.InspectPartitionTable(first6, sectorSize: 4096);
        Assert.Equal("GPT", style);
        Assert.Single(parsed);
        Assert.Equal("ROOTFS", parsed[0].Name);
        Assert.Equal("Linux Filesystem", parsed[0].TypeDescription);

        // Validation checks
        Assert.Throws<ArgumentNullException>(() => MbrGptBuilder.BuildGpt(1000, null!));
        Assert.Throws<ArgumentException>(() => MbrGptBuilder.BuildGpt(50, partitions));
        Assert.Throws<ArgumentOutOfRangeException>(() => MbrGptBuilder.BuildGpt(1000, partitions, sectorSize: 300));
        Assert.Throws<ArgumentException>(() => MbrGptBuilder.BuildGpt(100_000, new GptPartitionSpec[129]));
        Assert.Throws<ArgumentOutOfRangeException>(() => MbrGptBuilder.BuildGpt(1000, new[]
        {
            new GptPartitionSpec(MbrGptBuilder.GptTypeBasicData, Guid.NewGuid(), 10, 500, 0, "OOB")
        }));
    }

    [Fact]
    public void BuildGpt_HybridMbr_DetectedAsHybridDualBoot()
    {
        ulong totalSectors = 16_777_216; // 8 GB
        var gptParts = new[]
        {
            new GptPartitionSpec(MbrGptBuilder.GptTypeEfiSystem, Guid.NewGuid(), 2048, 133_119, 0, "UNIFUS_EFI"),
            new GptPartitionSpec(MbrGptBuilder.GptTypeBasicData, Guid.NewGuid(), 133_120, totalSectors - 2048, 0, "UNIFUS")
        };
        var mbrMirror = new[]
        {
            new MbrPartitionSpec(MbrGptBuilder.MbrTypeFat32Lba, 2048, 131_072, true)
        };

        var layout = MbrGptBuilder.BuildGpt(totalSectors, gptParts, hybridMbr: true, hybridMbrEntries: mbrMirror);

        byte[] first34 = new byte[34 * 512];
        Array.Copy(layout.ProtectiveMbr, 0, first34, 0, 512);
        Array.Copy(layout.PrimaryHeader, 0, first34, 512, 512);
        Array.Copy(layout.PartitionEntries, 0, first34, 1024, layout.PartitionEntries.Length);

        var (style, parsed) = MbrGptBuilder.InspectPartitionTable(first34);
        Assert.Equal("Hybrid MBR+GPT", style);
        Assert.Equal(2, parsed.Count);
    }

    [Fact]
    public void InspectPartitionTable_HandlesRawCorruptAndDescribeHelpers()
    {
        Assert.Equal(("RAW", 0), (MbrGptBuilder.InspectPartitionTable(new byte[100]).Style, MbrGptBuilder.InspectPartitionTable(new byte[100]).Partitions.Count));
        Assert.Equal("RAW", MbrGptBuilder.InspectPartitionTable(new byte[512]).Style);
        Assert.Throws<ArgumentOutOfRangeException>(() => MbrGptBuilder.InspectPartitionTable(new byte[512], sectorSize: 0));

        // Corrupt GPT with entrySize == 0 should not loop or crash
        byte[] corruptGpt = new byte[34 * 512];
        Encoding.ASCII.GetBytes("EFI PART", corruptGpt.AsSpan(512, 8));
        BinaryPrimitives.WriteUInt32LittleEndian(corruptGpt.AsSpan(512 + 80, 4), 128);
        BinaryPrimitives.WriteUInt32LittleEndian(corruptGpt.AsSpan(512 + 84, 4), 0); // corrupt 0 size
        var (cStyle, cParts) = MbrGptBuilder.InspectPartitionTable(corruptGpt);
        Assert.Equal("GPT", cStyle);
        Assert.Empty(cParts);

        // DescribeMbrType & DescribeGptType
        Assert.Equal("NTFS / exFAT", MbrGptBuilder.DescribeMbrType(0x07));
        Assert.Equal("FAT32 (LBA)", MbrGptBuilder.DescribeMbrType(0x0C));
        Assert.Equal("FAT16", MbrGptBuilder.DescribeMbrType(0x0E));
        Assert.Equal("Linux", MbrGptBuilder.DescribeMbrType(0x83));
        Assert.Equal("EFI System (ESP)", MbrGptBuilder.DescribeMbrType(0xEF));
        Assert.Equal("GPT Protective", MbrGptBuilder.DescribeMbrType(0xEE));
        Assert.Equal("Apple HFS/HFS+", MbrGptBuilder.DescribeMbrType(0xAF));
        Assert.Equal("0x99", MbrGptBuilder.DescribeMbrType(0x99));

        Assert.Equal("EFI System Partition", MbrGptBuilder.DescribeGptType(MbrGptBuilder.GptTypeEfiSystem));
        Assert.Equal("Microsoft Basic Data", MbrGptBuilder.DescribeGptType(MbrGptBuilder.GptTypeBasicData));
        Assert.Equal("Linux Filesystem", MbrGptBuilder.DescribeGptType(MbrGptBuilder.GptTypeLinuxFilesystem));
        Assert.Equal("Apple HFS+", MbrGptBuilder.DescribeGptType(MbrGptBuilder.GptTypeAppleHfsPlus));
        Assert.Equal("Apple APFS", MbrGptBuilder.DescribeGptType(MbrGptBuilder.GptTypeAppleApfs));
        Guid unknown = Guid.NewGuid();
        Assert.Equal(unknown.ToString(), MbrGptBuilder.DescribeGptType(unknown));
    }

    // =========================================================================
    // 3. Fat32Formatter Tests
    // =========================================================================

    [Fact]
    public void LargeFat32Formatter_BuildsValid128GbBootSectorAndFsInfo()
    {
        // 128 GB in 512-byte sectors (exceeds Windows' built-in 32 GB FAT32 cap!)
        uint sectors128Gb = 268_435_456u;
        var fat = Fat32Formatter.BuildFat32Structures(sectors128Gb, "UNIFUS_128G");

        Assert.Equal(512, fat.BootSector.Length);
        Assert.Equal(0x55, fat.BootSector[510]);
        Assert.Equal(0xAA, fat.BootSector[511]);
        Assert.Equal("FAT32   ", Encoding.ASCII.GetString(fat.BootSector, 82, 8));
        Assert.Equal("UNIFUS_128G", Encoding.ASCII.GetString(fat.BootSector, 71, 11));
        Assert.Equal(64u, fat.SectorsPerCluster); // 32 KB clusters
        Assert.Equal(0x41615252u, BinaryPrimitives.ReadUInt32LittleEndian(fat.FsInfoSector.AsSpan(0, 4)));
        Assert.Equal(0xAA550000u, BinaryPrimitives.ReadUInt32LittleEndian(fat.FsInfoSector.AsSpan(508, 4)));

        // Verify FAT is large enough to index all clusters + 2
        uint dataSectors = sectors128Gb - (fat.ReservedSectors + 2 * fat.SectorsPerFat);
        uint totalClusters = dataSectors / fat.SectorsPerCluster;
        Assert.True((ulong)fat.SectorsPerFat * 128UL >= totalClusters + 2);
    }

    [Fact]
    public void Fat32Formatter_HandlesSmall33Mb4KbSectorsWriteAndValidation()
    {
        // Minimum valid ~33 MB FAT32 (66,600 sectors -> spc=1 -> >= 65525 clusters)
        var small = Fat32Formatter.BuildFat32Structures(66_600, "small!@#");
        Assert.Equal(1u, small.SectorsPerCluster);
        Assert.Equal("SMALL      ", Encoding.ASCII.GetString(small.BootSector, 71, 11));

        // WriteFat32Structures writes primary/backup boot, FSInfo, FAT1, FAT2, RootDir
        using var ms = new MemoryStream();
        Fat32Formatter.WriteFat32Structures(ms, partitionOffsetBytes: 1024, small);
        byte[] buf = ms.ToArray();
        Assert.Equal(0x55, buf[1024 + 510]);
        Assert.Equal(0xAA, buf[1024 + 511]);
        // Backup boot at LBA 6
        Assert.Equal(0x55, buf[1024 + (6 * 512) + 510]);
        // FAT1 initial signature
        Assert.Equal(0x0FFFFFF8u, BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(1024 + (int)(small.ReservedSectors * 512), 4)));
        // FAT2 initial signature
        Assert.Equal(0x0FFFFFF8u, BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(1024 + (int)((small.ReservedSectors + small.SectorsPerFat) * 512), 4)));
        // Root dir volume label
        int rootOff = 1024 + (int)((small.ReservedSectors + 2 * small.SectorsPerFat) * 512);
        Assert.Equal("SMALL      ", Encoding.ASCII.GetString(buf, rootOff, 11));
        Assert.Equal(0x08, buf[rootOff + 11]);

        // SanitizeFatLabel edge cases
        Assert.Equal("UNIFUS     ", Fat32Formatter.SanitizeFatLabel(null));
        Assert.Equal("UNIFUS     ", Fat32Formatter.SanitizeFatLabel("   !!!   "));
        Assert.Equal("ABCDEFGHIJK", Fat32Formatter.SanitizeFatLabel("abcdefghijklmnop"));

        // Validation errors
        Assert.Throws<ArgumentException>(() => Fat32Formatter.BuildFat32Structures(10_000));
        Assert.Throws<ArgumentOutOfRangeException>(() => Fat32Formatter.BuildFat32Structures(100_000, sectorSize: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => Fat32Formatter.BuildFat32Structures(100_000, sectorSize: 300));
        Assert.Throws<ArgumentException>(() => Fat32Formatter.BuildFat32Structures(66_600, clusterSizeBytes: 32768));
    }

    // =========================================================================
    // 4. WindowsUnattendGenerator Tests
    // =========================================================================

    [Fact]
    public void WindowsUnattendGenerator_ContainsAllRufusBypassFlagsAndValidXml()
    {
        var opt = new WindowsCustomizeOptions
        {
            Enabled = true,
            BypassTpmSecureBootRam = true,
            BypassMicrosoftAccount = true,
            CreateLocalAccount = true,
            LocalAccountUsername = "KhmerDev & <Admin>",
            UseSameRegionalOptions = true,
            DisableDataCollection = true,
            DisableBitLockerAutoEncryption = true
        };

        string xml = WindowsUnattendGenerator.GenerateAutounattendXml(opt, "km-KH", "arm64");
        var doc = XDocument.Parse(xml); // Ensures strictly well-formed XML
        Assert.NotNull(doc.Root);

        Assert.Contains("BypassTPMCheck", xml);
        Assert.Contains("BypassSecureBootCheck", xml);
        Assert.Contains("BypassRAMCheck", xml);
        Assert.Contains("BypassNRO", xml);
        Assert.Contains("PreventDeviceEncryption", xml);
        Assert.Contains("<Name>KhmerDev &amp; &lt;Admin&gt;</Name>", xml);
        Assert.Contains("<UILanguage>km-KH</UILanguage>", xml);
        Assert.Contains("<ProtectYourPC>3</ProtectYourPC>", xml);
        Assert.Contains(@"processorArchitecture=""arm64""", xml);
    }

    [Fact]
    public void WindowsUnattendGenerator_HandlesMinimalOptionsAndNull()
    {
        Assert.Throws<ArgumentNullException>(() => WindowsUnattendGenerator.GenerateAutounattendXml(null!));

        var emptyOpt = new WindowsCustomizeOptions
        {
            BypassTpmSecureBootRam = false,
            BypassMicrosoftAccount = false,
            CreateLocalAccount = false,
            UseSameRegionalOptions = false,
            DisableDataCollection = false,
            DisableBitLockerAutoEncryption = false
        };
        string xml = WindowsUnattendGenerator.GenerateAutounattendXml(emptyOpt);
        var doc = XDocument.Parse(xml);
        Assert.Empty(doc.Root!.Elements());
    }

    // =========================================================================
    // 5. VentoyMultiBootEngine Tests
    // =========================================================================

    [Fact]
    public void VentoyGrubConfigGenerator_SupportsAllOperatingSystemsAndEdgeCases()
    {
        var cfg = new MultiBootPluginConfig();
        string grub = VentoyMultiBootEngine.GenerateGrubMultiBootConfig(cfg);

        Assert.Contains("casper/vmlinuz", grub);       // Ubuntu / Mint / Pop!_OS
        Assert.Contains("live/vmlinuz", grub);         // Debian / Kali / GParted
        Assert.Contains("images/pxeboot/vmlinuz", grub); // Fedora / RHEL
        Assert.Contains("arch/boot/x86_64/vmlinuz-linux", grub); // Arch / Manjaro
        Assert.Contains("/unifus/wimboot", grub);      // Windows ISO/WIM
        Assert.Contains("bootaa64.efi", grub);         // ARM64 UEFI chainload
        Assert.Contains("/EFI/OC/OpenCore.efi", grub); // macOS OpenCore
        Assert.Contains("fwsetup", grub);              // UEFI Firmware Settings

        // Null config and invalid timeout fall back cleanly
        var badCfg = new MultiBootPluginConfig
        {
            Control = [new() { Key = "VTOY_MENU_TIMEOUT", Value = "invalid" }]
        };
        string grub2 = VentoyMultiBootEngine.GenerateGrubMultiBootConfig(badCfg);
        Assert.Contains("set timeout=10", grub2);

        string grubNull = VentoyMultiBootEngine.GenerateGrubMultiBootConfig(null);
        Assert.Contains("set timeout=10", grubNull);

        string theme = VentoyMultiBootEngine.GenerateAngkorGoldGrubTheme();
        Assert.Contains("boot_menu", theme);
        Assert.Contains("UNIFUS MultiBoot", theme);
    }

    [Fact]
    public async Task VentoyMultiBootEngine_CoreFilesPluginScanAndCopyWorkEndToEnd()
    {
        string tmpRoot = CreateTempDir();
        string cacheDir = Path.Combine(tmpRoot, "cache");
        string dataRoot = Path.Combine(tmpRoot, "data");
        string efiRoot = Path.Combine(tmpRoot, "efi");
        string srcDir = Path.Combine(tmpRoot, "src");
        Directory.CreateDirectory(dataRoot);
        Directory.CreateDirectory(efiRoot);
        Directory.CreateDirectory(srcDir);

        try
        {
            var catalog = new BootloaderCatalogService(cacheDir);
            string fakeGrub = Path.Combine(srcDir, "grubx64.efi");
            await File.WriteAllBytesAsync(fakeGrub, [0x4D, 0x5A, 0x90, 0x00]);
            catalog.ImportLocalPayload(fakeGrub, "grubx64.efi");

            var engine = new VentoyMultiBootEngine(catalog, new Iso9660Inspector());
            var drive = new UsbDriveInfo { PhysicalDriveNumber = 2, InterfaceType = "USB", IsRemovable = true, SizeBytes = 32UL * 1024 * 1024 * 1024 };
            var installOpts = new MultiBootInstallOptions
            {
                TargetDrive = drive,
                EnableSecureBoot = true,
                InstallWindowsBypassTemplates = true,
                IncludeOpenCoreStub = true
            };
            var pluginCfg = new MultiBootPluginConfig();
            pluginCfg.MenuAliases.Add(new MultiBootMenuAlias { Image = "/ISO/ubuntu-24.04.iso", Alias = "Ubuntu LTS" });

            // 1. Write MultiBoot Core Files
            await engine.WriteMultiBootCoreFilesAsync(dataRoot, efiRoot, installOpts, pluginCfg);
            Assert.True(File.Exists(Path.Combine(efiRoot, "EFI", "BOOT", "BOOTX64.EFI")));
            Assert.True(File.Exists(Path.Combine(efiRoot, "grub", "grub.cfg")));
            Assert.True(File.Exists(Path.Combine(efiRoot, "unifus", "themes", "angkor-gold", "theme.txt")));
            Assert.True(Directory.Exists(Path.Combine(efiRoot, "EFI", "OC")));
            Assert.True(File.Exists(Path.Combine(dataRoot, "unifus", "version.txt")));
            Assert.True(File.Exists(Path.Combine(dataRoot, "unifus", "secureboot.flag")));
            Assert.True(File.Exists(Path.Combine(dataRoot, "unifus", "win11_bypass_unattend.xml")));
            Assert.True(File.Exists(Path.Combine(dataRoot, "unifus", "unifus.json")));
            Assert.True(File.Exists(Path.Combine(dataRoot, "ventoy", "ventoy.json")));

            // 2. Disable SecureBoot update must remove stale secureboot.flag
            installOpts.EnableSecureBoot = false;
            await engine.WriteMultiBootCoreFilesAsync(dataRoot, efiRoot, installOpts, pluginCfg);
            Assert.False(File.Exists(Path.Combine(dataRoot, "unifus", "secureboot.flag")));

            // 3. LoadPluginConfig round-trip & fallback to ventoy.json
            var loaded = engine.LoadPluginConfig(dataRoot);
            Assert.Single(loaded.MenuAliases);
            Assert.Equal("Ubuntu LTS", loaded.MenuAliases[0].Alias);

            File.Delete(Path.Combine(dataRoot, "unifus", "unifus.json"));
            var loadedFallback = engine.LoadPluginConfig(dataRoot);
            Assert.Single(loadedFallback.MenuAliases);

            // 4. CopyIsoToMultiBootDriveAsync & self-copy safety
            string srcIso = Path.Combine(srcDir, "ubuntu-24.04.iso");
            byte[] isoBytes = Encoding.ASCII.GetBytes("FAKE_ISO_CONTENT_123456");
            await File.WriteAllBytesAsync(srcIso, isoBytes);
            await engine.CopyIsoToMultiBootDriveAsync(srcIso, dataRoot, "ISO");

            string copiedPath = Path.Combine(dataRoot, "ISO", "ubuntu-24.04.iso");
            Assert.Equal(isoBytes, await File.ReadAllBytesAsync(copiedPath));

            // Self-copy must NOT truncate file to 0 bytes
            await engine.CopyIsoToMultiBootDriveAsync(copiedPath, dataRoot, "ISO");
            Assert.Equal(isoBytes, await File.ReadAllBytesAsync(copiedPath));

            await Assert.ThrowsAsync<FileNotFoundException>(() =>
                engine.CopyIsoToMultiBootDriveAsync(Path.Combine(srcDir, "missing.iso"), dataRoot));

            // 5. ScanBootableImages (includes valid types, ignores .txt and $RECYCLE.BIN)
            await File.WriteAllBytesAsync(Path.Combine(dataRoot, "ISO", "darwin-recovery.dmg"), new byte[128]);
            await File.WriteAllTextAsync(Path.Combine(dataRoot, "ISO", "readme.txt"), "ignore me");
            Directory.CreateDirectory(Path.Combine(dataRoot, "$RECYCLE.BIN"));
            await File.WriteAllBytesAsync(Path.Combine(dataRoot, "$RECYCLE.BIN", "deleted.iso"), new byte[64]);

            var scanned = engine.ScanBootableImages(dataRoot);
            Assert.Equal(2, scanned.Count);
            var ubuntu = scanned.Single(i => i.FileName == "ubuntu-24.04.iso");
            Assert.Equal(OsFamily.Linux, ubuntu.OsFamily);
            Assert.Equal("Ubuntu LTS", ubuntu.Alias);
            var darwin = scanned.Single(i => i.FileName == "darwin-recovery.dmg");
            Assert.Equal(OsFamily.MacOs, darwin.OsFamily);

            // 6. Helper methods
            Assert.Equal(OsFamily.MacOs, VentoyMultiBootEngine.QuickClassifyFileName("darwin-recovery.dmg"));
            Assert.Equal(OsFamily.Windows, VentoyMultiBootEngine.QuickClassifyFileName("Win11_24H2.iso"));
            Assert.Equal(OsFamily.Bsd, VentoyMultiBootEngine.QuickClassifyFileName("FreeBSD-14.iso"));
            Assert.Equal(OsFamily.Dos, VentoyMultiBootEngine.QuickClassifyFileName("freedos13.iso"));
            Assert.Equal(OsFamily.Utility, VentoyMultiBootEngine.QuickClassifyFileName("gparted-live.iso"));
            Assert.Equal(OsFamily.Unknown, VentoyMultiBootEngine.QuickClassifyFileName(null));
            Assert.Equal(@"E:\", VentoyMultiBootEngine.EnsureTrailingSlash("E"));
            Assert.Equal(@"E:\", VentoyMultiBootEngine.EnsureTrailingSlash("E:"));
            Assert.Equal(@"E:\", VentoyMultiBootEngine.EnsureTrailingSlash(@"E:\"));
            Assert.Equal("UNIFUS", VentoyMultiBootEngine.SanitizeLabel("   !!!   "));
        }
        finally
        {
            Directory.Delete(tmpRoot, recursive: true);
        }
    }

    // =========================================================================
    // 6. PersistenceFileBuilder Tests
    // =========================================================================

    [Fact]
    public async Task PersistenceFileBuilder_SuperblockAndFileCreationWork()
    {
        byte[] sb = PersistenceFileBuilder.BuildExtSuperblock(262_144, 4096, "casper-rw");
        Assert.Equal(1024, sb.Length);
        Assert.Equal(PersistenceFileBuilder.ExtMagic, BinaryPrimitives.ReadUInt16LittleEndian(sb.AsSpan(56, 2)));
        Assert.StartsWith("casper-rw", Encoding.ASCII.GetString(sb, 120, 16).TrimEnd('\0'));

        // Small block count (<64) must not underflow, null label must not throw
        byte[] sbSmall = PersistenceFileBuilder.BuildExtSuperblock(32, 1024, null);
        Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(sbSmall.AsSpan(12, 4)));
        Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(sbSmall.AsSpan(20, 4))); // s_first_data_block = 1 for 1024B

        Assert.Throws<ArgumentOutOfRangeException>(() => PersistenceFileBuilder.BuildExtSuperblock(0, 4096, "x"));
        Assert.Throws<ArgumentOutOfRangeException>(() => PersistenceFileBuilder.BuildExtSuperblock(1000, 512, "x"));

        string tmpDir = CreateTempDir();
        try
        {
            string outFile = Path.Combine(tmpDir, "casper-rw.dat");
            double lastPct = 0;
            var prog = new Progress<double>(p => lastPct = p);
            await PersistenceFileBuilder.CreateExtPersistenceImageAsync(outFile, 64, "writable", prog);

            var fi = new FileInfo(outFile);
            Assert.Equal(64L * 1024 * 1024, fi.Length);

            byte[] readSb = new byte[1024];
            await using (var fs = File.OpenRead(outFile))
            {
                fs.Position = 1024;
                await fs.ReadExactlyAsync(readSb);
            }
            Assert.Equal(PersistenceFileBuilder.ExtMagic, BinaryPrimitives.ReadUInt16LittleEndian(readSb.AsSpan(56, 2)));
            Assert.StartsWith("writable", Encoding.ASCII.GetString(readSb, 120, 16).TrimEnd('\0'));

            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
                PersistenceFileBuilder.CreateExtPersistenceImageAsync(outFile, 16));
            await Assert.ThrowsAsync<ArgumentException>(() =>
                PersistenceFileBuilder.CreateExtPersistenceImageAsync("", 64));
        }
        finally
        {
            Directory.Delete(tmpDir, recursive: true);
        }
    }

    // =========================================================================
    // 7. UsbDriveService & Win32DiskInterop Tests
    // =========================================================================

    [Fact]
    public void UsbSafetyGuardrail_AndHelpersWorkCorrectly()
    {
        Assert.False(UsbDriveService.ValidateTargetSafety(null).IsSafe);

        var osDisk = new UsbDriveInfo
        {
            PhysicalDriveNumber = 0,
            InterfaceType = "NVMe",
            IsSystemOrBootDisk = true,
            SizeBytes = 512UL * 1024 * 1024 * 1024
        };
        Assert.False(UsbDriveService.ValidateTargetSafety(osDisk).IsSafe);

        var fixedSata = new UsbDriveInfo
        {
            PhysicalDriveNumber = 1,
            InterfaceType = "SATA",
            IsRemovable = false,
            IsSystemOrBootDisk = false,
            SizeBytes = 1000UL * 1024 * 1024 * 1024
        };
        Assert.False(UsbDriveService.ValidateTargetSafety(fixedSata).IsSafe);

        var badSectorDrive = new UsbDriveInfo
        {
            PhysicalDriveNumber = 2,
            InterfaceType = "USB",
            IsRemovable = true,
            SectorSize = 0,
            SizeBytes = 32UL * 1024 * 1024 * 1024
        };
        Assert.False(UsbDriveService.ValidateTargetSafety(badSectorDrive).IsSafe);

        var nullInterfaceDrive = new UsbDriveInfo
        {
            PhysicalDriveNumber = 2,
            InterfaceType = null!,
            IsRemovable = false,
            SizeBytes = 32UL * 1024 * 1024 * 1024
        };
        Assert.False(UsbDriveService.ValidateTargetSafety(nullInterfaceDrive).IsSafe);

        var safeUsb = new UsbDriveInfo
        {
            PhysicalDriveNumber = 2,
            InterfaceType = "USB",
            IsRemovable = true,
            IsSystemOrBootDisk = false,
            SizeBytes = 32UL * 1024 * 1024 * 1024
        };
        Assert.True(UsbDriveService.ValidateTargetSafety(safeUsb).IsSafe);

        // ParseVidPid
        var (vid, pid) = UsbDriveService.ParseVidPid(@"USBSTOR\DISK&VEN_SANDISK\VID_0781&PID_55a3&REV_1.00");
        Assert.Equal("0781", vid);
        Assert.Equal("55A3", pid);
        Assert.Equal(("", ""), UsbDriveService.ParseVidPid(null));

        // DetectMultiBootStatus
        string tmpDir = CreateTempDir();
        try
        {
            Directory.CreateDirectory(Path.Combine(tmpDir, "unifus"));
            File.WriteAllText(Path.Combine(tmpDir, "unifus", "version.txt"), "1.0.0");
            File.WriteAllText(Path.Combine(tmpDir, "unifus", "secureboot.flag"), "1");
            var mbDrive = new UsbDriveInfo { DriveLetters = [tmpDir], PartitionStyle = "GPT" };
            UsbDriveService.DetectMultiBootStatus(mbDrive);
            Assert.True(mbDrive.IsUnifusMultiBoot);
            Assert.True(mbDrive.SecureBootConfigured);
            Assert.Equal("1.0.0", mbDrive.MultiBootVersion);
        }
        finally
        {
            Directory.Delete(tmpDir, recursive: true);
        }

        // Win32DiskInterop validation
        _ = Win32DiskInterop.IsAdministrator();
        using var invalidHandle = new SafeFileHandle(IntPtr.Zero, ownsHandle: false);
        Assert.Throws<ArgumentNullException>(() => Win32DiskInterop.WriteSectors(invalidHandle, 0, null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => Win32DiskInterop.WriteSectors(invalidHandle, 0, new byte[512], sectorSize: 0));
        Assert.Throws<ArgumentException>(() => Win32DiskInterop.WriteSectors(invalidHandle, 0, new byte[100], sectorSize: 512));
        Assert.Throws<ArgumentOutOfRangeException>(() => Win32DiskInterop.ReadSectors(invalidHandle, 0, 1, sectorSize: 0));
        Assert.Empty(Win32DiskInterop.ReadSectors(invalidHandle, 0, 0, sectorSize: 512));
        Win32DiskInterop.ReleaseVolumeHandles([]);
    }

    // =========================================================================
    // 8. Iso9660Inspector Tests
    // =========================================================================

    [Fact]
    public async Task Iso9660Inspector_DetectsSyntheticAppleDmgAndComputesChecksums()
    {
        string tmpDmg = Path.Combine(Path.GetTempPath(), $"unifus_test_{Guid.NewGuid():N}.dmg");
        try
        {
            byte[] data = new byte[4096];
            Encoding.ASCII.GetBytes("koly", data.AsSpan(data.Length - 512, 4));
            await File.WriteAllBytesAsync(tmpDmg, data);

            var inspector = new Iso9660Inspector();
            var info = await inspector.InspectAsync(tmpDmg);

            Assert.Equal(OsFamily.MacOs, info.DetectedOs);
            Assert.True(info.IsAppleDmg);
            Assert.True(info.SupportsMacOpenCore);
            Assert.Equal(WriteMode.MacOsOpenCore, info.RecommendedWriteMode);

            var hashes = await inspector.ComputeChecksumsAsync(tmpDmg);
            Assert.Equal(32, hashes.Md5.Length);
            Assert.Equal(40, hashes.Sha1.Length);
            Assert.Equal(64, hashes.Sha256.Length);
            Assert.Equal(128, hashes.Sha512.Length);
        }
        finally
        {
            if (File.Exists(tmpDmg)) File.Delete(tmpDmg);
        }
    }

    [Fact]
    public async Task Iso9660Inspector_ParsesSyntheticWindowsIsoWithElToritoAndMultiExtentWim()
    {
        string tmpIso = Path.Combine(Path.GetTempPath(), $"unifus_win11_{Guid.NewGuid():N}.iso");
        try
        {
            // Layout (2048-byte sectors):
            // Sector 0: ISOHybrid MBR
            // Sector 16: Primary Volume Descriptor (root at LBA 20)
            // Sector 17: El Torito Boot Record (catalog at LBA 19)
            // Sector 18: Volume Descriptor Set Terminator
            // Sector 19: El Torito Boot Catalog (BIOS + UEFI)
            // Sector 20: Root Directory (SOURCES dir at LBA 21, EFI dir at LBA 22)
            // Sector 21: SOURCES Directory (BOOT.WIM + multi-extent >4GB INSTALL.WIM)
            // Sector 22: EFI Directory (BOOT dir at LBA 23)
            // Sector 23: EFI/BOOT Directory (BOOTX64.EFI, BOOTAA64.EFI)
            byte[] iso = new byte[24 * 2048];

            // Sector 0: ISOHybrid MBR
            byte[] mbr = MbrGptBuilder.BuildMbr([new MbrPartitionSpec(MbrGptBuilder.MbrTypeFat32Lba, 1, 23, true)]);
            Array.Copy(mbr, 0, iso, 0, 512);

            // Sector 16: PVD
            int pvd = 16 * 2048;
            iso[pvd] = 0x01;
            Encoding.ASCII.GetBytes("CD001", iso.AsSpan(pvd + 1, 5));
            Encoding.ASCII.GetBytes("CCCOMA_X64FRE_EN-US_DV9         ", iso.AsSpan(pvd + 40, 32));
            BinaryPrimitives.WriteUInt32LittleEndian(iso.AsSpan(pvd + 156 + 2, 4), 20);   // Root LBA
            BinaryPrimitives.WriteUInt32LittleEndian(iso.AsSpan(pvd + 156 + 10, 4), 2048); // Root len

            // Sector 17: El Torito Boot Record
            int et = 17 * 2048;
            iso[et] = 0x00;
            Encoding.ASCII.GetBytes("CD001", iso.AsSpan(et + 1, 5));
            Encoding.ASCII.GetBytes("EL TORITO SPECIFICATION", iso.AsSpan(et + 7, 23));
            BinaryPrimitives.WriteUInt32LittleEndian(iso.AsSpan(et + 71, 4), 19); // Catalog LBA

            // Sector 18: Terminator
            int term = 18 * 2048;
            iso[term] = 0xFF;
            Encoding.ASCII.GetBytes("CD001", iso.AsSpan(term + 1, 5));

            // Sector 19: El Torito Catalog (BIOS default + UEFI section header)
            int cat = 19 * 2048;
            iso[cat] = 0x01; // Validation entry
            iso[cat + 1] = 0x00; // BIOS x86
            iso[cat + 30] = 0x55;
            iso[cat + 31] = 0xAA;
            iso[cat + 64] = 0x91; // Final section header
            iso[cat + 65] = 0xEF; // UEFI

            // Sector 20: Root dir entries
            int pos = 20 * 2048;
            pos += WriteIsoDirRecord(iso, pos, "SOURCES", extentLba: 21, dataLen: 2048, flags: 0x02);
            pos += WriteIsoDirRecord(iso, pos, "EFI", extentLba: 22, dataLen: 2048, flags: 0x02);

            // Sector 21: SOURCES dir entries (multi-extent 5 GB install.wim!)
            pos = 21 * 2048;
            pos += WriteIsoDirRecord(iso, pos, "BOOT.WIM;1", extentLba: 24, dataLen: 500_000, flags: 0x00);
            pos += WriteIsoDirRecord(iso, pos, "INSTALL.WIM;1", extentLba: 25, dataLen: 3_000_000_000u, flags: 0x80);
            pos += WriteIsoDirRecord(iso, pos, "INSTALL.WIM;1", extentLba: 26, dataLen: 2_000_000_000u, flags: 0x00);

            // Sector 22: EFI dir
            pos = 22 * 2048;
            WriteIsoDirRecord(iso, pos, "BOOT", extentLba: 23, dataLen: 2048, flags: 0x02);

            // Sector 23: EFI/BOOT dir
            pos = 23 * 2048;
            pos += WriteIsoDirRecord(iso, pos, "BOOTX64.EFI;1", extentLba: 27, dataLen: 1024, flags: 0x00);
            WriteIsoDirRecord(iso, pos, "BOOTAA64.EFI;1", extentLba: 28, dataLen: 1024, flags: 0x00);

            await File.WriteAllBytesAsync(tmpIso, iso);

            var inspector = new Iso9660Inspector();
            var info = await inspector.InspectAsync(tmpIso);

            Assert.Equal(OsFamily.Windows, info.DetectedOs);
            Assert.True(info.IsIsoHybrid);
            Assert.True(info.HasBiosBoot);
            Assert.True(info.HasUefiBoot);
            Assert.True(info.HasUefiArm64);
            Assert.True(info.HasLargeInstallWim);
            Assert.Equal(5_000_000_000UL, info.LargestFileBytes);
            Assert.Equal(FileSystemType.Ntfs, info.RecommendedFileSystem);
            Assert.Equal(WriteMode.IsoExtract, info.RecommendedWriteMode);
            Assert.True(info.SupportsWindowsCustomize);
            Assert.Contains("UEFI x64", info.BootCapabilitiesSummary);
            Assert.Contains("UEFI ARM64", info.BootCapabilitiesSummary);
        }
        finally
        {
            if (File.Exists(tmpIso)) File.Delete(tmpIso);
        }
    }

    [Fact]
    public async Task Iso9660Inspector_PreservesDdRawModeForRawDiskImagesAndChecksKnownHashVectors()
    {
        string tmpDir = CreateTempDir();
        try
        {
            var inspector = new Iso9660Inspector();

            // .img named ubuntu must recommend DdRawImage (NOT IsoExtract!)
            string ubuntuImg = Path.Combine(tmpDir, "ubuntu-24.04-arm64.img");
            byte[] mbr = MbrGptBuilder.BuildMbr([new MbrPartitionSpec(MbrGptBuilder.MbrTypeLinux, 2048, 10000, true)]);
            await File.WriteAllBytesAsync(ubuntuImg, mbr);

            var imgInfo = await inspector.InspectAsync(ubuntuImg);
            Assert.Equal(OsFamily.Linux, imgInfo.DetectedOs);
            Assert.Equal("Ubuntu Linux", imgInfo.OsDisplayName);
            Assert.Equal(WriteMode.DdRawImage, imgInfo.RecommendedWriteMode);

            // .efi & .wim
            string efiFile = Path.Combine(tmpDir, "Shell.efi");
            await File.WriteAllBytesAsync(efiFile, [0x4D, 0x5A]);
            var efiInfo = await inspector.InspectAsync(efiFile);
            Assert.Equal(OsFamily.Utility, efiInfo.DetectedOs);
            Assert.True(efiInfo.HasUefiBoot);

            string wimFile = Path.Combine(tmpDir, "install.wim");
            await File.WriteAllBytesAsync(wimFile, Encoding.ASCII.GetBytes("MSWIM"));
            var wimInfo = await inspector.InspectAsync(wimFile);
            Assert.Equal(OsFamily.Windows, wimInfo.DetectedOs);
            Assert.True(wimInfo.SupportsWindowsCustomize);

            // Known SHA-256 / MD5 / SHA-1 test vector for "abc"
            string abcFile = Path.Combine(tmpDir, "abc.bin");
            await File.WriteAllBytesAsync(abcFile, Encoding.ASCII.GetBytes("abc"));
            var hashes = await inspector.ComputeChecksumsAsync(abcFile);
            Assert.Equal("900150983cd24fb0d6963f7d28e17f72", hashes.Md5);
            Assert.Equal("a9993e364706816aba3e25717850c26c9cd0d89d", hashes.Sha1);
            Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", hashes.Sha256);

            // Empty file checksum still reports 100%
            string emptyFile = Path.Combine(tmpDir, "empty.bin");
            await File.WriteAllBytesAsync(emptyFile, []);
            double reported = 0;
            var emptyHash = await inspector.ComputeChecksumsAsync(emptyFile, new Progress<double>(p => reported = p));
            Assert.Equal("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", emptyHash.Sha256);

            Assert.Throws<FileNotFoundException>(() => inspector.Inspect(Path.Combine(tmpDir, "does_not_exist.iso")));
        }
        finally
        {
            Directory.Delete(tmpDir, recursive: true);
        }
    }

    private static int WriteIsoDirRecord(byte[] buf, int offset, string name, uint extentLba, uint dataLen, byte flags)
    {
        byte[] nameBytes = Encoding.ASCII.GetBytes(name);
        int len = 33 + nameBytes.Length;
        if (len % 2 != 0) len++;
        buf[offset] = (byte)len;
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(offset + 2, 4), extentLba);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(offset + 10, 4), dataLen);
        buf[offset + 25] = flags;
        buf[offset + 32] = (byte)nameBytes.Length;
        Array.Copy(nameBytes, 0, buf, offset + 33, nameBytes.Length);
        return len;
    }

    // =========================================================================
    // 9. BootloaderCatalogService Tests
    // =========================================================================

    [Fact]
    public async Task BootloaderCatalogService_PayloadsImportDownloadAndSecurityWork()
    {
        string tmpDir = CreateTempDir();
        try
        {
            var svc = new BootloaderCatalogService(tmpDir);
            Assert.NotEmpty(svc.GetBootloaderPayloads());
            Assert.NotEmpty(svc.GetOfficialOsCatalog());
            Assert.False(svc.IsPayloadInstalled("wimboot"));

            // Path traversal rejection
            Assert.Throws<ArgumentException>(() => svc.GetPayloadLocalPath(""));
            Assert.Throws<ArgumentException>(() => svc.GetPayloadLocalPath(@"..\evil.efi"));
            Assert.Throws<ArgumentException>(() => svc.GetPayloadLocalPath("sub/evil.efi"));

            // Local import
            string src = Path.Combine(tmpDir, "src_wimboot");
            await File.WriteAllBytesAsync(src, [1, 2, 3, 4]);
            svc.ImportLocalPayload(src, "wimboot");
            Assert.True(svc.IsPayloadInstalled("wimboot"));
            // Self-import no-op
            svc.ImportLocalPayload(svc.GetPayloadLocalPath("wimboot"), "wimboot");
            Assert.Throws<FileNotFoundException>(() => svc.ImportLocalPayload(Path.Combine(tmpDir, "nope"), "wimboot"));

            // Mock HTTP binary download succeeds
            var payload = svc.GetBootloaderPayloads()[0];
            using var okHandler = new StubHttpHandler(HttpStatusCode.OK, "application/octet-stream", [0xDE, 0xAD, 0xBE, 0xEF]);
            string downloaded = await svc.DownloadPayloadAsync(payload, okHandler);
            Assert.True(File.Exists(downloaded));
            Assert.Equal([0xDE, 0xAD, 0xBE, 0xEF], await File.ReadAllBytesAsync(downloaded));

            // Mock HTTP HTML page is rejected & leaves no .downloading temp file
            var htmlPayload = svc.GetBootloaderPayloads()[2];
            using var htmlHandler = new StubHttpHandler(HttpStatusCode.OK, "text/html", Encoding.UTF8.GetBytes("<html>Not a binary</html>"));
            await Assert.ThrowsAsync<InvalidOperationException>(() => svc.DownloadPayloadAsync(htmlPayload, htmlHandler));
            Assert.False(File.Exists(svc.GetPayloadLocalPath(htmlPayload.FileName)));
            Assert.False(File.Exists(svc.GetPayloadLocalPath(htmlPayload.FileName) + ".downloading"));
        }
        finally
        {
            Directory.Delete(tmpDir, recursive: true);
        }
    }

    private sealed class StubHttpHandler(HttpStatusCode status, string contentType, byte[] body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var resp = new HttpResponseMessage(status)
            {
                Content = new ByteArrayContent(body)
            };
            resp.Content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
            resp.Content.Headers.ContentLength = body.Length;
            return Task.FromResult(resp);
        }
    }

    // =========================================================================
    // 10. ProcessRunner Tests
    // =========================================================================

    [Fact]
    public async Task ProcessRunner_CapturesStdoutStderrStdinAndFindsTools()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => ProcessRunner.RunAsync("", ""));

        var lines = new List<string>();
        var res = await ProcessRunner.RunAsync("cmd.exe", "/c echo UNIFUS_OK", onOutputLine: line => lines.Add(line));
        Assert.Equal(0, res.ExitCode);
        Assert.Contains("UNIFUS_OK", res.StdOut);
        Assert.Contains(lines, l => l.Contains("UNIFUS_OK"));

        var failRes = await ProcessRunner.RunAsync("cmd.exe", "/c exit 7");
        Assert.Equal(7, failRes.ExitCode);

        var stdinRes = await ProcessRunner.RunAsync("findstr.exe", "MATCH", stdinInput: "skip\r\nMATCH_LINE\r\n");
        Assert.Equal(0, stdinRes.ExitCode);
        Assert.Contains("MATCH_LINE", stdinRes.StdOut);

        Assert.NotNull(ProcessRunner.FindToolOnPath("cmd.exe"));
        Assert.Null(ProcessRunner.FindToolOnPath("definitely_nonexistent_tool_unifus_12345.exe"));
        Assert.Null(ProcessRunner.FindToolOnPath());
    }

    // =========================================================================
    // 11. RufusFlashEngine & Models Tests
    // =========================================================================

    [Fact]
    public async Task RufusFlashEngine_ValidationsAndHelpersWork()
    {
        Assert.Equal("UNIFUS", RufusFlashEngine.SanitizeLabel(null));
        Assert.Equal("UNIFUS", RufusFlashEngine.SanitizeLabel("@@@"));
        Assert.Equal("MY_USB-1234", RufusFlashEngine.SanitizeLabel("MY_USB-123456789"));

        string freeLetter = RufusFlashEngine.FindUnusedDriveLetter();
        Assert.Equal(1, freeLetter.Length);
        Assert.InRange(freeLetter[0], 'D', 'Z');

        string tmpDir = CreateTempDir();
        try
        {
            var engine = new RufusFlashEngine(new BootloaderCatalogService(tmpDir));
            var osDisk = new UsbDriveInfo { PhysicalDriveNumber = 0, InterfaceType = "NVMe", IsSystemOrBootDisk = true, SizeBytes = 512UL * 1024 * 1024 * 1024 };

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                engine.FlashAsync(new RufusFlashOptions { TargetDrive = osDisk }));

            var badDrive = new UsbDriveInfo { PhysicalDriveNumber = -1, SectorSize = 512, SizeBytes = 1024 };
            await Assert.ThrowsAsync<ArgumentException>(() =>
                engine.BackupUsbToImageAsync(badDrive, Path.Combine(tmpDir, "b.img")));
            await Assert.ThrowsAsync<ArgumentException>(() =>
                engine.RunBadBlocksCheckAsync(badDrive, 1));
            await Assert.ThrowsAsync<ArgumentException>(() =>
                engine.BackupUsbToImageAsync(new UsbDriveInfo { PhysicalDriveNumber = 2, SectorSize = 512, SizeBytes = 1024 }, ""));
        }
        finally
        {
            Directory.Delete(tmpDir, recursive: true);
        }
    }

    [Fact]
    public void Models_FormattersAndDisplaySummariesWork()
    {
        Assert.Equal("512 B", PartitionEntryInfo.FormatBytes(512));
        Assert.Equal("1 KB", PartitionEntryInfo.FormatBytes(1024));
        Assert.Equal("1.5 MB", PartitionEntryInfo.FormatBytes(1536 * 1024));
        Assert.Equal("32 GB", PartitionEntryInfo.FormatBytes(32UL * 1024 * 1024 * 1024));
        Assert.Equal("2 TB", PartitionEntryInfo.FormatBytes(2UL * 1024 * 1024 * 1024 * 1024));

        var drive = new UsbDriveInfo
        {
            PhysicalDriveNumber = 3,
            Model = "SanDisk Extreme",
            VolumeLabel = "UNIFUS",
            SizeBytes = 64UL * 1024 * 1024 * 1024,
            DriveLetters = ["E:"],
            IsUnifusMultiBoot = true
        };
        Assert.Equal(@"\\.\PhysicalDrive3", drive.DevicePath);
        Assert.Equal("E:", drive.PrimaryDriveLetter);
        Assert.Contains("[E:] UNIFUS (SanDisk Extreme)", drive.DisplayTitle);
        Assert.Contains("MultiBoot", drive.ToString());

        var report = new FlashProgressReport { SpeedBytesPerSecond = 100 * 1024 * 1024 };
        Assert.Equal("100 MB/s", report.SpeedFormatted);
        Assert.Equal(string.Empty, new FlashProgressReport { SpeedBytesPerSecond = 0 }.SpeedFormatted);

        var log = new OperationLogEntry { Severity = LogSeverity.Success, Category = "Test", Message = "Done" };
        Assert.Contains("[SUCCESS] [Test] Done", log.FormattedLine);
    }

    [Fact]
    public void Fat32Formatter_WriteFat32Structures_ZeroesStaleFatSectors()
    {
        var meta = Fat32Formatter.BuildFat32Structures(66_600, "CLEAN_FAT");
        long totalRequired = 1024L + ((long)(meta.ReservedSectors + (2 * meta.SectorsPerFat) + meta.SectorsPerCluster) * 512L);
        byte[] dirty = new byte[totalRequired];
        Array.Fill(dirty, (byte)0xAA);

        using var ms = new MemoryStream(dirty);
        Fat32Formatter.WriteFat32Structures(ms, partitionOffsetBytes: 1024, meta);

        // Verify OEM name updated and FAT1/FAT2 sectors after sector 0 are completely zeroed
        Assert.Equal("UNIFUS12", Encoding.ASCII.GetString(dirty, 1024 + 3, 8));

        long fat1Sec1 = 1024L + ((meta.ReservedSectors + 1L) * 512L);
        long fat2Sec1 = 1024L + ((meta.ReservedSectors + meta.SectorsPerFat + 1L) * 512L);
        Assert.Equal(0, dirty[fat1Sec1]);
        Assert.Equal(0, dirty[fat1Sec1 + 511]);
        Assert.Equal(0, dirty[fat2Sec1]);
        Assert.Equal(0, dirty[fat2Sec1 + 511]);
    }

    [Fact]
    public async Task Iso9660Inspector_DualPvdAndJoliet_DoesNotDoubleCountFileSize()
    {
        string tmpIso = Path.Combine(Path.GetTempPath(), $"unifus_joliet_{Guid.NewGuid():N}.iso");
        try
        {
            // Layout: PVD (16) -> Joliet SVD (17) -> Terminator (18) -> PVD Root (20) -> PVD SOURCES (21) -> Joliet Root (22) -> Joliet SOURCES (23)
            byte[] iso = new byte[24 * 2048];

            // Sector 16: PVD
            int pvd = 16 * 2048;
            iso[pvd] = 0x01;
            Encoding.ASCII.GetBytes("CD001", iso.AsSpan(pvd + 1, 5));
            Encoding.ASCII.GetBytes("WIN11_DUAL_TREE                 ", iso.AsSpan(pvd + 40, 32));
            BinaryPrimitives.WriteUInt32LittleEndian(iso.AsSpan(pvd + 156 + 2, 4), 20);
            BinaryPrimitives.WriteUInt32LittleEndian(iso.AsSpan(pvd + 156 + 10, 4), 2048);

            // Sector 17: Joliet SVD (%/@ escape sequence at 88..90)
            int svd = 17 * 2048;
            iso[svd] = 0x02;
            Encoding.ASCII.GetBytes("CD001", iso.AsSpan(svd + 1, 5));
            iso[svd + 88] = 0x25; iso[svd + 89] = 0x2F; iso[svd + 90] = 0x45;
            BinaryPrimitives.WriteUInt32LittleEndian(iso.AsSpan(svd + 156 + 2, 4), 22);
            BinaryPrimitives.WriteUInt32LittleEndian(iso.AsSpan(svd + 156 + 10, 4), 2048);

            // Sector 18: Terminator
            int term = 18 * 2048;
            iso[term] = 0xFF;
            Encoding.ASCII.GetBytes("CD001", iso.AsSpan(term + 1, 5));

            // Sector 20 & 21: PVD tree (2.5 GB install.wim)
            WriteIsoDirRecord(iso, 20 * 2048, "SOURCES", extentLba: 21, dataLen: 2048, flags: 0x02);
            WriteIsoDirRecord(iso, 21 * 2048, "INSTALL.WIM;1", extentLba: 24, dataLen: 2_500_000_000u, flags: 0x00);

            // Sector 22 & 23: Joliet UTF-16BE tree (same 2.5 GB install.wim)
            WriteJolietDirRecord(iso, 22 * 2048, "sources", extentLba: 23, dataLen: 2048, flags: 0x02);
            WriteJolietDirRecord(iso, 23 * 2048, "install.wim;1", extentLba: 24, dataLen: 2_500_000_000u, flags: 0x00);

            await File.WriteAllBytesAsync(tmpIso, iso);

            var inspector = new Iso9660Inspector();
            var info = await inspector.InspectAsync(tmpIso);

            Assert.Equal(OsFamily.Windows, info.DetectedOs);
            Assert.Equal(2_500_000_000UL, info.LargestFileBytes);
            Assert.False(info.HasLargeInstallWim);
            Assert.Equal(FileSystemType.Fat32, info.RecommendedFileSystem);
        }
        finally
        {
            if (File.Exists(tmpIso)) File.Delete(tmpIso);
        }
    }

    private static int WriteJolietDirRecord(byte[] buf, int offset, string name, uint extentLba, uint dataLen, byte flags)
    {
        byte[] nameBytes = Encoding.BigEndianUnicode.GetBytes(name);
        int len = 33 + nameBytes.Length;
        if (len % 2 != 0) len++;
        buf[offset] = (byte)len;
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(offset + 2, 4), extentLba);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(offset + 10, 4), dataLen);
        buf[offset + 25] = flags;
        buf[offset + 32] = (byte)nameBytes.Length;
        Array.Copy(nameBytes, 0, buf, offset + 33, nameBytes.Length);
        return len;
    }

    [Fact]
    public void RufusFlashEngine_BuildHybridMbrSectorAndOpenCoreHelpersWork()
    {
        var gptParts = new List<PartitionEntryInfo>
        {
            new() { Index = 1, Name = "UNIFUS_BOOT", StartLba = 2048, SectorCount = 60_000_000, IsEfiSystem = false },
            new() { Index = 2, Name = "UEFI_NTFS", StartLba = 60_002_048, SectorCount = 4096, IsEfiSystem = true }
        };

        byte[] hybridMbr = RufusFlashEngine.BuildHybridMbrSector(gptParts, FileSystemType.Ntfs);
        Assert.Equal(512, hybridMbr.Length);
        Assert.Equal(0x55, hybridMbr[510]);
        Assert.Equal(0xAA, hybridMbr[511]);
        Assert.Equal(MbrGptBuilder.MbrTypeGptProtective, hybridMbr[446 + 4]);
        Assert.Equal(0x80, hybridMbr[446 + 16]); // Active primary mirrored entry
        Assert.Equal(MbrGptBuilder.MbrTypeNtfsExFat, hybridMbr[446 + 16 + 4]);
        Assert.Equal(MbrGptBuilder.MbrTypeEfiSystem, hybridMbr[446 + 32 + 4]);

        string tmpDir = CreateTempDir();
        try
        {
            string parentWithEfi = Path.Combine(tmpDir, "pkg");
            string nestedEfi = Path.Combine(parentWithEfi, "EFI");
            Directory.CreateDirectory(nestedEfi);
            Assert.Equal(nestedEfi, RufusFlashEngine.ResolveOpenCoreSourceFolder(parentWithEfi));
            Assert.Equal(nestedEfi, RufusFlashEngine.ResolveOpenCoreSourceFolder(nestedEfi));
        }
        finally
        {
            Directory.Delete(tmpDir, recursive: true);
        }

        var (efiRoot, dataRoot) = RufusFlashEngine.ResolveMacOsPartitionRoots(["X", "Y"]);
        Assert.Equal(@"X:\", efiRoot);
        Assert.Equal(@"Y:\", dataRoot);
    }
}
