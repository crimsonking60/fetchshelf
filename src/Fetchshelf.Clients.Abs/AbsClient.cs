using System.Net.Http.Headers;
using System.Net.Http.Json;
using Fetchshelf.Core.Metadata;
using Fetchshelf.Core.Organizer;

namespace Fetchshelf.Clients.Abs;

/// <summary>
/// Typed client for the Audiobookshelf API. Every request is bearer-authenticated
/// with the configured token.
/// </summary>
public sealed class AbsClient
{
    private readonly HttpClient _httpClient;
    private readonly AbsClientOptions _options;

    public AbsClient(HttpClient httpClient, AbsClientOptions options)
    {
        _httpClient = httpClient;
        _options = options;
        _httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", options.Token);
    }

    public async Task<IReadOnlyList<AbsLibrary>> ListLibrariesAsync(CancellationToken cancellationToken = default)
    {
        using var response = await _httpClient.GetAsync(BuildUrl("/api/libraries"), cancellationToken);
        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<AbsLibrariesResponse>(cancellationToken: cancellationToken);
        return result?.Libraries ?? [];
    }

    public async Task<IReadOnlyList<AbsAuthor>> SearchLibraryAsync(
        string libraryId, string authorName, CancellationToken cancellationToken = default)
    {
        var url = $"{BuildUrl($"/api/libraries/{Uri.EscapeDataString(libraryId)}/search")}?q={Uri.EscapeDataString(authorName)}";
        using var response = await _httpClient.GetAsync(url, cancellationToken);
        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<AbsSearchResponse>(cancellationToken: cancellationToken);
        return result?.Authors ?? [];
    }

    public async Task<IReadOnlyList<AbsLibraryItem>> GetAuthorItemsAsync(string authorId, CancellationToken cancellationToken = default)
    {
        var url = $"{BuildUrl($"/api/authors/{Uri.EscapeDataString(authorId)}")}?include=items";
        using var response = await _httpClient.GetAsync(url, cancellationToken);
        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<AbsAuthorResponse>(cancellationToken: cancellationToken);
        return result?.LibraryItems ?? [];
    }

    /// <summary>
    /// Every series of a library, with its books: <c>GET /api/libraries/{id}/series</c>, read
    /// <paramref name="pageSize"/> series a page, in name order.
    /// </summary>
    public async Task<IReadOnlyList<AbsSeriesInfo>> ListSeriesAsync(string libraryId, int pageSize = 100, CancellationToken cancellationToken = default)
    {
        var series = new List<AbsSeriesInfo>();
        for (var page = 0; ; page++)
        {
            var url = $"{BuildUrl($"/api/libraries/{Uri.EscapeDataString(libraryId)}/series")}?limit={pageSize}&page={page}&sort=name";
            using var response = await _httpClient.GetAsync(url, cancellationToken);
            response.EnsureSuccessStatusCode();
            var result = await response.Content.ReadFromJsonAsync<AbsSeriesPage>(cancellationToken: cancellationToken);
            var results = result?.Results ?? [];
            series.AddRange(results.Select(ToSeriesInfo));
            if (results.Count < pageSize || series.Count >= (result?.Total ?? 0))
            {
                return series;
            }
        }
    }

    private static AbsSeriesInfo ToSeriesInfo(AbsSeriesResult series) => new(
        series.Name,
        series.Books.Select(book => new AbsSeriesBook(
            book.Id,
            book.Media?.Metadata?.Title ?? string.Empty,
            AbsSeriesSequence.Of(book.Media?.Metadata?.SeriesName, series.Name),
            HasAudio: book.Media?.NumTracks > 0,
            HasEbook: !string.IsNullOrEmpty(book.Media?.EbookFormat),
            string.IsNullOrWhiteSpace(book.Media?.Metadata?.Language) ? null : book.Media.Metadata.Language.Trim())).ToList());

