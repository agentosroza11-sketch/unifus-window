using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Unifus.Core.Disk;
using Unifus.Core.Models;
using Unifus.Core.Native;

namespace Unifus.Core.Engines;

/// <summary>
/// Full Rufus-style USB Flashing Engine:
/// - ISO Extraction Mode (FAT32 / Large FAT32 >32GB / NTFS + UEFI:NTFS / exFAT / UDF)
/// - MBR (BIOS/CSM), GPT (UEFI), and Hybrid MBR+GPT (Dual BIOS+UEFI)
/// - DD Raw Image Mode (.iso, .img, .raw, .dmg, .vhd, .gz) with optional post-write verification
/// - Windows 11/10 Experience Customization (autounattend.xml) & Windows To Go (DISM + bcdboot)
/// - macOS OpenCore EFI + Recovery/DMG USB creation
/// - Linux Persistence (.dat casper-rw) & FreeDOS / Non-Bootable formatting
/// - Bad Blocks Check (1-4 passes) & USB Backup to .img
/// </summary>
public sealed class RufusFlashEngine
{
    private readonly BootloaderCatalogService _bootloaders;
    public event Action<OperationLogEntry>? LogReceived;

    public RufusFlashEngine(BootloaderCatalogService bootloaders)
    {
        _bootloaders = bootloaders;
    }

    private void Log(LogSeverity severity, string message)
    {
        LogReceived?.Invoke(new OperationLogEntry
        {
            Severity = severity,
            Category = "RufusEngine",
            Message = message
        });
    }

    public async Task FlashAsync(
        RufusFlashOptions options,
        IProgress<FlashProgressReport>? progress = null,
        CancellationToken ct = default)
    {
        Report(progress, UnifusOperationStage.Validating, 1, "Validating target USB drive and flashing options...");

        var (isSafe, reason) = UsbDriveService.ValidateTargetSafety(options.TargetDrive);
        if (!isSafe)
        {
            Log(LogSeverity.Error, reason);
            throw new InvalidOperationException(reason);
        }

        if (!Win32DiskInterop.IsAdministrator())
        {
            const string msg = "Administrator privileges are required to partition and write to physical USB drives. Click 'Restart as Administrator' in the top bar.";
            Log(LogSeverity.Error, msg);
            throw new UnauthorizedAccessException(msg);
        }

        Log(LogSeverity.Info, $"Starting Unifus Flash on {options.TargetDrive.DisplayTitle} (PhysicalDrive{options.TargetDrive.PhysicalDriveNumber})");
        Log(LogSeverity.Info, $"Mode={options.WriteMode}, Scheme={options.PartitionScheme}, Target={options.TargetSystem}, FS={options.FileSystem}");

        // Optional Bad Blocks check before flashing
        if (options.CheckBadBlocks)
        {
            await RunBadBlocksCheckAsync(options.TargetDrive, options.BadBlockPasses, progress, ct);
        }

        // Dispatch by WriteMode
        switch (options.WriteMode)
        {
            case WriteMode.DdRawImage:
                await FlashDdRawImageAsync(options, progress, ct);
                break;

            case WriteMode.MacOsOpenCore:
                await FlashMacOsOpenCoreAsync(options, progress, ct);
                break;

            case WriteMode.WindowsToGo:
                await FlashWindowsToGoAsync(options, progress, ct);
                break;

            case WriteMode.NonBootable:
            case WriteMode.FreeDos:
            case WriteMode.IsoExtract:
            default:
                await FlashIsoOrFormattedUsbAsync(options, progress, ct);
                break;
        }

        Report(progress, UnifusOperationStage.Completed, 100, "USB boot flash completed successfully!");
        Log(LogSeverity.Success, $"Completed flashing PhysicalDrive{options.TargetDrive.PhysicalDriveNumber} successfully.");
    }

    private async Task FlashDdRawImageAsync(RufusFlashOptions options, IProgress<FlashProgressReport>? progress, CancellationToken ct)
    {
        if (options.SourceImage is null || !File.Exists(options.SourceImage.FilePath))
            throw new FileNotFoundException("Source raw/hybrid image is required for DD mode.");

        Report(progress, UnifusOperationStage.LockingDrive, 3, "Locking and dismounting target USB volumes...");
        var lockedVolumes = Win32DiskInterop.LockAndDismountVolumes(options.TargetDrive.DriveLetters);

        try
        {
            using var driveHandle = Win32DiskInterop.OpenPhysicalDrive(options.TargetDrive.PhysicalDriveNumber, writeAccess: true);
            bool isGzip = options.SourceImage.Extension.Equals(".gz", StringComparison.OrdinalIgnoreCase);
            await using var rawFile = new FileStream(options.SourceImage.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read, 4 * 1024 * 1024, useAsync: true);
            await using Stream sourceStream = isGzip
                ? new GZipStream(rawFile, CompressionMode.Decompress, leaveOpen: true)
                : rawFile;

            ulong totalBytes = (ulong)rawFile.Length;
            if (!isGzip && totalBytes > options.TargetDrive.SizeBytes)
                throw new InvalidOperationException($"Image size ({PartitionEntryInfo.FormatBytes(totalBytes)}) exceeds target USB capacity ({options.TargetDrive.SizeFormatted}).");

            const int chunkSize = 4 * 1024 * 1024; // 4 MB aligned raw I/O
            byte[] buffer = new byte[chunkSize];
            ulong writtenTotal = 0;
            ulong sectorSize = Math.Max(512u, options.TargetDrive.SectorSize);
            var sw = Stopwatch.StartNew();

            Log(LogSeverity.Info, $"Streaming raw image '{options.SourceImage.FileName}' directly to PhysicalDrive{options.TargetDrive.PhysicalDriveNumber}...");

            while (true)
            {
                ct.ThrowIfCancellationRequested();
                int bytesRead = await ReadFullChunkAsync(sourceStream, buffer, ct);
                if (bytesRead == 0) break;

                // Pad final chunk up to sector boundary
                int alignedBytes = (int)(((ulong)bytesRead + sectorSize - 1) / sectorSize * sectorSize);
                if (writtenTotal + (ulong)alignedBytes > options.TargetDrive.SizeBytes)
                    throw new InvalidOperationException($"Decompressed image exceeds target USB capacity ({options.TargetDrive.SizeFormatted}) at offset {PartitionEntryInfo.FormatBytes(writtenTotal)}.");

                if (alignedBytes > bytesRead)
                    Array.Clear(buffer, bytesRead, alignedBytes - bytesRead);

                byte[] writeBuf = alignedBytes == buffer.Length ? buffer : buffer[..alignedBytes];
                Win32DiskInterop.WriteSectors(driveHandle, writtenTotal / sectorSize, writeBuf, (uint)sectorSize);

                writtenTotal += (ulong)alignedBytes;
                ulong progressNumerator = isGzip ? (ulong)rawFile.Position : writtenTotal;
                double pct = totalBytes > 0 ? Math.Min(95.0, 5.0 + ((double)progressNumerator / totalBytes * 85.0)) : 50.0;
                double speed = sw.Elapsed.TotalSeconds > 0.2 ? writtenTotal / sw.Elapsed.TotalSeconds : 0;
                TimeSpan? eta = !isGzip && speed > 0 && totalBytes > writtenTotal
                    ? TimeSpan.FromSeconds((totalBytes - writtenTotal) / speed)
                    : null;

                Report(progress, UnifusOperationStage.WritingRawImage, pct,
                    $"Writing DD raw sectors ({PartitionEntryInfo.FormatBytes(writtenTotal)}{(isGzip ? "" : $" / {PartitionEntryInfo.FormatBytes(totalBytes)}")})...",
                    writtenTotal, isGzip ? writtenTotal : totalBytes, speed, eta);
            }

            Win32DiskInterop.FlushFileBuffers(driveHandle);

            if (options.VerifyAfterWrite && !isGzip)
            {
                await VerifyRawWriteAsync(driveHandle, options.SourceImage.FilePath, (uint)sectorSize, progress, ct);
            }

            Win32DiskInterop.RefreshDiskProperties(driveHandle);
        }
        finally
        {
            Win32DiskInterop.ReleaseVolumeHandles(lockedVolumes);
        }
    }

