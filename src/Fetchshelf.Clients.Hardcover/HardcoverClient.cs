using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Fetchshelf.Clients.Hardcover;

/// <summary>
/// Typed client for Hardcover's GraphQL API. It only reads: the token's user, the books with a reading status,
/// the books on one of the user's lists or another user's list, and the authors and series the user follows. Variables travel in the request body, never inside the query text.
/// </summary>
public sealed class HardcoverClient
{
    /// <summary>Books per request; a long shelf is read a page at a time.</summary>
    public const int PageSize = 100;

    /// <summary>The longest <c>Retry-After</c> worth waiting for before giving up on a rate-limited request.</summary>
    private static readonly TimeSpan MaxRetryAfter = TimeSpan.FromMinutes(2);

    /// <summary>
    /// The waits before asking again after a failure that tends to pass: no connection (a name that didn't resolve, a
    /// refused or dropped connection, no answer in time) or a 502, 503 or 504. Two more tries, then the error stands.
    /// </summary>
    public static readonly IReadOnlyList<TimeSpan> TransientRetryDelays = [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(20)];

    private const string EditionIdentifiers = "isbn_10 isbn_13 asin";

    // The editions read for their ISBNs and ASINs are the 20 most read ones: that keeps a page of 100 books at 2,000
    // editions, inside Hardcover's 5,000 rows per query. The default editions are read as well, in case they aren't among them.
    private const string BookFields = $$"""
        id
        title
        slug
        contributions { contribution author { name } }
        book_series { position series { name } }
        image { url }
        editions(limit: 20, order_by: {users_count: desc}) { {{EditionIdentifiers}} }
        default_audio_edition { {{EditionIdentifiers}} }
        default_ebook_edition { {{EditionIdentifiers}} }
        default_physical_edition { {{EditionIdentifiers}} }
        """;

    private const string MeQuery = "query Me { me { id username } }";

    private const string FollowedQuery = """
        query Followed($userId: bigint!, $limit: Int!, $offset: Int!) {
          follows(
            where: {user_id: {_eq: $userId}, followable_type: {_in: ["Author", "Series"]}}
            order_by: {id: asc}
            limit: $limit
            offset: $offset
          ) {
            followable_type
            author { id name }
            series { id name }
          }
        }
        """;

    private const string BooksWithStatusQuery = $$$"""
        query BooksWithStatus($userId: Int!, $statusId: Int!, $limit: Int!, $offset: Int!) {
          user_books(
            where: {user_id: {_eq: $userId}, status_id: {_eq: $statusId}}
            order_by: {id: asc}
            limit: $limit
            offset: $offset
          ) {
            book { {{{BookFields}}} }
          }
        }
        """;

    private const string ListBooksQuery = $$$"""
        query ListBooks($userId: Int!, $slug: String!, $limit: Int!, $offset: Int!) {
          lists(where: {user_id: {_eq: $userId}, slug: {_eq: $slug}}) {
            id
            name
            list_books(order_by: {id: asc}, limit: $limit, offset: $offset) {
              book { {{{BookFields}}} }
            }
          }
        }
        """;

    // Another user's list, by their username, which Hardcover compares ignoring case (citext).
    private const string OwnersListBooksQuery = $$$"""
        query OwnersListBooks($owner: citext!, $slug: String!, $limit: Int!, $offset: Int!) {
          lists(where: {user: {username: {_eq: $owner}}, slug: {_eq: $slug}}) {
            id
            name
            list_books(order_by: {id: asc}, limit: $limit, offset: $offset) {
              book { {{{BookFields}}} }
            }
          }
        }
        """;

    private const string EditionCoverQuery = """
        query EditionCover($where: editions_bool_exp!) {
          editions(where: $where, limit: 5) { image { url } book { image { url } } }
        }
        """;

    /// <summary>How many of a book's genres a lookup keeps, the most used first.</summary>
    public const int LookupGenres = 5;

    private const string EditionLookupQuery = """
        query EditionLookup($where: editions_bool_exp!) {
          editions(where: $where, limit: 5) {
            pages isbn_13 isbn_10 asin
            book {
              id title slug release_year description compilation pages cached_tags
              contributions { contribution author { name } }
              book_series { position details featured series { id name } }
            }
          }
        }
        """;

