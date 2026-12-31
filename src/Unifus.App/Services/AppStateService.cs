using System.Collections.ObjectModel;
using System.Diagnostics;
using Unifus.Core.Disk;
using Unifus.Core.Engines;
using Unifus.Core.Images;
using Unifus.Core.Models;
using Unifus.Core.Native;

namespace Unifus_App.Services;

/// <summary>
/// Central application state & service registry shared across all WinUI 3 pages and dialogs.
/// </summary>
public sealed class AppStateService : IDisposable
{
    public const string AppVersion = "1.2.0";

    public static AppStateService Instance { get; } = new();

    public AppSettingsService Settings { get; }
    public UsbDriveService UsbService { get; }
    public Iso9660Inspector ImageInspector { get; }
    public BootloaderCatalogService BootloaderCatalog { get; }
    public RufusFlashEngine RufusEngine { get; }

    public ObservableCollection<UsbDriveInfo> Drives { get; } = [];
    public ObservableCollection<OperationLogEntry> Logs { get; } = [];

    public UsbDriveInfo? SelectedDrive { get; set; }
    public WindowsCustomizeOptions WindowsCustomize { get; } = new();
    public bool IsAdministrator => Win32DiskInterop.IsAdministrator();
    public bool IsOperationBusy { get; set; }

    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private readonly List<OperationLogEntry> _pendingLogs = [];
    private readonly object _logLock = new();

    public event EventHandler? DrivesRefreshed;
    public event Action<OperationLogEntry>? LogAdded;

    private AppStateService()
    {
        Settings = new AppSettingsService();
        UsbService = new UsbDriveService();
        ImageInspector = new Iso9660Inspector();
        BootloaderCatalog = new BootloaderCatalogService();
        RufusEngine = new RufusFlashEngine(BootloaderCatalog);

        WindowsCustomize.Enabled = Settings.Current.EnableWin11BypassByDefault;

        RufusEngine.LogReceived += AddLog;

        AddLog(new OperationLogEntry
        {
            Severity = LogSeverity.Info,
            Category = "System",
            Message = $"Unifus v{AppVersion} initialized. Privileges: {(IsAdministrator ? "Administrator (Full Raw Disk Access)" : "Standard User (Read/Inspect Mode)")}."
        });

        UsbService.StartMonitoring();
    }

    public string T(string key) => LocalizationService.Get(key, Settings.Current.Language);

    public void AddLog(OperationLogEntry entry)
    {
        var handler = LogAdded;
        if (handler is null)
        {
            lock (_logLock) _pendingLogs.Add(entry);
            return;
        }
        handler.Invoke(entry);
    }

    public List<OperationLogEntry> DrainPendingLogs()
    {
        lock (_logLock)
        {
            var copy = new List<OperationLogEntry>(_pendingLogs);
            _pendingLogs.Clear();
            return copy;
        }
    }

    public void LogInfo(string category, string message) =>
        AddLog(new OperationLogEntry { Severity = LogSeverity.Info, Category = category, Message = message });

    public void LogSuccess(string category, string message) =>
        AddLog(new OperationLogEntry { Severity = LogSeverity.Success, Category = category, Message = message });

    public void LogWarning(string category, string message) =>
        AddLog(new OperationLogEntry { Severity = LogSeverity.Warning, Category = category, Message = message });

    public void LogError(string category, string message) =>
        AddLog(new OperationLogEntry { Severity = LogSeverity.Error, Category = category, Message = message });

    public async Task RefreshDrivesAsync()
    {
        await _refreshLock.WaitAsync();
        try
        {
            var list = await UsbService.GetUsbDrivesAsync(Settings.Current.ListUsbHardDrives);
            int? previousId = SelectedDrive?.PhysicalDriveNumber;

            Drives.Clear();
            foreach (var d in list) Drives.Add(d);

            SelectedDrive = previousId.HasValue
                ? Drives.FirstOrDefault(d => d.PhysicalDriveNumber == previousId.Value) ?? Drives.FirstOrDefault()
                : Drives.FirstOrDefault();

            LogInfo("USB", $"Detected {Drives.Count} eligible USB drive(s) (USB HDDs included: {Settings.Current.ListUsbHardDrives}).");
            DrivesRefreshed?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    public static bool TryRestartAsAdministrator()
    {
        try
        {
            string? exePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath)) return false;

            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                UseShellExecute = true,
                Verb = "runas"
            };
            Process.Start(psi);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        UsbService.Dispose();
    }
}