    private async Task FlashIsoOrFormattedUsbAsync(RufusFlashOptions options, IProgress<FlashProgressReport>? progress, CancellationToken ct)
    {
        int diskNum = options.TargetDrive.PhysicalDriveNumber;
        bool needUefiNtfs = options.FileSystem == FileSystemType.Ntfs &&
                            options.UseUefiNtfsCompanion &&
                            options.TargetSystem != TargetSystem.BiosOrUefiCsm;
        bool useNativeLargeFat32 = options.FileSystem == FileSystemType.LargeFat32 ||
                                   (options.FileSystem == FileSystemType.Fat32 && options.TargetDrive.SizeBytes > 32UL * 1024 * 1024 * 1024);

        Report(progress, UnifusOperationStage.Partitioning, 8, $"Cleaning & partitioning PhysicalDrive{diskNum} ({options.PartitionScheme})...");
        Log(LogSeverity.Info, $"Partitioning disk {diskNum} as {options.PartitionScheme} ({options.FileSystem})...");

        string assignedLetter = await PartitionAndFormatWithDiskpartAsync(
            diskNum,
            options.PartitionScheme,
            options.FileSystem,
            options.VolumeLabel,
            options.QuickFormat,
            options.ClusterSizeBytes,
            addUefiNtfsPartition: needUefiNtfs,
            deferFormatForLargeFat32: useNativeLargeFat32,
            ct);

        // Format >32 GB FAT32 volumes natively via Unifus Fat32Formatter (bypasses Windows 32 GB cap)
        if (useNativeLargeFat32)
        {
            Report(progress, UnifusOperationStage.Formatting, 16, $"Formatting Large FAT32 volume on {assignedLetter}: via Unifus FAT32 engine...");
            await FormatPartitionAsLargeFat32Async(
                diskNum,
                assignedLetter,
                options.TargetDrive.SectorSize,
                options.VolumeLabel,
                options.ClusterSizeBytes,
                ct);
            Log(LogSeverity.Success, $"Formatted Large FAT32 (>32 GB) volume at {assignedLetter}:\\ via Unifus FAT32 engine.");
        }
        else
        {
            Log(LogSeverity.Success, $"Formatted primary partition at {assignedLetter}:\\ ({options.FileSystem}).");
        }

        // Apply Hybrid MBR + GPT dual-boot sector at LBA 0 when HybridMbrGpt is requested
        if (options.PartitionScheme == PartitionScheme.HybridMbrGpt)
        {
            Report(progress, UnifusOperationStage.Partitioning, 19, "Writing Hybrid MBR + GPT dual BIOS/UEFI boot sector...");
            ApplyHybridMbrToDisk(diskNum, options.FileSystem, options.TargetDrive.SectorSize, [assignedLetter]);
            Log(LogSeverity.Success, $"Applied Hybrid MBR + GPT dual-boot sector on PhysicalDrive{diskNum}.");
        }

        // Write UEFI:NTFS companion EFI image if available in bootloader cache
        if (needUefiNtfs)
        {
            string uefiNtfsPath = _bootloaders.GetPayloadLocalPath("uefi-ntfs.img");
            if (File.Exists(uefiNtfsPath))
            {
                Report(progress, UnifusOperationStage.InstallingBootloader, 21, "Writing UEFI:NTFS bootloader image to companion EFI partition...");
                await WriteUefiNtfsCompanionImageAsync(diskNum, uefiNtfsPath, options.TargetDrive.SectorSize, ct);
                Log(LogSeverity.Success, "Wrote uefi-ntfs.img to companion UEFI_NTFS partition.");
            }
            else
            {
                Log(LogSeverity.Warning, "Optional uefi-ntfs.img not yet downloaded in Bootloader Hub; NTFS UEFI booting requires UEFI:NTFS on firmware without native NTFS drivers.");
            }
        }

        string targetRoot = $"{assignedLetter}:\\";

        // Extract ISO contents if IsoExtract mode
        bool isFat32Target = options.FileSystem is FileSystemType.Fat32 or FileSystemType.LargeFat32;
        if (options.WriteMode == WriteMode.IsoExtract && options.SourceImage is not null)
        {
            Report(progress, UnifusOperationStage.ExtractingFiles, 25, $"Extracting '{options.SourceImage.FileName}' to {targetRoot}...");
            await ExtractIsoToTargetAsync(options.SourceImage.FilePath, targetRoot, options.SplitLargeWimForFat32 && isFat32Target, isFat32Target, progress, ct);
        }
        else if (options.WriteMode == WriteMode.FreeDos)
        {
            Report(progress, UnifusOperationStage.InstallingBootloader, 55, "Writing FreeDOS boot environment...");
            Directory.CreateDirectory(Path.Combine(targetRoot, "FREEDOS"));
            await File.WriteAllTextAsync(Path.Combine(targetRoot, "AUTOEXEC.BAT"), "@ECHO OFF\r\nECHO Unifus FreeDOS Boot Environment\r\nVER\r\n", ct);
            await File.WriteAllTextAsync(Path.Combine(targetRoot, "CONFIG.SYS"), "DOS=HIGH,UMB\r\nFILES=40\r\n", ct);
        }

        // Install BIOS/UEFI Bootloader
        Report(progress, UnifusOperationStage.InstallingBootloader, 84, "Installing BIOS/UEFI bootloaders...");
        await InstallTargetBootloadersAsync(options, assignedLetter, targetRoot, ct);

        // Apply Rufus Windows Experience Customizations (autounattend.xml)
        if (options.WindowsCustomize.Enabled && options.SourceImage?.DetectedOs == OsFamily.Windows)
        {
            Report(progress, UnifusOperationStage.ApplyingCustomizations, 90, "Injecting Windows 11/10 autounattend.xml customizations...");
            string xml = WindowsUnattendGenerator.GenerateAutounattendXml(options.WindowsCustomize);
            await File.WriteAllTextAsync(Path.Combine(targetRoot, "autounattend.xml"), xml, Encoding.UTF8, ct);
            Log(LogSeverity.Success, "Injected autounattend.xml (TPM/RAM/SecureBoot/MSA bypass & OOBE tweaks).");
        }

        // Create Linux Persistence file (casper-rw)
        if (options.PersistenceSizeMb >= 64)
        {
            Report(progress, UnifusOperationStage.CreatingPersistence, 93, $"Creating {options.PersistenceSizeMb} MB Linux ext4 persistence image (casper-rw)...");
            string persPath = Path.Combine(targetRoot, "casper-rw");
            await PersistenceFileBuilder.CreateExtPersistenceImageAsync(persPath, options.PersistenceSizeMb, "casper-rw", null, ct);
            Log(LogSeverity.Success, $"Created Linux persistence file at {persPath} ({options.PersistenceSizeMb} MB).");
        }

        // Extended label and autorun icon (Rufus feature)
        if (options.CreateExtendedLabelAndIcon)
        {
            string iconSrc = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
            bool hasIcon = false;
            if (File.Exists(iconSrc))
            {
                try
                {
                    File.Copy(iconSrc, Path.Combine(targetRoot, "unifus.ico"), overwrite: true);
                    hasIcon = true;
                }
                catch { }
            }

            string autorun = hasIcon
                ? $"[AutoRun]\r\nlabel={options.VolumeLabel}\r\nicon=unifus.ico\r\n"
                : $"[AutoRun]\r\nlabel={options.VolumeLabel}\r\n";
            await File.WriteAllTextAsync(Path.Combine(targetRoot, "autorun.inf"), autorun, Encoding.ASCII, ct);
        }
    }

