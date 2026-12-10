using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;

namespace DesignSystem.Controls;

/// <summary>
/// Icon whose look is chosen by a string from Jira (issue type or priority name).
/// "Sub-task" becomes the pseudo-class :subtask; unknown names fall back to the default look.
/// </summary>
public abstract class KeyedIcon : TemplatedControl
{
    public static readonly StyledProperty<string?> KindProperty =
        AvaloniaProperty.Register<KeyedIcon, string?>(nameof(Kind));

    public static readonly StyledProperty<Geometry?> GlyphProperty =
        AvaloniaProperty.Register<KeyedIcon, Geometry?>(nameof(Glyph));

    public string? Kind { get => GetValue(KindProperty); set => SetValue(KindProperty, value); }
    /// <summary>Set by the control theme per kind; override in a style to swap in your own icon.</summary>
    public Geometry? Glyph { get => GetValue(GlyphProperty); set => SetValue(GlyphProperty, value); }

    protected abstract string[] KnownKinds { get; }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != KindProperty) return;
        var key = new string((Kind ?? "").ToLowerInvariant().Where(char.IsLetter).ToArray());
        foreach (var k in KnownKinds)
            PseudoClasses.Set(":" + k, k == key);
    }
}

/// <summary>Issue type badge. Kind = fields.issuetype.name (Bug, Story, Task, Epic, Sub-task).</summary>
public class IssueTypeIcon : KeyedIcon
{
    protected override string[] KnownKinds { get; } = { "bug", "story", "task", "epic", "subtask" };
}

/// <summary>Priority glyph. Kind = fields.priority.name (Highest, High, Medium, Low, Lowest).</summary>
public class PriorityIcon : KeyedIcon
{
    protected override string[] KnownKinds { get; } = { "highest", "high", "medium", "low", "lowest" };
}
