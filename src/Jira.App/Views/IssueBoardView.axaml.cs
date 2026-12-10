using System.ComponentModel;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Jira.App.ViewModels;

namespace Jira.App.Views;

public partial class IssueBoardView : UserControl
{
    TopLevel? _top;
    IssueBoardViewModel? _board;

    public IssueBoardView()
    {
        InitializeComponent();
        AddHandler(DoubleTappedEvent, (_, e) =>
        {
            if (IsIssueButton(e.Source)) Board?.OpenSelected();
        });
    }

    IssueBoardViewModel? Board => DataContext as IssueBoardViewModel;

    // On the window, not this control: the keys should work wherever focus is, as long as nobody is typing.
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _top = TopLevel.GetTopLevel(this);
        _top?.AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _top?.RemoveHandler(KeyDownEvent, OnKeyDown);
        _top = null;
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnDataContextChanged(System.EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_board is not null) _board.PropertyChanged -= OnBoardChanged;
        _board = Board;
        if (_board is not null) _board.PropertyChanged += OnBoardChanged;
    }

    void OnBoardChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(IssueBoardViewModel.Selected) || _board?.Selected is not { } selected) return;
        // After layout, so a row that was just re-created for a new filter is there to scroll to.
        Dispatcher.UIThread.Post(() => this.GetVisualDescendants().OfType<Button>()
            .FirstOrDefault(b => IsIssueButton(b) && ReferenceEquals(b.DataContext, selected) && b.IsEffectivelyVisible)
            ?.BringIntoView(), DispatcherPriority.Loaded);
    }

    void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (Board is not { } board || !IsEffectivelyVisible || e.KeyModifiers != KeyModifiers.None) return;
        if (e.Source is Visual typing && typing.FindAncestorOfType<TextBox>(includeSelf: true) is not null) return;
        // Arrows and Enter belong to whatever has focus, unless that is an issue or nothing in particular.
        var onIssueOrNothing = e.Source == _top || IsIssueButton(e.Source);
        switch (e.Key)
        {
            case Key.J:
            case Key.Down when onIssueOrNothing:
                board.MoveSelection(+1);
                break;
            case Key.K:
            case Key.Up when onIssueOrNothing:
                board.MoveSelection(-1);
                break;
            case Key.O when board.HasSelected:
            case Key.Enter when board.HasSelected && onIssueOrNothing:
                board.OpenSelected();
                break;
            case Key.Escape when board.HasSelected:
                board.CloseDetailsCommand.Execute(null);
                break;
            case Key.OemQuestion:
            case Key.Divide:
                FilterBox.Focus();
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    static bool IsIssueButton(object? source) =>
        (source as Visual)?.FindAncestorOfType<Button>(includeSelf: true) is { } b
        && (b.Classes.Contains("issuerow") || b.Classes.Contains("issuecard"));
}
