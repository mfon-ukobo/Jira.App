using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Jira.App.ViewModels;

namespace Jira.App.Views;

public partial class IssueSearchBox : UserControl
{
    public IssueSearchBox()
    {
        InitializeComponent();
        // Tunnel: a TextBox uses Up/Down/Enter itself, so take them before it does.
        Box.AddHandler(KeyDownEvent, OnBoxKeyDown, RoutingStrategies.Tunnel);
        Box.GotFocus += (_, _) => ViewModel?.Reopen();
        ResultList.Tapped += (_, _) => ViewModel?.OpenSelected();
        ResultList.SelectionChanged += (_, _) =>
        {
            if (ResultList.SelectedItem is { } item) ResultList.ScrollIntoView(item);
        };
    }

    IssueSearchViewModel? ViewModel => DataContext as IssueSearchViewModel;

    /// <summary>Puts the cursor in the box with its text selected, ready to type over.</summary>
    public void FocusSearch()
    {
        Box.Focus();
        Box.SelectAll();
    }

    void OnBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel is not { } vm) return;
        switch (e.Key)
        {
            case Key.Down: vm.MoveSelection(+1); break;
            case Key.Up: vm.MoveSelection(-1); break;
            case Key.Enter: vm.OpenSelected(); break;
            case Key.Escape: vm.Dismiss(); break;
            default: return;
        }
        e.Handled = true;
    }
}
