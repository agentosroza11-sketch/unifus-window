using Unifus.Core.Models;

namespace Unifus.Core.Engines;

public sealed record BootloaderPayloadItem(
    string Id,
    string Name,
    string Description,
    string Category,
    string FileName,
    string DownloadUrl,
    string HomepageUrl,
    bool IsRequiredForMultiBoot);

public sealed record OsIsoCatalogItem(
    string Id,
    string Name,
    OsFamily OsFamily,
    string Version,
    string Architecture,
    string Description,
    string OfficialUrl,
    string BootNotes);

/// <summary>
/// Manages Unifus bootloader payloads (UEFI:NTFS, GRUB2 EFI, iPXE wimboot, OpenCore EFI, Memdisk)
/// and provides a curated official OS ISO catalog for Windows, Linux, macOS, BSD, and Rescue tools.
/// </summary>
public sealed class BootloaderCatalogService
{
    public string BootloaderCacheDirectory { get; }

    public BootloaderCatalogService(string? customCacheDir = null)
    {
        BootloaderCacheDirectory = customCacheDir ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Unifus",
            "Bootloaders");
        Directory.CreateDirectory(BootloaderCacheDirectory);
    }

    public IReadOnlyList<BootloaderPayloadItem> GetBootloaderPayloads() =>
    [
        new(
            "uefi-ntfs",
            "Rufus UEFI:NTFS Driver Image",
            "Enables UEFI systems without native NTFS drivers to boot >4GB Windows NTFS USB partitions (x64, IA32, ARM64).",
            "Rufus / UEFI",
            "uefi-ntfs.img",
            "https://github.com/pbatard/rufus/raw/master/res/uefi/uefi-ntfs.img",
            "https://github.com/pbatard/uefi-ntfs",
            false),
        new(
            "wimboot",
            "iPXE wimboot (Windows WIM/ISO MultiBoot)",
            "Allows GRUB2 / Unifus MultiBoot to boot Windows install.wim / boot.wim / WinPE directly from exFAT/NTFS.",
            "Ventoy / MultiBoot",
            "wimboot",
            "https://github.com/ipxe/wimboot/releases/latest/download/wimboot",
            "https://ipxe.org/wimboot",
            true),
        new(
            "grub2-efi-x64",
            "GRUB2 Signed UEFI x64 Bootloader",
            "Core multi-boot UEFI x64 stage for scanning & booting Windows, Linux, macOS, BSD, and Utility ISOs.",
            "Ventoy / MultiBoot",
            "grubx64.efi",
            "https://github.com/a1ive/grub2-filemanager/releases/latest",
            "https://www.gnu.org/software/grub/",
            true),
        new(
            "opencore-efi",
            "OpenCore EFI (macOS Bootloader)",
            "Acidanthera OpenCore UEFI bootloader package for booting macOS Recovery & Installer USBs on Intel/AMD/Mac systems.",
            "macOS / OpenCore",
            "OpenCore-RELEASE.zip",
            "https://github.com/acidanthera/OpenCorePkg/releases/latest",
            "https://dortania.github.io/OpenCore-Install-Guide/",
            false),
        new(
            "memdisk",
            "Syslinux MEMDISK",
            "RAM-disk bootloader for legacy BIOS booting of floppy, DOS, and raw .img diagnostic tools.",
            "BIOS / Legacy",
            "memdisk",
            "https://wiki.syslinux.org/wiki/index.php?title=MEMDISK",
            "https://wiki.syslinux.org/",
            false)
    ];

    public IReadOnlyList<OsIsoCatalogItem> GetOfficialOsCatalog() =>
    [
        new("win11", "Windows 11 (Official Microsoft)", OsFamily.Windows, "24H2 / 25H2", "x64 / ARM64",
            "Official Windows 11 ISO. Supports Unifus TPM/RAM/MSA bypass, NTFS+UEFI:NTFS, and Windows To Go.",
            "https://www.microsoft.com/software-download/windows11", "GPT • UEFI (non-CSM) • NTFS/FAT32"),
        new("win10", "Windows 10 (Official Microsoft)", OsFamily.Windows, "22H2", "x64 / x86",
            "Official Windows 10 ISO with dual BIOS/UEFI support.",
            "https://www.microsoft.com/software-download/windows10", "MBR or GPT • BIOS/UEFI"),
        new("ubuntu", "Ubuntu Desktop LTS", OsFamily.Linux, "24.04 LTS", "x64 / ARM64",
            "Most popular Linux distribution. Full Rufus persistence & Ventoy/Unifus MultiBoot loopback support.",
            "https://ubuntu.com/download/desktop", "GPT/MBR • Dual BIOS+UEFI • Persistence"),
        new("fedora", "Fedora Workstation", OsFamily.Linux, "41 / 42", "x64 / ARM64",
            "Modern upstream Linux with Wayland, SELinux, and Secure Boot signed UEFI.",
            "https://fedoraproject.org/workstation/download", "GPT • UEFI Secure Boot"),
        new("arch", "Arch Linux", OsFamily.Linux, "Rolling", "x64",
            "Lightweight rolling-release Linux. Supported in DD mode, ISO mode, and Unifus MultiBoot.",
            "https://archlinux.org/download/", "GPT/MBR • ISOHybrid"),
        new("kali", "Kali Linux Live", OsFamily.Linux, "Rolling", "x64 / ARM64",
            "Security & penetration testing Linux with encrypted persistence support.",
            "https://www.kali.org/get-kali/", "GPT/MBR • Persistence Ready"),
        new("debian", "Debian GNU/Linux", OsFamily.Linux, "12 Bookworm", "x64 / ARM64",
            "Universal stable Linux OS for servers and desktops.",
            "https://www.debian.org/download", "MBR/GPT • Dual BIOS+UEFI"),
        new("mint", "Linux Mint Cinnamon", OsFamily.Linux, "22 LTS", "x64",
            "Beginner-friendly Windows-familiar desktop Linux.",
            "https://linuxmint.com/download.php", "GPT/MBR • Persistence Ready"),
        new("macos", "macOS Recovery & OpenCore", OsFamily.MacOs, "Sequoia / Sonoma", "x64 / Apple",
            "Create macOS bootable USB on Windows using Recovery DMG/ISO + OpenCore EFI partition.",
            "https://dortania.github.io/OpenCore-Install-Guide/installer-guide/windows-install.html", "GPT • UEFI + OpenCore EFI"),
        new("freebsd", "FreeBSD / pfSense / TrueNAS", OsFamily.Bsd, "14.x", "x64 / ARM64",
            "Enterprise BSD OS & network appliance installers (DD Raw or MultiBoot).",
            "https://www.freebsd.org/where/", "GPT/MBR • DD or MultiBoot"),
        new("gparted", "GParted Live / Clonezilla", OsFamily.Utility, "Latest", "x64",
            "Disk partitioning, imaging, and bare-metal backup rescue tools.",
            "https://gparted.org/download.php", "Dual BIOS+UEFI • MultiBoot"),
        new("freedos", "FreeDOS", OsFamily.Dos, "1.3 / 1.4", "x86 BIOS",
            "Lightweight DOS environment for BIOS firmware flashing and legacy diagnostics.",
            "https://www.freedos.org/download/", "MBR • Legacy BIOS")
    ];

    public string GetPayloadLocalPath(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            throw new ArgumentException("Payload file name is required.", nameof(fileName));
        string safeName = Path.GetFileName(fileName);
        if (safeName != fileName || safeName.Contains(".."))
            throw new ArgumentException("Payload file name must not contain path separators or traversal.", nameof(fileName));
        return Path.Combine(BootloaderCacheDirectory, safeName);
    }

    public bool IsPayloadInstalled(string fileName) => File.Exists(GetPayloadLocalPath(fileName));

    public void ImportLocalPayload(string sourceFilePath, string targetFileName)
    {
        if (string.IsNullOrWhiteSpace(sourceFilePath) || !File.Exists(sourceFilePath))
            throw new FileNotFoundException("Payload file not found.", sourceFilePath);

        string dest = GetPayloadLocalPath(targetFileName);
        if (string.Equals(Path.GetFullPath(sourceFilePath), Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase))
            return;

        File.Copy(sourceFilePath, dest, overwrite: true);
    }

    public Task<string> DownloadPayloadAsync(
        BootloaderPayloadItem item,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
        => DownloadPayloadAsync(item, httpHandler: null, progress, ct);

    internal async Task<string> DownloadPayloadAsync(
        BootloaderPayloadItem item,
        HttpMessageHandler? httpHandler,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        string dest = GetPayloadLocalPath(item.FileName);
        string tmp = dest + ".downloading";

        using var http = httpHandler is not null
            ? new HttpClient(httpHandler, disposeHandler: false)
            : new HttpClient();
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Unifus/1.1 (agentech; agentos)");
        http.Timeout = TimeSpan.FromMinutes(5);

        try
        {
            using var response = await http.GetAsync(item.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();

            string? mediaType = response.Content.Headers.ContentType?.MediaType;
            if (mediaType is not null && mediaType.StartsWith("text/html", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"Remote URL '{item.DownloadUrl}' returned an HTML webpage instead of binary payload '{item.FileName}'. Download the release archive from '{item.HomepageUrl}' and use 'Import Local'.");
            }

            long? total = response.Content.Headers.ContentLength;
            await using (var netStream = await response.Content.ReadAsStreamAsync(ct))
            await using (var fileStream = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                byte[] buffer = new byte[81920];
                long downloaded = 0;
                int read;
                while ((read = await netStream.ReadAsync(buffer, ct)) > 0)
                {
                    await fileStream.WriteAsync(buffer.AsMemory(0, read), ct);
                    downloaded += read;
                    if (total.HasValue && total.Value > 0)
                        progress?.Report((double)downloaded / total.Value * 100.0);
                }

                await fileStream.FlushAsync(ct);
            }

            File.Move(tmp, dest, overwrite: true);
            progress?.Report(100);
            return dest;
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            throw;
        }
    }
}
