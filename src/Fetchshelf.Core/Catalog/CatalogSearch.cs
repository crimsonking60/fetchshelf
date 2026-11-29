using System.Globalization;
using System.Text;

namespace Fetchshelf.Core.Catalog;

/// <summary>
/// How the Books page's filter box matches a name or title: every word of the query must be in it, ignoring case, accents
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

    /// <summary>The books with every word of <paramref name="query"/> in their title or authors, in their order; all of them for an empty query.</summary>
    public static IReadOnlyList<CatalogBook> FilterBooks(IReadOnlyList<CatalogBook> books, string? query)
    {
        var words = Words(query ?? string.Empty);
        return words.Count == 0
            ? books
            : books.Where(book => Matches(string.Join(' ', [book.Title, .. book.Authors]), words)).ToList();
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
