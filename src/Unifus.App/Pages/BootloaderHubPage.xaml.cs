using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Unifus.Core.Engines;
using Unifus_App.Services;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Unifus_App.Pages;

public sealed partial class BootloaderHubPage : Page
{
    private readonly AppStateService _state = AppStateService.Instance;

    public BootloaderHubPage()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            _state.Settings.SettingsChanged += OnSettingsChanged;
            ApplyLocalization();
            CacheDirText.Text = _state.BootloaderCatalog.BootloaderCacheDirectory;
            RenderPayloads();
            RenderOsCatalog();
        };
        Unloaded += (_, _) => _state.Settings.SettingsChanged -= OnSettingsChanged;
    }

    private void OnSettingsChanged(object? sender, EventArgs e) => DispatcherQueue.TryEnqueue(ApplyLocalization);

    private void ApplyLocalization()
    {
        HeaderTitleText.Text = _state.T("HubHeader");
        HeaderSubText.Text = _state.T("HubSub");
    }

    private void RenderPayloads()
    {
        PayloadsContainer.Children.Clear();
        foreach (var item in _state.BootloaderCatalog.GetBootloaderPayloads())
        {
            bool installed = _state.BootloaderCatalog.IsPayloadInstalled(item.FileName);

            var row = new Border
            {
                Style = (Style)Application.Current.Resources["UnifusSettingsRowStyle"],
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 10, 12, 10)
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnSpacing = 12;

            var infoPanel = new StackPanel { Spacing = 2 };
            infoPanel.Children.Add(new TextBlock
            {
                Text = $"{item.Name}  •  {(installed ? "Installed" : "Not Cached")}",
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
            });
            infoPanel.Children.Add(new TextBlock
            {
                Text = item.Description,
                Style = (Style)Application.Current.Resources["UnifusSubtitleStyle"]
            });

            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };

            var homeBtn = new Button { Content = "Homepage", CornerRadius = new CornerRadius(6) };
            homeBtn.Click += (_, _) =>
            {
                try { Process.Start(new ProcessStartInfo(item.HomepageUrl) { UseShellExecute = true }); } catch { }
            };
            actions.Children.Add(homeBtn);

            var importBtn = new Button { Content = "Import Local", CornerRadius = new CornerRadius(6) };
            importBtn.Click += async (_, _) => await ImportPayloadAsync(item);
            actions.Children.Add(importBtn);

            var dlBtn = new Button
            {
                Content = installed ? "Re-Download" : "Download",
                CornerRadius = new CornerRadius(6)
            };
            dlBtn.Click += async (_, _) => await DownloadPayloadAsync(item, dlBtn);
            actions.Children.Add(dlBtn);

            Grid.SetColumn(infoPanel, 0);
            Grid.SetColumn(actions, 1);
            grid.Children.Add(infoPanel);
            grid.Children.Add(actions);
            row.Child = grid;
            PayloadsContainer.Children.Add(row);
        }
    }

    private void RenderOsCatalog()
    {
        CatalogContainer.Children.Clear();
        foreach (var os in _state.BootloaderCatalog.GetOfficialOsCatalog())
        {
            var row = new Border
            {
                Style = (Style)Application.Current.Resources["UnifusSettingsRowStyle"],
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 8, 12, 8)
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnSpacing = 12;

            var info = new StackPanel { Spacing = 2 };
            info.Children.Add(new TextBlock
            {
                Text = $"{os.Name} ({os.Version} • {os.Architecture})",
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
            });
            info.Children.Add(new TextBlock
            {
                Text = $"{os.Description}  [{os.BootNotes}]",
                Style = (Style)Application.Current.Resources["UnifusSubtitleStyle"]
            });

            var openBtn = new Button
            {
                Content = "Official Download",
                CornerRadius = new CornerRadius(6),
                VerticalAlignment = VerticalAlignment.Center
            };
            openBtn.Click += (_, _) =>
            {
                try { Process.Start(new ProcessStartInfo(os.OfficialUrl) { UseShellExecute = true }); } catch { }
            };

            Grid.SetColumn(info, 0);
            Grid.SetColumn(openBtn, 1);
            grid.Children.Add(info);
            grid.Children.Add(openBtn);
            row.Child = grid;
            CatalogContainer.Children.Add(row);
        }
    }

    private async Task DownloadPayloadAsync(BootloaderPayloadItem item, Button btn)
    {
        btn.IsEnabled = false;
        btn.Content = "Downloading...";
        try
        {
            await _state.BootloaderCatalog.DownloadPayloadAsync(item);
            ShowInfo(InfoBarSeverity.Success, "Payload Synced", $"Downloaded '{item.FileName}' into Unifus bootloader cache.");
            _state.LogSuccess("BootloaderHub", $"Downloaded '{item.FileName}'.");
            RenderPayloads();
        }
        catch (Exception ex)
        {
            ShowInfo(InfoBarSeverity.Warning, "Download Unavailable", $"Direct download returned: {ex.Message}. You can open the homepage or click 'Import Local'.");
            btn.IsEnabled = true;
            btn.Content = "Download";
        }
    }

    private async Task ImportPayloadAsync(BootloaderPayloadItem item)
    {
        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add("*");
        if (App.MainWindowInstance is not null)
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.MainWindowInstance));

        var file = await picker.PickSingleFileAsync();
        if (file is null) return;

        try
        {
            _state.BootloaderCatalog.ImportLocalPayload(file.Path, item.FileName);
            ShowInfo(InfoBarSeverity.Success, "Payload Imported", $"Imported '{file.Name}' as '{item.FileName}'.");
            RenderPayloads();
        }
        catch (Exception ex)
        {
            ShowInfo(InfoBarSeverity.Error, "Import Failed", ex.Message);
        }
    }

    private void OpenCacheFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", _state.BootloaderCatalog.BootloaderCacheDirectory) { UseShellExecute = true });
        }
        catch { }
    }

    private async void VerifyFileButton_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add("*");
        if (App.MainWindowInstance is not null)
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.MainWindowInstance));

        var file = await picker.PickSingleFileAsync();
        if (file is null) return;

        VerifyFileButton.IsEnabled = false;
        HashOutputBox.Text = "Computing MD5, SHA-1, SHA-256, and SHA-512...";
        try
        {
            var prog = new Progress<double>(p => HashProgressBar.Value = p);
            var res = await _state.ImageInspector.ComputeChecksumsAsync(file.Path, prog);

            string expected = ExpectedHashBox.Text.Trim().ToLowerInvariant();
            string matchLine = string.Empty;
            if (!string.IsNullOrWhiteSpace(expected))
            {
                bool matched = expected == res.Sha256 || expected == res.Md5 || expected == res.Sha1 || expected == res.Sha512;
                matchLine = matched ? "\nMATCH VERIFIED: Hash matches expected value 100%!" : "\nMISMATCH WARNING: File hash does NOT match expected value!";
                ShowInfo(matched ? InfoBarSeverity.Success : InfoBarSeverity.Error,
                    matched ? "Checksum Verified!" : "Checksum Mismatch!",
                    matched ? "The image file integrity is 100% verified." : "Warning: the computed hash does not match the expected hash.");
            }

            HashOutputBox.Text =
                $"File:    {file.Name} ({res.Elapsed.TotalSeconds:0.2}s)\n" +
                $"MD5:     {res.Md5}\n" +
                $"SHA-1:   {res.Sha1}\n" +
                $"SHA-256: {res.Sha256}\n" +
                $"SHA-512: {res.Sha512}{matchLine}";
        }
        catch (Exception ex)
        {
            HashOutputBox.Text = $"Error: {ex.Message}";
        }
        finally
        {
            VerifyFileButton.IsEnabled = true;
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
