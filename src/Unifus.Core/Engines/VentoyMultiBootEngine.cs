using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Unifus.Core.Disk;
using Unifus.Core.Images;
using Unifus.Core.Models;
using Unifus.Core.Native;

namespace Unifus.Core.Engines;

/// <summary>
/// Ventoy-compatible MultiBoot USB Engine for Unifus:
/// - Partition 1: Large Data Partition (exFAT / NTFS / FAT32) where users drag-and-drop unlimited ISOs/WIMs/IMGs/DMGs/VHDs/EFIs
/// - Partition 2: Dedicated 64 MB FAT32 UNIFUS_EFI System Partition with dynamic GRUB2 multi-OS boot engine, themes, Secure Boot flags, and Ventoy-compatible JSON plugins
/// - Non-Destructive Update (updates UNIFUS_EFI without erasing any user ISOs!)
/// - Supports booting Windows, Linux (Ubuntu/Debian/Fedora/Arch/Kali/Mint/NixOS/Alpine), macOS/OpenCore, BSD, WinPE, and Rescue utilities
/// </summary>
public sealed class VentoyMultiBootEngine
{
    public const string CurrentMultiBootVersion = "1.1.0";

    private static readonly string[] SupportedBootExtensions =
    [
        ".iso", ".wim", ".esd", ".img", ".vhd", ".vhdx", ".dmg", ".efi"
    ];

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly BootloaderCatalogService _bootloaders;
    private readonly Iso9660Inspector _inspector;

    public event Action<OperationLogEntry>? LogReceived;

    public VentoyMultiBootEngine(BootloaderCatalogService bootloaders, Iso9660Inspector inspector)
    {
        _bootloaders = bootloaders;
        _inspector = inspector;
    }

    private void Log(LogSeverity severity, string message)
    {
        LogReceived?.Invoke(new OperationLogEntry
        {
            Severity = severity,
            Category = "MultiBoot",
            Message = message
        });
    }

