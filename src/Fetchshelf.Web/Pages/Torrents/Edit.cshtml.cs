using Fetchshelf.Core.Metadata;
using Fetchshelf.Core.Organizer;
using Fetchshelf.Data;
using Fetchshelf.Data.Configuration;
using Fetchshelf.Data.Entities;
using Fetchshelf.Data.Organizer;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;

namespace Fetchshelf.Web.Pages.Torrents;

public class EditModel(FetchshelfDbContext dbContext, LinkRunner linkRunner, FetchshelfSettings settings, TimeProvider timeProvider) : PageModel
{
    public string Id { get; private set; } = string.Empty;

    [BindProperty]
    public EditInputModel Input { get; set; } = new();

    /// <summary>The first published year set by hand; empty lets the book lookups find one.</summary>
    [BindProperty]
    public string? FirstPublished { get; set; }

    /// <summary>The year the book lookups found, shown beside the field.</summary>
    public int? LookedUpYear { get; private set; }

    /// <summary>Why the ISBN wasn't saved.</summary>
    public string? IsbnError { get; private set; }

    /// <summary>Why the year wasn't saved.</summary>
    public string? YearError { get; private set; }

    /// <summary>The latest year that can be entered: next year, for a book announced ahead.</summary>
    public int LatestYear => timeProvider.GetUtcNow().Year + 1;

    /// <summary>The Language field's choices, by the names the pages show.</summary>
    public IEnumerable<SelectListItem> LanguageItems =>
        Enum.GetValues<Language>().Select(language => new SelectListItem(LanguageNameResolver.DisplayName(language), language.ToString()));

    public IEnumerable<LegacyCategory> Categories => Enum.GetValues<LegacyCategory>();

    public IEnumerable<BookFlags> AllFlags => Enum.GetValues<BookFlags>().Where(f => f != BookFlags.None);

    /// <summary>Whether `genres = true`, which offers the main category and genres for editing.</summary>
    public bool GenresOn => settings.Genres;

    /// <summary>Every genre MAM has, by its names, A-Z, plus any the book has that Fetchshelf doesn't know.</summary>
    public IReadOnlyList<GenreCategory> AllGenres =>
        GenreLabels.All.Concat(Input.Genres.Select(id => (GenreCategory)id)).Distinct()
            .OrderBy(GenreLabels.Label, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>The series suggestions from the book's lookup, each offered as a link that fills in the series field.</summary>
    public IReadOnlyList<SeriesSuggestion> Suggestions { get; private set; } = [];

    /// <summary>Where the suggestions come from: Hardcover, as Open Library gives no series.</summary>
    public string? SuggestionSource { get; private set; }

    /// <summary>Whether the book was found by its title and author, the likeliest to be another book.</summary>
    public bool SuggestionsByTitle { get; private set; }

    /// <summary>The suggestion filled in, when one was chosen.</summary>
    public SeriesSuggestion? Used { get; private set; }

    /// <param name="useSeries">A suggestion, by its place in <see cref="Suggestions"/>, to fill in the series field with.</param>
    public async Task OnGetAsync(string id, int? useSeries)
    {
        Id = id;
        if (await OriginalMetadataAsync(id) is { } metadata)
        {
            Input = EditInputModel.From(metadata);
            FirstPublished = (await LoadYearAsync(id))?.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (await dbContext.BookLookups.AsNoTracking().FirstOrDefaultAsync(l => l.TorrentId == id && l.Source != null) is { } lookup)
            {
                Suggestions = SeriesSuggestions.Find(metadata.Series, SeriesSuggestions.Read(lookup.SeriesJson));
                (SuggestionSource, SuggestionsByTitle) = (lookup.Source, lookup.MatchedBy == "title");
            }

            if (useSeries is { } index && index >= 0 && index < Suggestions.Count)
            {
                Used = Suggestions[index];
                Input.Series = string.Join('\n', SeriesSuggestions.Apply(metadata.Series, Used).Select(SeriesParser.FormatLine));
            }
        }
    }

    public async Task<IActionResult> OnPostAsync(string id)
    {
        Id = id;
        int? year = null;
        if (!string.IsNullOrWhiteSpace(FirstPublished))
        {
            if (!int.TryParse(FirstPublished.Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var parsed)
                || PublishedYears.Check(parsed, LatestYear - 1) == PublishedYearCheck.Impossible)
            {
                YearError = $"First published must be a year from 1 to {LatestYear}, or empty.";
                await LoadYearAsync(id);
                return Page();
            }

            year = parsed;
        }

        var original = await OriginalMetadataAsync(id);
        if (Input.IsbnError(original) is { } isbnError)
        {
            IsbnError = isbnError;
            await LoadYearAsync(id);
            return Page();
        }

        var edited = Input.ToMetadata(original);
        var stored = await dbContext.Torrents.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id);
        var yearChanged = stored is not null && stored.EditedPublishedYear != year;
        // A year changed on its own doesn't make MAM's details hand-edited: a refresh still updates them.
        if (!yearChanged || original is null || MetadataDiff.ByHand(original, edited).Count > 0)
        {
            await linkRunner.SetManualMetadataAsync(id, edited, original);
        }

        await linkRunner.SetEditedPublishedYearAsync(id, year);
        return RedirectToPage("/Torrents/Detail", new { id });
    }

    /// <summary>Reads the looked-up year shown beside the field.</summary>
    /// <returns>The year set by hand, if any.</returns>
    private async Task<int?> LoadYearAsync(string id)
    {
        LookedUpYear = (await dbContext.BookLookups.AsNoTracking().FirstOrDefaultAsync(l => l.TorrentId == id))?.PublishedYear;
        return (await dbContext.Torrents.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id))?.EditedPublishedYear;
    }

    /// <summary>
    /// The metadata the form starts from: the torrent's record, or for a torrent without one, what MAM said about
    /// it when the Link job refused it for having no author.
    /// </summary>
    private async Task<TorrentMetadata?> OriginalMetadataAsync(string id)
    {
        if (await dbContext.Torrents.FindAsync(id) is { } entity)
        {
            return TorrentMetadataSerializer.Deserialize(entity.MetadataJson);
        }

        var linkError = await dbContext.ErroredTorrents
            .FirstOrDefaultAsync(e => e.Stage == ErrorStage.Linker && e.Key == id && e.DisplayMetadataJson != null);
        return linkError is null ? null : TorrentMetadataSerializer.Deserialize(linkError.DisplayMetadataJson!);
    }
}