    private const string SearchBooksQuery = """
        query SearchBooks($query: String!, $perPage: Int!) {
          search(query: $query, query_type: "Book", per_page: $perPage, page: 1) { results }
        }
        """;

    private readonly HttpClient _httpClient;
    private readonly HardcoverClientOptions _options;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    public HardcoverClient(HttpClient httpClient, HardcoverClientOptions options, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _httpClient = httpClient;
        _options = options;
        _delay = delay ?? ((wait, ct) => Task.Delay(wait, ct));
        _httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", StripBearer(options.Token));
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd(options.UserAgent);
    }

    /// <summary>The user the token belongs to. Also the cheapest way to check that the token works.</summary>
    public async Task<HardcoverUser> GetMeAsync(CancellationToken cancellationToken = default)
    {
        var data = await QueryAsync(MeQuery, new { }, cancellationToken);
        var me = data.GetProperty("me");
        // Hardcover answers with a list holding the one user; accept a single object as well.
        var user = me.ValueKind == JsonValueKind.Array
            ? me.EnumerateArray().Cast<JsonElement?>().FirstOrDefault()
            : me;
        if (user is not { ValueKind: JsonValueKind.Object } found)
        {
            throw new HardcoverException("Hardcover did not say which user the token belongs to.");
        }

        return new HardcoverUser(found.GetProperty("id").GetInt64(), found.GetProperty("username").GetString() ?? string.Empty);
    }

    /// <summary>
    /// The authors and series the user follows on Hardcover, in the order they were followed. A follow of one deleted
    /// on Hardcover (no author or series to it) is left out.
    /// </summary>
    public async Task<IReadOnlyList<HardcoverFollow>> GetFollowedAsync(long userId, CancellationToken cancellationToken = default)
    {
        var follows = new List<HardcoverFollow>();
        for (var offset = 0; ; offset += PageSize)
        {
            var data = await QueryAsync(FollowedQuery, new { userId, limit = PageSize, offset }, cancellationToken);
            var rows = 0;
            foreach (var row in data.GetProperty("follows").EnumerateArray())
            {
                rows++;
                var (kind, property) = row.GetProperty("followable_type").GetString() switch
                {
                    "Author" => (HardcoverFollowKind.Author, "author"),
                    "Series" => (HardcoverFollowKind.Series, "series"),
                    _ => ((HardcoverFollowKind?)null, string.Empty),
                };
                if (kind is { } found
                    && row.TryGetProperty(property, out var followed) && followed.ValueKind == JsonValueKind.Object
                    && followed.TryGetProperty("name", out var name) && name.GetString() is { Length: > 0 } text)
                {
                    follows.Add(new HardcoverFollow(found, followed.GetProperty("id").GetInt64(), text.Trim()));
                }
            }

            if (rows < PageSize)
            {
                return follows;
            }
        }
    }

    /// <summary>Every book the user has given this reading status, oldest first.</summary>
    public async Task<IReadOnlyList<HardcoverBook>> GetBooksWithStatusAsync(
        long userId, HardcoverReadingStatus status, CancellationToken cancellationToken = default)
    {
        var books = new List<HardcoverBook>();
        for (var offset = 0; ; offset += PageSize)
        {
            var data = await QueryAsync(
                BooksWithStatusQuery, new { userId, statusId = (int)status, limit = PageSize, offset }, cancellationToken);
            var page = ReadBooks(data.GetProperty("user_books"));
            books.AddRange(page.Books);
            if (page.Rows < PageSize)
            {
                return books;
            }
        }
    }

    /// <summary>Every book on the user's list with this slug, in the order they were added.</summary>
    /// <exception cref="HardcoverException">The user has no list with this slug.</exception>
    public async Task<IReadOnlyList<HardcoverBook>> GetListBooksAsync(
        long userId, string slug, CancellationToken cancellationToken = default)
    {
        return await ReadListAsync(
            offset => QueryAsync(ListBooksQuery, new { userId, slug, limit = PageSize, offset }, cancellationToken),
            $"You have no Hardcover list with the slug '{slug}'.");
    }

    /// <summary>Every book on the list with this slug of the Hardcover user <paramref name="owner"/>, in the order they were added.</summary>
    /// <exception cref="HardcoverException">The user has no list with this slug that the token can read.</exception>
    public async Task<IReadOnlyList<HardcoverBook>> GetListBooksAsync(
        string owner, string slug, CancellationToken cancellationToken = default)
    {
        return await ReadListAsync(
            offset => QueryAsync(OwnersListBooksQuery, new { owner, slug, limit = PageSize, offset }, cancellationToken),
            $"Hardcover has no list '{slug}' of the user @{owner} that can be read: check the name and the slug, and that the list is public.");
    }