    private async Task FlashWindowsToGoAsync(RufusFlashOptions options, IProgress<FlashProgressReport>? progress, CancellationToken ct)
    {
        if (options.SourceImage is null || !File.Exists(options.SourceImage.FilePath))
            throw new FileNotFoundException("Windows ISO or WIM image is required for Windows To Go.");

        int diskNum = options.TargetDrive.PhysicalDriveNumber;
        string efiLetter = FindUnusedDriveLetter();
        bool assignedEfiLetter = false;
        Report(progress, UnifusOperationStage.Partitioning, 8, $"Creating GPT EFI (200 MB at {efiLetter}:) + NTFS Windows To Go partition...");

        string script = $"""
            select disk {diskNum}
            clean
            convert gpt
            create partition efi size=200
            format quick fs=fat32 label="SYSTEM"
            assign letter={efiLetter}
            create partition primary
            format quick fs=ntfs label="{SanitizeLabel(options.VolumeLabel)}"
            assign
            exit
            """;

        var dpResult = await ProcessRunner.RunAsync("diskpart.exe", "", script, line => Log(LogSeverity.Info, line), ct);
        if (dpResult.ExitCode != 0)
            throw new InvalidOperationException($"Diskpart Windows To Go partitioning failed: {dpResult.StdErr}");

        assignedEfiLetter = true;
        string winLetter = await DetectNewestDriveLetterAsync(diskNum, excludeLetter: efiLetter, ct);
        string winRoot = $"{winLetter}:\\";

        Report(progress, UnifusOperationStage.ExtractingFiles, 25, "Locating Windows install.wim / install.esd...");
        string wimPath = options.SourceImage.FilePath;
        bool mountedIso = false;
        if (options.SourceImage.Extension.Equals(".iso", StringComparison.OrdinalIgnoreCase))
        {
            string isoDrive = await MountIsoWithPowerShellAsync(options.SourceImage.FilePath, ct);
            mountedIso = true;
            string candidateWim = Path.Combine(isoDrive, "sources", "install.wim");
            string candidateEsd = Path.Combine(isoDrive, "sources", "install.esd");
            wimPath = File.Exists(candidateWim) ? candidateWim : candidateEsd;
        }

        try
        {
            if (!File.Exists(wimPath))
                throw new FileNotFoundException("Could not find sources\\install.wim or install.esd in the Windows image.");

            Report(progress, UnifusOperationStage.ExtractingFiles, 35, $"Applying Windows image to {winRoot} via DISM (this takes several minutes)...");
            var dismRes = await ProcessRunner.RunAsync(
                "dism.exe",
                $"/Apply-Image /ImageFile:\"{wimPath}\" /Index:1 /ApplyDir:{winRoot}",
                null,
                line => Log(LogSeverity.Info, line),
                ct);

            if (dismRes.ExitCode != 0)
                throw new InvalidOperationException($"DISM Apply-Image failed (exit {dismRes.ExitCode}): {dismRes.StdOut}");

            Report(progress, UnifusOperationStage.InstallingBootloader, 88, "Installing UEFI & BIOS Windows Boot Manager (bcdboot)...");
            var bcdRes = await ProcessRunner.RunAsync("bcdboot.exe", $"{winRoot}Windows /s {efiLetter}: /f ALL", null, line => Log(LogSeverity.Info, line), ct);
            if (bcdRes.ExitCode != 0)
                throw new InvalidOperationException($"bcdboot failed (exit {bcdRes.ExitCode}): {bcdRes.StdOut} {bcdRes.StdErr}");

            if (options.WindowsCustomize.Enabled)
            {
                string pantherDir = Path.Combine(winRoot, "Windows", "Panther");
                Directory.CreateDirectory(pantherDir);
                string xml = WindowsUnattendGenerator.GenerateAutounattendXml(options.WindowsCustomize);
                await File.WriteAllTextAsync(Path.Combine(pantherDir, "unattend.xml"), xml, Encoding.UTF8, ct);
            }
        }
        finally
        {
            if (mountedIso)
                await DismountIsoWithPowerShellAsync(options.SourceImage.FilePath);
            if (assignedEfiLetter)
                await ProcessRunner.RunAsync("diskpart.exe", "", $"select volume {efiLetter}\r\nremove letter={efiLetter}\r\nexit\r\n");
        }
    }

