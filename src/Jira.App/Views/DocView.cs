using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using Jira.App.Services;

namespace Jira.App.Views;

/// <summary>
/// Shows rich text from Jira (a description or comment) as DocLines: headings, lists, quotes, code, links.
/// Text stays selectable; links open in the browser, and only web and mail links count as links.
/// </summary>
public class DocView : StackPanel
{
    public static readonly StyledProperty<IReadOnlyList<DocLine>?> LinesProperty =
        AvaloniaProperty.Register<DocView, IReadOnlyList<DocLine>?>(nameof(Lines));

    static readonly FontFamily Mono = new("Cascadia Mono, Consolas, Courier New, monospace");

    static DocView() => LinesProperty.Changed.AddClassHandler<DocView>((view, _) => view.Rebuild());

    public DocView() => Spacing = 6;

    public IReadOnlyList<DocLine>? Lines
    {
        get => GetValue(LinesProperty);
        set => SetValue(LinesProperty, value);
    }

    void Rebuild()
    {
        Children.Clear();
        foreach (var line in Lines ?? []) Children.Add(Render(line));
    }

    Control Render(DocLine line)
    {
        if (line.Kind == DocLineKind.Rule)
            return Themed(new Border { Height = 1, Margin = new Thickness(0, 4) }, Border.BackgroundProperty, "color.border");

        var text = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap };
        foreach (var span in line.Spans) text.Inlines!.Add(Inline(span));

        Control body = text;
        switch (line.Kind)
        {
            case DocLineKind.Heading:
                text.FontSize = line.Level switch { 1 => 20, 2 => 18, 3 => 16, _ => 14 };
                text.FontWeight = FontWeight.SemiBold;
                text.Margin = new Thickness(0, 6, 0, 0);
                break;
            case DocLineKind.Code:
                text.FontFamily = Mono;
                text.FontSize = 12;
                body = Themed(new Border { Child = text, Padding = new Thickness(10, 8), CornerRadius = new CornerRadius(4) },
                    Border.BackgroundProperty, "elevation.surface.sunken");
                break;
            case DocLineKind.Quote:
                Themed(text, TextBlock.ForegroundProperty, "color.text.subtle");
                body = Themed(new Border { Child = text, Padding = new Thickness(10, 0, 0, 0), BorderThickness = new Thickness(3, 0, 0, 0) },
                    Border.BorderBrushProperty, "color.border.bold");
                break;
        }

        if (line.Marker is null && line.Indent == 0) return body;
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(Math.Max(0, line.Indent - 1) * 18, 0, 0, 0) };
        var marker = new TextBlock { Text = line.Marker ?? "", MinWidth = 18, Margin = new Thickness(0, 0, 4, 0), VerticalAlignment = VerticalAlignment.Top };
        Themed(marker, TextBlock.ForegroundProperty, "color.text.subtle");
        row.Children.Add(marker);
        Grid.SetColumn(body, 1);
        row.Children.Add(body);
        return row;
    }

    static Inline Inline(DocSpan span)
    {
        if (span.Link is { } link && Uri.TryCreate(link, UriKind.Absolute, out var uri)
            && uri.Scheme is "http" or "https" or "mailto")
        {
            var button = new HyperlinkButton { Content = span.Text, NavigateUri = uri, Padding = new Thickness(0) };
            ToolTip.SetTip(button, link);
            return new InlineUIContainer(button) { BaselineAlignment = BaselineAlignment.TextBottom };
        }
        var run = new Run(span.Text);
        if (span.Bold) run.FontWeight = FontWeight.SemiBold;
        if (span.Italic) run.FontStyle = FontStyle.Italic;
        if (span.Strike) run.TextDecorations = TextDecorations.Strikethrough;
        if (span.Code) run.FontFamily = Mono;
        return run;
    }

    static T Themed<T>(T control, AvaloniaProperty property, string key) where T : Control
    {
        control.Bind(property, control.GetResourceObservable(key));
        return control;
    }
}
