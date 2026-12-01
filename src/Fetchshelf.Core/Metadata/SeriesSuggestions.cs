using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Fetchshelf.Core.Metadata;

/// <summary>A series a book lookup found: its name, and its place as a number and as written ("1", "1-3", "Book 4").</summary>
public sealed record LookedUpSeries(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("position")] double? Position,
    [property: JsonPropertyName("details")] string? Details);

/// <summary>
/// A series to offer for a book: one a lookup found that MAM's metadata lacks (<see cref="Replaces"/> null), or the
/// same series with other numbers (<see cref="Replaces"/> MAM's, whose spelling it keeps).
/// </summary>
public sealed record SeriesSuggestion(Series Suggested, string? Replaces)
{
    /// <summary>The series as the Edit page's series field writes it: "Discworld #4".</summary>
    public string Line => SeriesParser.FormatLine(Suggested);
}

/// <summary>
/// Series suggestions from a book lookup. A book's series decides its folder, so a looked-up series is never applied on
/// its own: it is offered on the torrent's page and its Edit page, and applied as an edit.
/// </summary>
public static class SeriesSuggestions
{
    /// <summary>The series in a lookup row's <c>SeriesJson</c>; none when it is empty or can't be read.</summary>
    public static IReadOnlyList<LookedUpSeries> Read(string? seriesJson)
    {
        if (string.IsNullOrWhiteSpace(seriesJson))
        {
            return [];
        }

        try
        {
            return (JsonSerializer.Deserialize<List<LookedUpSeries>>(seriesJson) ?? []).Where(series => !string.IsNullOrWhiteSpace(series.Name)).ToList();
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>
    /// The suggestions: each looked-up series MAM's metadata doesn't have, or has with other numbers. A name differing
    /// only in spelling counts as the same series when its key matches (<see cref="SeriesNameKey"/>), or when the
    /// looked-up one is MAM's with a sub-series in brackets ("Discworld (Rincewind)" for "Discworld"). A looked-up
    /// series without a number adds nothing to one MAM has.
    /// </summary>
    public static IReadOnlyList<SeriesSuggestion> Find(IReadOnlyList<Series> mam, IReadOnlyList<LookedUpSeries> lookedUp)
    {
        var suggestions = new List<SeriesSuggestion>();
        foreach (var found in lookedUp)
        {
            var suggested = ToSeries(found);
            if (mam.FirstOrDefault(series => IsSame(series.Name, suggested.Name)) is not { } same)
            {
                suggestions.Add(new SeriesSuggestion(suggested, null));
            }
            else if (suggested.Entries.Count > 0 && !SameNumbers(same, suggested))
            {
                suggestions.Add(new SeriesSuggestion(suggested with { Name = same.Name }, same.Name));
            }
        }

        return suggestions;
    }

    /// <summary>MAM's series with the suggestion applied: the series it replaces swapped for it, or it added last.</summary>
    public static IReadOnlyList<Series> Apply(IReadOnlyList<Series> mam, SeriesSuggestion suggestion) =>
        suggestion.Replaces is { } replaced
            ? mam.Select(series => series.Name == replaced ? suggestion.Suggested : series).ToList()
            : [.. mam, suggestion.Suggested];

    /// <summary>
    /// The looked-up series as a <see cref="Series"/>: its place as written when it reads as series entries (an en dash
    /// taken for a hyphen), else its number, else none.
    /// </summary>
    public static Series ToSeries(LookedUpSeries found)
    {
        var name = found.Name.Trim();
        if (found.Details is { } details && SeriesParser.Parse(name, details.Replace('–', '-')) is { Entries.Count: > 0 } parsed)
        {
            return parsed;
        }

        return found.Position is { } position && position >= 0
            ? SeriesParser.Parse(name, ((decimal)position).ToString("0.##", CultureInfo.InvariantCulture))
            : new Series { Name = name, Entries = [] };
    }

    private static bool IsSame(string mamName, string lookedUpName)
    {
        var mamKey = SeriesNameKey.Of(mamName);
        if (mamKey.Length == 0)
        {
            return false;
        }

        if (SeriesNameKey.Of(lookedUpName) == mamKey)
        {
            return true;
        }

        // Hardcover's name with a sub-series in brackets after MAM's.
        var bracket = lookedUpName.IndexOf('(', StringComparison.Ordinal);
        return bracket > 0 && lookedUpName.TrimEnd().EndsWith(')') && SeriesNameKey.Of(lookedUpName[..bracket]) == mamKey;
    }

    private static bool SameNumbers(Series a, Series b) =>
        a.SortedEntries.Select(entry => (entry.FirstNumber, entry.LastNumber))
            .SequenceEqual(b.SortedEntries.Select(entry => (entry.FirstNumber, entry.LastNumber)));
}