    /// <param name="lookedUp">What the book lookups found, as `metadata.json` takes it (<see cref="LibraryMetadataJsonBuilder.Build"/>).</param>
    public async Task UpdateItemMetadataAsync(
        string itemId, TorrentMetadata metadata, LookedUpDetails? lookedUp = null, CancellationToken cancellationToken = default)
    {
        var request = new AbsMetadataUpdateRequest { Metadata = ToAbsMetadata(metadata, lookedUp ?? LookedUpDetails.None) };
        using var response = await _httpClient.PatchAsync(
            BuildUrl($"/api/items/{Uri.EscapeDataString(itemId)}/media"), JsonContent.Create(request), cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    /// <summary>
    /// Asks Audiobookshelf to scan a library for changed folders (`POST /api/libraries/{id}/scan`). It needs an admin
    /// token. Audiobookshelf answers at once and scans in the background, so how the scan goes isn't known here.
    /// </summary>
    public async Task ScanLibraryAsync(string libraryId, CancellationToken cancellationToken = default)
    {
        using var response = await _httpClient.PostAsync(BuildUrl($"/api/libraries/{Uri.EscapeDataString(libraryId)}/scan"), null, cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    public async Task DeleteItemAsync(string itemId, CancellationToken cancellationToken = default)
    {
        using var response = await _httpClient.DeleteAsync(BuildUrl($"/api/items/{Uri.EscapeDataString(itemId)}"), cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    private AbsMetadata ToAbsMetadata(TorrentMetadata metadata, LookedUpDetails lookedUp)
    {
        var (title, subtitle) = LibraryMetadataJsonBuilder.SplitTitle(metadata.Title);

        return new AbsMetadata
        {
            Title = title,
            Subtitle = subtitle,
            Authors = metadata.Authors.Select(name => new AbsAuthorName(name)).ToList(),
            Narrators = metadata.Narrators,
            Series = metadata.Series
                .Select(series => new AbsSeries { Name = series.Name, Sequence = LibraryMetadataJsonBuilder.FormatSequence(series) })
                .ToList(),
            Description = lookedUp.Description ?? metadata.Description,
            PublishedYear = LibraryMetadataJsonBuilder.PublishedYearText(lookedUp.PublishedYear),
            Isbn = metadata.Isbn,
            Asin = metadata.Asin,
            Genres = LibraryMetadataJsonBuilder.BuildGenres(metadata, _options.MamGenreNames, lookedUp.Genres),
            Language = LanguageNameResolver.DisplayName(metadata.Language),
            Explicit = metadata.Flags.HasFlag(BookFlags.Explicit),
            Abridged = metadata.Flags.HasFlag(BookFlags.Abridged),
        };
    }

    /// <summary>A collection, with its books in its order; null when Audiobookshelf has none by that id (deleted there).</summary>
    public async Task<AbsCollectionInfo?> GetCollectionAsync(string collectionId, CancellationToken cancellationToken = default)
    {
        using var response = await _httpClient.GetAsync(BuildUrl($"/api/collections/{Uri.EscapeDataString(collectionId)}"), cancellationToken);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }

        return await ReadCollectionAsync(response, cancellationToken);
    }

    /// <summary>
    /// Makes a collection in a library with these books (item ids of that library), in this order. Audiobookshelf makes
    /// no empty collection, so <paramref name="bookIds"/> must hold one at least.
    /// </summary>
    public async Task<AbsCollectionInfo> CreateCollectionAsync(
        string libraryId, string name, IReadOnlyList<string> bookIds, CancellationToken cancellationToken = default)
    {
        using var response = await _httpClient.PostAsync(
            BuildUrl("/api/collections"), JsonContent.Create(new { libraryId, name, books = bookIds }), cancellationToken);
        return await ReadCollectionAsync(response, cancellationToken);
    }

    /// <summary>Adds books to a collection, after those in it; ones in it already, or of another library, are skipped by Audiobookshelf.</summary>
    public async Task<AbsCollectionInfo> AddToCollectionAsync(string collectionId, IReadOnlyList<string> bookIds, CancellationToken cancellationToken = default)
    {
        using var response = await _httpClient.PostAsync(
            BuildUrl($"/api/collections/{Uri.EscapeDataString(collectionId)}/batch/add"), JsonContent.Create(new { books = bookIds }), cancellationToken);
        return await ReadCollectionAsync(response, cancellationToken);
    }

    /// <summary>Takes books out of a collection.</summary>
    public async Task<AbsCollectionInfo> RemoveFromCollectionAsync(string collectionId, IReadOnlyList<string> bookIds, CancellationToken cancellationToken = default)
    {
        using var response = await _httpClient.PostAsync(
            BuildUrl($"/api/collections/{Uri.EscapeDataString(collectionId)}/batch/remove"), JsonContent.Create(new { books = bookIds }), cancellationToken);
        return await ReadCollectionAsync(response, cancellationToken);
    }

    /// <summary>
    /// Renames a collection and puts its books in this order. Audiobookshelf only orders the books it has with
    /// <paramref name="bookIds"/>: it neither adds nor takes out any.
    /// </summary>
    public async Task<AbsCollectionInfo> UpdateCollectionAsync(
        string collectionId, string name, IReadOnlyList<string> bookIds, CancellationToken cancellationToken = default)
    {
        using var response = await _httpClient.PatchAsync(
            BuildUrl($"/api/collections/{Uri.EscapeDataString(collectionId)}"), JsonContent.Create(new { name, books = bookIds }), cancellationToken);
        return await ReadCollectionAsync(response, cancellationToken);
    }

    /// <summary>Deletes a collection; one Audiobookshelf no longer has is gone already.</summary>
    public async Task DeleteCollectionAsync(string collectionId, CancellationToken cancellationToken = default)
    {
        using var response = await _httpClient.DeleteAsync(BuildUrl($"/api/collections/{Uri.EscapeDataString(collectionId)}"), cancellationToken);
        if (response.StatusCode != System.Net.HttpStatusCode.NotFound)
        {
            response.EnsureSuccessStatusCode();
        }
    }

    private static async Task<AbsCollectionInfo> ReadCollectionAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        response.EnsureSuccessStatusCode();
        var collection = await response.Content.ReadFromJsonAsync<AbsCollectionResponse>(cancellationToken: cancellationToken)
            ?? throw new HttpRequestException("Audiobookshelf answered with no collection.");
        return new AbsCollectionInfo(collection.Id, collection.LibraryId, collection.Name, collection.Books.Select(book => book.Id).ToList());
    }

    private string BuildUrl(string path) => $"{_options.BaseUrl.TrimEnd('/')}{path}";
}
