using Fetchshelf.Clients.Abs;
using Fetchshelf.Core.Organizer;
using Fetchshelf.Data.Configuration;
using Fetchshelf.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Fetchshelf.Data.Organizer;

/// <summary>
/// What one matcher run did: books matched to an Audiobookshelf item, books Audiobookshelf does not show
/// yet (it may not have scanned them), books that cannot be matched or whose lookup failed, and matched books let go
/// as `[audiobookshelf] media_type` leaves their media type out.
/// </summary>
public sealed record AbsMatchSummary(int Matched, int NotFoundYet, int Failed, int LeftOut = 0);

/// <summary>The settings the Audiobookshelf job matches by.</summary>
/// <param name="FetchshelfToAbsPaths">
/// `[audiobookshelf] path_mapping` turned around: a path prefix as Fetchshelf sees it to the same place as
/// Audiobookshelf sees it.
/// </param>
/// <param name="MediaTypes">
/// `[audiobookshelf] media_type`: the media types (<c>Torrents.MediaType</c> names) kept in step with Audiobookshelf;
/// null for every type.
/// </param>
public sealed record AbsMatcherOptions(IReadOnlyDictionary<string, string> FetchshelfToAbsPaths, IReadOnlySet<string>? MediaTypes = null);

/// <summary>
/// Matches linked torrents to their Audiobookshelf library item. Distinct from the
/// metadata-push hooks in <see cref="LinkRunner"/>, which act only once a torrent already has a
/// stored id. Books in a library with <c>layout = "series"</c> are left out: Audiobookshelf takes a folder for one item,
/// and every book of a series shares one, and so are books of a media type `[audiobookshelf] media_type` leaves out. A
/// book of such a type matched before is let go: its id is forgotten, so its item is neither updated nor deleted.
/// </summary>
public sealed class AbsMatcher(
    FetchshelfDbContext dbContext,
    AbsClient absClient,
    ILogger<AbsMatcher>? logger = null,
    AbsMatcherOptions? options = null,
    IReadOnlyList<Library>? libraries = null)
{
    private readonly IReadOnlyDictionary<string, string> _fetchshelfToAbsPaths = options?.FetchshelfToAbsPaths ?? new Dictionary<string, string>();
    private readonly IReadOnlySet<string>? _mediaTypes = options?.MediaTypes;
    private readonly ILogger<AbsMatcher> _logger = logger ?? NullLogger<AbsMatcher>.Instance;

    public async Task<AbsMatchSummary> RunAsync(CancellationToken cancellationToken = default)
    {
        var leftOut = await LetGoOfLeftOutMediaTypesAsync(cancellationToken);
        var candidates = (await dbContext.Torrents
            .Where(t => t.LibraryPath != null && t.AbsId == null)
            .ToListAsync(cancellationToken))
            .Where(t => !InSeriesLibrary(t.LibraryPath!) && Kept(t))
            .ToList();
        var erroredKeys = await ErrorLog.KeysAsync(dbContext, ErrorStage.Audiobookshelf, cancellationToken);
        await ClearErrorsOfBooksNoLongerMatchedAsync(erroredKeys, candidates, cancellationToken);

        if (candidates.Count == 0)
        {
            _logger.LogInformation("No linked books are waiting to be matched in Audiobookshelf");
            return new AbsMatchSummary(0, 0, 0, leftOut);
        }

        IReadOnlyList<AbsLibrary>? libraries = null;
        var (matched, notFoundYet, failed) = (0, 0, 0);

        // A book's error row says why it couldn't be matched, until a run matches it or finds it not scanned yet.
        async Task FailAsync(TorrentEntity torrent, string error)
        {
            failed++;
            await ErrorLog.RecordAsync(dbContext, ErrorStage.Audiobookshelf, torrent.Id, torrent.Title, error, cancellationToken: CancellationToken.None);
        }

        async Task ClearAsync(TorrentEntity torrent)
        {
            if (erroredKeys.Remove(torrent.Id))
            {
                await ErrorLog.ClearAsync(dbContext, ErrorStage.Audiobookshelf, torrent.Id, CancellationToken.None);
            }
        }

        try
        {
            foreach (var torrent in candidates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var metadata = TorrentMetadataSerializer.Deserialize(torrent.MetadataJson);
                var firstAuthor = metadata.Authors.FirstOrDefault();
                if (firstAuthor is null)
                {
                    _logger.LogError("Cannot match {Title} in Audiobookshelf: it has no author to search for", torrent.Title);
                    await FailAsync(torrent, "It has no author to search Audiobookshelf for.");
                    continue;
                }

                // Fetched once, and only when some book needs it; failing to reach Audiobookshelf ends the run.
                libraries ??= await ListLibrariesAsync(cancellationToken);

                var absPath = PathMapper.Translate(_fetchshelfToAbsPaths, torrent.LibraryPath!);
                var candidateLibraries = libraries.Where(library => library.Folders.Any(folder => PathPrefix.IsSameOrUnder(absPath, folder.FullPath))).ToList();
                if (candidateLibraries.Count == 0)
                {
                    _logger.LogError(
                        "Cannot match {Title} in Audiobookshelf: no Audiobookshelf library has a folder containing {AbsPath}. "
                        + "Audiobookshelf must see the library at the same path as Fetchshelf, or [audiobookshelf.path_mapping] must map "
                        + "Audiobookshelf's path to Fetchshelf's",
                        torrent.Title, absPath);
                    await FailAsync(
                        torrent,
                        $"No Audiobookshelf library has a folder containing {absPath}. Audiobookshelf must see the library at the same "
                        + "path as Fetchshelf, or [audiobookshelf] path_mapping must map its path to Fetchshelf's.");
                    continue;
                }

                string? matchedId;
                try
                {
                    matchedId = await FindMatchAsync(candidateLibraries, absPath, firstAuthor, cancellationToken);
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                {
                    _logger.LogError("Could not match {Title} in Audiobookshelf: {Error}", torrent.Title, ex.Message);
                    await FailAsync(torrent, ex.Message);
                    continue;
                }

                if (matchedId is null)
                {
                    _logger.LogWarning(
                        "{Title} is not in Audiobookshelf yet at {AbsPath}; trying again next run. "
                        + "If this persists, check that Audiobookshelf has scanned the library",
                        torrent.Title, absPath);
                    notFoundYet++;
                    await ClearAsync(torrent); // not a failure: Audiobookshelf hasn't scanned it yet
                    continue;
                }

                torrent.AbsId = matchedId;
                matched++;
                await ClearAsync(torrent);
                _logger.LogInformation("Matched {Title} to Audiobookshelf item {AbsId}", torrent.Title, matchedId);
            }

            // Every book was gone through: what was matched is saved even if the run was cancelled meanwhile.
            await dbContext.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            // The matches found before the run was cancelled, or stopped by an error, are kept if they can be. If even
            // that fails, the error that stopped the run is the one reported.
            try
            {
                await dbContext.SaveChangesAsync(CancellationToken.None);
            }
            catch (Exception saveException)
            {
                _logger.LogWarning(
                    "Could not keep the Audiobookshelf matches found before the run stopped ({Reason}): {Error}",
                    ex.Message, saveException.Message);
            }

            throw;
        }

        return new AbsMatchSummary(matched, notFoundYet, failed, leftOut);
    }

    /// <summary>Whether `media_type` keeps the book's media type in step with Audiobookshelf.</summary>
    private bool Kept(TorrentEntity torrent) => _mediaTypes is null || (torrent.MediaType is { } type && _mediaTypes.Contains(type));

    /// <summary>
    /// Forgets the Audiobookshelf id of the matched books whose media type `media_type` leaves out, such as ebooks matched
    /// before it was set; the items stay in Audiobookshelf as they are.
    /// </summary>
    private async Task<int> LetGoOfLeftOutMediaTypesAsync(CancellationToken cancellationToken)
    {
        if (_mediaTypes is null)
        {
            return 0;
        }

        var kept = _mediaTypes.ToList();
        var leftOut = await dbContext.Torrents
            .Where(t => t.AbsId != null && (t.MediaType == null || !kept.Contains(t.MediaType)))
            .ToListAsync(cancellationToken);
        if (leftOut.Count == 0)
        {
            return 0;
        }

        foreach (var torrent in leftOut)
        {
            _logger.LogInformation(
                "Let go of Audiobookshelf item {AbsId} of {Title}: [audiobookshelf] media_type leaves out {MediaType}",
                torrent.AbsId, torrent.Title, torrent.MediaType ?? "an unknown media type");
            torrent.AbsId = null;
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        return leftOut.Count;
    }

    /// <summary>
    /// The error of a book that is no longer waiting to be matched (unlinked, retired for a better copy, or matched some
    /// other way) would never be cleared by a run, so it is cleared here.
    /// </summary>
    private async Task ClearErrorsOfBooksNoLongerMatchedAsync(HashSet<string> erroredKeys, List<TorrentEntity> candidates, CancellationToken cancellationToken)
    {
        var stale = erroredKeys.Except(candidates.Select(t => t.Id)).ToList();
        if (stale.Count > 0)
        {
            await dbContext.ErroredTorrents.Where(e => e.Stage == ErrorStage.Audiobookshelf && stale.Contains(e.Key)).ExecuteDeleteAsync(cancellationToken);
            erroredKeys.ExceptWith(stale);
        }
    }

    private async Task<IReadOnlyList<AbsLibrary>> ListLibrariesAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await absClient.ListLibrariesAsync(cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogError("Could not list the Audiobookshelf libraries: {Error}", ex.Message);
            throw;
        }
    }

    private async Task<string?> FindMatchAsync(
        IReadOnlyList<AbsLibrary> candidateLibraries, string libraryPath, string firstAuthor, CancellationToken cancellationToken)
    {
        foreach (var library in candidateLibraries)
        {
            var authors = await absClient.SearchLibraryAsync(library.Id, firstAuthor, cancellationToken);
            foreach (var author in authors)
            {
                var items = await absClient.GetAuthorItemsAsync(author.Id, cancellationToken);
                var match = items.FirstOrDefault(item => item.Path == libraryPath);
                if (match is not null)
                {
                    return match.Id;
                }
            }
        }

        return null;
    }

    private bool InSeriesLibrary(string libraryPath) =>
        libraries is not null && LibraryFolders.IndexContaining(libraries, libraryPath) is { } index && libraries[index].IsSeriesLayout;
}