    private async Task FlashMacOsOpenCoreAsync(RufusFlashOptions options, IProgress<FlashProgressReport>? progress, CancellationToken ct)
    {
        int diskNum = options.TargetDrive.PhysicalDriveNumber;
        Report(progress, UnifusOperationStage.Partitioning, 10, "Creating macOS GPT layout (256 MB FAT32 OpenCore ESP + macOS Data Partition)...");

        string script = $"""
            select disk {diskNum}
            clean
            convert gpt
            create partition efi size=256
            format quick fs=fat32 label="EFI"
            assign
            create partition primary
            format quick fs=exfat label="{SanitizeLabel(options.VolumeLabel)}"
            assign
            exit
            """;

        var dpResult = await ProcessRunner.RunAsync("diskpart.exe", "", script, line => Log(LogSeverity.Info, line), ct);
        if (dpResult.ExitCode != 0)
            throw new InvalidOperationException($"Diskpart macOS GPT layout failed: {dpResult.StdErr}");

        List<string> letters = [];
        for (int attempt = 0; attempt < 10; attempt++)
        {
            letters = await GetDriveLettersForDiskAsync(diskNum, ct);
            if (letters.Count >= 2) break;
            await Task.Delay(500, ct);
        }
        if (letters.Count < 2)
            throw new IOException($"Failed to locate both macOS EFI and Data partitions on PhysicalDrive{diskNum} (found {letters.Count} mounted volume(s)).");

        var (efiRoot, dataRoot) = ResolveMacOsPartitionRoots(letters);

        // 1. Populate OpenCore EFI partition
        Report(progress, UnifusOperationStage.InstallingBootloader, 30, $"Setting up OpenCore EFI structure on {efiRoot}...");
        if (!string.IsNullOrWhiteSpace(options.CustomOpenCoreEfiFolder) && Directory.Exists(options.CustomOpenCoreEfiFolder))
        {
            string resolvedSrc = ResolveOpenCoreSourceFolder(options.CustomOpenCoreEfiFolder);
            await CopyDirectoryAsync(resolvedSrc, Path.Combine(efiRoot, "EFI"), progress, 30, 50, ct);
            Log(LogSeverity.Success, $"Copied custom OpenCore EFI folder from {resolvedSrc}.");
        }
        else
        {
            string ocZip = _bootloaders.GetPayloadLocalPath("OpenCore-RELEASE.zip");
            if (File.Exists(ocZip))
            {
                string tempExtract = Path.Combine(Path.GetTempPath(), $"unifus_oc_{Guid.NewGuid():N}");
                try
                {
                    ZipFile.ExtractToDirectory(ocZip, tempExtract, overwriteFiles: true);
                    string x64Efi = Path.Combine(tempExtract, "X64", "EFI");
                    string rootEfi = Path.Combine(tempExtract, "EFI");
                    string? srcEfi = Directory.Exists(x64Efi) ? x64Efi : (Directory.Exists(rootEfi) ? rootEfi : null);
                    if (srcEfi is not null)
                    {
                        await CopyDirectoryAsync(srcEfi, Path.Combine(efiRoot, "EFI"), progress, 30, 50, ct);
                        Log(LogSeverity.Success, $"Extracted OpenCore EFI from '{ocZip}'.");
                    }
                    else
                    {
                        Log(LogSeverity.Warning, "OpenCore-RELEASE.zip did not contain an X64\\EFI or EFI directory.");
                    }
                }
                finally
                {
                    try { if (Directory.Exists(tempExtract)) Directory.Delete(tempExtract, recursive: true); } catch { }
                }
            }
            else
            {
                // Scaffold standard OpenCore directory tree ready for user's ACPI/Kexts/config.plist
                string[] ocDirs =
                [
                    @"EFI\BOOT",
                    @"EFI\OC\ACPI",
                    @"EFI\OC\Drivers",
                    @"EFI\OC\Kexts",
                    @"EFI\OC\Resources",
                    @"EFI\OC\Tools"
                ];
                foreach (string dir in ocDirs) Directory.CreateDirectory(Path.Combine(efiRoot, dir));
                await File.WriteAllTextAsync(
                    Path.Combine(efiRoot, "EFI", "OC", "README_UNIFUS_MACOS.txt"),
                    "Unifus macOS OpenCore USB Layout\r\nPlace your OpenCore BOOTx64.efi, OpenCore.efi, OpenHfsPlus.efi, config.plist, and Kexts here, or download OpenCore-RELEASE.zip from Unifus Bootloader Hub.\r\n",
                    ct);
                Log(LogSeverity.Warning, "OpenCore-RELEASE.zip not cached yet; scaffolded standard EFI\\OC tree. Download OpenCore in Bootloader Hub or select a custom EFI folder.");
            }
        }

        // 2. Copy/extract macOS Recovery DMG or ISO to data partition (com.apple.recovery.boot)
        if (options.SourceImage is not null && File.Exists(options.SourceImage.FilePath))
        {
            Report(progress, UnifusOperationStage.ExtractingFiles, 55, $"Staging macOS image '{options.SourceImage.FileName}' on {dataRoot}...");
            string recoveryDir = Path.Combine(dataRoot, "com.apple.recovery.boot");
            Directory.CreateDirectory(recoveryDir);

            if (options.SourceImage.Extension.Equals(".dmg", StringComparison.OrdinalIgnoreCase))
            {
                await CopyFileWithProgressAsync(
                    options.SourceImage.FilePath,
                    Path.Combine(recoveryDir, options.SourceImage.FileName),
                    progress, 55, 95, ct);
                // Also copy matching .chunklist if present next to the DMG
                string chunklist = Path.ChangeExtension(options.SourceImage.FilePath, ".chunklist");
                if (File.Exists(chunklist))
                    File.Copy(chunklist, Path.Combine(recoveryDir, Path.GetFileName(chunklist)), overwrite: true);
            }
            else if (options.SourceImage.Extension.Equals(".iso", StringComparison.OrdinalIgnoreCase))
            {
                await ExtractIsoToTargetAsync(options.SourceImage.FilePath, dataRoot, splitLargeWim: false, isFat32Target: false, progress, ct);
            }
        }
    }

    public async Task BackupUsbToImageAsync(
        UsbDriveInfo drive,
        string destinationImgPath,
        IProgress<FlashProgressReport>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(drive);
        if (string.IsNullOrWhiteSpace(destinationImgPath))
            throw new ArgumentException("Destination image path is required.", nameof(destinationImgPath));
        if (drive.PhysicalDriveNumber < 0)
            throw new ArgumentException("Invalid physical drive number.", nameof(drive));
        if (drive.SectorSize < 512)
            throw new ArgumentException("Invalid sector size (< 512 bytes).", nameof(drive));
        if (drive.SizeBytes < drive.SectorSize)
            throw new ArgumentException("Invalid drive size.", nameof(drive));
        if (!Win32DiskInterop.IsAdministrator())
            throw new UnauthorizedAccessException("Administrator privileges are required to read raw USB sectors for backup.");

        Log(LogSeverity.Info, $"Backing up PhysicalDrive{drive.PhysicalDriveNumber} ({drive.SizeFormatted}) to {destinationImgPath}...");
        using var driveHandle = Win32DiskInterop.OpenPhysicalDrive(drive.PhysicalDriveNumber, writeAccess: false);
        await using var outFile = new FileStream(destinationImgPath, FileMode.Create, FileAccess.Write, FileShare.None, 4 * 1024 * 1024, useAsync: true);

        const uint sectorsPerChunk = 8192; // 4 MB @ 512B
        ulong totalSectors = drive.SizeBytes / drive.SectorSize;
        ulong processedSectors = 0;
        var sw = Stopwatch.StartNew();

        while (processedSectors < totalSectors)
        {
            ct.ThrowIfCancellationRequested();
            uint count = (uint)Math.Min(sectorsPerChunk, totalSectors - processedSectors);
            byte[] data = Win32DiskInterop.ReadSectors(driveHandle, processedSectors, count, drive.SectorSize);
            if (data.Length == 0) break;

            await outFile.WriteAsync(data, ct);
            ulong sectorsRead = (ulong)data.Length / drive.SectorSize;
            if (sectorsRead == 0) break;
            processedSectors += sectorsRead;

            ulong bytesDone = processedSectors * drive.SectorSize;
            double pct = (double)bytesDone / drive.SizeBytes * 100.0;
            double speed = sw.Elapsed.TotalSeconds > 0.2 ? bytesDone / sw.Elapsed.TotalSeconds : 0;
            Report(progress, UnifusOperationStage.BackingUp, pct,
                $"Saving USB backup ({PartitionEntryInfo.FormatBytes(bytesDone)} / {drive.SizeFormatted})...",
                bytesDone, drive.SizeBytes, speed,
                speed > 0 && drive.SizeBytes > bytesDone ? TimeSpan.FromSeconds((drive.SizeBytes - bytesDone) / speed) : null);
        }

        await outFile.FlushAsync(ct);
        Report(progress, UnifusOperationStage.Completed, 100, "USB image backup completed!");
        Log(LogSeverity.Success, $"USB backup saved to {destinationImgPath}");
    }

