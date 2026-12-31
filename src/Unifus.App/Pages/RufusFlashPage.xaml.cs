using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Unifus.Core.Disk;
using Unifus.Core.Models;
using Unifus_App.Dialogs;
using Unifus_App.Services;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Unifus_App.Pages;

public sealed partial class RufusFlashPage : Page
{
    private readonly AppStateService _state = AppStateService.Instance;
    private BootImageInfo? _selectedImage;
    private CancellationTokenSource? _cts;
    private bool _defaultsApplied;
    private bool _syncingUi;
    private bool _isDialogOpen;

    public RufusFlashPage()
    {
        InitializeComponent();
        Loaded += RufusFlashPage_Loaded;
        Unloaded += RufusFlashPage_Unloaded;
    }

    private void RufusFlashPage_Loaded(object sender, RoutedEventArgs e)
    {
        _state.DrivesRefreshed += OnDrivesRefreshed;
        _state.Settings.SettingsChanged += OnSettingsChanged;
        _syncingUi = true;
        try
        {
            ListUsbHddCheck.IsChecked = _state.Settings.Current.ListUsbHardDrives;
            if (!_defaultsApplied)
            {
                VerifyRawCheck.IsChecked = _state.Settings.Current.VerifyRawWritesByDefault;
                SchemeCombo.SelectedIndex = _state.Settings.Current.DefaultPartitionScheme switch
                {
                    PartitionScheme.Mbr => 0,
                    PartitionScheme.Gpt => 1,
                    _ => 2
                };
                _defaultsApplied = true;
            }
            BadBlockPassesCombo.IsEnabled = BadBlocksCheck.IsChecked == true;
        }
        finally
        {
            _syncingUi = false;
        }
        ApplyLocalization();
        SyncDrivesUi();
    }

    private void RufusFlashPage_Unloaded(object sender, RoutedEventArgs e)
    {
        _state.DrivesRefreshed -= OnDrivesRefreshed;
        _state.Settings.SettingsChanged -= OnSettingsChanged;
    }

    private void OnDrivesRefreshed(object? sender, EventArgs e) => DispatcherQueue.TryEnqueue(SyncDrivesUi);
    private void OnSettingsChanged(object? sender, EventArgs e) => DispatcherQueue.TryEnqueue(() =>
    {
        _syncingUi = true;
        try
        {
            ListUsbHddCheck.IsChecked = _state.Settings.Current.ListUsbHardDrives;
        }
        finally
        {
            _syncingUi = false;
        }
        ApplyLocalization();
    });

    private void ApplyLocalization()
    {
        HeaderTitleText.Text = _state.T("RufusHeader");
        HeaderSubText.Text = _state.T("RufusSub");
        DriveLabel.Text = _state.T("TargetDevice");
        RefreshBtnText.Text = _state.T("RefreshDrives");
        ListUsbHddCheck.Content = _state.T("ListUsbHdd");
        BootSelectLabel.Text = _state.T("BootSelection");
        SelectImageBtnText.Text = _state.T("SelectImage");
        CheckHashBtnText.Text = _state.T("ChecksumBtn");
        WinCustomizeBtnText.Text = _state.T("WinCustomizeBtn");
        WriteModeLabel.Text = _state.T("ImageOption");
        SchemeLabel.Text = _state.T("PartitionScheme");
        TargetSysLabel.Text = _state.T("TargetSystem");
        VolLabelTitle.Text = _state.T("VolumeLabel");
        FsLabel.Text = _state.T("FileSystem");
        ClusterLabel.Text = _state.T("ClusterSize");
        PersistenceLabel.Text = _state.T("PersistenceLabel");
        AdvancedExpander.Header = _state.T("AdvancedOptions");
        QuickFormatCheck.Content = _state.T("QuickFormat");
        ExtendedLabelCheck.Content = _state.T("ExtendedLabel");
        UefiNtfsCheck.Content = _state.T("UefiNtfs");
        SplitWimCheck.Content = _state.T("SplitWim");
        OldBiosFixCheck.Content = _state.T("OldBiosFix");
        VerifyRawCheck.Content = _state.T("VerifyWrite");
        BadBlocksCheck.Content = _state.T("CheckBadBlocks");
        StartFlashText.Text = _state.T("StartFlash");
        CancelFlashButton.Content = _state.T("CancelOp");
        DriveComboBox.PlaceholderText = _state.T("NoUsbFound");
        if (!_state.IsOperationBusy) ProgressStatusText.Text = _state.T("ReadyStatus");
    }