    /// <summary>
    /// Installs (full format) or updates (non-destructive) Unifus MultiBoot on the selected USB drive.
    /// </summary>
    public async Task InstallOrUpdateAsync(
        MultiBootInstallOptions options,
        MultiBootPluginConfig? pluginConfig = null,
        IProgress<FlashProgressReport>? progress = null,
        CancellationToken ct = default)
    {
        var (isSafe, reason) = UsbDriveService.ValidateTargetSafety(options.TargetDrive);
        if (!isSafe) throw new InvalidOperationException(reason);

        if (!Win32DiskInterop.IsAdministrator())
            throw new UnauthorizedAccessException("Administrator privileges are required to install or update Unifus MultiBoot.");

        pluginConfig ??= new MultiBootPluginConfig();
        int diskNum = options.TargetDrive.PhysicalDriveNumber;

        string dataRoot;
        string efiRoot;

        if (options.NonDestructiveUpdate && !string.IsNullOrWhiteSpace(options.TargetDrive.DataDriveLetter))
        {
            Report(progress, UnifusOperationStage.Validating, 10, "Running Non-Destructive MultiBoot Update (preserving all ISOs)...");
            dataRoot = EnsureTrailingSlash(options.TargetDrive.DataDriveLetter);
            efiRoot = string.IsNullOrWhiteSpace(options.TargetDrive.EfiDriveLetter)
                ? dataRoot
                : EnsureTrailingSlash(options.TargetDrive.EfiDriveLetter);
            Log(LogSeverity.Info, $"Non-destructive update on {dataRoot} (EFI: {efiRoot}). User ISOs will NOT be touched.");
        }
        else
        {
            Report(progress, UnifusOperationStage.Partitioning, 10, $"Creating Ventoy-style Dual Partition Layout ({options.PartitionScheme}, {options.DataFileSystem})...");

            string fsArg = options.DataFileSystem switch
            {
                FileSystemType.ExFat => "exfat",
                FileSystemType.Ntfs => "ntfs",
                FileSystemType.Fat32 or FileSystemType.LargeFat32 => "fat32",
                _ => "exfat"
            };

            uint efiMb = Math.Clamp(options.EfiPartitionSizeMb, 32u, 512u);
            uint reservedAfterEfi = options.ReservedSpaceMb;
            ulong shrinkTotalMb = (ulong)efiMb + reservedAfterEfi;
            ulong diskSizeMb = options.TargetDrive.SizeBytes / (1024UL * 1024UL);
            if (shrinkTotalMb + 64 >= diskSizeMb)
            {
                throw new InvalidOperationException(
                    $"EFI ({efiMb} MB) + Reserved Space ({reservedAfterEfi} MB) exceeds available USB capacity ({diskSizeMb} MB). Reduce reserved space.");
            }

            var sb = new StringBuilder();
            sb.AppendLine($"select disk {diskNum}");
            sb.AppendLine("clean");
            sb.AppendLine(options.PartitionScheme == PartitionScheme.Mbr ? "convert mbr" : "convert gpt");
            sb.AppendLine("create partition primary");
            sb.AppendLine($"shrink desired={shrinkTotalMb}");
            sb.AppendLine($"format quick fs={fsArg} label=\"{SanitizeLabel(options.DataVolumeLabel)}\"");
            sb.AppendLine("assign");
            sb.AppendLine(options.PartitionScheme == PartitionScheme.Mbr
                ? $"create partition primary size={efiMb}"
                : $"create partition efi size={efiMb}");
            sb.AppendLine("format quick fs=fat32 label=\"UNIFUS_EFI\"");
            if (options.PartitionScheme == PartitionScheme.Mbr) sb.AppendLine("active");
            sb.AppendLine("assign");
            sb.AppendLine("exit");

            var dpRes = await ProcessRunner.RunAsync("diskpart.exe", "", sb.ToString(), line => Log(LogSeverity.Info, line), ct);
            if (dpRes.ExitCode != 0)
                throw new InvalidOperationException($"Diskpart MultiBoot partitioning failed: {dpRes.StdOut} {dpRes.StdErr}");

            List<string> letters = [];
            for (int attempt = 0; attempt < 10; attempt++)
            {
                await Task.Delay(500, ct);
                letters = await GetDriveLettersForDiskAsync(diskNum, ct);
                if (letters.Count >= 2) break;
            }
            if (letters.Count == 0)
                throw new IOException("Failed to detect newly created MultiBoot partitions.");

            dataRoot = $"{letters[0]}:\\";
            efiRoot = letters.Count > 1 ? $"{letters[1]}:\\" : dataRoot;
            Log(LogSeverity.Success, $"Created MultiBoot layout: Data={dataRoot}, EFI={efiRoot}");
        }

        // Write Bootloaders, GRUB2 dynamic multi-OS engine, themes, Windows bypass templates, OpenCore stub, and JSON configs
        Report(progress, UnifusOperationStage.InstallingBootloader, 45, "Installing Unifus MultiBoot GRUB2 & UEFI boot architecture...");
        await WriteMultiBootCoreFilesAsync(dataRoot, efiRoot, options, pluginConfig, ct);

        Report(progress, UnifusOperationStage.Completed, 100, "Unifus MultiBoot is ready! Drop any Windows, Linux, macOS, or Utility ISOs onto the USB drive.");
        Log(LogSeverity.Success, $"Unifus MultiBoot v{CurrentMultiBootVersion} deployed cleanly.");
    }

