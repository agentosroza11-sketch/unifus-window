using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Unifus.Core.Models;

namespace Unifus_App.Dialogs;

public sealed partial class DiskConfirmDialog : ContentDialog
{
    public DiskConfirmDialog(UsbDriveInfo drive, string actionSummary)
    {
        InitializeComponent();
        DriveNameText.Text = drive.DisplayTitle;
        DriveDetailText.Text = $"PhysicalDrive{drive.PhysicalDriveNumber} • {drive.InterfaceType} • {drive.SizeFormatted} • Partition Style: {drive.PartitionStyle}";
        ActionSummaryText.Text = actionSummary;
    }

    private void ModalCloseButton_Click(object sender, RoutedEventArgs e) => Hide();
}
