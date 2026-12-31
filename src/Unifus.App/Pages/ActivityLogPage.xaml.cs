using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Unifus.Core.Disk;
using Unifus.Core.Models;
using Unifus_App.Services;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Unifus_App.Pages;

public sealed partial class ActivityLogPage : Page
{
    private readonly AppStateService _state = AppStateService.Instance;

    public ActivityLogPage()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            _state.DrivesRefreshed += OnDrivesRefreshed;
            _state.Settings.SettingsChanged += OnSettingsChanged;
            ApplyLocalization();
            LogListView.ItemsSource = _state.Logs;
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
        HeaderTitleText.Text = _state.T("LogsHeader");
        HeaderSubText.Text = _state.T("LogsSub");
    }

    private void SyncDrives()
    {
        InspectDriveCombo.ItemsSource = null;
        InspectDriveCombo.ItemsSource = _state.Drives;
        if (_state.SelectedDrive is not null && _state.Drives.Contains(_state.SelectedDrive))
            InspectDriveCombo.SelectedItem = _state.SelectedDrive;
        else if (_state.Drives.Count > 0)
            InspectDriveCombo.SelectedIndex = 0;

        RenderDrivePartitions();
    }

    private void InspectDriveCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        RenderDrivePartitions();
    }

    private void RenderDrivePartitions()
    {
        var drive = InspectDriveCombo.SelectedItem as UsbDriveInfo;
        if (drive is null)
        {
            DiskMetaSummaryText.Text = "No USB drive selected.";
            PartitionsListView.ItemsSource = null;
            return;
        }

        DiskMetaSummaryText.Text =
            $"PhysicalDrive{drive.PhysicalDriveNumber} • {drive.Model} • {drive.SizeFormatted} • Sector: {drive.SectorSize}B • Style: {drive.PartitionStyle} • VID:{drive.VendorId} PID:{drive.ProductId}";
        PartitionsListView.ItemsSource = drive.Partitions;
    }

    private async void InspectRawButton_Click(object sender, RoutedEventArgs e)
    {
        var drive = InspectDriveCombo.SelectedItem as UsbDriveInfo;
        if (drive is null) return;

        if (sender is Button btn) btn.IsEnabled = false;
        DiskMetaSummaryText.Text = $"Reading raw sectors (LBA 0..33) from PhysicalDrive{drive.PhysicalDriveNumber}...";

        try
        {
            var (style, parts) = await Task.Run(() => UsbDriveService.ReadRawPartitionTable(drive.PhysicalDriveNumber, drive.SectorSize));
            DiskMetaSummaryText.Text = $"LIVE RAW SECTORS (LBA 0..33): Style = {style} • {parts.Count} partition(s) parsed directly from PhysicalDrive{drive.PhysicalDriveNumber}.";
            PartitionsListView.ItemsSource = parts;
            _state.LogSuccess("Inspector", $"Read raw MBR/GPT sectors from PhysicalDrive{drive.PhysicalDriveNumber}: {style} ({parts.Count} partitions).");
        }
        catch (Exception ex)
        {
            DiskMetaSummaryText.Text = $"Raw read requires Administrator privileges: {ex.Message}";
            _state.LogWarning("Inspector", ex.Message);
        }
        finally
        {
            if (sender is Button b) b.IsEnabled = true;
        }
    }

    private async void ExportLogButton_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileSavePicker();
        picker.FileTypeChoices.Add("Text Log", [".txt"]);
        picker.SuggestedFileName = $"unifus_log_{DateTime.Now:yyyyMMdd_HHmmss}";
        if (App.MainWindowInstance is not null)
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.MainWindowInstance));

        var file = await picker.PickSaveFileAsync();
        if (file is null) return;

        try
        {
            var sb = new StringBuilder();
            foreach (var entry in _state.Logs.Reverse())
                sb.AppendLine(entry.FormattedLine);

            await File.WriteAllTextAsync(file.Path, sb.ToString(), Encoding.UTF8);
            _state.LogSuccess("Logs", $"Exported log to {file.Path}");
        }
        catch (Exception ex)
        {
            _state.LogError("Logs", $"Failed to export log: {ex.Message}");
        }
    }

    private void ClearLogButton_Click(object sender, RoutedEventArgs e)
    {
        _state.Logs.Clear();
    }
}