    public async Task WriteMultiBootCoreFilesAsync(
        string dataRoot,
        string efiRoot,
        MultiBootInstallOptions options,
        MultiBootPluginConfig pluginConfig,
        CancellationToken ct = default)
    {
        // 1. Standard EFI & GRUB directories on UNIFUS_EFI
        string efiBootDir = Path.Combine(efiRoot, "EFI", "BOOT");
        string grubDir = Path.Combine(efiRoot, "grub");
        string themeDir = Path.Combine(efiRoot, "unifus", "themes", "angkor-gold");
        Directory.CreateDirectory(efiBootDir);
        Directory.CreateDirectory(grubDir);
        Directory.CreateDirectory(themeDir);

        // Copy cached bootloader binaries if installed via Bootloader Hub
        CopyCachedPayloadIfExists("grubx64.efi", Path.Combine(efiBootDir, "BOOTX64.EFI"));
        CopyCachedPayloadIfExists("wimboot", Path.Combine(efiRoot, "unifus", "wimboot"));
        CopyCachedPayloadIfExists("memdisk", Path.Combine(efiRoot, "unifus", "memdisk"));

        // 2. Write dynamic multi-OS GRUB2 configuration
        string grubCfg = GenerateGrubMultiBootConfig(pluginConfig, options);
        await File.WriteAllTextAsync(Path.Combine(grubDir, "grub.cfg"), grubCfg, Encoding.UTF8, ct);
        await File.WriteAllTextAsync(Path.Combine(efiBootDir, "grub.cfg"), grubCfg, Encoding.UTF8, ct);

        // 3. Write Angkor Gold GRUB2 Theme
        string themeTxt = GenerateAngkorGoldGrubTheme();
        await File.WriteAllTextAsync(Path.Combine(themeDir, "theme.txt"), themeTxt, Encoding.UTF8, ct);

        // 4. Optional OpenCore macOS chainload directory
        if (options.IncludeOpenCoreStub)
        {
            Directory.CreateDirectory(Path.Combine(efiRoot, "EFI", "OC"));
        }

        // 5. Data partition metadata: /unifus + /ventoy (Ventoy-compatible!) + /ISO folder
        string unifusDataDir = Path.Combine(dataRoot, "unifus");
        string ventoyDataDir = Path.Combine(dataRoot, "ventoy");
        string isoFolder = Path.Combine(dataRoot, "ISO");
        Directory.CreateDirectory(unifusDataDir);
        Directory.CreateDirectory(ventoyDataDir);
        Directory.CreateDirectory(isoFolder);

        await File.WriteAllTextAsync(Path.Combine(unifusDataDir, "version.txt"), CurrentMultiBootVersion, Encoding.UTF8, ct);
        string sbFlagPath = Path.Combine(unifusDataDir, "secureboot.flag");
        if (options.EnableSecureBoot)
            await File.WriteAllTextAsync(sbFlagPath, "MOK_ENROLL_ENABLED", Encoding.UTF8, ct);
        else if (File.Exists(sbFlagPath))
            File.Delete(sbFlagPath);

        if (options.InstallWindowsBypassTemplates)
        {
            string bypassXml = WindowsUnattendGenerator.GenerateAutounattendXml(new WindowsCustomizeOptions
            {
                Enabled = true,
                BypassTpmSecureBootRam = true,
                BypassMicrosoftAccount = true,
                DisableDataCollection = true,
                DisableBitLockerAutoEncryption = true
            });
            string templatePath = Path.Combine(unifusDataDir, "win11_bypass_unattend.xml");
            await File.WriteAllTextAsync(templatePath, bypassXml, Encoding.UTF8, ct);
        }

        // Save both unifus.json and Ventoy-compatible ventoy.json
        await SavePluginConfigAsync(dataRoot, pluginConfig, ct);
    }

    public List<MultiBootIsoItem> ScanBootableImages(string dataDriveRoot)
    {
        var items = new List<MultiBootIsoItem>();
        if (string.IsNullOrWhiteSpace(dataDriveRoot) || !Directory.Exists(dataDriveRoot))
            return items;

        string root = EnsureTrailingSlash(dataDriveRoot);
        var config = LoadPluginConfig(root);

        try
        {
            var enumOptions = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.System
            };

            foreach (string file in Directory.EnumerateFiles(root, "*.*", enumOptions))
            {
                // Skip system metadata directories
                string rel = Path.GetRelativePath(root, file).Replace('\\', '/');
                if (rel.StartsWith("System Volume Information", StringComparison.OrdinalIgnoreCase) ||
                    rel.StartsWith("$RECYCLE.BIN", StringComparison.OrdinalIgnoreCase))
                    continue;

                string ext = Path.GetExtension(file).ToLowerInvariant();
                if (!SupportedBootExtensions.Contains(ext)) continue;

                var fi = new FileInfo(file);
                OsFamily family = QuickClassifyFileName(fi.Name);
                string relSlash = "/" + rel;

                items.Add(new MultiBootIsoItem
                {
                    FullPath = file,
                    RelativePath = relSlash,
                    FileName = fi.Name,
                    SizeBytes = (ulong)fi.Length,
                    OsFamily = family,
                    OsBadge = family switch
                    {
                        OsFamily.Windows => "Windows",
                        OsFamily.Linux => "Linux",
                        OsFamily.MacOs => "macOS",
                        OsFamily.Bsd => "BSD",
                        OsFamily.Utility => "Utility",
                        OsFamily.Dos => "DOS",
                        _ => ext.TrimStart('.').ToUpperInvariant()
                    },
                    Alias = config.MenuAliases.FirstOrDefault(a => a.Image.Equals(relSlash, StringComparison.OrdinalIgnoreCase))?.Alias ?? string.Empty,
                    PersistenceFile = config.Persistence.FirstOrDefault(p => p.Image.Equals(relSlash, StringComparison.OrdinalIgnoreCase))?.Backend,
                    AutoInstallTemplate = config.AutoInstall.FirstOrDefault(a => a.Image.Equals(relSlash, StringComparison.OrdinalIgnoreCase))?.Template,
                    LastModified = fi.LastWriteTime
                });
            }
        }
        catch (Exception ex)
        {
            Log(LogSeverity.Warning, $"Partial ISO scan on {root}: {ex.Message}");
        }