    private void SyncDrivesUi()
    {
        DriveComboBox.ItemsSource = null;
        DriveComboBox.ItemsSource = _state.Drives;
        if (_state.SelectedDrive is not null && _state.Drives.Contains(_state.SelectedDrive))
            DriveComboBox.SelectedItem = _state.SelectedDrive;
        else if (_state.Drives.Count > 0)
            DriveComboBox.SelectedIndex = 0;

        DriveComboBox.PlaceholderText = _state.T("NoUsbFound");
        UpdateDriveSafetyBadge();
    }

    private void UpdateDriveSafetyBadge()
    {
        var drive = DriveComboBox.SelectedItem as UsbDriveInfo;
        if (drive is null)
        {
            DriveSafetyBadge.Text = "";
            return;
        }
        var (safe, reason) = UsbDriveService.ValidateTargetSafety(drive);
        DriveSafetyBadge.Text = safe
            ? $"PhysicalDrive{drive.PhysicalDriveNumber} • {drive.PartitionStyle} • {drive.SizeFormatted} • Verified Safe USB"
            : reason;
    }

    private void DriveComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DriveComboBox.SelectedItem is UsbDriveInfo drive)
            _state.SelectedDrive = drive;
        UpdateDriveSafetyBadge();
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        await _state.RefreshDrivesAsync();
    }

    private async void ListUsbHddCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncingUi) return;
        bool val = ListUsbHddCheck.IsChecked == true;
        if (_state.Settings.Current.ListUsbHardDrives != val)
        {
            _state.Settings.Current.ListUsbHardDrives = val;
            _state.Settings.Save();
            await _state.RefreshDrivesAsync();
        }
    }

    private async void SelectImageButton_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker();
        foreach (string ext in new[] { ".iso", ".img", ".dmg", ".wim", ".esd", ".vhd", ".vhdx", ".raw", ".gz", ".efi" })
            picker.FileTypeFilter.Add(ext);

        if (App.MainWindowInstance is not null)
        {
            IntPtr hwnd = WindowNative.GetWindowHandle(App.MainWindowInstance);
            InitializeWithWindow.Initialize(picker, hwnd);
        }

        var file = await picker.PickSingleFileAsync();
        if (file is null) return;

        ImagePathBox.Text = file.Path;
        HashResultText.Visibility = Visibility.Collapsed;
        ProgressStatusText.Text = "Inspecting boot image...";

        try
        {
            _selectedImage = await _state.ImageInspector.InspectAsync(file.Path);
            ApplyImageInspection(_selectedImage);
            CheckHashButton.IsEnabled = true;
            ProgressStatusText.Text = _state.T("ReadyStatus");
        }
        catch (Exception ex)
        {
            ShowInfo(InfoBarSeverity.Error, "Image Inspection Error", ex.Message);
        }
    }

    private void ApplyImageInspection(BootImageInfo img)
    {
        ImageAnalysisCard.Visibility = Visibility.Visible;
        DetectedOsText.Text = $"{img.OsDisplayName} ({img.SizeFormatted})";
        string wimNote = img.HasLargeInstallWim ? " • >4GB install.wim detected (NTFS+UEFI:NTFS or WIM split recommended)" : "";
        DetectedCapsText.Text = $"Boot: {img.BootCapabilitiesSummary}{wimNote}";

        WinCustomizeButton.Visibility = img.SupportsWindowsCustomize ? Visibility.Visible : Visibility.Collapsed;

        // Auto-select smart defaults (just like Rufus!)
        string fallbackName = Path.GetFileNameWithoutExtension(img.FileName);
        VolumeLabelBox.Text = !string.IsNullOrWhiteSpace(img.VolumeId)
            ? img.VolumeId
            : (string.IsNullOrWhiteSpace(fallbackName)
                ? "UNIFUS_BOOT"
                : fallbackName[..Math.Min(11, fallbackName.Length)].ToUpperInvariant());

        WriteModeCombo.SelectedIndex = img.RecommendedWriteMode switch
        {
            WriteMode.IsoExtract => 0,
            WriteMode.DdRawImage => 1,
            WriteMode.WindowsToGo => 2,
            WriteMode.MacOsOpenCore => 3,
            WriteMode.FreeDos => 4,
            _ => 0
        };

        SchemeCombo.SelectedIndex = img.RecommendedScheme switch
        {
            PartitionScheme.Mbr => 0,
            PartitionScheme.Gpt => 1,
            _ => 2
        };

        TargetSystemCombo.SelectedIndex = img.RecommendedTarget switch
        {
            TargetSystem.BiosOrUefiCsm => 0,
            TargetSystem.UefiNonCsm => 1,
            _ => 2
        };

        FileSystemCombo.SelectedIndex = img.RecommendedFileSystem switch
        {
            FileSystemType.Fat32 => 0,
            FileSystemType.LargeFat32 => 1,
            FileSystemType.Ntfs => 2,
            FileSystemType.ExFat => 3,
            FileSystemType.Udf => 4,
            _ => 0
        };

        _state.LogInfo("Inspector", $"Loaded '{img.FileName}' -> {img.OsDisplayName} [{img.BootCapabilitiesSummary}]");
    }

    private async void CheckHashButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedImage is null) return;
        CheckHashButton.IsEnabled = false;
        HashResultText.Visibility = Visibility.Visible;
        HashResultText.Text = "Computing MD5 / SHA-1 / SHA-256...";
        try
        {
            var prog = new Progress<double>(p => FlashProgressBar.Value = p);
            var res = await _state.ImageInspector.ComputeChecksumsAsync(_selectedImage.FilePath, prog);
            HashResultText.Text = $"SHA-256: {res.Sha256}\nMD5: {res.Md5}  •  SHA-1: {res.Sha1} ({res.Elapsed.TotalSeconds:0.1}s)";
            _state.LogSuccess("Checksum", $"SHA-256 ({_selectedImage.FileName}): {res.Sha256}");
        }
        catch (Exception ex)
        {
            HashResultText.Text = $"Hash error: {ex.Message}";
        }
        finally
        {
            CheckHashButton.IsEnabled = true;
            FlashProgressBar.Value = 0;
        }
    }

    private async void WinCustomizeButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isDialogOpen || XamlRoot is null) return;
        _isDialogOpen = true;
        try
        {
            var dialog = new WindowsCustomizeDialog(_state.WindowsCustomize)
            {
                XamlRoot = XamlRoot,
                RequestedTheme = App.MainWindowInstance?.CurrentRequestedTheme ?? ElementTheme.Default
            };
            await dialog.ShowAsync();
        }
        finally
        {
            _isDialogOpen = false;
        }
    }

    private void WriteModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (FileSystemCombo is null) return;
        bool isDd = WriteModeCombo.SelectedIndex == 1;
        FileSystemCombo.IsEnabled = !isDd;
        ClusterSizeCombo.IsEnabled = !isDd;
        VolumeLabelBox.IsEnabled = !isDd;

        if (WriteModeCombo.SelectedIndex == 3) // macOS OpenCore
        {
            SchemeCombo.SelectedIndex = 1; // GPT
            TargetSystemCombo.SelectedIndex = 1; // UEFI
            FileSystemCombo.SelectedIndex = 3; // exFAT
        }
    }

    private void FileSystemCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SplitWimCheck is null || _selectedImage is null) return;
        bool isFat32 = FileSystemCombo.SelectedIndex is 0 or 1;
        if (isFat32 && _selectedImage.HasLargeInstallWim)
        {
            SplitWimCheck.IsChecked = true;
        }
    }

    private void BadBlocksCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (BadBlockPassesCombo is not null)
            BadBlockPassesCombo.IsEnabled = BadBlocksCheck.IsChecked == true;
    }

    private void SchemeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (TargetSystemCombo is null) return;
        TargetSystemCombo.SelectedIndex = SchemeCombo.SelectedIndex switch
        {
            0 => 0, // MBR -> BIOS/CSM
            1 => 1, // GPT -> UEFI
            _ => 2  // Hybrid -> Dual
        };
    }

    private void PersistenceSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (PersistenceValueText is null) return;
        ulong mb = (ulong)e.NewValue;
        PersistenceValueText.Text = mb == 0 ? "0 MB (Disabled)" : $"{mb} MB ({mb / 1024.0:0.##} GB ext4)";
    }

    private async void StartFlashButton_Click(object sender, RoutedEventArgs e)
    {
        if (_state.IsOperationBusy)
        {
            ShowInfo(InfoBarSeverity.Warning, "Operation In Progress", "Wait for the current USB operation to finish before starting another.");
            return;
        }
        if (_isDialogOpen || XamlRoot is null) return;

        var drive = DriveComboBox.SelectedItem as UsbDriveInfo;
        if (drive is null)
        {
            ShowInfo(InfoBarSeverity.Warning, "No USB Drive Selected", "Insert a USB flash drive and click Refresh.");
            return;
        }

        WriteMode mode = (WriteModeCombo.SelectedIndex) switch
        {
            0 => WriteMode.IsoExtract,
            1 => WriteMode.DdRawImage,
            2 => WriteMode.WindowsToGo,
            3 => WriteMode.MacOsOpenCore,
            4 => WriteMode.FreeDos,
            _ => WriteMode.NonBootable
        };

        if (mode is WriteMode.IsoExtract or WriteMode.DdRawImage or WriteMode.WindowsToGo && _selectedImage is null)
        {
            ShowInfo(InfoBarSeverity.Warning, "No Boot Image Selected", "Select an ISO, IMG, DMG, WIM, or VHD image first.");
            return;
        }

        PartitionScheme scheme = SchemeCombo.SelectedIndex switch
        {
            0 => PartitionScheme.Mbr,
            1 => PartitionScheme.Gpt,
            _ => PartitionScheme.HybridMbrGpt
        };

        TargetSystem targetSys = TargetSystemCombo.SelectedIndex switch
        {
            0 => TargetSystem.BiosOrUefiCsm,
            1 => TargetSystem.UefiNonCsm,
            _ => TargetSystem.BiosAndUefiDual
        };

        FileSystemType fsType = FileSystemCombo.SelectedIndex switch
        {
            0 => FileSystemType.Fat32,
            1 => FileSystemType.LargeFat32,
            2 => FileSystemType.Ntfs,
            3 => FileSystemType.ExFat,
            _ => FileSystemType.Udf
        };

        uint clusterBytes = ClusterSizeCombo.SelectedIndex switch
        {
            1 => 4096,
            2 => 8192,
            3 => 16384,
            4 => 32768,
            5 => 65536,
            _ => 0
        };

        string summary = $"Mode: {mode}\nPartition: {scheme} ({targetSys})\nFile System: {fsType} • Label: {VolumeLabelBox.Text}\nImage: {_selectedImage?.FileName ?? "None (Format/FreeDOS)"}";
        ContentDialogResult confirmResult;
        _isDialogOpen = true;
        try
        {
            var confirm = new DiskConfirmDialog(drive, summary)
            {
                XamlRoot = XamlRoot,
                RequestedTheme = App.MainWindowInstance?.CurrentRequestedTheme ?? ElementTheme.Default
            };
            confirmResult = await confirm.ShowAsync();
        }
        finally
        {
            _isDialogOpen = false;
        }

        if (confirmResult != ContentDialogResult.Primary)
            return;

        var options = new RufusFlashOptions
        {
            TargetDrive = drive,
            SourceImage = _selectedImage,
            WriteMode = mode,
            PartitionScheme = scheme,
            TargetSystem = targetSys,
            FileSystem = fsType,
            ClusterSizeBytes = clusterBytes,
            VolumeLabel = string.IsNullOrWhiteSpace(VolumeLabelBox.Text) ? "UNIFUS_BOOT" : VolumeLabelBox.Text.Trim(),
            QuickFormat = QuickFormatCheck.IsChecked == true,
            CreateExtendedLabelAndIcon = ExtendedLabelCheck.IsChecked == true,
            UseUefiNtfsCompanion = UefiNtfsCheck.IsChecked == true,
            SplitLargeWimForFat32 = SplitWimCheck.IsChecked == true,
            AddOldBiosFixes = OldBiosFixCheck.IsChecked == true,
            VerifyAfterWrite = VerifyRawCheck.IsChecked == true,
            CheckBadBlocks = BadBlocksCheck.IsChecked == true,
            BadBlockPasses = BadBlockPassesCombo.SelectedIndex switch { 1 => 2, 2 => 4, _ => 1 },
            PersistenceSizeMb = (ulong)PersistenceSlider.Value,
            WindowsCustomize = _state.WindowsCustomize
        };

        SetBusy(true);
        _cts = new CancellationTokenSource();

        var progress = new Progress<FlashProgressReport>(report =>
        {
            FlashProgressBar.Value = report.Percent;
            ProgressStatusText.Text = report.Message;
            string eta = report.EstimatedRemaining.HasValue ? $" • ETA {report.EstimatedRemaining.Value:mm\\:ss}" : "";
            ProgressSpeedText.Text = string.IsNullOrEmpty(report.SpeedFormatted) ? $"{report.Percent:0}%" : $"{report.SpeedFormatted}{eta}";
        });

        try
        {
            await _state.RufusEngine.FlashAsync(options, progress, _cts.Token);
            ShowInfo(InfoBarSeverity.Success, "Flash Complete!", $"'{drive.Model}' is now bootable ({scheme} / {targetSys}).");
            await _state.RefreshDrivesAsync();
        }
        catch (OperationCanceledException)
        {
            ProgressStatusText.Text = "Operation cancelled.";
            ShowInfo(InfoBarSeverity.Warning, "Cancelled", "USB flashing was cancelled by the user.");
        }
        catch (Exception ex)
        {
            ProgressStatusText.Text = "Flash failed.";
            ShowInfo(InfoBarSeverity.Error, "Flash Failed", ex.Message);
        }
        finally
        {
            SetBusy(false);
            _cts?.Dispose();
            _cts = null;
        }
    }

    private void CancelFlashButton_Click(object sender, RoutedEventArgs e)
    {
        _cts?.Cancel();
    }

    private void SetBusy(bool busy)
    {
        _state.IsOperationBusy = busy;
        StartFlashButton.IsEnabled = !busy;
        CancelFlashButton.IsEnabled = busy;
        DriveComboBox.IsEnabled = !busy;
        SelectImageButton.IsEnabled = !busy;
    }

    private void ShowInfo(InfoBarSeverity severity, string title, string message)
    {
        StatusInfoBar.Severity = severity;
        StatusInfoBar.Title = title;
        StatusInfoBar.Message = message;
        StatusInfoBar.IsOpen = true;
    }
}
