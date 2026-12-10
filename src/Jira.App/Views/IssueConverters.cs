using System;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Avalonia.Data.Converters;

namespace Jira.App.Views;

/// <summary>Display formatting shared by the issue list, kanban and board views.</summary>
public static partial class IssueConverters
{
    static DateOnly Today => DateOnly.FromDateTime(DateTime.Today);

    /// <summary>True when every value is the same and not null: a row's key against the selected issue's key.</summary>
    public static readonly IMultiValueConverter Same = new FuncMultiValueConverter<object?, bool>(values =>
    {
        var all = values.ToList();
        return all.Count > 1 && all[0] is not null && all.All(v => Equals(v, all[0]));
    });

    /// <summary>Enum names for menus: DueDate → "Due date".</summary>
    public static readonly IValueConverter Humanize = new FuncValueConverter<object?, string>(v =>
    {
        var words = CamelHump().Replace(v?.ToString() ?? "", " $1").ToLowerInvariant();
        return words.Length == 0 ? words : char.ToUpperInvariant(words[0]) + words[1..];
    });

    /// <summary>"just now", "5m ago", "3h ago", "4d ago", then the date.</summary>
    public static readonly IValueConverter Relative = new FuncValueConverter<DateTimeOffset, string>(t =>
    {
        var age = DateTimeOffset.Now - t;
        return age.TotalMinutes < 1 ? "just now"
            : age.TotalHours < 1 ? $"{(int)age.TotalMinutes}m ago"
            : age.TotalDays < 1 ? $"{(int)age.TotalHours}h ago"
            : age.TotalDays < 30 ? $"{(int)age.TotalDays}d ago"
            : t.LocalDateTime.ToString("MMM d, yyyy", CultureInfo.CurrentCulture);
    });

    public static readonly IValueConverter FullDate = new FuncValueConverter<DateTimeOffset, string>(t =>
        t.LocalDateTime.ToString("f", CultureInfo.CurrentCulture));

    /// <summary>"Dec 24", or "Dec 24, 2027" outside this year.</summary>
    public static readonly IValueConverter DueText = new FuncValueConverter<DateOnly?, string?>(d =>
        d?.ToString(d.Value.Year == Today.Year ? "MMM d" : "MMM d, yyyy", CultureInfo.CurrentCulture));

    /// <summary>Binds to the whole issue: a finished issue is never shown as overdue.</summary>
    public static readonly IValueConverter IsOverdue =
        new FuncValueConverter<Jira.App.Services.Issue?, bool>(i => i is not null && Jira.App.Models.IssueQuery.IsOverdue(i, Today));

    public static readonly IValueConverter Chevron = new FuncValueConverter<bool?, string>(open => open == true ? "▾" : "▸");

    public static readonly IValueConverter Arrow = new FuncValueConverter<bool, string>(descending => descending ? "↓" : "↑");

    public static readonly IValueConverter DirectionText = new FuncValueConverter<bool, string>(descending =>
        descending ? "↓ Descending" : "↑ Ascending");

    /// <summary>True when the bound value equals ConverterParameter; marks the sorted column header.</summary>
    public static readonly IValueConverter EqualsParameter = new FuncValueConverter<object?, object?, bool>(Equals);

    [GeneratedRegex("(?<!^)([A-Z])")]
    private static partial Regex CamelHump();
}
