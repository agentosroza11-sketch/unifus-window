using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Unifus_App.Dialogs;
using Unifus_App.Pages;
using Unifus_App.Services;
using Windows.Graphics;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.ViewManagement;

namespace Unifus_App;

public sealed partial class MainWindow : Window
{
    private readonly AppStateService _state = AppStateService.Instance;
    private readonly UISettings _uiSettings = new();
    private bool _isDialogOpen;

    public MainWindow()
    {
        InitializeComponent();

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBarDragRegion);
        AppWindow.Resize(new SizeInt32(1240, 800));

        string iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
        if (File.Exists(iconPath))
            AppWindow.SetIcon(iconPath);

        _state.Settings.SettingsChanged += OnSettingsChanged;
        _state.LogAdded += OnLogAdded;
        _state.UsbService.DrivesChanged += OnDrivesChanged;
        _uiSettings.ColorValuesChanged += OnColorValuesChanged;
        Closed += MainWindow_Closed;

        foreach (var pending in _state.DrainPendingLogs())
            _state.Logs.Insert(0, pending);

        ApplyThemeAndLocalization();
        UpdateAdminBadge();

        MainNavView.SelectedItem = NavRufusItem;
        ContentFrame.Navigate(typeof(RufusFlashPage));

        _ = InitializeDrivesAsync();
    }

    private void OnSettingsChanged(object? sender, EventArgs e) => DispatcherQueue.TryEnqueue(ApplyThemeAndLocalization);
    private void OnLogAdded(Unifus.Core.Models.OperationLogEntry entry) => DispatcherQueue.TryEnqueue(() => _state.Logs.Insert(0, entry));
    private void OnDrivesChanged(object? sender, EventArgs e) => DispatcherQueue.TryEnqueue(async () => await _state.RefreshDrivesAsync());
    private void OnColorValuesChanged(UISettings sender, object args) => DispatcherQueue.TryEnqueue(ApplyThemeAndLocalization);

    private void MainWindow_Closed(object sender, WindowEventArgs args)
    {
        _state.Settings.SettingsChanged -= OnSettingsChanged;
        _state.LogAdded -= OnLogAdded;
        _state.UsbService.DrivesChanged -= OnDrivesChanged;
        _uiSettings.ColorValuesChanged -= OnColorValuesChanged;
        _state.Dispose();
    }

    private async Task InitializeDrivesAsync()
    {
        await _state.RefreshDrivesAsync();
    }

    public ElementTheme CurrentRequestedTheme => WindowRootGrid.RequestedTheme;

    private void ApplyThemeAndLocalization()
    {
        App.ApplyTypographyResources(_state.Settings.Current);
        var defaultFont = new FontFamily(_state.Settings.Current.BuildFontFamilyString());
        MainNavView.FontFamily = defaultFont;
        MainNavView.FontSize = _state.Settings.Current.FontSize;

        ElementTheme theme = _state.Settings.ResolveElementTheme();
        WindowRootGrid.RequestedTheme = theme;
        ShortcutHintsBar.RequestedTheme = theme;
        ShortcutHintsBar.Visibility = _state.Settings.Current.ShowShortcutHintsBar ? Visibility.Visible : Visibility.Collapsed;

        // Sync TitleBar caption button colors for Light vs Dark (handles live Windows theme changes)
        bool isSystemDark = false;
        if (theme == ElementTheme.Default)
        {
            var bg = _uiSettings.GetColorValue(UIColorType.Background);
            isSystemDark = (bg.R + bg.G + bg.B) < 384;
        }
        bool isDark = theme == ElementTheme.Dark || (theme == ElementTheme.Default && isSystemDark);

        if (AppWindowTitleBar.IsCustomizationSupported())
        {
            var tb = AppWindow.TitleBar;
            tb.ButtonBackgroundColor = Colors.Transparent;
            tb.ButtonInactiveBackgroundColor = Colors.Transparent;
            tb.ButtonForegroundColor = isDark ? Colors.White : Colors.Black;
            tb.ButtonHoverForegroundColor = isDark ? Colors.White : Colors.Black;
            tb.ButtonHoverBackgroundColor = isDark
                ? Color.FromArgb(30, 255, 255, 255)
                : Color.FromArgb(20, 0, 0, 0);
            tb.ButtonPressedBackgroundColor = isDark
                ? Color.FromArgb(50, 255, 255, 255)
                : Color.FromArgb(35, 0, 0, 0);
        }

        Title = _state.T("AppTitle");
        TitleSubtitleText.Text = _state.T("AppSubtitle");
        LangToggleButton.Label = _state.T("LangToggle");
        RefreshUsbTopButton.Label = _state.T("RefreshDrives");
        ThemeToggleButton.Label = _state.T("Theme");
        ShortcutsButton.Label = _state.T("Shortcuts");
        SettingsButton.Label = _state.T("Settings");

        NavRufusItem.Content = _state.T("NavRufus");
        NavStudioItem.Content = _state.T("NavMacStudio");
        NavHubItem.Content = _state.T("NavHub");
        NavLogsItem.Content = _state.T("NavLogs");
        NavShortcutsItem.Content = _state.T("Shortcuts");
        NavSettingsItem.Content = _state.T("Settings");

        HintRefreshText.Text = _state.T("HintRefresh");
        HintTabsText.Text = _state.T("HintTabs");
        HintSettingsText.Text = _state.T("HintSettings");
        HintShortcutsText.Text = _state.T("HintShortcuts");
        HintHideText.Text = _state.T("HintHints");

        ThemeToggleIcon.Glyph = _state.Settings.Current.ThemeMode switch
        {
            AppThemeMode.Dark => "\uE708",
            AppThemeMode.Light => "\uE706",
            _ => "\uE793"
        };

        UpdateAdminBadge();
    }

    private void UpdateAdminBadge()
    {
        if (_state.IsAdministrator)
        {
            AdminStatusButton.Label = _state.T("AdminBadge");
            AdminShieldIcon.Glyph = "\uE73E";
        }
        else
        {
            AdminStatusButton.Label = _state.T("StandardBadge");
            AdminShieldIcon.Glyph = "\uEA18";
        }
    }

    private void MainNavView_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItemContainer is not NavigationViewItem item) return;
        string? tag = item.Tag?.ToString();
        Type? pageType = tag switch
        {
            "rufus" => typeof(RufusFlashPage),
            "studio" => typeof(MacOsStudioPage),
            "hub" => typeof(BootloaderHubPage),
            "logs" => typeof(ActivityLogPage),
            _ => null
        };

        if (pageType is not null && ContentFrame.CurrentSourcePageType != pageType)
        {
            ContentFrame.Navigate(pageType);
        }
    }

    private async void MainNavView_ItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (args.InvokedItemContainer is not NavigationViewItem item) return;
        string? tag = item.Tag?.ToString();
        if (tag == "settings")
        {
            await OpenSettingsDialogAsync();
        }
        else if (tag == "shortcuts")
        {
            await OpenShortcutsDialogAsync();
        }
    }

    private async void RefreshUsbTopButton_Click(object sender, RoutedEventArgs e)
    {
        await _state.RefreshDrivesAsync();
    }

    private void LangToggleButton_Click(object sender, RoutedEventArgs e)
    {
        _state.Settings.ToggleLanguage();
    }

    private void ThemeToggleButton_Click(object sender, RoutedEventArgs e)
    {
        _state.Settings.CycleTheme();
    }

    private void AdminStatusButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_state.IsAdministrator && AppStateService.TryRestartAsAdministrator())
        {
            Close();
        }
    }

    private async void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        await OpenSettingsDialogAsync();
    }

    private async void ShortcutsButton_Click(object sender, RoutedEventArgs e)
    {
        await OpenShortcutsDialogAsync();
    }

    private void HideHintsBarButton_Click(object sender, RoutedEventArgs e)
    {
        _state.Settings.Current.ShowShortcutHintsBar = false;
        _state.Settings.Save();
    }

    public async Task OpenSettingsDialogAsync()
    {
        if (_isDialogOpen || Content?.XamlRoot is null) return;
        _isDialogOpen = true;
        try
        {
            var dialog = new SettingsDialog(_state.Settings)
            {
                XamlRoot = Content.XamlRoot,
                RequestedTheme = WindowRootGrid.RequestedTheme
            };
            await dialog.ShowAsync();
            await _state.RefreshDrivesAsync();
        }
        finally
        {
            _isDialogOpen = false;
        }
    }

    public async Task OpenShortcutsDialogAsync()
    {
        if (_isDialogOpen || Content?.XamlRoot is null) return;
        _isDialogOpen = true;
        try
        {
            var dialog = new ShortcutsDialog
            {
                XamlRoot = Content.XamlRoot,
                RequestedTheme = WindowRootGrid.RequestedTheme
            };
            await dialog.ShowAsync();
        }
        finally
        {
            _isDialogOpen = false;
        }
    }

    private async void WindowRootGrid_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        bool ctrl = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(CoreVirtualKeyStates.Down);
        bool shift = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(CoreVirtualKeyStates.Down);

        if (e.Key == VirtualKey.F5)
        {
            e.Handled = true;
            await _state.RefreshDrivesAsync();
        }
        else if (ctrl && shift && e.Key == VirtualKey.H)
        {
            e.Handled = true;
            _state.Settings.Current.ShowShortcutHintsBar = !_state.Settings.Current.ShowShortcutHintsBar;
            _state.Settings.Save();
        }
        else if (ctrl && e.Key == (VirtualKey)188) // Ctrl+,
        {
            e.Handled = true;
            await OpenSettingsDialogAsync();
        }
        else if (ctrl && shift && e.Key == (VirtualKey)191) // Ctrl+Shift+?
        {
            e.Handled = true;
            await OpenShortcutsDialogAsync();
        }
        else if (ctrl && !shift)
        {
            switch (e.Key)
            {
                case VirtualKey.Number1: MainNavView.SelectedItem = NavRufusItem; e.Handled = true; break;
                case VirtualKey.Number2: MainNavView.SelectedItem = NavStudioItem; e.Handled = true; break;
                case VirtualKey.Number3: MainNavView.SelectedItem = NavHubItem; e.Handled = true; break;
                case VirtualKey.Number4: MainNavView.SelectedItem = NavLogsItem; e.Handled = true; break;
            }
        }
    }
}
