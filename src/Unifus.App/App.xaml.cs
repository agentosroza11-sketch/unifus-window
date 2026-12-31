using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Unifus_App.Services;

namespace Unifus_App;

public partial class App : Application
{
    public static MainWindow? MainWindowInstance { get; private set; }

    public App()
    {
        InitializeComponent();
        UnhandledException += App_UnhandledException;
    }

    public static void ApplyTypographyResources(UnifusSettings settings)
    {
        settings.NormalizeTypography();
        var fontFamily = new FontFamily(settings.BuildFontFamilyString());
        var res = Current.Resources;
        res["ContentControlThemeFontFamily"] = fontFamily;
        res["UnifusDefaultFontFamily"] = fontFamily;
        res["ControlContentThemeFontSize"] = settings.FontSize;
        res["UnifusBodyFontSize"] = settings.FontSize;
        res["UnifusBodyLineHeight"] = settings.GetComputedLineHeight();
        res["UnifusCaptionFontSize"] = Math.Max(9.0, settings.FontSize - 1.0);
        res["UnifusCaptionLineHeight"] = settings.GetComputedLineHeight(Math.Max(9.0, settings.FontSize - 1.0));
        res["UnifusSectionTitleFontSize"] = settings.FontSize + 2.0;
        res["UnifusSectionTitleLineHeight"] = settings.GetComputedLineHeight(settings.FontSize + 2.0);
        res["UnifusPageTitleFontSize"] = settings.FontSize + 7.0;
        res["UnifusPageTitleLineHeight"] = settings.GetComputedLineHeight(settings.FontSize + 7.0);
    }

    private void App_UnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        try
        {
            string logDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Unifus");
            Directory.CreateDirectory(logDir);
            File.AppendAllText(
                Path.Combine(logDir, "crash.log"),
                $"[{DateTime.Now:O}] {e.Message}\r\n{e.Exception}\r\n\r\n");
        }
        catch { }
    }

    protected override void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        ApplyTypographyResources(AppStateService.Instance.Settings.Current);
        MainWindowInstance = new MainWindow();
        MainWindowInstance.Activate();
    }
}
