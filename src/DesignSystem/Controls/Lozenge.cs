using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data.Converters;

namespace DesignSystem.Controls;

public enum LozengeAppearance { Default, InProgress, Success, Removed, New, Moved }

/// <summary>Small uppercase status badge (ADS "lozenge"). Use for issue status.</summary>
public class Lozenge : TemplatedControl
{
    public static readonly StyledProperty<string?> TextProperty =
        AvaloniaProperty.Register<Lozenge, string?>(nameof(Text));
    public static readonly StyledProperty<LozengeAppearance> AppearanceProperty =
        AvaloniaProperty.Register<Lozenge, LozengeAppearance>(nameof(Appearance));
    public static readonly StyledProperty<bool> IsBoldProperty =
        AvaloniaProperty.Register<Lozenge, bool>(nameof(IsBold));

    public static readonly IValueConverter Upper =
        new FuncValueConverter<string?, string?>(s => s?.ToUpperInvariant());

    public string? Text { get => GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public LozengeAppearance Appearance { get => GetValue(AppearanceProperty); set => SetValue(AppearanceProperty, value); }
    public bool IsBold { get => GetValue(IsBoldProperty); set => SetValue(IsBoldProperty, value); }

    /// <summary>Maps a Jira status category key (fields.status.statusCategory.key) to an appearance.</summary>
    public static LozengeAppearance ForStatusCategory(string? key) => key switch
    {
        "indeterminate" => LozengeAppearance.InProgress,
        "done" => LozengeAppearance.Success,
        _ => LozengeAppearance.Default, // "new", "undefined"
    };

    /// <summary>ForStatusCategory as a binding converter.</summary>
    public static readonly IValueConverter StatusCategory =
        new FuncValueConverter<string?, LozengeAppearance>(ForStatusCategory);

    public Lozenge() => UpdatePseudoClasses();

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == AppearanceProperty || change.Property == IsBoldProperty)
            UpdatePseudoClasses();
    }

    private void UpdatePseudoClasses()
    {
        foreach (var a in System.Enum.GetValues<LozengeAppearance>())
            PseudoClasses.Set(":" + a.ToString().ToLowerInvariant(), a == Appearance);
        PseudoClasses.Set(":bold", IsBold);
    }
}