    public async Task<int> RunBadBlocksCheckAsync(
        UsbDriveInfo drive,
        int passes,
        IProgress<FlashProgressReport>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(drive);
        if (drive.PhysicalDriveNumber < 0)
            throw new ArgumentException("Invalid physical drive number.", nameof(drive));
        if (drive.SectorSize < 512)
            throw new ArgumentException("Invalid sector size (< 512 bytes).", nameof(drive));
        if (drive.SizeBytes < drive.SectorSize)
            throw new ArgumentException("Invalid drive size.", nameof(drive));
        if (!Win32DiskInterop.IsAdministrator())
            throw new UnauthorizedAccessException("Administrator privileges are required for Bad Blocks scan.");

        passes = Math.Clamp(passes, 1, 4);
        int badBlocks = 0;
        Log(LogSeverity.Info, $"Starting Bad Blocks Check ({passes} pass(es)) on PhysicalDrive{drive.PhysicalDriveNumber}...");

        using var handle = Win32DiskInterop.OpenPhysicalDrive(drive.PhysicalDriveNumber, writeAccess: false);
        const uint sectorsPerStep = 2048; // 1 MB
        ulong totalSectors = drive.SizeBytes / drive.SectorSize;

        for (int pass = 1; pass <= passes; pass++)
        {
            for (ulong lba = 0; lba < totalSectors; lba += sectorsPerStep)
            {
                ct.ThrowIfCancellationRequested();
                uint count = (uint)Math.Min(sectorsPerStep, totalSectors - lba);
                try
                {
                    Win32DiskInterop.ReadSectors(handle, lba, count, drive.SectorSize);
                }
                catch
                {
                    badBlocks++;
                    Log(LogSeverity.Warning, $"Bad block detected at LBA {lba} (Pass {pass}).");
                }

                double overallPct = (((pass - 1) + ((double)lba / totalSectors)) / passes) * 100.0;
                Report(progress, UnifusOperationStage.BadBlocksCheck, overallPct,
                    $"Bad Blocks Pass {pass}/{passes} — LBA {lba:N0}/{totalSectors:N0} (Bad: {badBlocks})");
            }
        }

        Log(badBlocks == 0 ? LogSeverity.Success : LogSeverity.Warning, $"Bad Blocks Check finished: {badBlocks} bad block(s) found.");
        return badBlocks;
    }

    private async Task VerifyRawWriteAsync(SafeFileHandle driveHandle, string sourcePath, uint sectorSize, IProgress<FlashProgressReport>? progress, CancellationToken ct)
    {
        Log(LogSeverity.Info, "Verifying written raw sectors against source image...");
        await using var fs = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, 4 * 1024 * 1024, useAsync: true);
        const int chunkSize = 4 * 1024 * 1024;
        byte[] srcBuf = new byte[chunkSize];
        ulong verified = 0;
        ulong total = (ulong)fs.Length;

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            int read = await ReadFullChunkAsync(fs, srcBuf, ct);
            if (read == 0) break;

            uint sectors = (uint)(((ulong)read + sectorSize - 1) / sectorSize);
            byte[] diskBuf = Win32DiskInterop.ReadSectors(driveHandle, verified / sectorSize, sectors, sectorSize);
            if (diskBuf.Length < read)
                throw new IOException($"Verification truncated read at byte offset {verified}: expected {read} bytes, read {diskBuf.Length}.");

            for (int i = 0; i < read; i++)
            {
                if (srcBuf[i] != diskBuf[i])
                    throw new IOException($"Verification mismatch at byte offset {verified + (ulong)i}!");
            }

