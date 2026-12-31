namespace Unifus_App.Services;

/// <summary>
/// Bilingual localization engine: Khmer (km) primary default + English (en) secondary.
/// Covers all navigation items, Rufus/Ventoy/macOS controls, modals, and shortcut hints.
/// </summary>
public static class LocalizationService
{
    private static readonly Dictionary<string, (string Km, string En)> Strings = new(StringComparer.OrdinalIgnoreCase)
    {
        // App & Shell
        ["AppTitle"] = ("Unifus — កម្មវិធីបង្កើត USB Boot គ្រប់ប្រព័ន្ធ", "Unifus — Universal USB Boot Creator"),
        ["AppSubtitle"] = ("Rufus Flash • MBR & GPT EFI • Windows / Linux / macOS", "Rufus Flash • MBR & GPT EFI • Windows / Linux / macOS"),
        ["LangToggle"] = ("ខ្មែរ", "EN"),
        ["LangSidebar"] = ("ភាសា៖ ខ្មែរ", "Lang: English"),
        ["AdminBadge"] = ("អ្នកគ្រប់គ្រង (Admin)", "Administrator"),
        ["StandardBadge"] = ("ធម្មតា (ចុចដើម្បីបើក Admin)", "Standard (Click for Admin)"),
        ["RefreshDrives"] = ("ស្កេន USB ឡើងវិញ", "Refresh USB Drives"),
        ["Settings"] = ("ការកំណត់", "Settings"),
        ["Shortcuts"] = ("ផ្លូវកាត់ក្តារចុច", "Keyboard Shortcuts"),
        ["Theme"] = ("ស្បែកកម្មវិធី", "App Theme"),
        ["ThemeSystem"] = ("តាមប្រព័ន្ធ (System)", "System Default"),
        ["ThemeDark"] = ("ងងឹត (Dark)", "Dark"),
        ["ThemeLight"] = ("ភ្លឺ (Light)", "Light"),
        ["Close"] = ("បិទ", "Close"),
        ["Apply"] = ("អនុវត្ត", "Apply"),
        ["Cancel"] = ("បោះបង់", "Cancel"),

        // Navigation
        ["NavRufus"] = ("Rufus Flash (ដុត USB)", "Rufus Flash (Direct)"),
        ["NavMacStudio"] = ("macOS & ឧបករណ៍ OS", "macOS & Cross-OS Studio"),
        ["NavHub"] = ("មជ្ឈមណ្ឌល ISO & Bootloader", "ISO & Bootloader Hub"),
        ["NavLogs"] = ("កំណត់ហេតុ & ពិនិត្យ Disk", "Activity Log & Disk Map"),

        // Rufus Page
        ["RufusHeader"] = ("ដុត USB Boot ផ្ទាល់ (Rufus Mode)", "Direct USB Boot Flash (Rufus Mode)"),
        ["RufusSub"] = ("គាំទ្រ MBR (BIOS/CSM), GPT (UEFI), Hybrid, DD Raw, Windows 11 Bypass, Linux Persistence និង macOS OpenCore", "Supports MBR (BIOS/CSM), GPT (UEFI), Hybrid, DD Raw, Windows 11 Bypass, Linux Persistence & macOS OpenCore"),
        ["TargetDevice"] = ("ឧបករណ៍ USB គោលដៅ", "Target USB Device"),
        ["NoUsbFound"] = ("មិនទាន់រកឃើញ USB Flash Drive — សូមដោត USB រួចចុច ស្កេនឡើងវិញ", "No USB Flash Drive detected — Insert a USB drive and click Refresh"),
        ["ListUsbHdd"] = ("បង្ហាញ USB Hard Drive / SSD ខាងក្រៅ", "List external USB Hard Drives / SSDs"),
        ["BootSelection"] = ("ជ្រើសរើសឯកសារ Boot (ISO / IMG / DMG / WIM / VHD)", "Boot Selection (ISO / IMG / DMG / WIM / VHD)"),
        ["SelectImage"] = ("ជ្រើសឯកសារ ISO/IMG...", "SELECT ISO / IMG..."),
        ["ChecksumBtn"] = ("ពិនិត្យ Hash (SHA-256)", "Check Hash"),
        ["ImageOption"] = ("របៀបសរសេរ (Write Mode)", "Write Mode / Image Option"),
        ["PartitionScheme"] = ("ទម្រង់ Partition", "Partition Scheme"),
        ["TargetSystem"] = ("ប្រព័ន្ធ Boot គោលដៅ", "Target System"),
        ["VolumeLabel"] = ("ឈ្មោះ USB (Volume Label)", "Volume Label"),
        ["FileSystem"] = ("ប្រព័ន្ធឯកសារ (File System)", "File System"),
        ["ClusterSize"] = ("ទំហំ Cluster", "Cluster Size"),
        ["AdvancedOptions"] = ("ជម្រើសកម្រិតខ្ពស់ (Rufus Format & Boot Options)", "Advanced Format & Boot Options"),
        ["QuickFormat"] = ("Format លឿន (Quick Format)", "Quick format"),
        ["ExtendedLabel"] = ("បង្កើត Label និង Icon បន្ថែម", "Create extended label and icon files"),
        ["OldBiosFix"] = ("បន្ថែមដំណោះស្រាយសម្រាប់ BIOS ចាស់ៗ", "Add fixes for old BIOSes"),
        ["UefiNtfs"] = ("ប្រើ UEFI:NTFS សម្រាប់ Windows >4GB", "Enable UEFI:NTFS companion for >4GB NTFS"),
        ["SplitWim"] = ("បំបែក install.wim >4GB ដើម្បីដាក់លើ FAT32", "Auto-split >4GB install.wim for FAT32"),
        ["CheckBadBlocks"] = ("ពិនិត្យ Bad Blocks លើ USB", "Check device for bad blocks"),
        ["VerifyWrite"] = ("ផ្ទៀងផ្ទាត់ទិន្នន័យក្រោយសរសេរ DD", "Verify raw sectors after DD write"),
        ["PersistenceLabel"] = ("ទំហំ Persistent Partition សម្រាប់ Linux (MB)", "Linux Persistent Partition Size (MB)"),
        ["WinCustomizeBtn"] = ("កំណត់ Windows 11 Bypass (TPM/MSA)", "Customize Windows 11 (TPM/MSA)"),
        ["StartFlash"] = ("ចាប់ផ្តើមដុត USB (START)", "START FLASH"),
        ["CancelOp"] = ("បញ្ឈប់", "CANCEL"),
        ["ReadyStatus"] = ("រួចរាល់សម្រាប់ប្រតិបត្តិការ", "READY"),

        // Ventoy MultiBoot Page
        ["VentoyHeader"] = ("Unifus MultiBoot (Ventoy Mode)", "Unifus MultiBoot (Ventoy Mode)"),
        ["VentoySub"] = ("បង្កើត USB ម្តង ដាក់ ISO បានច្រើនគ្រប់ប្រព័ន្ធ (Windows, Linux, macOS, BSD, WinPE) ដោយមិនបាច់ Format ម្តងទៀត", "Format once, drag & drop unlimited Windows, Linux, macOS, BSD & Rescue ISOs with dynamic GRUB2 + UEFI boot menu"),
        ["InstallMultiBoot"] = ("ដំឡើង MultiBoot (Format ថ្មី)", "Install MultiBoot (Clean)"),
        ["UpdateMultiBoot"] = ("ធ្វើបច្ចុប្បន្នភាព (មិនលុប ISO)", "Update Bootloader (Safe)"),
        ["AddIsoBtn"] = ("បន្ថែមឯកសារ ISO / WIM / DMG...", "Add ISO / WIM / DMG..."),
        ["DeleteIsoBtn"] = ("លុប ISO ដែលបានជ្រើស", "Remove Selected"),
        ["PreviewGrubBtn"] = ("មើលកូដ GRUB2 Menu", "Preview GRUB2 Menu"),
        ["SavePluginsBtn"] = ("រក្សាទុកការកំណត់ JSON", "Save Plugin Config"),
        ["SecureBootOpt"] = ("បើកការគាំទ្រ Secure Boot (MOK)", "Enable Secure Boot Support (MOK)"),
        ["ReservedSpace"] = ("ទុកទំហំទំនេរចុង USB (MB)", "Preserve Space at End of Disk (MB)"),

        // macOS & Cross-OS Studio
        ["StudioHeader"] = ("macOS OpenCore & ឧបករណ៍ Cross-OS Studio", "macOS OpenCore & Cross-OS Studio"),
        ["StudioSub"] = ("បង្កើត macOS Recovery + OpenCore EFI USB, បង្កើត Linux Persistence .dat, និង Backup USB ជាឯកសារ .img", "Create macOS Recovery + OpenCore EFI USB, generate Linux Persistence .dat images, and backup/clone USB drives to .img"),

        // Hub
        ["HubHeader"] = ("មជ្ឈមណ្ឌល Bootloader & ទាញយក ISO ផ្លូវការ", "Bootloader Payloads & Official OS ISO Hub"),
        ["HubSub"] = ("គ្រប់គ្រង UEFI:NTFS, GRUB2 EFI, iPXE wimboot, OpenCore EFI និងផ្ទៀងផ្ទាត់ Hash គ្រប់ឯកសារ", "Manage UEFI:NTFS, GRUB2 EFI, iPXE wimboot, OpenCore EFI payloads, official OS links, and file checksums"),

        // Logs
        ["LogsHeader"] = ("កំណត់ហេតុប្រតិបត្តិការ & តារាង Partition (MBR / GPT)", "Operation Activity Log & Live MBR/GPT Inspector"),
        ["LogsSub"] = ("ពិនិត្យតារាង MBR/GPT ផ្ទាល់ពី USB និងនាំចេញកំណត់ហេតុ", "Inspect live raw MBR/GPT sectors from any USB drive and export diagnostic logs"),

        // Settings Dialog
        ["SettingsAppearance"] = ("រូបរាង និងពុម្ពអក្សរ", "Appearance & Typography"),
        ["SettingsFlash"] = ("ការដុត USB និងសុវត្ថិភាព", "Flash & Safety"),
        ["SettingsAbout"] = ("អំពី Unifus", "About Unifus"),
        ["TypographySection"] = ("ពុម្ពអក្សរលំនាំដើម (Typography)", "Default Typography"),
        ["PrimaryFontLabel"] = ("ពុម្ពអក្សរចម្បង (Primary Font)", "Primary Font"),
        ["KhmerFontLabel"] = ("ពុម្ពអក្សរខ្មែរ (Khmer Font)", "Khmer Font"),
        ["FontSizeLabel"] = ("ទំហំអក្សរ (Font Size)", "Font Size"),
        ["LineHeightLabel"] = ("កម្ពស់បន្ទាត់ (Line Height)", "Line Height"),
        ["ResetTypographyBtn"] = ("ត្រឡប់លំនាំដើម (Segoe UI + AgentosUI, 11, 1.25)", "Reset Defaults (Segoe UI + AgentosUI, 11, 1.25)"),
        ["CopyrightLine1"] = ("រក្សាសិទ្ធិ © ដោយ agentech", "Copyright © by agentech"),
        ["CopyrightLine2"] = ("អភិវឌ្ឍដោយ agentos", "Developed by agentos"),

        // Hints Bar
        ["HintRefresh"] = ("ស្កេន USB", "Refresh USB"),
        ["HintSettings"] = ("ការកំណត់", "Settings"),
        ["HintShortcuts"] = ("ផ្លូវកាត់", "Shortcuts"),
        ["HintHints"] = ("លាក់របារ", "Hide Bar"),
        ["HintTabs"] = ("ប្តូរទំព័រ", "Switch Views")
    };

    public static string Get(string key, AppLanguage lang)
    {
        if (Strings.TryGetValue(key, out var pair))
            return lang == AppLanguage.Khmer ? pair.Km : pair.En;
        return key;
    }
}