    private static async Task<IReadOnlyList<HardcoverBook>> ReadListAsync(Func<int, Task<JsonElement>> query, string notFound)
    {
        var books = new List<HardcoverBook>();
        for (var offset = 0; ; offset += PageSize)
        {
            var data = await query(offset);
            var list = data.GetProperty("lists").EnumerateArray().Cast<JsonElement?>().FirstOrDefault()
                ?? throw new HardcoverException(notFound);
            var page = ReadBooks(list.GetProperty("list_books"));
            books.AddRange(page.Books);
            if (page.Rows < PageSize)
            {
                return books;
            }
        }
    }

    /// <summary>
    /// The cover address of the first edition with one of these identifiers (the edition's own image, else its book's), or
    /// null when Hardcover has no such edition or no image. At least one identifier must be given.
    /// </summary>
    public async Task<string?> GetEditionCoverAsync(string? isbn13, string? isbn10, string? asin, CancellationToken cancellationToken = default)
    {
        var data = await QueryAsync(EditionCoverQuery, new { where = IdentifierCondition(isbn13, isbn10, asin) }, cancellationToken);
        return Array(data, "editions")
            .Select(edition => ImageUrl(edition) ?? (edition.TryGetProperty("book", out var book) ? ImageUrl(book) : null))
            .FirstOrDefault(url => url is not null);
    }

