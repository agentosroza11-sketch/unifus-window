using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Unifus.Core.Models;

namespace Unifus_App.Dialogs;

public sealed partial class WindowsCustomizeDialog : ContentDialog
{
    private readonly WindowsCustomizeOptions _options;

    public WindowsCustomizeDialog(WindowsCustomizeOptions options)
    {
        _options = options;
        InitializeComponent();

        EnableCustomizeToggle.IsOn = options.Enabled;
        BypassTpmCheck.IsChecked = options.BypassTpmSecureBootRam;
        BypassMsaCheck.IsChecked = options.BypassMicrosoftAccount;
        LocalAccountCheck.IsChecked = options.CreateLocalAccount;
        LocalUsernameBox.Text = options.LocalAccountUsername;
        RegionalCheck.IsChecked = options.UseSameRegionalOptions;
        TelemetryCheck.IsChecked = options.DisableDataCollection;
        BitLockerCheck.IsChecked = options.DisableBitLockerAutoEncryption;
        UpdateControlStates();
    }

    private void UpdateControlStates()
    {
        bool enabled = EnableCustomizeToggle.IsOn;
        BypassTpmCheck.IsEnabled = enabled;
        BypassMsaCheck.IsEnabled = enabled;
        LocalAccountCheck.IsEnabled = enabled;
        LocalUsernameBox.IsEnabled = enabled && LocalAccountCheck.IsChecked == true;
        RegionalCheck.IsEnabled = enabled;
        TelemetryCheck.IsEnabled = enabled;
        BitLockerCheck.IsEnabled = enabled;
    }

    private void EnableCustomizeToggle_Toggled(object sender, RoutedEventArgs e) => UpdateControlStates();
    private void LocalAccountCheck_Changed(object sender, RoutedEventArgs e) => UpdateControlStates();

    private void WindowsCustomizeDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        _options.Enabled = EnableCustomizeToggle.IsOn;
        _options.BypassTpmSecureBootRam = BypassTpmCheck.IsChecked == true;
        _options.BypassMicrosoftAccount = BypassMsaCheck.IsChecked == true;
        _options.CreateLocalAccount = LocalAccountCheck.IsChecked == true;
        _options.LocalAccountUsername = string.IsNullOrWhiteSpace(LocalUsernameBox.Text) ? "User" : LocalUsernameBox.Text.Trim();
        _options.UseSameRegionalOptions = RegionalCheck.IsChecked == true;
        _options.DisableDataCollection = TelemetryCheck.IsChecked == true;
        _options.DisableBitLockerAutoEncryption = BitLockerCheck.IsChecked == true;
    }

    private void ModalCloseButton_Click(object sender, RoutedEventArgs e) => Hide();
}
