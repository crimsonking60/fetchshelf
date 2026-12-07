using Tomlyn;

namespace Fetchshelf.Data.Configuration;

public static partial class ConfigLoader
{
    /// <summary>
    /// The tables of the array of tables <paramref name="section"/> in <paramref name="toml"/>, as written rather than as
    /// read into the settings: no defaults filled in and nothing inherited, such as the top-level `languages` a grab block
    /// would get. Keys are strings; values are strings, longs, doubles, booleans, lists and tables (nested
    /// <see cref="IReadOnlyDictionary{TKey,TValue}"/>), dates as their text. Used to edit a list block on the Lists page
    /// and to copy one from config.toml there.
    /// </summary>
    /// <exception cref="ConfigurationException">It isn't TOML.</exception>
    public static IReadOnlyList<IReadOnlyDictionary<string, object?>> TablesOf(string toml, string section)
    {
        Dictionary<object, object?> document;
        try
        {
            document = ReadTomlDocument(toml);
        }
        catch (TomlException ex)
        {
            throw new ConfigurationException($"Invalid configuration: {ex.Message}", ex);
        }

        return document.TryGetValue(section, out var value) && value is List<object?> tables
            ? tables.OfType<Dictionary<object, object?>>().Select(Plain).ToList()
            : [];
    }

    private static IReadOnlyDictionary<string, object?> Plain(Dictionary<object, object?> table) =>
        table.ToDictionary(entry => (string)entry.Key, entry => PlainValue(entry.Value), StringComparer.Ordinal);

    private static object? PlainValue(object? value) => value switch
    {
        Dictionary<object, object?> table => Plain(table),
        List<object?> items => items.Select(PlainValue).ToList(),
        _ => value,
    };
}
