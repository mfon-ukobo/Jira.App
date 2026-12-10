using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace DesignSystem.Controls;

/// <summary>Round user avatar. Shows Source if set, otherwise initials on a colour picked from the name.</summary>
public class Avatar : TemplatedControl
{
    public static readonly StyledProperty<string?> DisplayNameProperty =
        AvaloniaProperty.Register<Avatar, string?>(nameof(DisplayName));
    public static readonly StyledProperty<IImage?> SourceProperty =
        AvaloniaProperty.Register<Avatar, IImage?>(nameof(Source));

    public static readonly IValueConverter Initials = new FuncValueConverter<string?, string>(name =>
        string.Concat((name ?? "").Split(' ', System.StringSplitOptions.RemoveEmptyEntries)
            .Take(2).Select(w => char.ToUpperInvariant(w[0]))));

    public string? DisplayName { get => GetValue(DisplayNameProperty); set => SetValue(DisplayNameProperty, value); }
    public IImage? Source { get => GetValue(SourceProperty); set => SetValue(SourceProperty, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == DisplayNameProperty)
        {
            // Stable colour per name: same person, same colour, every run.
            var hash = (DisplayName ?? "").Aggregate(17, (h, c) => unchecked(h * 31 + c));
            var slot = (hash & 0x7fffffff) % 6;
            for (var i = 0; i < 6; i++) PseudoClasses.Set(":c" + i, i == slot);
        }
    }
}
