using System.Globalization;
using System.Text;

namespace Fetchshelf.Data.Configuration;

/// <summary>
/// Writes one block of an array of tables, such as a <c>[[hardcover_list]]</c> with its <c>[[hardcover_list.grab]]</c>
/// blocks, as TOML: the list's keys in the order given, then each table in a list of tables as its own sub-block. Values
/// are those <see cref="ConfigLoader.TablesOf"/> reads: strings, whole numbers, numbers, booleans, lists of them, and
/// tables, which are written inline.
/// </summary>
public static class TomlBlockWriter
{
    public static string Write(string section, IReadOnlyDictionary<string, object?> table)
    {
        var text = new StringBuilder();
        WriteTable(text, section, table);
        return text.ToString();
    }

    private static void WriteTable(StringBuilder text, string header, IReadOnlyDictionary<string, object?> table)
    {
        text.Append("[[").Append(header).Append("]]\n");
        var subBlocks = new List<(string Key, IReadOnlyList<IReadOnlyDictionary<string, object?>> Tables)>();
        foreach (var (key, value) in table)
        {
            if (value is null)
            {
                continue;
            }

            if (value is IEnumerable<object?> items && value is not string && items.ToList() is { Count: > 0 } list
                && list.All(item => item is IReadOnlyDictionary<string, object?>))
            {
                subBlocks.Add((key, list.Cast<IReadOnlyDictionary<string, object?>>().ToList()));
                continue;
            }

            text.Append(Key(key)).Append(" = ").Append(Value(value)).Append('\n');
        }

        foreach (var (key, tables) in subBlocks)
        {
            foreach (var sub in tables)
            {
                text.Append('\n');
                WriteTable(text, $"{header}.{Key(key)}", sub);
            }
        }
    }

    private static string Value(object value) => value switch
    {
        string s => Quote(s),
        bool b => b ? "true" : "false",
        int or long => Convert.ToInt64(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
        double d => d.ToString("0.0###############", CultureInfo.InvariantCulture),
        IReadOnlyDictionary<string, object?> table =>
            "{ " + string.Join(", ", table.Where(entry => entry.Value is not null).Select(entry => $"{Key(entry.Key)} = {Value(entry.Value!)}")) + " }",
        IEnumerable<object?> items => "[" + string.Join(", ", items.OfType<object>().Select(Value)) + "]",
        _ => throw new ArgumentException($"Can't write a {value.GetType().Name} as TOML.", nameof(value)),
    };

    /// <summary>A bare key when it can be one, else quoted.</summary>
    private static string Key(string key) =>
        key.Length > 0 && key.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-') ? key : Quote(key);

    private static string Quote(string value)
    {
        var text = new StringBuilder("\"");
        foreach (var c in value)
        {
            text.Append(c switch
            {
                '"' => "\\\"",
                '\\' => "\\\\",
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                _ when char.IsControl(c) => $"\\u{(int)c:X4}",
                _ => c.ToString(),
            });
        }

        return text.Append('"').ToString();
    }
}