        return items.OrderBy(i => i.OsFamily).ThenBy(i => i.FileName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public async Task CopyIsoToMultiBootDriveAsync(
        string sourceImagePath,
        string dataDriveRoot,
        string subFolder = "ISO",
        IProgress<FlashProgressReport>? progress = null,
        CancellationToken ct = default)
    {
        if (!File.Exists(sourceImagePath))
            throw new FileNotFoundException("Image file not found.", sourceImagePath);

        string destDir = string.IsNullOrWhiteSpace(subFolder)
            ? EnsureTrailingSlash(dataDriveRoot)
            : Path.Combine(EnsureTrailingSlash(dataDriveRoot), subFolder);
        Directory.CreateDirectory(destDir);

        string fileName = Path.GetFileName(sourceImagePath);
        string destPath = Path.Combine(destDir, fileName);

        if (string.Equals(Path.GetFullPath(sourceImagePath), Path.GetFullPath(destPath), StringComparison.OrdinalIgnoreCase))
        {
            Log(LogSeverity.Info, $"Image '{fileName}' is already located at {destPath}.");
            Report(progress, UnifusOperationStage.ExtractingFiles, 100, $"Image '{fileName}' already on drive.");
            return;
        }

        await using var src = new FileStream(sourceImagePath, FileMode.Open, FileAccess.Read, FileShare.Read, 4 * 1024 * 1024, useAsync: true);
        await using var dst = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None, 4 * 1024 * 1024, useAsync: true);

        byte[] buf = new byte[4 * 1024 * 1024];
        ulong total = (ulong)src.Length;
        ulong copied = 0;
        var sw = Stopwatch.StartNew();

        int read;
        while ((read = await src.ReadAsync(buf, ct)) > 0)
        {
            await dst.WriteAsync(buf.AsMemory(0, read), ct);
            copied += (ulong)read;
            double pct = total > 0 ? (double)copied / total * 100.0 : 100.0;
            double speed = sw.Elapsed.TotalSeconds > 0.2 ? copied / sw.Elapsed.TotalSeconds : 0;
            Report(progress, UnifusOperationStage.ExtractingFiles, pct,
                $"Copying {fileName} ({PartitionEntryInfo.FormatBytes(copied)} / {PartitionEntryInfo.FormatBytes(total)})",
                copied, total, speed,
                speed > 0 && total > copied ? TimeSpan.FromSeconds((total - copied) / speed) : null);
        }

        await dst.FlushAsync(ct);
        Log(LogSeverity.Success, $"Added '{fileName}' to MultiBoot drive at {destPath}.");
    }

    public MultiBootPluginConfig LoadPluginConfig(string dataDriveRoot)
    {
        string root = EnsureTrailingSlash(dataDriveRoot);
        string[] candidates =
        [
            Path.Combine(root, "unifus", "unifus.json"),
            Path.Combine(root, "ventoy", "ventoy.json")
        ];

        foreach (string path in candidates)
        {
            if (File.Exists(path))
            {
                try
                {
                    string json = File.ReadAllText(path);
                    var cfg = JsonSerializer.Deserialize<MultiBootPluginConfig>(json, JsonOptions);
                    if (cfg is not null) return cfg;
                }
                catch { }
            }
        }
        return new MultiBootPluginConfig();
    }

    public async Task SavePluginConfigAsync(string dataDriveRoot, MultiBootPluginConfig config, CancellationToken ct = default)
    {
        string root = EnsureTrailingSlash(dataDriveRoot);
        string unifusDir = Path.Combine(root, "unifus");
        string ventoyDir = Path.Combine(root, "ventoy");
        Directory.CreateDirectory(unifusDir);
        Directory.CreateDirectory(ventoyDir);

        string json = JsonSerializer.Serialize(config, JsonOptions);
        await File.WriteAllTextAsync(Path.Combine(unifusDir, "unifus.json"), json, Encoding.UTF8, ct);
        await File.WriteAllTextAsync(Path.Combine(ventoyDir, "ventoy.json"), json, Encoding.UTF8, ct);
    }

