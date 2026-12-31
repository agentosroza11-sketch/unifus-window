using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Unifus_App.Services;

namespace Unifus_App.Dialogs;

public sealed partial class ShortcutsDialog : ContentDialog
{
    public ShortcutsDialog()
    {
        InitializeComponent();
        var lang = AppStateService.Instance.Settings.Current.Language;
        TitleText.Text = LocalizationService.Get("Shortcuts", lang);
        CloseButtonText = LocalizationService.Get("Close", lang);
    }

    private void ModalCloseButton_Click(object sender, RoutedEventArgs e) => Hide();
}