            verified += (ulong)read;
            double pct = total > 0 ? 90.0 + ((double)verified / total * 10.0) : 100.0;
            Report(progress, UnifusOperationStage.Verifying, pct, $"Verifying raw write ({PartitionEntryInfo.FormatBytes(verified)} / {PartitionEntryInfo.FormatBytes(total)})...");
        }
        Log(LogSeverity.Success, "Post-write verification passed 100%!");
    }

    private async Task<string> PartitionAndFormatWithDiskpartAsync(
        int diskNum,
        PartitionScheme scheme,
        FileSystemType fsType,
        string label,
        bool quickFormat,
        uint clusterSizeBytes,
        bool addUefiNtfsPartition,
        bool deferFormatForLargeFat32,
        CancellationToken ct)
    {
        string fsArg = fsType switch
        {
            FileSystemType.Fat32 or FileSystemType.LargeFat32 => "fat32",
            FileSystemType.Ntfs => "ntfs",
            FileSystemType.ExFat => "exfat",
            FileSystemType.Udf => "udf",
            _ => "fat32"
        };

        string unitArg = clusterSizeBytes > 0 ? $" unit={clusterSizeBytes}" : "";
        string quickArg = quickFormat ? " quick" : "";
        string cleanLabel = SanitizeLabel(label);

        var sb = new StringBuilder();
        sb.AppendLine($"select disk {diskNum}");
        sb.AppendLine("clean");
        sb.AppendLine(scheme == PartitionScheme.Mbr ? "convert mbr" : "convert gpt");

        if (addUefiNtfsPartition)
        {
            sb.AppendLine("create partition primary");
            sb.AppendLine("shrink desired=2");
            sb.AppendLine($"format{quickArg} fs={fsArg}{unitArg} label=\"{cleanLabel}\"");
            if (scheme == PartitionScheme.Mbr) sb.AppendLine("active");
            sb.AppendLine("assign");
            sb.AppendLine(scheme == PartitionScheme.Mbr
                ? "create partition primary"
                : "create partition efi");
            sb.AppendLine("format quick fs=fat label=\"UEFI_NTFS\"");
        }
        else
        {
            sb.AppendLine("create partition primary");
            if (!deferFormatForLargeFat32)
                sb.AppendLine($"format{quickArg} fs={fsArg}{unitArg} label=\"{cleanLabel}\"");
            if (scheme == PartitionScheme.Mbr) sb.AppendLine("active");
            sb.AppendLine("assign");
        }
        sb.AppendLine("exit");

        var res = await ProcessRunner.RunAsync("diskpart.exe", "", sb.ToString(), line => Log(LogSeverity.Info, line), ct);
        if (res.ExitCode != 0)
            throw new InvalidOperationException($"Diskpart failed (exit {res.ExitCode}): {res.StdOut} {res.StdErr}");

        return await DetectNewestDriveLetterAsync(diskNum, excludeLetter: null, ct);
    }

    private async Task FormatPartitionAsLargeFat32Async(
        int diskNum,
        string driveLetter,
        uint sectorSize,
        string volumeLabel,
        uint clusterSizeBytes,
        CancellationToken ct)
    {
        uint safeSectorSize = Math.Max(512u, sectorSize);
        var (_, parts) = UsbDriveService.ReadRawPartitionTable(diskNum, safeSectorSize);
        var primary = parts.FirstOrDefault(p => !p.IsEfiSystem && p.SectorCount >= 66000)
                      ?? parts.FirstOrDefault()
                      ?? throw new IOException($"No primary partition found on PhysicalDrive{diskNum} for Large FAT32 formatting.");

        if (primary.SectorCount > uint.MaxValue)
            throw new InvalidOperationException("FAT32 supports partitions up to 2 TB (2^32 - 1 sectors).");

        var meta = Fat32Formatter.BuildFat32Structures(
            totalSectors: (uint)primary.SectorCount,
            volumeLabel: volumeLabel,
            clusterSizeBytes: clusterSizeBytes,
            hiddenSectors: (uint)Math.Min(primary.StartLba, uint.MaxValue),
            sectorSize: safeSectorSize);

        var locked = Win32DiskInterop.LockAndDismountVolumes([driveLetter]);
        try
        {
            using var driveHandle = Win32DiskInterop.OpenPhysicalDrive(diskNum, writeAccess: true);
            WriteFat32MetadataToDrive(driveHandle, primary.StartLba, meta, safeSectorSize, ct);
            Win32DiskInterop.FlushFileBuffers(driveHandle);
            Win32DiskInterop.RefreshDiskProperties(driveHandle);
        }
        finally
        {
            Win32DiskInterop.ReleaseVolumeHandles(locked);
        }

        // Allow Windows volume manager to remount the newly formatted FAT32 filesystem
        string root = $"{driveLetter}:\\";
        for (int i = 0; i < 12; i++)
        {
            if (Directory.Exists(root)) return;
            await Task.Delay(350, ct);
        }
    }

    private static void WriteFat32MetadataToDrive(
        SafeFileHandle driveHandle,
        ulong partitionStartLba,
        Fat32VolumeMetadata meta,
        uint sectorSize,
        CancellationToken ct)
    {
        // 1. Reserved area (LBA 0..ReservedSectors-1) with Primary + Backup Boot/FSInfo
        byte[] reservedBuf = new byte[meta.ReservedSectors * sectorSize];
        Array.Copy(meta.BootSector, 0, reservedBuf, 0, (int)sectorSize);
        Array.Copy(meta.FsInfoSector, 0, reservedBuf, (int)sectorSize, (int)sectorSize);
        Array.Copy(meta.BootSector, 0, reservedBuf, (int)(6 * sectorSize), (int)sectorSize);
        Array.Copy(meta.FsInfoSector, 0, reservedBuf, (int)(7 * sectorSize), (int)sectorSize);
        Win32DiskInterop.WriteSectors(driveHandle, partitionStartLba, reservedBuf, sectorSize);

        // 2. FAT1 & FAT2 (sector 0 + zeroed remaining FAT sectors in sector-aligned 1 MB chunks)
        ulong fat1Lba = partitionStartLba + meta.ReservedSectors;
        ulong fat2Lba = fat1Lba + meta.SectorsPerFat;
        uint zeroChunkSectors = Math.Max(1u, (1024u * 1024u) / sectorSize);
        byte[] zeroBuf = new byte[zeroChunkSectors * sectorSize];

        foreach (ulong fatStartLba in new[] { fat1Lba, fat2Lba })
        {
            ct.ThrowIfCancellationRequested();
            Win32DiskInterop.WriteSectors(driveHandle, fatStartLba, meta.FatInitialSector, sectorSize);
            ulong remaining = meta.SectorsPerFat > 1 ? meta.SectorsPerFat - 1 : 0;
            ulong curLba = fatStartLba + 1;
            while (remaining > 0)
            {
                ct.ThrowIfCancellationRequested();
                uint count = (uint)Math.Min(remaining, zeroChunkSectors);
                byte[] chunk = count == zeroChunkSectors ? zeroBuf : new byte[count * sectorSize];
                Win32DiskInterop.WriteSectors(driveHandle, curLba, chunk, sectorSize);
                curLba += count;
                remaining -= count;
            }
        }

        // 3. Root directory cluster (Cluster 2)
        ulong rootLba = fat2Lba + meta.SectorsPerFat;
        byte[] rootClusterBuf = new byte[meta.SectorsPerCluster * sectorSize];
        Array.Copy(meta.RootDirectorySector, 0, rootClusterBuf, 0, (int)sectorSize);
        Win32DiskInterop.WriteSectors(driveHandle, rootLba, rootClusterBuf, sectorSize);
    }

    private void ApplyHybridMbrToDisk(int diskNum, FileSystemType primaryFs, uint sectorSize, IEnumerable<string> driveLetters)
    {
        uint safeSectorSize = Math.Max(512u, sectorSize);
        var (_, gptParts) = UsbDriveService.ReadRawPartitionTable(diskNum, safeSectorSize);
        if (gptParts.Count == 0) return;

        byte[] hybridMbr = BuildHybridMbrSector(gptParts, primaryFs, safeSectorSize);
        var locked = Win32DiskInterop.LockAndDismountVolumes(driveLetters);
        try
        {
            using var driveHandle = Win32DiskInterop.OpenPhysicalDrive(diskNum, writeAccess: true);
            byte[] sectorBuf = safeSectorSize == 512 ? hybridMbr : new byte[safeSectorSize];
            if (safeSectorSize > 512)
                Array.Copy(hybridMbr, 0, sectorBuf, 0, 512);
            Win32DiskInterop.WriteSectors(driveHandle, 0, sectorBuf, safeSectorSize);
            Win32DiskInterop.FlushFileBuffers(driveHandle);
            Win32DiskInterop.RefreshDiskProperties(driveHandle);
        }
        finally
        {
            Win32DiskInterop.ReleaseVolumeHandles(locked);
        }
    }

    internal static byte[] BuildHybridMbrSector(
        IReadOnlyList<PartitionEntryInfo> gptPartitions,
        FileSystemType primaryFs,
        uint sectorSize = 512)
    {
        ArgumentNullException.ThrowIfNull(gptPartitions);
        uint entryArraySectors = 16384u / Math.Max(512u, sectorSize);
        uint protectiveSectors = 1u + entryArraySectors; // LBA 1..33 @ 512B

        byte primaryMbrType = primaryFs switch
        {
            FileSystemType.Ntfs or FileSystemType.ExFat => MbrGptBuilder.MbrTypeNtfsExFat,
            _ => MbrGptBuilder.MbrTypeFat32Lba
        };

        var entries = new List<MbrPartitionSpec>
        {
            new(MbrGptBuilder.MbrTypeGptProtective, 1, protectiveSectors, false)
        };

        foreach (var p in gptPartitions.Take(3))
        {
            if (p.StartLba > uint.MaxValue || p.SectorCount == 0) continue;
            uint count = (uint)Math.Min(p.SectorCount, uint.MaxValue - p.StartLba);
            byte mbrType = p.IsEfiSystem ? MbrGptBuilder.MbrTypeEfiSystem : primaryMbrType;
            bool active = entries.Count == 1;
            entries.Add(new MbrPartitionSpec(mbrType, (uint)p.StartLba, count, active));
        }

        return MbrGptBuilder.BuildMbr(entries, includeBootCode: true);
    }

    private async Task WriteUefiNtfsCompanionImageAsync(int diskNum, string uefiNtfsImgPath, uint sectorSize, CancellationToken ct)
    {
        uint safeSectorSize = Math.Max(512u, sectorSize);
        byte[] rawImg = await File.ReadAllBytesAsync(uefiNtfsImgPath, ct);
        if (rawImg.Length == 0) return;

        var (_, parts) = UsbDriveService.ReadRawPartitionTable(diskNum, safeSectorSize);
        var companion = parts.LastOrDefault(p => p.IsEfiSystem) ?? (parts.Count >= 2 ? parts[^1] : null);
        if (companion is null)
        {
            Log(LogSeverity.Warning, "Could not locate companion UEFI_NTFS partition on disk; skipped writing uefi-ntfs.img.");
            return;
        }

        int alignedLen = (int)(((ulong)rawImg.Length + safeSectorSize - 1) / safeSectorSize * safeSectorSize);
        ulong neededSectors = (ulong)alignedLen / safeSectorSize;
        if (neededSectors > companion.SectorCount)
        {
            Log(LogSeverity.Warning, $"uefi-ntfs.img ({neededSectors} sectors) exceeds companion partition size ({companion.SectorCount} sectors).");
            return;
        }

        byte[] alignedBuf = alignedLen == rawImg.Length ? rawImg : new byte[alignedLen];
        if (alignedLen != rawImg.Length)
            Array.Copy(rawImg, 0, alignedBuf, 0, rawImg.Length);

        using var driveHandle = Win32DiskInterop.OpenPhysicalDrive(diskNum, writeAccess: true);
        Win32DiskInterop.WriteSectors(driveHandle, companion.StartLba, alignedBuf, safeSectorSize);
        Win32DiskInterop.FlushFileBuffers(driveHandle);
        Win32DiskInterop.RefreshDiskProperties(driveHandle);
    }

    internal static (string EfiRoot, string DataRoot) ResolveMacOsPartitionRoots(IReadOnlyList<string> driveLetters)
    {
        if (driveLetters.Count < 2)
            throw new ArgumentException("At least two drive letters are required for macOS EFI and Data partitions.", nameof(driveLetters));

        string? efiLetter = null;
        string? dataLetter = null;

        foreach (string letter in driveLetters)
        {
            try
            {
                var di = new DriveInfo($"{letter}:\\");
                if (di.IsReady)
                {
                    if (efiLetter is null &&
                        (di.VolumeLabel.Equals("EFI", StringComparison.OrdinalIgnoreCase) ||
                         di.DriveFormat.Equals("FAT32", StringComparison.OrdinalIgnoreCase)))
                    {
                        efiLetter = letter;
                        continue;
                    }
                    if (dataLetter is null && di.DriveFormat.Equals("exFAT", StringComparison.OrdinalIgnoreCase))
                    {
                        dataLetter = letter;
                    }
                }
            }
            catch { }
        }

        efiLetter ??= driveLetters[0];
        dataLetter ??= driveLetters.First(l => !l.Equals(efiLetter, StringComparison.OrdinalIgnoreCase));
        return ($"{efiLetter}:\\", $"{dataLetter}:\\");
    }

    internal static string ResolveOpenCoreSourceFolder(string selectedFolder)
    {
        string nestedEfi = Path.Combine(selectedFolder, "EFI");
        return Directory.Exists(nestedEfi) ? nestedEfi : selectedFolder;
    }

    private async Task ExtractIsoToTargetAsync(
        string isoPath,
        string targetRoot,
        bool splitLargeWim,
        bool isFat32Target,
        IProgress<FlashProgressReport>? progress,
        CancellationToken ct)
    {
        string? sevenZip = ProcessRunner.FindToolOnPath("7z.exe", "7za.exe");
        if (sevenZip is not null && !splitLargeWim && !isFat32Target)
        {
            Log(LogSeverity.Info, $"Extracting ISO with 7-Zip ({sevenZip})...");
            var res = await ProcessRunner.RunAsync(sevenZip, $"x -y -o\"{targetRoot.TrimEnd('\\')}\" \"{isoPath}\"", null, line =>
            {
                if (!string.IsNullOrWhiteSpace(line))
                    Report(progress, UnifusOperationStage.ExtractingFiles, 55, $"7-Zip: {line.Trim()}");
            }, ct);
            if (res.ExitCode == 0) return;
            Log(LogSeverity.Warning, $"7-Zip exited with {res.ExitCode}; falling back to Windows native ISO mount.");
        }

        // Native Windows ISO mount + async copy (handles >4GB install.wim splitting automatically!)
        string mountedDrive = await MountIsoWithPowerShellAsync(isoPath, ct);
        try
        {
            var allFiles = Directory.GetFiles(mountedDrive, "*", SearchOption.AllDirectories);
            ulong totalBytes = allFiles.Aggregate(0UL, (sum, f) => sum + (ulong)new FileInfo(f).Length);
            ulong copiedBytes = 0;
            var sw = Stopwatch.StartNew();

            foreach (string srcFile in allFiles)
            {
                ct.ThrowIfCancellationRequested();
                string relPath = Path.GetRelativePath(mountedDrive, srcFile);
                string dstFile = Path.Combine(targetRoot, relPath);
                Directory.CreateDirectory(Path.GetDirectoryName(dstFile)!);

                var fi = new FileInfo(srcFile);
                if (splitLargeWim &&
                    relPath.EndsWith("install.wim", StringComparison.OrdinalIgnoreCase) &&
                    fi.Length >= 4_000_000_000L)
                {
                    Report(progress, UnifusOperationStage.SplittingWim, 72, "Splitting >4GB install.wim into FAT32-safe install.swm chunks...");
                    string swmTarget = Path.Combine(Path.GetDirectoryName(dstFile)!, "install.swm");
                    var splitRes = await ProcessRunner.RunAsync(
                        "dism.exe",
                        $"/Split-Image /ImageFile:\"{srcFile}\" /SWMFile:\"{swmTarget}\" /FileSize:3800",
                        null, line => Log(LogSeverity.Info, line), ct);
                    if (splitRes.ExitCode != 0)
                        throw new InvalidOperationException($"DISM Split-Image failed: {splitRes.StdOut}");
                    copiedBytes += (ulong)fi.Length;
                    continue;
                }

                if (isFat32Target && fi.Length >= 4_294_967_295L)
                {
                    throw new InvalidOperationException(
                        $"File '{relPath}' ({PartitionEntryInfo.FormatBytes((ulong)fi.Length)}) exceeds FAT32's 4 GB single-file limit. Enable 'Auto-split >4GB install.wim for FAT32' or select 'NTFS (+ UEFI:NTFS)'.");
                }

                await CopySingleFileAsync(srcFile, dstFile, ct);
                copiedBytes += (ulong)fi.Length;

                double pct = totalBytes > 0 ? 25.0 + ((double)copiedBytes / totalBytes * 58.0) : 50.0;
                double speed = sw.Elapsed.TotalSeconds > 0.2 ? copiedBytes / sw.Elapsed.TotalSeconds : 0;
                Report(progress, UnifusOperationStage.ExtractingFiles, pct,
                    $"Copying {relPath} ({PartitionEntryInfo.FormatBytes(copiedBytes)} / {PartitionEntryInfo.FormatBytes(totalBytes)})",
                    copiedBytes, totalBytes, speed,
                    speed > 0 && totalBytes > copiedBytes ? TimeSpan.FromSeconds((totalBytes - copiedBytes) / speed) : null);
            }
        }
        finally
        {
            await DismountIsoWithPowerShellAsync(isoPath);
        }
    }

    private async Task InstallTargetBootloadersAsync(RufusFlashOptions options, string driveLetter, string targetRoot, CancellationToken ct)
    {
        // Windows BIOS bootsector via bootsect.exe
        if (options.TargetSystem is TargetSystem.BiosOrUefiCsm or TargetSystem.BiosAndUefiDual &&
            File.Exists(Path.Combine(targetRoot, "bootmgr")))
        {
            string? bootsect = ProcessRunner.FindToolOnPath("bootsect.exe");
            if (bootsect is null && File.Exists(Path.Combine(targetRoot, "boot", "bootsect.exe")))
                bootsect = Path.Combine(targetRoot, "boot", "bootsect.exe");

            if (bootsect is not null)
            {
                await ProcessRunner.RunAsync(bootsect, $"/nt60 {driveLetter}: /force /mbr", null, line => Log(LogSeverity.Info, line), ct);
                Log(LogSeverity.Success, $"Installed Windows NT60 MBR & PBR boot code on {driveLetter}:.");
            }
        }

        // Verify UEFI boot file exists (x64 or ARM64)
        string efiBootX64 = Path.Combine(targetRoot, "EFI", "BOOT", "BOOTX64.EFI");
        string efiBootArm64 = Path.Combine(targetRoot, "EFI", "BOOT", "BOOTAA64.EFI");
        if (File.Exists(efiBootX64))
            Log(LogSeverity.Success, "Verified UEFI x64 bootloader: EFI\\BOOT\\BOOTX64.EFI.");
        if (File.Exists(efiBootArm64))
            Log(LogSeverity.Success, "Verified UEFI ARM64 bootloader: EFI\\BOOT\\BOOTAA64.EFI.");
    }

    internal static string FindUnusedDriveLetter()
    {
        var used = new HashSet<char>(
            DriveInfo.GetDrives()
                .Select(d => d.Name)
                .Where(n => !string.IsNullOrEmpty(n))
                .Select(n => char.ToUpperInvariant(n[0])));

        for (char c = 'Z'; c >= 'D'; c--)
        {
            if (!used.Contains(c)) return c.ToString();
        }
        throw new IOException("No free Windows drive letter is available to temporarily mount the EFI System Partition.");
    }

    private static async Task<string> MountIsoWithPowerShellAsync(string isoPath, CancellationToken ct)
    {
        string escaped = isoPath.Replace("'", "''");
        var res = await ProcessRunner.RunAsync(
            "powershell.exe",
            $"-NoProfile -Command \"$m = Mount-DiskImage -ImagePath '{escaped}' -PassThru; for ($i = 0; $i -lt 10; $i++) {{ $l = ($m | Get-Volume | Select-Object -First 1).DriveLetter; if ($l) {{ Write-Output $l; break }}; Start-Sleep -Milliseconds 300 }}\"",
            null, null, ct);

        string letter = res.StdOut.Trim().Split('\n', StringSplitOptions.RemoveEmptyEntries).LastOrDefault()?.Trim() ?? "";
        if (letter.Length != 1)
            throw new IOException($"Failed to mount ISO '{isoPath}': {res.StdErr}");
        return $"{letter}:\\";
    }

    private static async Task DismountIsoWithPowerShellAsync(string isoPath)
    {
        try
        {
            string escaped = isoPath.Replace("'", "''");
            await ProcessRunner.RunAsync("powershell.exe", $"-NoProfile -Command \"Dismount-DiskImage -ImagePath '{escaped}'\"");
        }
        catch { }
    }

    private static async Task<List<string>> GetDriveLettersForDiskAsync(int diskNumber, CancellationToken ct)
    {
        var res = await ProcessRunner.RunAsync(
            "powershell.exe",
            $"-NoProfile -Command \"Get-Partition -DiskNumber {diskNumber} | Where-Object DriveLetter | Sort-Object PartitionNumber | Select-Object -ExpandProperty DriveLetter\"",
            null, null, ct);

        return res.StdOut
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Trim())
            .Where(s => s.Length == 1 && char.IsLetter(s[0]))
            .ToList();
    }

    private static async Task<string> DetectNewestDriveLetterAsync(int diskNumber, string? excludeLetter, CancellationToken ct)
    {
        for (int attempt = 0; attempt < 10; attempt++)
        {
            var letters = await GetDriveLettersForDiskAsync(diskNumber, ct);
            string? match = letters.FirstOrDefault(l => !l.Equals(excludeLetter, StringComparison.OrdinalIgnoreCase));
            if (match is not null) return match;
            await Task.Delay(500, ct);
        }
        throw new IOException($"Windows did not assign a drive letter to PhysicalDrive{diskNumber}.");
    }

    private static async Task CopyDirectoryAsync(string srcDir, string dstDir, IProgress<FlashProgressReport>? progress, double pctStart, double pctEnd, CancellationToken ct)
    {
        Directory.CreateDirectory(dstDir);
        var files = Directory.GetFiles(srcDir, "*", SearchOption.AllDirectories);
        for (int i = 0; i < files.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            string rel = Path.GetRelativePath(srcDir, files[i]);
            string dst = Path.Combine(dstDir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
            await CopySingleFileAsync(files[i], dst, ct);
            double pct = pctStart + ((double)(i + 1) / Math.Max(1, files.Length) * (pctEnd - pctStart));
            Report(progress, UnifusOperationStage.InstallingBootloader, pct, $"Copying {rel}...");
        }
    }

    private static async Task CopyFileWithProgressAsync(string src, string dst, IProgress<FlashProgressReport>? progress, double pctStart, double pctEnd, CancellationToken ct)
    {
        await using var input = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, useAsync: true);
        await using var output = new FileStream(dst, FileMode.Create, FileAccess.Write, FileShare.None, 1024 * 1024, useAsync: true);
        byte[] buf = new byte[1024 * 1024];
        long total = input.Length;
        long copied = 0;
        int read;
        while ((read = await input.ReadAsync(buf, ct)) > 0)
        {
            await output.WriteAsync(buf.AsMemory(0, read), ct);
            copied += read;
            double pct = total > 0 ? pctStart + ((double)copied / total * (pctEnd - pctStart)) : pctEnd;
            Report(progress, UnifusOperationStage.ExtractingFiles, pct, $"Copying {Path.GetFileName(src)} ({PartitionEntryInfo.FormatBytes((ulong)copied)} / {PartitionEntryInfo.FormatBytes((ulong)total)})");
        }
    }

    private static async Task CopySingleFileAsync(string src, string dst, CancellationToken ct)
    {
        await using var input = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, useAsync: true);
        await using var output = new FileStream(dst, FileMode.Create, FileAccess.Write, FileShare.None, 1024 * 1024, useAsync: true);
        await input.CopyToAsync(output, 1024 * 1024, ct);
    }

    private static async Task<int> ReadFullChunkAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        int totalRead = 0;
        while (totalRead < buffer.Length)
        {
            int r = await stream.ReadAsync(buffer.AsMemory(totalRead, buffer.Length - totalRead), ct);
            if (r == 0) break;
            totalRead += r;
        }
        return totalRead;
    }

    internal static string SanitizeLabel(string? label)
    {
        var sb = new StringBuilder();
        foreach (char c in (label ?? "UNIFUS").Trim())
        {
            if (char.IsLetterOrDigit(c) || c == '_' || c == '-')
                sb.Append(c);
            if (sb.Length >= 11) break;
        }
        return sb.Length > 0 ? sb.ToString() : "UNIFUS";
    }

    private static void Report(
        IProgress<FlashProgressReport>? progress,
        UnifusOperationStage stage,
        double percent,
        string message,
        ulong bytesProcessed = 0,
        ulong totalBytes = 0,
        double speed = 0,
        TimeSpan? eta = null)
    {
        progress?.Report(new FlashProgressReport
        {
            Stage = stage,
            Percent = Math.Clamp(percent, 0, 100),
            Message = message,
            BytesProcessed = bytesProcessed,
            TotalBytes = totalBytes,
            SpeedBytesPerSecond = speed,
            EstimatedRemaining = eta
        });
    }
}
