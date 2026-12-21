namespace Fetchshelf.Core.Metadata;

/// <summary>
/// Which entries of a comic archive are its pages, and their order: natural order by full name, so <c>page2.jpg</c>
/// comes before <c>page10.jpg</c>, case is ignored, and a folder's pages stay together.
/// </summary>
public sealed class ComicPageOrder : IComparer<string>
{
    public static readonly ComicPageOrder Instance = new();

    private static readonly HashSet<string> PageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".gif", ".webp", ".avif",
    };

    /// <summary>Whether an entry is a page: an image by its extension, not hidden and not in a <c>__MACOSX/</c> folder.</summary>
    public static bool IsPage(string name)
    {
        var parts = name.Split('/');
        return PageExtensions.Contains(Path.GetExtension(name))
            && !parts.Contains("__MACOSX", StringComparer.OrdinalIgnoreCase)
            && !parts.Any(part => part.StartsWith('.'));
    }

    /// <summary>The pages among <paramref name="names"/>, in reading order.</summary>
    public static IReadOnlyList<string> Pages(IEnumerable<string> names) =>
        names.Where(IsPage).Order(Instance).ToList();

    public int Compare(string? x, string? y)
    {
        if (ReferenceEquals(x, y))
        {
            return 0;
        }

        if (x is null || y is null)
        {
            return x is null ? -1 : 1;
        }

        var natural = Natural(x, y);
        return natural != 0 ? natural : string.CompareOrdinal(x, y);
    }

    private static int Natural(string x, string y)
    {
        int i = 0, j = 0;
        while (i < x.Length && j < y.Length)
        {
            if (char.IsAsciiDigit(x[i]) && char.IsAsciiDigit(y[j]))
            {
                var startX = i;
                var startY = j;
                while (i < x.Length && char.IsAsciiDigit(x[i]))
                {
                    i++;
                }

                while (j < y.Length && char.IsAsciiDigit(y[j]))
                {
                    j++;
                }

                var digitsX = x.AsSpan(startX, i - startX).TrimStart('0');
                var digitsY = y.AsSpan(startY, j - startY).TrimStart('0');
                if (digitsX.Length != digitsY.Length)
                {
                    return digitsX.Length.CompareTo(digitsY.Length);
                }

                var digits = digitsX.SequenceCompareTo(digitsY);
                if (digits != 0)
                {
                    return digits;
                }

                continue;
            }

            var a = Key(x[i]);
            var b = Key(y[j]);
            if (a != b)
            {
                return a.CompareTo(b);
            }

            i++;
            j++;
        }

        return (x.Length - i).CompareTo(y.Length - j);
    }

    /// <summary>A character as it sorts: a folder's separator before anything else, so a folder sorts with its contents.</summary>
    private static int Key(char c) => c == '/' ? -1 : char.ToUpperInvariant(c);
}
