using System.Globalization;
using System.Text.Json;

namespace Fetchshelf.Core.Catalog;

/// <summary>
/// A magic shelf's rules as they are stored: JSON with a version, so a later change can be read alongside the old.
/// <code>
/// {"version":1,"join":"and","rules":[
///   {"field":"media_type","operator":"equals","value":"Audiobook"},
///   {"join":"or","rules":[{"field":"added","operator":"within_last","value":6,"unit":"months"}]}]}
/// </code>
/// </summary>
public static class ShelfRulesJson
{
    public const int Version = 1;

    /// <summary>The deepest groups may be nested.</summary>
    public const int MaxDepth = 20;

    public static string Write(ShelfRuleGroup rules)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", Version);
            WriteGroupBody(writer, rules);
            writer.WriteEndObject();
        }

        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    private static void WriteGroupBody(Utf8JsonWriter writer, ShelfRuleGroup group)
    {
        writer.WriteString("join", group.IsOr ? ShelfRuleJoin.Or : ShelfRuleJoin.And);
        writer.WriteStartArray("rules");
        foreach (var node in group.Rules)
        {
            writer.WriteStartObject();
            switch (node)
            {
                case ShelfRuleGroup nested:
                    WriteGroupBody(writer, nested);
                    break;
                case ShelfRule rule:
                    WriteRule(writer, rule);
                    break;
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private static void WriteRule(Utf8JsonWriter writer, ShelfRule rule)
    {
        writer.WriteString("field", rule.Field);
        writer.WriteString("operator", rule.Operator);
        var field = ShelfRuleFields.Find(rule.Field);
        var shape = field?.Operator(rule.Operator)?.Shape ?? ShelfRuleShape.One;
        // Numbers are written as numbers (a count, a size, a shelf's or a genre's id), everything else as text.
        var numeric = shape == ShelfRuleShape.Duration
            || field?.Input == ShelfRuleInput.Number || rule.Field is ShelfRuleFields.Shelf or ShelfRuleFields.Genre;
        switch (shape)
        {
            case ShelfRuleShape.None:
                break;
            case ShelfRuleShape.Many:
                writer.WriteStartArray("value");
                foreach (var value in rule.Values)
                {
                    WriteValue(writer, null, value, numeric);
                }

                writer.WriteEndArray();
                break;
            default:
                if (rule.Value is { } first)
                {
                    WriteValue(writer, "value", first, numeric);
                }

                if (shape == ShelfRuleShape.Range && rule.ValueEnd is { } end)
                {
                    WriteValue(writer, "valueEnd", end, numeric);
                }

                break;
        }

        if (shape == ShelfRuleShape.Duration && rule.Unit is { } unit)
        {
            writer.WriteString("unit", unit);
        }
    }

    private static void WriteValue(Utf8JsonWriter writer, string? name, string value, bool numeric)
    {
        if (name is not null)
        {
            writer.WritePropertyName(name);
        }

        if (numeric && decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var number))
        {
            writer.WriteNumberValue(number);
        }
        else
        {
            writer.WriteStringValue(value);
        }
    }

    /// <summary>The rules in <paramref name="json"/>. Throws <see cref="ShelfRuleException"/>, saying what it found, when they can't be read.</summary>
    public static ShelfRuleGroup Read(string json)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            throw new ShelfRuleException($"The rules aren't JSON: {ex.Message}");
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new ShelfRuleException("The rules aren't a group.");
            }

            if (root.TryGetProperty("version", out var version) && (!version.TryGetInt32(out var number) || number > Version))
            {
                throw new ShelfRuleException($"The rules are of version {version}, written by a newer Fetchshelf.");
            }

            return ReadGroup(root, 0);
        }
    }

    private static ShelfRuleGroup ReadGroup(JsonElement element, int depth)
    {
        if (depth > MaxDepth)
        {
            throw new ShelfRuleException($"The groups are nested deeper than {MaxDepth}.");
        }

        var join = element.TryGetProperty("join", out var joinValue) ? joinValue.GetString() : ShelfRuleJoin.And;
        if (join is not (ShelfRuleJoin.And or ShelfRuleJoin.Or))
        {
            throw new ShelfRuleException($"Unknown join: {join}.");
        }

        var nodes = new List<ShelfRuleNode>();
        if (element.TryGetProperty("rules", out var rules))
        {
            if (rules.ValueKind != JsonValueKind.Array)
            {
                throw new ShelfRuleException("A group's rules aren't a list.");
            }

            foreach (var node in rules.EnumerateArray())
            {
                if (node.ValueKind != JsonValueKind.Object)
                {
                    throw new ShelfRuleException("A rule isn't an object.");
                }

                nodes.Add(node.TryGetProperty("rules", out _) ? ReadGroup(node, depth + 1) : ReadRule(node));
            }
        }

        return new ShelfRuleGroup(join, nodes);
    }

    private static ShelfRule ReadRule(JsonElement element)
    {
        var fieldName = element.TryGetProperty("field", out var f) && f.ValueKind == JsonValueKind.String ? f.GetString() : null;
        var field = ShelfRuleFields.Find(fieldName) ?? throw new ShelfRuleException($"Unknown field: {fieldName ?? "none"}.");
        var operatorName = element.TryGetProperty("operator", out var o) && o.ValueKind == JsonValueKind.String ? o.GetString() : null;
        var op = field.Operator(operatorName) ?? throw new ShelfRuleException($"Unknown operator for {field.Name}: {operatorName ?? "none"}.");
        var values = new List<string>();
        if (element.TryGetProperty("value", out var value))
        {
            if (value.ValueKind == JsonValueKind.Array)
            {
                values.AddRange(value.EnumerateArray().Select(Text).OfType<string>());
            }
            else if (Text(value) is { } one)
            {
                values.Add(one);
            }
        }

        var end = element.TryGetProperty("valueEnd", out var endValue) ? Text(endValue) : null;
        var unit = element.TryGetProperty("unit", out var unitValue) ? Text(unitValue) : null;
        return new ShelfRule(field.Name, op.Name, values, end, unit);
    }

    private static string? Text(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Number => value.GetRawText(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => null,
    };
}
