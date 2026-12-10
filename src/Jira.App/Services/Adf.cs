using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Jira.App.Services;

public enum DocLineKind { Paragraph, Heading, Quote, Code, Rule }

/// <summary>A run of text with one set of styles. Link is the URL when the run is a link.</summary>
public record DocSpan(string Text, bool Bold = false, bool Italic = false, bool Code = false, bool Strike = false, string? Link = null);

/// <summary>
/// One line of a document, flattened for display: lists become indented lines with a bullet or number in Marker,
/// table rows become one line of cells. Level is the heading level (1–6).
/// </summary>
public record DocLine(DocLineKind Kind, IReadOnlyList<DocSpan> Spans, int Indent = 0, string? Marker = null, int Level = 0)
{
    public string Text => string.Concat(Spans.Select(s => s.Text));
}

/// <summary>
/// Atlassian Document Format (the rich text of Jira descriptions and comments) to display lines, and plain text
/// back to ADF for new comments. Unknown node types keep their text, so nothing a user wrote is silently dropped.
/// </summary>
public static partial class Adf
{
    public static IReadOnlyList<DocLine> ToLines(JsonElement? doc)
    {
        var lines = new List<DocLine>();
        if (doc is { ValueKind: JsonValueKind.Object } d) Blocks(d, lines, 0, quote: false);
        return lines;
    }

    /// <summary>A comment body: blank lines separate paragraphs, single line breaks stay line breaks.</summary>
    public static object FromText(string text)
    {
        var paragraphs = BlankLines().Split(text.Replace("\r\n", "\n").Trim())
            .Where(p => p.Trim().Length > 0)
            .Select(p => new
            {
                type = "paragraph",
                content = p.Split('\n')
                    .SelectMany((line, i) => i == 0
                        ? Text(line)
                        : new object[] { new { type = "hardBreak" } }.Concat(Text(line)))
                    .ToArray(),
            });
        return new { type = "doc", version = 1, content = paragraphs.ToArray() };

        static IEnumerable<object> Text(string line) => line.Length == 0 ? [] : [new { type = "text", text = line }];
    }

    static void Blocks(JsonElement parent, List<DocLine> lines, int indent, bool quote)
    {
        foreach (var node in Children(parent)) Block(node, lines, indent, quote);
    }

    static void Block(JsonElement node, List<DocLine> lines, int indent, bool quote)
    {
        switch (Type(node))
        {
            case "paragraph":
                lines.Add(new DocLine(quote ? DocLineKind.Quote : DocLineKind.Paragraph, Inline(node), indent));
                break;
            case "heading":
                lines.Add(new DocLine(DocLineKind.Heading, Inline(node), indent, Level: Math.Clamp(Attr(node, "level")?.GetInt32() ?? 1, 1, 6)));
                break;
            case "codeBlock":
                lines.Add(new DocLine(DocLineKind.Code, [new DocSpan(PlainText(node), Code: true)], indent));
                break;
            case "rule":
                lines.Add(new DocLine(DocLineKind.Rule, [], indent));
                break;
            case "blockquote":
            case "panel":
                Blocks(node, lines, indent, quote: true);
                break;
            case "bulletList":
                foreach (var item in Children(node)) Item(item, "•", lines, indent, quote);
                break;
            case "orderedList":
                var number = Attr(node, "order")?.GetInt32() ?? 1;
                foreach (var item in Children(node)) Item(item, $"{number++}.", lines, indent, quote);
                break;
            case "taskList":
                foreach (var item in Children(node))
                {
                    var done = Attr(item, "state")?.GetString() == "DONE";
                    if (Type(item) == "taskItem") lines.Add(new DocLine(DocLineKind.Paragraph, Inline(item), indent + 1, done ? "☑" : "☐"));
                    else Block(item, lines, indent + 1, quote);
                }
                break;
            case "decisionList":
                foreach (var item in Children(node)) lines.Add(new DocLine(DocLineKind.Paragraph, Inline(item), indent + 1, "◆"));
                break;
            case "table":
                foreach (var row in Children(node))
                {
                    var cells = Children(row).ToList();
                    var header = cells.Count > 0 && cells.All(c => Type(c) == "tableHeader");
                    var text = string.Join("  │  ", cells.Select(c => PlainText(c).Trim()));
                    lines.Add(new DocLine(DocLineKind.Paragraph, [new DocSpan(text, Bold: header)], indent));
                }
                break;
            case "mediaSingle":
            case "mediaGroup":
            case "media":
                lines.Add(new DocLine(DocLineKind.Paragraph, [new DocSpan("[Attachment: open in Jira to view]", Italic: true)], indent));
                break;
            case "expand":
            case "nestedExpand":
                if (Attr(node, "title")?.GetString() is { Length: > 0 } title)
                    lines.Add(new DocLine(DocLineKind.Paragraph, [new DocSpan(title, Bold: true)], indent));
                Blocks(node, lines, indent, quote);
                break;
            default:
                // Something newer than this code: show its text rather than lose it.
                if (Children(node).Any(c => Type(c) is "text" or "hardBreak" or "mention" or "emoji" or "inlineCard"))
                    lines.Add(new DocLine(quote ? DocLineKind.Quote : DocLineKind.Paragraph, Inline(node), indent));
                else
                    Blocks(node, lines, indent, quote);
                break;
        }
    }

