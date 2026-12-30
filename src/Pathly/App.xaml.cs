using System.Windows;
using Pathly.Services;
using Pathly.ViewModels;

namespace Pathly;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var settings = Settings.Load();
        ThemeService.Apply(settings.Theme);
        var model = new MainViewModel(settings);
        // Pathly keeps no log: an error report could contain the user's paths.
        DispatcherUnhandledException += (_, args) =>
        {
            args.Handled = MainWindow is { IsLoaded: true };
            model.Notify(NoticeKind.Error, "Something went wrong in Pathly. If files were being copied or moved, check them before you go on.", [args.Exception.Message]);
        };
        MainWindow = new MainWindow(model);
        MainWindow.Show();
    }
}
