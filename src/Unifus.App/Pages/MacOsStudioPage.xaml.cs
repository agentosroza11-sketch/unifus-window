using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Unifus.Core.Engines;
using Unifus.Core.Models;
using Unifus_App.Dialogs;
using Unifus_App.Services;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Unifus_App.Pages;

public sealed partial class MacOsStudioPage : Page
{
    private readonly AppStateService _state = AppStateService.Instance;
    private BootImageInfo? _macImage;
    private CancellationTokenSource? _cts;
    private bool _isDialogOpen;

    public MacOsStudioPage()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            _state.DrivesRefreshed += OnDrivesRefreshed;
            _state.Settings.SettingsChanged += OnSettingsChanged;
            ApplyLocalization();
            SyncDrives();
        };
        Unloaded += (_, _) =>
        {
            _state.DrivesRefreshed -= OnDrivesRefreshed;
            _state.Settings.SettingsChanged -= OnSettingsChanged;
        };
    }

    private void OnDrivesRefreshed(object? sender, EventArgs e) => DispatcherQueue.TryEnqueue(SyncDrives);
    private void OnSettingsChanged(object? sender, EventArgs e) => DispatcherQueue.TryEnqueue(ApplyLocalization);

    private void ApplyLocalization()
    {
        HeaderTitleText.Text = _state.T("StudioHeader");
        HeaderSubText.Text = _state.T("StudioSub");
        StudioCancelButton.Content = _state.T("CancelOp");
    }

    private void MacDriveCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (MacDriveCombo.SelectedItem is UsbDriveInfo drive)
            _state.SelectedDrive = drive;
    }

    private void StudioCancelButton_Click(object sender, RoutedEventArgs e)
    {
        _cts?.Cancel();
    }

    private void SetStudioBusy(bool busy)
    {
        _state.IsOperationBusy = busy;
        CreateMacUsbButton.IsEnabled = !busy;
        BackupUsbButton.IsEnabled = !busy;
        BuildPersistButton.IsEnabled = !busy;
        StudioCancelButton.IsEnabled = busy;
    }

    private void SyncDrives()
    {
        MacDriveCombo.ItemsSource = null;
        MacDriveCombo.ItemsSource = _state.Drives;
        if (_state.SelectedDrive is not null && _state.Drives.Contains(_state.SelectedDrive))
            MacDriveCombo.SelectedItem = _state.SelectedDrive;
        else if (_state.Drives.Count > 0)
            MacDriveCombo.SelectedIndex = 0;
    }

    private async void BrowseMacImage_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker();
        foreach (string ext in new[] { ".dmg", ".iso", ".raw", ".img" }) picker.FileTypeFilter.Add(ext);
        if (App.MainWindowInstance is not null)
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.MainWindowInstance));

        var file = await picker.PickSingleFileAsync();
        if (file is null) return;
        MacImageBox.Text = file.Path;
        try
        {
            _macImage = await _state.ImageInspector.InspectAsync(file.Path);
            StudioStatusText.Text = $"Loaded {_macImage.OsDisplayName} ({_macImage.SizeFormatted})";
        }
        catch (Exception ex)
        {
            _macImage = null;
            ShowInfo(InfoBarSeverity.Error, "Image Inspection Error", ex.Message);
        }
    }

    private async void BrowseOpenCoreFolder_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");
        if (App.MainWindowInstance is not null)
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.MainWindowInstance));

        var folder = await picker.PickSingleFolderAsync();
        if (folder is not null) OpenCoreFolderBox.Text = folder.Path;
    }

    private async void CreateMacUsbButton_Click(object sender, RoutedEventArgs e)
    {
        if (_state.IsOperationBusy)
        {
            ShowInfo(InfoBarSeverity.Warning, "Operation In Progress", "Wait for the current USB operation to finish before starting another.");
            return;
        }
        if (_isDialogOpen || XamlRoot is null) return;

        var drive = MacDriveCombo.SelectedItem as UsbDriveInfo;
        if (drive is null)
        {
            ShowInfo(InfoBarSeverity.Warning, "No USB Drive Selected", "Select a target USB drive first.");
            return;
        }
        _state.SelectedDrive = drive;

        ContentDialogResult confirmResult;
        _isDialogOpen = true;
        try
        {
            var confirm = new DiskConfirmDialog(drive, $"macOS OpenCore GPT USB\nEFI Partition: 256 MB FAT32 (OpenCore)\nImage: {_macImage?.FileName ?? "OpenCore EFI only"}")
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
        if (confirmResult != ContentDialogResult.Primary) return;

        var opts = new RufusFlashOptions
        {
            TargetDrive = drive,
            SourceImage = _macImage,
            WriteMode = WriteMode.MacOsOpenCore,
            PartitionScheme = PartitionScheme.Gpt,
            TargetSystem = TargetSystem.UefiNonCsm,
            FileSystem = FileSystemType.ExFat,
            VolumeLabel = "MACOS_BOOT",
            CustomOpenCoreEfiFolder = string.IsNullOrWhiteSpace(OpenCoreFolderBox.Text) ? null : OpenCoreFolderBox.Text
        };

        SetStudioBusy(true);
        _cts = new CancellationTokenSource();
        var prog = new Progress<FlashProgressReport>(r =>
        {
            StudioProgressBar.Value = r.Percent;
            StudioStatusText.Text = r.Message;
        });

        try
        {
            await _state.RufusEngine.FlashAsync(opts, prog, _cts.Token);
            ShowInfo(InfoBarSeverity.Success, "macOS USB Created!", "GPT OpenCore EFI + macOS Recovery layout is ready.");
            await _state.RefreshDrivesAsync();
        }
        catch (OperationCanceledException)
        {
            StudioStatusText.Text = "Operation cancelled.";
            ShowInfo(InfoBarSeverity.Warning, "Cancelled", "macOS USB creation was cancelled.");
        }
        catch (Exception ex)
        {
            StudioProgressBar.Value = 0;
            ShowInfo(InfoBarSeverity.Error, "macOS USB Creation Failed", ex.Message);
        }
        finally
        {
            SetStudioBusy(false);
            _cts?.Dispose();
            _cts = null;
        }
    }

    private async void BuildPersistButton_Click(object sender, RoutedEventArgs e)
    {
        if (_state.IsOperationBusy)
        {
            ShowInfo(InfoBarSeverity.Warning, "Operation In Progress", "Wait for the current operation to finish before building a persistence file.");
            return;
        }

        var picker = new FileSavePicker();
        picker.FileTypeChoices.Add("Linux Persistence Image", [".dat"]);
        string label = (PersistLabelCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "casper-rw";
        picker.SuggestedFileName = $"{label}_persistence";

        if (App.MainWindowInstance is not null)
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.MainWindowInstance));

        var file = await picker.PickSaveFileAsync();
        if (file is null) return;

        ulong sizeMb = (ulong)Math.Clamp(double.IsNaN(PersistSizeBox.Value) ? 1024 : PersistSizeBox.Value, 64, 16384);
        SetStudioBusy(true);
        _cts = new CancellationTokenSource();

        try
        {
            var prog = new Progress<double>(p => StudioProgressBar.Value = p);
            await PersistenceFileBuilder.CreateExtPersistenceImageAsync(file.Path, sizeMb, label, prog, _cts.Token);
            StudioStatusText.Text = $"Created {sizeMb} MB ext4 persistence file '{file.Name}' (label: {label}).";
            ShowInfo(InfoBarSeverity.Success, "Persistence File Ready", $"Saved {sizeMb} MB '{label}' persistence image to {file.Path}");
            _state.LogSuccess("Persistence", $"Created {sizeMb} MB ext4 persistence image '{file.Path}' (label={label}).");
        }
        catch (OperationCanceledException)
        {
            StudioStatusText.Text = "Operation cancelled.";
            ShowInfo(InfoBarSeverity.Warning, "Cancelled", "Persistence file creation was cancelled.");
        }
        catch (Exception ex)
        {
            StudioProgressBar.Value = 0;
            ShowInfo(InfoBarSeverity.Error, "Persistence Build Error", ex.Message);
        }
        finally
        {
            SetStudioBusy(false);
            _cts?.Dispose();
            _cts = null;
        }
    }

    private async void BackupUsbButton_Click(object sender, RoutedEventArgs e)
    {
        if (_state.IsOperationBusy)
        {
            ShowInfo(InfoBarSeverity.Warning, "Operation In Progress", "Wait for the current USB operation to finish before starting a backup.");
            return;
        }

        var drive = MacDriveCombo.SelectedItem as UsbDriveInfo;
        if (drive is null)
        {
            ShowInfo(InfoBarSeverity.Warning, "No USB Drive Selected", "Select a USB drive to back up.");
            return;
        }
        _state.SelectedDrive = drive;

        var picker = new FileSavePicker();
        picker.FileTypeChoices.Add("Raw Disk Image", [".img"]);
        picker.SuggestedFileName = $"unifus_backup_disk{drive.PhysicalDriveNumber}";
        if (App.MainWindowInstance is not null)
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.MainWindowInstance));

        var file = await picker.PickSaveFileAsync();
        if (file is null) return;

        SetStudioBusy(true);
        _cts = new CancellationTokenSource();
        var prog = new Progress<FlashProgressReport>(r =>
        {
            StudioProgressBar.Value = r.Percent;
            StudioStatusText.Text = $"{r.Message} {r.SpeedFormatted}";
        });

        try
        {
            await _state.RufusEngine.BackupUsbToImageAsync(drive, file.Path, prog, _cts.Token);
            ShowInfo(InfoBarSeverity.Success, "USB Backup Complete", $"Saved full raw image to {file.Path}");
        }
        catch (OperationCanceledException)
        {
            StudioStatusText.Text = "Backup cancelled.";
            ShowInfo(InfoBarSeverity.Warning, "Cancelled", "USB backup was cancelled.");
        }
        catch (Exception ex)
        {
            StudioProgressBar.Value = 0;
            ShowInfo(InfoBarSeverity.Error, "Backup Failed", ex.Message);
        }
        finally
        {
            SetStudioBusy(false);
            _cts?.Dispose();
            _cts = null;
        }
    }

    private void ShowInfo(InfoBarSeverity severity, string title, string message)
    {
        StatusInfoBar.Severity = severity;
        StatusInfoBar.Title = title;
        StatusInfoBar.Message = message;
        StatusInfoBar.IsOpen = true;
    }
}