    /// <summary>A list item: its first line carries the marker, nested lists go one level deeper.</summary>
    static void Item(JsonElement item, string marker, List<DocLine> lines, int indent, bool quote)
    {
        var start = lines.Count;
        Blocks(item, lines, indent + 1, quote);
        if (lines.Count == start) lines.Add(new DocLine(DocLineKind.Paragraph, [], indent + 1));
        lines[start] = lines[start] with { Marker = marker };
    }

    static List<DocSpan> Inline(JsonElement node)
    {
        var spans = new List<DocSpan>();
        foreach (var child in Children(node))
        {
            switch (Type(child))
            {
                case "text":
                    spans.Add(Styled(child.GetProperty("text").GetString() ?? "", child));
                    break;
                case "hardBreak":
                    spans.Add(new DocSpan("\n"));
                    break;
                case "mention":
                    var name = Attr(child, "text")?.GetString() ?? "someone";
                    spans.Add(new DocSpan(name.StartsWith('@') ? name : "@" + name, Bold: true));
                    break;
                case "emoji":
                    spans.Add(new DocSpan(Attr(child, "text")?.GetString() ?? Attr(child, "shortName")?.GetString() ?? ""));
                    break;
                case "inlineCard":
                case "blockCard":
                    var url = Attr(child, "url")?.GetString();
                    if (url is not null) spans.Add(new DocSpan(url, Link: url));
                    break;
                case "status":
                    spans.Add(new DocSpan((Attr(child, "text")?.GetString() ?? "").ToUpperInvariant(), Bold: true));
                    break;
                case "date":
                    if (long.TryParse(Attr(child, "timestamp")?.GetString(), out var ms))
                        spans.Add(new DocSpan(DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime.ToString("d MMM yyyy", CultureInfo.CurrentCulture)));
                    break;
                default:
                    var text = PlainText(child);
                    if (text.Length > 0) spans.Add(new DocSpan(text));
                    break;
            }
        }
        return spans;
    }

    static DocSpan Styled(string text, JsonElement node)
    {
        var span = new DocSpan(text);
        if (!node.TryGetProperty("marks", out var marks)) return span;
        foreach (var mark in marks.EnumerateArray())
        {
            span = Type(mark) switch
            {
                "strong" => span with { Bold = true },
                "em" => span with { Italic = true },
                "code" => span with { Code = true },
                "strike" => span with { Strike = true },
                "link" => span with { Link = Attr(mark, "href")?.GetString() },
                _ => span,
            };
        }
        return span;
    }

    static string PlainText(JsonElement node)
    {
        if (Type(node) == "text") return node.GetProperty("text").GetString() ?? "";
        if (Type(node) == "hardBreak") return "\n";
        if (Type(node) is "mention" or "emoji" or "status") return Attr(node, "text")?.GetString() ?? "";
        // Blocks inside one cell or code block are separate lines of it.
        var isBlockContainer = Children(node).Any(c => Type(c) is "paragraph" or "heading" or "bulletList" or "orderedList");
        return string.Join(isBlockContainer ? "\n" : "", Children(node).Select(PlainText));
    }

    static IEnumerable<JsonElement> Children(JsonElement node) =>
        node.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array ? content.EnumerateArray() : [];

    static string? Type(JsonElement node) => node.TryGetProperty("type", out var t) ? t.GetString() : null;

    static JsonElement? Attr(JsonElement node, string name) =>
        node.TryGetProperty("attrs", out var attrs) && attrs.ValueKind == JsonValueKind.Object && attrs.TryGetProperty(name, out var v)
            && v.ValueKind != JsonValueKind.Null ? v : null;

    [GeneratedRegex(@"\n\s*\n")]
    private static partial Regex BlankLines();
}
