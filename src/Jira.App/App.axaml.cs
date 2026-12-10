using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Jira.App.ViewModels;
using Jira.App.Views;

namespace Jira.App;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var viewModel = new MainViewModel();
            var splash = new SplashWindow { DataContext = viewModel };
            var splashClosed = false;
            splash.Closed += (_, _) => splashClosed = true;
            splash.Opened += async (_, _) =>
            {
                // At least a moment on screen, so a fast restore reads as a splash rather than a flicker.
                await Task.WhenAll(viewModel.RestoreLoginAsync(), Task.Delay(TimeSpan.FromSeconds(1.2))); // Restore handles its own errors.
                if (splashClosed) return; // Closed with Alt+F4: the app is already shutting down.
                var main = new MainWindow { DataContext = viewModel };
                desktop.MainWindow = main;
                main.Show();
                splash.Close();
            };
            desktop.MainWindow = splash;
        }

        base.OnFrameworkInitializationCompleted();
    }
}