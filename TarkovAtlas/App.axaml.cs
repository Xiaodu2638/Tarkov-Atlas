using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using TarkovAtlas.Services;
using Avalonia.Threading;

namespace TarkovAtlas;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            AppPaths.LogCrash(e.Exception);
            e.Handled = true;
        };

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var main = new MainWindow();
            // Windows draws the resize frame/title strip itself and follows the
            // system light/dark theme, which left a grey band above this dark
            // UI. Apply the DWM dark flag as soon as the handle exists so the
            // frame is painted dark from the first frame (no light flash).
            WindowChrome.Attach(main);
            desktop.MainWindow = main;
            // The main window intercepts its own close (minimizes to tray), so
            // the app must stay alive on explicit main-window close and let the
            // tray "退出" call Shutdown() instead.
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        }

        base.OnFrameworkInitializationCompleted();
    }
}

