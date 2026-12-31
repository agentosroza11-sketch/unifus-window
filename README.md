# Unifus — Universal USB Boot Flash Creator (Rufus + Ventoy Unified)

**Unifus** is a modern native Windows **C# + WinUI 3** USB boot flash creator that combines the complete capabilities of **Rufus** (direct OS flash, DD raw mode, Large FAT32 >32GB, NTFS + UEFI:NTFS, Windows 11 bypasses, Windows To Go, bad-block scan, USB backup) and **Ventoy** (format once with MBR/GPT dual partition + drag-and-drop unlimited Windows, Linux, macOS/OpenCore, BSD, WinPE, and Rescue ISOs).

## Key Features

- **MBR & GPT EFI Boot Engine (`Unifus.Core`)**
  - **MBR (BIOS / UEFI-CSM)** with active partition flag, CHS/LBA geometry, and old-BIOS compatibility fixes.
  - **GPT (UEFI non-CSM)** with Protective MBR, Primary + Backup GPT headers, and IEEE CRC-32 verified Partition Entry Arrays.
  - **Hybrid MBR + GPT (Dual BIOS + UEFI)** for universal booting on both legacy BIOS and modern UEFI firmware.
  - **Large FAT32 (>32 GB)** native BPB/FSInfo formatter, **NTFS + UEFI:NTFS**, **exFAT**, and **UDF**.
- **Rufus Mode (Direct USB Flash)**
  - ISO extraction (7-Zip or native Windows ISO mount), **DD Raw sector-by-sector write** (`.iso`, `.img`, `.raw`, `.dmg`, `.vhd`, `.gz`) with post-write verification.
  - **Windows User Experience Customization (`autounattend.xml`)**: bypass TPM 2.0 / Secure Boot / 4GB RAM, bypass Microsoft Account (`BypassNRO`), create local account, inherit regional settings, skip telemetry/privacy, disable BitLocker auto-encryption.
  - **Windows To Go** (DISM + `bcdboot` dual BIOS/UEFI).
  - **>4GB `install.wim` auto-splitting** (`install.swm`) for FAT32 UEFI drives.
  - **Linux Persistent Partition (`casper-rw`)**, **FreeDOS**, **Bad Blocks Check (1–4 passes)**, and **USB-to-IMG full backup**.
- **Ventoy Mode (MultiBoot All-OS USB)**
  - Dual-partition architecture: `UNIFUS` (exFAT/NTFS/FAT32 data partition) + `UNIFUS_EFI` (64 MB FAT32 ESP) with optional Reserved Space & Secure Boot (MOK) support.
  - **Non-Destructive Bootloader Update** — updates `UNIFUS_EFI` without touching your ISOs.
  - Dynamic **GRUB2 Multi-OS Boot Engine** supporting Windows ISOs/WIMs (`wimboot`), Ubuntu/Debian/Kali/Mint/Fedora/Arch/Manjaro/Alpine/NixOS, **macOS OpenCore**, BSD, and `.efi` utilities.
  - Synchronized `unifus/unifus.json` and `ventoy/ventoy.json` plugin configuration.
- **macOS & Cross-OS Boot Studio**
  - GPT + 256 MB FAT32 **OpenCore EFI** + macOS `.dmg`/`.iso` Recovery USB builder.
  - Standalone Linux ext4 persistence `.dat` builder (`casper-rw`, `persistence`, `writable`).
  - Bit-for-bit USB drive backup to `.img`.
- **Fluent WinUI 3 UI**
  - Mica backdrop, System / Dark / Light theme sync, 14 built-in color palettes, **Khmer (default) & English** instant language switch, rounded modals, toggleable shortcut hints bar, and hardware OS-disk safety protection.

## Build & Run

```powershell
dotnet build Unifus.slnx -p:Platform=x64
dotnet test tests\Unifus.Tests\Unifus.Tests.csproj
```

---
*Copyright © by agentech — Developed by agentos*
# unifus-window