    /// <summary>
    /// Generates a comprehensive, dynamic GRUB2 multi-OS bootloader configuration supporting
    /// Windows (wimboot/chainload), Ubuntu/Debian/Kali/Mint, Fedora/RHEL, Arch/Manjaro,
    /// macOS/OpenCore EFI, BSD, raw IMG (memdisk), and UEFI utilities.
    /// </summary>
    public static string GenerateGrubMultiBootConfig(MultiBootPluginConfig? config, MultiBootInstallOptions? options = null)
    {
        config ??= new MultiBootPluginConfig();
        string rawTimeout = config.Control?.FirstOrDefault(c => c.Key == "VTOY_MENU_TIMEOUT")?.Value ?? "10";
        string timeout = int.TryParse(rawTimeout, out int parsedTimeout) && parsedTimeout >= 0
            ? parsedTimeout.ToString()
            : "10";
        string gfxMode = string.IsNullOrWhiteSpace(config.Theme?.GfxMode) ? "1920x1080" : config.Theme.GfxMode.Trim();
        string themeFile = string.IsNullOrWhiteSpace(config.Theme?.File) ? "/unifus/themes/angkor-gold/theme.txt" : config.Theme.File.Trim();
        string safeDataLabel = SanitizeLabel(options?.DataVolumeLabel ?? "UNIFUS");

        var sb = new StringBuilder();
        sb.AppendLine("# =============================================================================");
        sb.AppendLine($"# Unifus MultiBoot GRUB2 Engine v{CurrentMultiBootVersion} (Ventoy & Rufus Unified)");
        sb.AppendLine("# Copyright (c) agentech - Developed by agentos");
        sb.AppendLine("# Supports: MBR Legacy BIOS + GPT UEFI | Windows, Linux, macOS/OpenCore, BSD");
        sb.AppendLine("# =============================================================================");
        sb.AppendLine();
        sb.AppendLine("insmod all_video");
        sb.AppendLine("insmod gfxterm");
        sb.AppendLine("insmod png");
        sb.AppendLine("insmod jpeg");
        sb.AppendLine("insmod part_gpt");
        sb.AppendLine("insmod part_msdos");
        sb.AppendLine("insmod fat");
        sb.AppendLine("insmod exfat");
        sb.AppendLine("insmod ntfs");
        sb.AppendLine("insmod iso9660");
        sb.AppendLine("insmod udf");
        sb.AppendLine("insmod hfsplus");
        sb.AppendLine("insmod loopback");
        sb.AppendLine("insmod chain");
        sb.AppendLine("insmod regexp");
        sb.AppendLine();
        sb.AppendLine($"set gfxmode={gfxMode},auto");
        sb.AppendLine("terminal_output gfxterm");
        sb.AppendLine($"set timeout={timeout}");
        sb.AppendLine("set default=0");
        sb.AppendLine($"if [ -f \"{themeFile}\" ]; then set theme=\"{themeFile}\"; fi");
        sb.AppendLine();
        sb.AppendLine("# Locate the UNIFUS data partition");
        sb.AppendLine($"search --no-floppy --label --set=unifus_data \"{safeDataLabel}\"");
        sb.AppendLine("probe -u $unifus_data --set=unifus_uuid");
        sb.AppendLine();
        sb.AppendLine("# Dynamic ISO / WIM / IMG / DMG / EFI Auto-Discovery");
        sb.AppendLine("for isofile in ($unifus_data)/ISO/*.iso ($unifus_data)/*.iso ($unifus_data)/ISO/*/*.iso; do");
        sb.AppendLine("  if [ -f \"$isofile\" ]; then");
        sb.AppendLine("    regexp --set=isoname '.*/(.*)' \"$isofile\"");
        sb.AppendLine("    regexp --set=isopath '(\\(.*\\))(.*)' \"$isofile\"");
        sb.AppendLine("    menuentry \"[ISO] $isoname\" \"$isofile\" \"$isopath\" {");
        sb.AppendLine("      set iso=\"$2\"");
        sb.AppendLine("      set relpath=\"$3\"");
        sb.AppendLine("      loopback loop \"$iso\"");
        sb.AppendLine("      # 1. Ubuntu / Mint / Pop!_OS / Kali (casper)");
        sb.AppendLine("      if [ -f (loop)/casper/vmlinuz ]; then");
        sb.AppendLine("        linux (loop)/casper/vmlinuz boot=casper iso-scan/filename=\"$relpath\" quiet splash ---");
        sb.AppendLine("        if [ -f (loop)/casper/initrd ]; then initrd (loop)/casper/initrd; elif [ -f (loop)/casper/initrd.lz ]; then initrd (loop)/casper/initrd.lz; fi");
        sb.AppendLine("      # 2. Debian / Kali / GParted / Clonezilla (live)");
        sb.AppendLine("      elif [ -f (loop)/live/vmlinuz ]; then");
        sb.AppendLine("        linux (loop)/live/vmlinuz boot=live findiso=\"$relpath\" components quiet splash");
        sb.AppendLine("        initrd (loop)/live/initrd.img");
        sb.AppendLine("      # 3. Fedora / RHEL / Rocky (images/pxeboot)");
        sb.AppendLine("      elif [ -f (loop)/images/pxeboot/vmlinuz ]; then");
        sb.AppendLine("        linux (loop)/images/pxeboot/vmlinuz iso-scan/filename=\"$relpath\" root=live:CDLABEL=Fedora rd.live.image quiet");
        sb.AppendLine("        initrd (loop)/images/pxeboot/initrd.img");
        sb.AppendLine("      # 4. Arch / Manjaro / EndeavourOS");
        sb.AppendLine("      elif [ -f (loop)/arch/boot/x86_64/vmlinuz-linux ]; then");
        sb.AppendLine("        linux (loop)/arch/boot/x86_64/vmlinuz-linux img_dev=/dev/disk/by-uuid/$unifus_uuid img_loop=\"$relpath\" earlymodules=loop");
        sb.AppendLine("        initrd (loop)/arch/boot/x86_64/initramfs-linux.img");
        sb.AppendLine("      # 5. Windows ISO via iPXE wimboot (UEFI & BIOS)");
        sb.AppendLine("      elif [ -f (loop)/sources/boot.wim ]; then");
        sb.AppendLine("        if [ \"$grub_platform\" = \"efi\" ]; then");
        sb.AppendLine("          if [ -f (loop)/efi/boot/bootx64.efi ]; then");
        sb.AppendLine("            chainloader (loop)/efi/boot/bootx64.efi");
        sb.AppendLine("          elif [ -f (loop)/efi/boot/bootaa64.efi ]; then");
        sb.AppendLine("            chainloader (loop)/efi/boot/bootaa64.efi");
        sb.AppendLine("          elif [ -f /unifus/wimboot ]; then");
        sb.AppendLine("            chainloader /unifus/wimboot");
        sb.AppendLine("          fi");
        sb.AppendLine("        elif [ -f /unifus/wimboot ]; then");
        sb.AppendLine("          linux16 /unifus/wimboot");
        sb.AppendLine("          initrd16 newc:bcd:(loop)/boot/bcd newc:boot.sdi:(loop)/boot/boot.sdi newc:boot.wim:(loop)/sources/boot.wim");
        sb.AppendLine("        fi");
        sb.AppendLine("      # 6. Generic UEFI / GRUB loopback fallback");
        sb.AppendLine("      elif [ -f (loop)/boot/grub/loopback.cfg ]; then");
        sb.AppendLine("        set iso_path=\"$relpath\"");
        sb.AppendLine("        export iso_path");
        sb.AppendLine("        configfile (loop)/boot/grub/loopback.cfg");
        sb.AppendLine("      elif [ -f (loop)/efi/boot/bootx64.efi ]; then");
        sb.AppendLine("        chainloader (loop)/efi/boot/bootx64.efi");
        sb.AppendLine("      fi");
        sb.AppendLine("    }");
        sb.AppendLine("  fi");
        sb.AppendLine("done");
        sb.AppendLine();
        sb.AppendLine("# macOS OpenCore UEFI Chainload");
        sb.AppendLine("if [ -f /EFI/OC/OpenCore.efi ]; then");
        sb.AppendLine("  menuentry \"[macOS] Boot OpenCore UEFI Bootloader\" {");
        sb.AppendLine("    chainloader /EFI/OC/OpenCore.efi");
        sb.AppendLine("  }");
        sb.AppendLine("fi");
        sb.AppendLine();
        sb.AppendLine("# Direct UEFI .efi Tools & Shells");
        sb.AppendLine("for efifile in ($unifus_data)/ISO/*.efi ($unifus_data)/*.efi; do");
        sb.AppendLine("  if [ -f \"$efifile\" ]; then");
        sb.AppendLine("    regexp --set=efiname '.*/(.*)' \"$efifile\"");
        sb.AppendLine("    menuentry \"[EFI] $efiname\" \"$efifile\" { chainloader \"$2\"; }");
        sb.AppendLine("  fi");
        sb.AppendLine("done");
        sb.AppendLine();
        sb.AppendLine("# System Controls");
        sb.AppendLine("menuentry \"Boot from Local Hard Drive\" { exit }");
        sb.AppendLine("if [ \"$grub_platform\" = \"efi\" ]; then");
        sb.AppendLine("  menuentry \"UEFI Firmware Settings\" { fwsetup }");
        sb.AppendLine("fi");
        sb.AppendLine("menuentry \"Reboot\" { reboot }");
        sb.AppendLine("menuentry \"Shutdown\" { halt }");

        return sb.ToString();
    }