    /// <summary>
    /// The book of the first edition with one of these identifiers, for a book lookup, with that edition's pages and ISBN;
    /// null when Hardcover has no such edition. At least one identifier must be given. Throws
    /// <see cref="HardcoverException"/> for an answer without the book's id or title, as Hardcover's API may change.
    /// </summary>
    public async Task<HardcoverLookup?> LookUpEditionAsync(string? isbn13, string? isbn10, string? asin, CancellationToken cancellationToken = default)
    {
        var data = await QueryAsync(EditionLookupQuery, new { where = IdentifierCondition(isbn13, isbn10, asin) }, cancellationToken);
        foreach (var edition in Array(data, "editions"))
        {
            if (!edition.TryGetProperty("book", out var book) || book.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            if (Number(book, "id") is not { } id || StringOrNull(book, "title") is not { } title)
            {
                throw new HardcoverException("Hardcover's answer to a book lookup lacked the book's id or title.");
            }

            return new HardcoverLookup
            {
                Id = (long)id,
                Title = title,
                Slug = StringOrNull(book, "slug"),
                Authors = Array(book, "contributions")
                    .Where(c => StringOrNull(c, "contribution") is null or "Author")
                    .Select(c => c.TryGetProperty("author", out var author) ? StringOrNull(author, "name") : null)
                    .OfType<string>()
                    .Where(name => name.Length > 0)
                    .Distinct(StringComparer.Ordinal)
                    .ToList(),
                ReleaseYear = Year(Number(book, "release_year")),
                Description = Text(StringOrNull(book, "description")),
                Compilation = book.TryGetProperty("compilation", out var compilation) && compilation.ValueKind is JsonValueKind.True or JsonValueKind.False
                    ? compilation.GetBoolean()
                    : null,
                Series = ReadBookSeries(book),
                Genres = ReadCachedGenres(book),
                Pages = Positive(Number(edition, "pages")) ?? Positive(Number(book, "pages")),
                Isbn = StringOrNull(edition, "isbn_13") ?? StringOrNull(edition, "isbn_10"),
            };
        }

        return null;
    }

    /// <summary>The book's featured series, or its first when none is featured; series without a name are left out.</summary>
    private static List<HardcoverLookupSeries> ReadBookSeries(JsonElement book)
    {
        var rows = Array(book, "book_series")
            .Select(row => (Row: row, Name: row.TryGetProperty("series", out var series) ? StringOrNull(series, "name") : null))
            .Where(row => !string.IsNullOrWhiteSpace(row.Name))
            .ToList();
        var featured = rows.Where(row => row.Row.TryGetProperty("featured", out var f) && f.ValueKind == JsonValueKind.True).ToList();
        return (featured.Count > 0 ? featured : rows.Take(1))
            .Select(row => new HardcoverLookupSeries(row.Name!.Trim(), Number(row.Row, "position"), Text(StringOrNull(row.Row, "details"))))
            .ToList();
    }

    /// <summary>
    /// The book's genres from <c>cached_tags</c>, a JSON object of tag lists by category, each most used first: only its
    /// <c>Genre</c> list is read, as <c>Mood</c> and <c>Tag</c> are readers' impressions. The object may come as a string.
    /// </summary>
    private static List<string> ReadCachedGenres(JsonElement book)
    {
        if (!book.TryGetProperty("cached_tags", out var tags))
        {
            return [];
        }

        if (tags.ValueKind == JsonValueKind.String)
        {
            try
            {
                using var parsed = JsonDocument.Parse(tags.GetString()!);
                return ReadGenreList(parsed.RootElement);
            }
            catch (JsonException)
            {
                return [];
            }
        }

        return ReadGenreList(tags);
    }

    private static List<string> ReadGenreList(JsonElement tags) =>
        tags.ValueKind == JsonValueKind.Object
            ? Array(tags, "Genre")
                .Select(tag => (Name: StringOrNull(tag, "tag"), Count: Number(tag, "count") ?? 0))
                .Where(tag => !string.IsNullOrWhiteSpace(tag.Name))
                .OrderByDescending(tag => tag.Count)
                .Select(tag => tag.Name!.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(LookupGenres)
                .ToList()
            : [];

    private static Dictionary<string, object> IdentifierCondition(string? isbn13, string? isbn10, string? asin)
    {
        var conditions = new List<object>();
        foreach (var (field, value) in new[] { ("isbn_13", isbn13), ("isbn_10", isbn10), ("asin", asin) })
        {
            if (value is not null)
            {
                conditions.Add(new Dictionary<string, object> { [field] = new Dictionary<string, string> { ["_eq"] = value } });
            }
        }

        return conditions.Count == 0
            ? throw new ArgumentException("No identifier to look an edition up by.")
            : new Dictionary<string, object> { ["_or"] = conditions };
    }

    /// <summary>
    /// A search hit as a lookup result, from the fields the search returns with each hit; null without its book id.
    /// Its first featured series' position and details, and whether it is a collection, are read when there.
    /// </summary>
    private static HardcoverLookup? ReadSearchLookup(JsonElement document, string title, IReadOnlyList<string> authors)
    {
        if ((Number(document, "id") ?? (long.TryParse(StringOrNull(document, "id"), System.Globalization.NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) ? parsed : null)) is not { } id)
        {
            return null;
        }

        List<HardcoverLookupSeries> series = [];
        bool? collection = null;
        if (document.TryGetProperty("featured_series", out var featured) && featured.ValueKind == JsonValueKind.Object)
        {
            var name = featured.TryGetProperty("series", out var inner) && inner.ValueKind == JsonValueKind.Object ? StringOrNull(inner, "name") : StringOrNull(featured, "name");
            name ??= Array(document, "series_names").Where(n => n.ValueKind == JsonValueKind.String).Select(n => n.GetString()).FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(name))
            {
                series.Add(new HardcoverLookupSeries(name.Trim(), Number(featured, "position"), Text(StringOrNull(featured, "details"))));
            }

            if (featured.TryGetProperty("collection", out var isCollection) && isCollection.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                collection = isCollection.GetBoolean();
            }
        }

        if (document.TryGetProperty("compilation", out var compilation) && compilation.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            collection = compilation.GetBoolean() || collection == true;
        }

        var isbns = Array(document, "isbns").Where(i => i.ValueKind == JsonValueKind.String).Select(i => i.GetString()!.Trim()).ToList();
        return new HardcoverLookup
        {
            Id = (long)id,
            Title = title,
            Slug = StringOrNull(document, "slug"),
            Authors = authors,
            ReleaseYear = Year(Number(document, "release_year")),
            Description = Text(StringOrNull(document, "description")),
            Compilation = collection,
            Series = series,
            Genres = Array(document, "genres").Where(g => g.ValueKind == JsonValueKind.String).Select(g => g.GetString()!.Trim())
                .Where(g => g.Length > 0).Take(LookupGenres).ToList(),
            Pages = Positive(Number(document, "pages")),
            Isbn = isbns.FirstOrDefault(i => i.Length == 13) ?? isbns.FirstOrDefault(i => i.Length == 10),
        };
    }

    private static double? Number(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDouble() : null;

    private static int? Year(double? value) => value is >= 1 and <= 9999 ? (int)value : null;

    private static int? Positive(double? value) => value is > 0 and < int.MaxValue ? (int)value : null;

    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>Hardcover's search for books, in its order: each hit's title, authors and cover address.</summary>
    public async Task<IReadOnlyList<HardcoverSearchHit>> SearchBooksAsync(string query, int perPage = 10, CancellationToken cancellationToken = default)
    {
        var data = await QueryAsync(SearchBooksQuery, new { query, perPage }, cancellationToken);
        if (!data.TryGetProperty("search", out var search) || !search.TryGetProperty("results", out var results)
            || results.ValueKind != JsonValueKind.Object)
        {
            return [];
        }

        return Array(results, "hits")
            .Select(hit => hit.TryGetProperty("document", out var document) ? document : default)
            .Where(document => document.ValueKind == JsonValueKind.Object)
            .Select(document =>
            {
                var title = StringOrNull(document, "title") ?? string.Empty;
                var authors = Array(document, "author_names").Where(name => name.ValueKind == JsonValueKind.String).Select(name => name.GetString()!).ToList();
                return new HardcoverSearchHit(title, authors, ImageUrl(document)) { Lookup = ReadSearchLookup(document, title, authors) };
            })
            .ToList();
    }

    private static string? ImageUrl(JsonElement element) =>
        element.TryGetProperty("image", out var image) && image.ValueKind == JsonValueKind.Object ? StringOrNull(image, "url") : null;

    private static (List<HardcoverBook> Books, int Rows) ReadBooks(JsonElement rows)
    {
        var books = new List<HardcoverBook>();
        var count = 0;
        foreach (var row in rows.EnumerateArray())
        {
            count++;
            if (row.TryGetProperty("book", out var book) && book.ValueKind == JsonValueKind.Object)
            {
                books.Add(ReadBook(book));
            }
        }

        return (books, count);
    }

    private static HardcoverBook ReadBook(JsonElement book) => new()
    {
        Id = book.GetProperty("id").GetInt64(),
        Title = StringOrNull(book, "title") ?? string.Empty,
        Slug = StringOrNull(book, "slug"),
        Authors = Array(book, "contributions")
            // A contribution without a role is the author's own; others are "Narrator", "Illustrator" and so on.
            .Where(c => StringOrNull(c, "contribution") is null or "Author")
            .Select(c => c.TryGetProperty("author", out var author) ? StringOrNull(author, "name") : null)
            .OfType<string>()
            .Where(name => name.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToList(),
        Series = Array(book, "book_series")
            .Select(s => (Name: s.TryGetProperty("series", out var series) ? StringOrNull(series, "name") : null, Entry: s))
            .Where(s => !string.IsNullOrEmpty(s.Name))
            .Select(s => new HardcoverSeriesEntry(
                s.Name!,
                s.Entry.TryGetProperty("position", out var position) && position.ValueKind == JsonValueKind.Number ? position.GetDouble() : null))
            .ToList(),
        CoverUrl = book.TryGetProperty("image", out var image) && image.ValueKind == JsonValueKind.Object ? StringOrNull(image, "url") : null,
        Identifiers = Array(book, "editions")
            .Concat(new[] { "default_audio_edition", "default_ebook_edition", "default_physical_edition" }
                .Select(name => book.TryGetProperty(name, out var edition) ? edition : default)
                .Where(edition => edition.ValueKind == JsonValueKind.Object))
            .SelectMany(edition => new[] { StringOrNull(edition, "isbn_13"), StringOrNull(edition, "isbn_10"), StringOrNull(edition, "asin") })
            .OfType<string>()
            .Select(value => value.Trim())
            .Where(value => value.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList(),
    };

    private static IEnumerable<JsonElement> Array(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : [];

    private static string? StringOrNull(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>
    /// Runs one query and returns its <c>data</c>, after waiting once for a rate limit to pass, and up to twice for a
    /// failure that tends to pass (<see cref="TransientRetryDelays"/>).
    /// </summary>
    private async Task<JsonElement> QueryAsync(string query, object variables, CancellationToken cancellationToken)
    {
        var rateLimitWaited = false;
        for (var retries = 0; ; retries++)
        {
            var canRetry = retries < TransientRetryDelays.Count;
            HttpResponseMessage response;
            try
            {
                response = await _httpClient.PostAsJsonAsync(_options.Endpoint, new { query, variables }, cancellationToken);
            }
            catch (Exception ex) when (canRetry && IsConnectionFailure(ex, cancellationToken))
            {
                await _delay(TransientRetryDelays[retries], cancellationToken);
                continue;
            }

            using (response)
            {
                var body = await response.Content.ReadAsStringAsync(cancellationToken);

                if (response.StatusCode == HttpStatusCode.TooManyRequests && !rateLimitWaited)
                {
                    var wait = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(60);
                    if (wait <= MaxRetryAfter)
                    {
                        rateLimitWaited = true;
                        retries--; // a rate limit isn't a failure: it doesn't use up a retry
                        await _delay(wait, cancellationToken);
                        continue;
                    }
                }

                if (canRetry && response.StatusCode is HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout)
                {
                    await _delay(TransientRetryDelays[retries], cancellationToken);
                    continue;
                }

                ThrowForStatus(response, body);
                return ReadData(body);
            }
        }
    }

    /// <summary>
    /// Whether the request got no answer: a network failure, or the client's timeout (a cancellation that wasn't asked
    /// for).
    /// </summary>
    private static bool IsConnectionFailure(Exception ex, CancellationToken cancellationToken) =>
        ex is HttpRequestException { StatusCode: null } || (ex is TaskCanceledException && !cancellationToken.IsCancellationRequested);

    private static void ThrowForStatus(HttpResponseMessage response, string body)
    {
        switch (response.StatusCode)
        {
            case HttpStatusCode.OK:
                return;
            case HttpStatusCode.Unauthorized:
                throw new HardcoverAuthenticationException(
                    "Hardcover rejected the token: it is wrong or has expired. Create a new one in Hardcover's account settings.");
            case HttpStatusCode.Forbidden:
                var scope = ReadErrorField(body, "scope");
                throw new HardcoverAuthenticationException(scope is null
                    ? $"Hardcover refused the request: {ReadErrorField(body, "error_description") ?? ReadErrorField(body, "message") ?? ReadErrorField(body, "error") ?? "no reason given"}."
                    : $"The Hardcover token lacks the {scope} permission. Create a token that has it.");
            case HttpStatusCode.TooManyRequests:
                throw new HardcoverException("Hardcover's rate limit is used up; try again later.");
            default:
                throw new HardcoverException(
                    $"Hardcover answered {(int)response.StatusCode} {response.ReasonPhrase}{(ReadErrorField(body, "error") is { } error ? $": {error}" : string.Empty)}.");
        }
    }

    private static JsonElement ReadData(string body)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(body);
        }
        catch (JsonException ex)
        {
            throw new HardcoverException("Hardcover's answer was not valid JSON.", ex);
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array && errors.GetArrayLength() > 0)
            {
                var messages = errors.EnumerateArray()
                    .Select(e => e.ValueKind == JsonValueKind.Object ? StringOrNull(e, "message") : e.ValueKind == JsonValueKind.String ? e.GetString() : null)
                    .OfType<string>();
                throw new HardcoverException($"Hardcover refused the query: {string.Join("; ", messages)}");
            }

            if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
            {
                throw new HardcoverException("Hardcover's answer had no data.");
            }

            return data.Clone();
        }
    }

    private static string? ReadErrorField(string body, string name)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            return document.RootElement.ValueKind == JsonValueKind.Object ? StringOrNull(document.RootElement, name) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string StripBearer(string token)
    {
        var trimmed = token.Trim();
        return trimmed.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? trimmed["Bearer ".Length..].Trim() : trimmed;
    }

    /// <summary>For log lines: the reading status as Hardcover's website names it.</summary>
    public static string Describe(HardcoverReadingStatus status) => status switch
    {
        HardcoverReadingStatus.WantToRead => "Want to Read",
        HardcoverReadingStatus.CurrentlyReading => "Currently Reading",
        HardcoverReadingStatus.Read => "Read",
        HardcoverReadingStatus.Paused => "Paused",
        HardcoverReadingStatus.DidNotFinish => "Did Not Finish",
        _ => ((int)status).ToString(CultureInfo.InvariantCulture),
    };
}
