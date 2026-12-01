using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Fetchshelf.Clients.Covers;

/// <summary>An Open Library edition, as a book lookup reads it: its work, pages and ISBNs.</summary>
/// <param name="WorkKey">The work's key, such as <c>/works/OL27448W</c>; null when the edition names none.</param>
public sealed record OpenLibraryEdition(string? WorkKey, int? Pages, string? Isbn13, string? Isbn10);

/// <summary>One result of Open Library's search: a work, with its first publication year and its editions' pages and ISBNs.</summary>
public sealed record OpenLibrarySearchResult(string Key, string Title, IReadOnlyList<string> Authors, int? FirstPublishYear, int? Pages, IReadOnlyList<string> Isbns);

/// <summary>
/// Open Library's book API, which needs no key, for book lookups: an edition by its ISBN, a work's first publication year,
/// and a search by title and author. Only the ISBN, the title and the author are sent. Requests are spaced
/// (<see cref="CoverClientOptions.OpenLibrarySpacing"/>), as its limits ask. 403, 429 and 5xx throw
/// <see cref="CoverServiceRefusedException"/>; an answer of an unexpected shape throws <see cref="JsonException"/>.
/// </summary>
public sealed partial class OpenLibraryBooksClient
{
    private readonly HttpClient _httpClient;
    private readonly CoverClientOptions _options;
    private readonly RequestSpacer _spacer;

    public OpenLibraryBooksClient(HttpClient httpClient, CoverClientOptions options, RequestSpacer? spacer = null)
    {
        _httpClient = httpClient;
        _options = options;
        _spacer = spacer ?? new RequestSpacer(options.OpenLibrarySpacing);
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd(options.UserAgent);
    }

    /// <summary>The edition with this ISBN (10 or 13 digits), or null when Open Library has none.</summary>
    public async Task<OpenLibraryEdition?> GetEditionByIsbnAsync(string isbn, CancellationToken cancellationToken = default)
    {
        using var document = await GetAsync($"isbn/{Uri.EscapeDataString(isbn)}.json", cancellationToken);
        if (document?.RootElement is not { ValueKind: JsonValueKind.Object } edition)
        {
            return null;
        }

        var work = Array(edition, "works").Select(w => w.ValueKind == JsonValueKind.Object ? StringOrNull(w, "key") : null).FirstOrDefault(key => key is not null);
        return new OpenLibraryEdition(
            work,
            Positive(Number(edition, "number_of_pages")),
            Strings(edition, "isbn_13").FirstOrDefault(),
            Strings(edition, "isbn_10").FirstOrDefault());
    }

    /// <summary>
    /// The year the work with this key (<c>/works/OL27448W</c>) was first published, from its <c>first_publish_date</c>;
    /// null when Open Library has no such work or no year for it.
    /// </summary>
    public async Task<int?> GetWorkFirstPublishYearAsync(string workKey, CancellationToken cancellationToken = default)
    {
        if (!WorkKeyPattern().IsMatch(workKey))
        {
            return null;
        }

        using var document = await GetAsync($"{workKey.TrimStart('/')}.json", cancellationToken);
        return document?.RootElement is { ValueKind: JsonValueKind.Object } work ? YearIn(StringOrNull(work, "first_publish_date")) : null;
    }

    /// <summary>Open Library's search for works by title and author, in its order, at most five.</summary>
    public async Task<IReadOnlyList<OpenLibrarySearchResult>> SearchAsync(string title, string author, CancellationToken cancellationToken = default)
    {
        var path = string.Create(
            CultureInfo.InvariantCulture,
            $"search.json?title={Uri.EscapeDataString(title)}&author={Uri.EscapeDataString(author)}&fields=key,title,author_name,first_publish_year,number_of_pages_median,isbn&limit=5");
        using var document = await GetAsync(path, cancellationToken);
        if (document?.RootElement is not { ValueKind: JsonValueKind.Object } root)
        {
            return [];
        }

        return Array(root, "docs")
            .Where(doc => doc.ValueKind == JsonValueKind.Object && StringOrNull(doc, "key") is not null)
            .Select(doc => new OpenLibrarySearchResult(
                StringOrNull(doc, "key")!,
                StringOrNull(doc, "title") ?? string.Empty,
                Strings(doc, "author_name").ToList(),
                Number(doc, "first_publish_year") is >= 1 and <= 9999 and var year ? (int)year! : null,
                Positive(Number(doc, "number_of_pages_median")),
                Strings(doc, "isbn").ToList()))
            .ToList();
    }

    /// <summary>The JSON at <paramref name="path"/>, or null for a 404 or another answer that says the book isn't there.</summary>
    private async Task<JsonDocument?> GetAsync(string path, CancellationToken cancellationToken)
    {
        await _spacer.WaitTurnAsync(cancellationToken);
        using var response = await _httpClient.GetAsync(new Uri(_options.OpenLibraryApiBaseUrl, path), HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!CoverDownload.Check(response, "Open Library"))
        {
            return null;
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
    }

    /// <summary>The four-digit year in a date as Open Library writes it: "1937", "September 21, 1937", "1937-09-21".</summary>
    public static int? YearIn(string? date) =>
        date is not null && YearPattern().Match(date) is { Success: true } match ? int.Parse(match.Value, CultureInfo.InvariantCulture) : null;

    [GeneratedRegex(@"\b\d{4}\b")]
    private static partial Regex YearPattern();

    [GeneratedRegex(@"^/works/OL\d+W$")]
    private static partial Regex WorkKeyPattern();

    private static IEnumerable<JsonElement> Array(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : [];

    private static IEnumerable<string> Strings(JsonElement element, string name) =>
        Array(element, name).Where(value => value.ValueKind == JsonValueKind.String).Select(value => value.GetString()!.Trim()).Where(value => value.Length > 0);

    private static string? StringOrNull(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static double? Number(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDouble() : null;

    private static int? Positive(double? value) => value is > 0 and < int.MaxValue ? (int)value : null;
}
