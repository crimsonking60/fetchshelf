using System.Text;
using System.Text.RegularExpressions;

namespace Fetchshelf.Data.Configuration;

/// <summary>
/// Puts values from the environment and from files into the string values of config.toml: <c>${NAME}</c> is the
/// environment variable <c>NAME</c>, <c>${file:/full/path}</c> the file's contents without the surrounding whitespace, and
/// <c>$${</c> a literal <c>${</c>. It works on the document as read from TOML, before any setting is bound or checked, so
/// every setting can take a secret from outside the file, repeated blocks included. A message never holds a value it put
/// in, only the variable's name or the file's path.
/// </summary>
public static partial class ConfigSubstitution
{
    /// <summary>
    /// Replaces the references in every string value of <paramref name="document"/>, in place: tables, arrays and arrays of
    /// tables, at any depth. Keys are left as they are.
    /// </summary>
    /// <param name="document">The document as <c>ConfigLoader</c> reads it from TOML.</param>
    /// <param name="environment">Looks an environment variable up; null when it isn't set.</param>
    /// <exception cref="ConfigurationException">A reference can't be resolved or isn't written right; the message names the setting.</exception>
    public static void Apply(Dictionary<object, object?> document, Func<string, string?>? environment = null) =>
        ApplyToTable(document, prefix: null, environment ?? Environment.GetEnvironmentVariable);

    private static void ApplyToTable(Dictionary<object, object?> table, string? prefix, Func<string, string?> environment)
    {
        foreach (var key in table.Keys.ToList())
        {
            var path = prefix is null ? (string)key : $"{prefix}.{key}";
            table[key] = ApplyToValue(table[key], path, environment);
        }
    }

    private static object? ApplyToValue(object? value, string path, Func<string, string?> environment)
    {
        switch (value)
        {
            case string text:
                return Resolve(text, path, environment);
            case Dictionary<object, object?> table:
                ApplyToTable(table, path, environment);
                return table;
            case List<object?> items:
                for (var i = 0; i < items.Count; i++)
                {
                    items[i] = ApplyToValue(items[i], $"{path}[{i}]", environment);
                }

                return items;
            default:
                return value;
        }
    }

    /// <summary>The value with its references replaced; one without <c>${</c> comes back as it is.</summary>
    /// <param name="setting">Where the value is in the file, such as <c>qbittorrent[0].password</c>, for messages.</param>
    public static string Resolve(string value, string setting, Func<string, string?> environment)
    {
        if (!value.Contains("${", StringComparison.Ordinal))
        {
            return value;
        }

        var result = new StringBuilder(value.Length);
        var i = 0;
        while (i < value.Length)
        {
            if (string.CompareOrdinal(value, i, "$${", 0, 3) == 0)
            {
                result.Append("${");
                i += 3;
                continue;
            }

            if (string.CompareOrdinal(value, i, "${", 0, 2) != 0)
            {
                result.Append(value[i]);
                i++;
                continue;
            }

            var end = value.IndexOf('}', i + 2);
            if (end < 0)
            {
                throw new ConfigurationException(
                    $"Invalid configuration: '{setting}' has a ${{ that isn't closed with }}. Write $${{ for a literal ${{.");
            }

            result.Append(Lookup(value[(i + 2)..end], setting, environment));
            i = end + 1;
        }

        return result.ToString();
    }

    private static string Lookup(string reference, string setting, Func<string, string?> environment)
    {
        if (reference.StartsWith("file:", StringComparison.Ordinal))
        {
            return ReadFile(reference["file:".Length..], setting);
        }

        if (!VariableName().IsMatch(reference))
        {
            throw new ConfigurationException(
                $"Invalid configuration: '{setting}' has a ${{...}} that is neither ${{NAME}}, an environment variable's name "
                + "(letters, digits and _, not starting with a digit), nor ${file:/full/path}. Write $${ for a literal ${.");
        }

        return environment(reference)
            ?? throw new ConfigurationException(
                $"Invalid configuration: '{setting}' uses ${{{reference}}}, but the environment variable {reference} is not set.");
    }

    private static string ReadFile(string path, string setting)
    {
        if (!Path.IsPathFullyQualified(path))
        {
            throw new ConfigurationException(
                $"Invalid configuration: '{setting}' uses ${{file:{path}}}, but the path must be a full path, such as /run/secrets/name.");
        }

        if (!File.Exists(path))
        {
            throw new ConfigurationException($"Invalid configuration: '{setting}' uses ${{file:{path}}}, but the file does not exist.");
        }

        try
        {
            // Secret files usually end with a newline, which is not part of the secret.
            return File.ReadAllText(path).Trim();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ConfigurationException(
                $"Invalid configuration: '{setting}' uses ${{file:{path}}}, but the file could not be read: {ex.Message}", ex);
        }
    }

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*$")]
    private static partial Regex VariableName();
}
