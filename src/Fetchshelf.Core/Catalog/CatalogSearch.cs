using System.Globalization;
using System.Text;

namespace Fetchshelf.Core.Catalog;

/// <summary>
/// How the Books page's search matches a name or title: every word of the query must be in it, ignoring case, accents
/// and punctuation, so "j.r.r. tolkien", "J R R Tolkien" and "tolkien" all find J.R.R. Tolkien.
/// </summary>
public static class CatalogSearch
{
    /// <summary>The query's words, as <see cref="Key"/> writes them; none for a query of only spaces and punctuation.</summary>
    public static IReadOnlyList<string> Words(string query) => Key(query).Split(' ', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Whether every one of <paramref name="words"/> is in <paramref name="text"/>; false when there are none.</summary>
    public static bool Matches(string text, IReadOnlyList<string> words)
    {
        if (words.Count == 0)
        {
            return false;
        }

        var key = Key(text);
        return words.All(word => key.Contains(word, StringComparison.Ordinal));
    }

    /// <summary>
    /// How well <paramref name="text"/> matches, lower first: 0 when it starts with the query, 1 when each word starts
    /// one of its words, 2 when the words are only somewhere inside it.
    /// </summary>
    public static int Rank(string text, IReadOnlyList<string> words)
    {
        var key = Key(text);
        if (key.StartsWith(string.Join(' ', words), StringComparison.Ordinal))
        {
            return 0;
        }

        var textWords = key.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.All(word => textWords.Any(textWord => textWord.StartsWith(word, StringComparison.Ordinal))) ? 1 : 2;
    }

    /// <summary>Lower case, accents removed, and every run of anything but letters and digits made one space.</summary>
    public static string Key(string text)
    {
        var builder = new StringBuilder(text.Length);
        var space = true;
        foreach (var c in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            if (char.IsLetterOrDigit(c))
            {
                builder.Append(char.ToLowerInvariant(c));
                space = false;
            }
            else if (!space)
            {
                builder.Append(' ');
                space = true;
            }
        }

        return builder.ToString().TrimEnd();
    }
}
