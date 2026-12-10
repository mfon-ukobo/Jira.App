using System;
using System.ComponentModel;
using Avalonia.Controls;
using Jira.App.ViewModels;

namespace Jira.App.Views;

public partial class IssueDetailsView : UserControl
{
    IssueDetailsViewModel? _details;

    public IssueDetailsView()
    {
        InitializeComponent();
        AssigneeButton.Flyout!.Opened += (_, _) =>
        {
            _details?.BeginAssign();
            PeopleBox.Focus();
        };
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_details is not null) _details.PropertyChanged -= OnDetailsChanged;
        _details = DataContext as IssueDetailsViewModel;
        if (_details is not null) _details.PropertyChanged += OnDetailsChanged;
        Scroller.Offset = default; // A new issue starts at its top.
    }

    // A change went through: the menu that made it has done its job.
    void OnDetailsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(IssueDetailsViewModel.Issue)) return;
        StatusButton.Flyout?.Hide();
        AssigneeButton.Flyout?.Hide();
    }
}
