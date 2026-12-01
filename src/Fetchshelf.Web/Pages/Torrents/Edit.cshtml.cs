using Fetchshelf.Core.Metadata;
using Fetchshelf.Core.Organizer;
using Fetchshelf.Data;
using Fetchshelf.Data.Configuration;
using Fetchshelf.Data.Entities;
using Fetchshelf.Data.Organizer;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Fetchshelf.Web.Pages.Torrents;

public class EditModel(FetchshelfDbContext dbContext, LinkRunner linkRunner, FetchshelfSettings settings) : PageModel
{
    public string Id { get; private set; } = string.Empty;

    [BindProperty]
    public EditInputModel Input { get; set; } = new();

    public IEnumerable<Language> Languages => Enum.GetValues<Language>();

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
        var original = await OriginalMetadataAsync(id);
        await linkRunner.SetManualMetadataAsync(id, Input.ToMetadata(original), original);

        return RedirectToPage("/Torrents/Detail", new { id });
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
