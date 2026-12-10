using Avalonia;

namespace Jira.App.Views;

/// <summary>
/// Puts the "selected" class on an element while IsSelected is true. Classes can't take a MultiBinding;
/// this attached property can, so a row compares its own key with the board's selected one.
/// </summary>
public static class Selection
{
    public static readonly AttachedProperty<bool> IsSelectedProperty =
        AvaloniaProperty.RegisterAttached<StyledElement, bool>("IsSelected", typeof(Selection));

    static Selection() =>
        IsSelectedProperty.Changed.AddClassHandler<StyledElement>((e, a) => e.Classes.Set("selected", a.GetNewValue<bool>()));

    public static bool GetIsSelected(StyledElement e) => e.GetValue(IsSelectedProperty);
    public static void SetIsSelected(StyledElement e, bool value) => e.SetValue(IsSelectedProperty, value);
}
