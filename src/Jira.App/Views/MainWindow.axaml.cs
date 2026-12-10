using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Jira.App.ViewModels;

namespace Jira.App.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        // Tunnel, so Ctrl+K reaches the search box even while another text box has focus.
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (DataContext is not MainViewModel { IsLoggedIn: true } vm) return;
            if (e.Key == Key.K && e.KeyModifiers == KeyModifiers.Control)
                SearchBox.FocusSearch();
            else if (e.Key is Key.R or Key.F5 && e.KeyModifiers == KeyModifiers.None && !IsTyping(e.Source))
                vm.RefreshCommand.Execute(null);
            else
                return;
            e.Handled = true;
        }, RoutingStrategies.Tunnel);

        // Keeps "Updated 5m ago" true while the window sits open.
        var clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        clock.Tick += (_, _) => (DataContext as MainViewModel)?.Tick();
        Opened += (_, _) => clock.Start();
        Closed += (_, _) => clock.Stop();
    }

    static bool IsTyping(object? source) => (source as Visual)?.FindAncestorOfType<TextBox>(includeSelf: true) is not null;
}