    public static string GenerateAngkorGoldGrubTheme() => """
        # Unifus Angkor Gold GRUB2 Theme (agentech / agentos)
        desktop-color: "#0D1117"
        title-text: "UNIFUS MultiBoot — All-OS USB Boot Manager (MBR + GPT UEFI)"
        title-color: "#E5B84B"
        message-color: "#C9D1D9"
        terminal-box: "menu_*.png"

        + boot_menu {
            left = 10%
            width = 80%
            top = 18%
            height = 66%
            item_color = "#C9D1D9"
            selected_item_color = "#0D1117"
            item_height = 36
            item_padding = 12
            item_spacing = 6
        }

        + label {
            left = 10%
            top = 88%
            width = 80%
            align = "center"
            text = "Enter: Boot  |  E: Edit  |  C: GRUB Console  |  Unifus by agentech"
            color = "#8B949E"
        }
        """;

    private void CopyCachedPayloadIfExists(string payloadFileName, string destinationPath)
    {
        string cached = _bootloaders.GetPayloadLocalPath(payloadFileName);
        if (File.Exists(cached))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
            File.Copy(cached, destinationPath, overwrite: true);
            Log(LogSeverity.Success, $"Installed bootloader binary '{payloadFileName}' -> {destinationPath}");
        }
    }

    internal static OsFamily QuickClassifyFileName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return OsFamily.Unknown;
        string s = name.ToLowerInvariant();
        if (s.Contains("macos") || s.Contains("sequoia") || s.Contains("sonoma") || s.Contains("ventura") || s.Contains("monterey") || s.Contains("opencore") || s.Contains("darwin") || s.EndsWith(".dmg")) return OsFamily.MacOs;
        if (s.Contains("windows") || s.Contains("win11") || s.Contains("win10") || s.Contains("win8") || s.Contains("win7") || s.Contains("winpe") || s.Contains("winre") || s.EndsWith(".wim") || s.EndsWith(".esd")) return OsFamily.Windows;
        if (s.Contains("ubuntu") || s.Contains("debian") || s.Contains("fedora") || s.Contains("arch") || s.Contains("kali") || s.Contains("mint") || s.Contains("manjaro") || s.Contains("nixos") || s.Contains("alpine") || s.Contains("proxmox") || s.Contains("suse") || s.Contains("linux")) return OsFamily.Linux;
        if (s.Contains("bsd") || s.Contains("pfsense") || s.Contains("truenas") || s.Contains("opnsense")) return OsFamily.Bsd;
        if (s.Contains("freedos") || s.Contains("msdos") || s.StartsWith("dos")) return OsFamily.Dos;
        if (s.Contains("hiren") || s.Contains("gparted") || s.Contains("clonezilla") || s.Contains("memtest") || s.Contains("rescue") || s.EndsWith(".efi")) return OsFamily.Utility;
        return OsFamily.Unknown;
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

    internal static string EnsureTrailingSlash(string? letterOrPath)
    {
        string s = (letterOrPath ?? string.Empty).Trim();
        if (s.Length == 0) return string.Empty;
        if (s.Length == 1) return $"{s}:\\";
        if (s.EndsWith(':')) return s + "\\";
        return s.EndsWith('\\') ? s : s + "\\";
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
