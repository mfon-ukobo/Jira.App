using System;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;

namespace DesignSystem;

/// <summary>Add after &lt;FluentTheme /&gt; in App.axaml: tokens, Fluent overrides, control styles.</summary>
public class DesignSystemTheme : Styles
{
    public DesignSystemTheme(IServiceProvider? serviceProvider = null)
    {
        AvaloniaXamlLoader.Load(serviceProvider, this);
    }
}
