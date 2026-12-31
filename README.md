# Unifus v1.1 — Universal USB Boot Flash Creator

[![Build & Release Unifus Portable](https://github.com/agentosroza11-sketch/unifus-window/actions/workflows/release.yml/badge.svg)](https://github.com/agentosroza11-sketch/unifus-window/actions/workflows/release.yml)

**Unifus** is a modern native Windows 11 **C# + WinUI 3** USB boot flash creator built on **.NET 10** and the **Windows App SDK**. It delivers Rufus-grade direct OS flashing, MBR/GPT/Hybrid partitioning, Large FAT32 (>32 GB), NTFS + UEFI:NTFS, Windows 11 Experience Bypass (`autounattend.xml`), Windows To Go, macOS OpenCore USB creation, Linux persistence, bad-block scanning, and raw USB-to-IMG backup in a self-contained portable Windows executable (`x64` and `ARM64`).

## Download (Portable Windows Releases)

Pre-built, self-contained single-file portable executables (no installer or .NET runtime required) are published automatically on [GitHub Releases](https://github.com/agentosroza11-sketch/unifus-window/releases):

| Architecture | Portable Executable |
| --- | --- |
| Windows x64 (Intel / AMD) | `Unifus-win-x64-portable.exe` |
| Windows ARM64 (Snapdragon / Apple Silicon VM) | `Unifus-win-arm64-portable.exe` |
| Checksums | `SHA256SUMS.txt` |

## Key Features

- **MBR & GPT EFI Boot Engine (`Unifus.Core`)**
  - **MBR (BIOS / UEFI-CSM)** with active partition flag, CHS/LBA geometry, and old-BIOS compatibility fixes.
  - **GPT (UEFI non-CSM)** with Protective MBR, Primary + Backup GPT headers, and IEEE CRC-32 verified Partition Entry Arrays.
  - **Hybrid MBR + GPT (Dual BIOS + UEFI)** for universal booting on both legacy BIOS and modern UEFI firmware.
  - **Large FAT32 (>32 GB)** native BPB/FSInfo formatter, **NTFS + UEFI:NTFS**, **exFAT**, and **UDF**.
- **Rufus Flash (Direct USB Mode)**
  - ISO extraction (7-Zip or native Windows ISO mount) and **DD Raw sector-by-sector write** (`.iso`, `.img`, `.raw`, `.dmg`, `.vhd`, `.vhdx`, `.gz`) with optional post-write verification.
  - **Windows 11/10 Experience Customization (`autounattend.xml`)**: bypass TPM 2.0 / Secure Boot / 4 GB RAM, bypass Microsoft Account (`BypassNRO`), create local administrator account, inherit regional settings, skip telemetry/privacy OOBE prompts, and disable BitLocker auto-encryption.
  - **Windows To Go** (DISM + `bcdboot` dual BIOS/UEFI).
  - **>4 GB `install.wim` auto-splitting** (`install.swm`) for FAT32 UEFI drives.
  - **Linux Persistent Partition (`casper-rw`)**, **FreeDOS**, **Bad Blocks Check (1–4 passes)**, and **MD5 / SHA-1 / SHA-256 / SHA-512** verification.
- **macOS & Cross-OS Boot Studio**
  - GPT + 256 MB FAT32 **OpenCore EFI** + macOS `.dmg`/`.iso` Recovery USB builder.
  - Standalone Linux ext4 persistence `.dat` builder (`casper-rw`, `persistence`, `writable`).
  - Bit-for-bit USB drive backup to raw `.img`.
- **ISO & Bootloader Hub & Live Disk Map**
  - Manage cached bootloader payloads (`uefi-ntfs.img`, `wimboot`, `grubx64.efi`, `OpenCore-RELEASE.zip`, `memdisk`) and curated official OS ISO links.
  - Live raw sector MBR/GPT partition table inspector and exportable operation activity logs.
- **Native Fluent WinUI 3 UI**
  - Mica backdrop, live **System / Dark / Light** theme synchronization, native **Settings** modal with `SelectorBar` and live Typography preview (`Segoe UI` + `AgentosUI`, customizable font size and line height).
  - Instant **Khmer (default) & English** bilingual switching, toggleable keyboard shortcut hints bar (`Ctrl+Shift+H`), and strict hardware OS-disk safety protection.

## What's New in v1.1.0

- **Version 1.1.0** release across `Unifus.App`, `Unifus.Core`, and application manifest.
- **GitHub Actions CI & Release Pipeline Fixes**:
  - Fixed `src/Unifus.App/.gitignore` excluding `Properties/PublishProfiles/*.pubxml` needed by CI portable builds.
  - Added `x64` and `ARM64` solution platforms to `Unifus.slnx` so `dotnet build Unifus.slnx -p:Platform=x64` succeeds cleanly.
  - Hardened `.github/workflows/release.yml` with `pull_request` validation, `fail-fast: false`, strict artifact checks, and automatic `SHA256SUMS.txt` generation on tagged releases.
- **Bug Fixes**:
  - Fixed live Windows System Dark/Light theme title bar caption button contrast updates.
  - Fixed `BootloaderHubPage` dynamic cards retaining stale brushes after runtime theme switches.
  - Synced `Windows 11 Bypass by Default` setting immediately to the live session customization state.
  - Added busy-state locking and drive refresh after operations in `MacOsStudioPage`.
  - Cleaned up temporary OpenCore archive extraction so the 256 MB FAT32 EFI partition stays clean.
  - Fixed PowerShell 5.1 string parsing issue in `tests/Run-UnifusUiTests.ps1`.

## Build, Test & Package

### Prerequisites

- Windows 10 (1809+) or Windows 11
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)

### Build & Unit Tests

```powershell
# Build the solution (x64 or ARM64)
dotnet build Unifus.slnx -p:Platform=x64

# Run core unit tests (22 tests)
dotnet test tests\Unifus.Tests\Unifus.Tests.csproj -c Release
```

### Build Portable Single-File Executables (`win-x64` & `win-arm64`)

```powershell
# Run tests and build both portable EXEs into .\dist\
.\build.ps1

# Build a single architecture
.\build.ps1 -Configuration Release -Rids win-x64
.\build.ps1 -Configuration Release -Rids win-arm64 -SkipTests
```

### Run Live WinUI 3 UI Automation Tests (COM UIA3)

```powershell
powershell -ExecutionPolicy Bypass -File tests\Run-UnifusUiTests.ps1 -ExePath dist\Unifus-win-x64-portable.exe
```

---
*Copyright © by agentech — Developed by agentos*
