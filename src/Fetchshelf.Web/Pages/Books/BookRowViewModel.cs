using Fetchshelf.Core.Catalog;
using Fetchshelf.Core.Metadata;
using Fetchshelf.Web.Catalog;

namespace Fetchshelf.Web.Pages.Books;

/// <summary>One book as a row of the Books page's list layout.</summary>
/// <param name="Authors">Every author, in the book's order.</param>
/// <param name="SeriesName">The series shown, which links to its books; null when the book is in none.</param>
/// <param name="SeriesText">"Name #2", or with <c>series</c> given, its number in that series.</param>
/// <param name="Genres">MAM's genre names, shown with `genres = true`.</param>
/// <param name="LibraryName">The book's `[[library]]` name.</param>
/// <param name="SizeBytes">The book's files together.</param>
public sealed record BookRowViewModel(
    string Id,
    string Title,
    IReadOnlyList<string> Authors,
    string? SeriesName,
    string? SeriesText,
    IReadOnlyList<string> Narrators,
    string MediaType,
    IReadOnlyList<string> Formats,
    string Language,
    IReadOnlyList<string> Genres,
    string? LibraryName,
    long SizeBytes,
    DateTimeOffset AddedAt,
    string? CoverHref,
    string Initial,
    int? PublishedYear = null,
    int? Pages = null)
{
    /// <summary>How many genres a row shows; the rest are in the cell's tooltip.</summary>
    public const int GenresShown = 3;

    public static BookRowViewModel From(CatalogBook book, string? series, string? libraryName)
    {
        var shownSeries = series is null ? book.Series.FirstOrDefault() : book.Series.FirstOrDefault(s => s.Name == series);
        return new BookRowViewModel(
            book.Id,
            book.Title,
            book.Authors,
            shownSeries?.Name,
            BookCardViewModel.SeriesText(shownSeries),
            book.Narrators,
            MediaTypeLabels.Of(book.MediaType),
            BookCardViewModel.FormatsOf(book),
            LanguageNameResolver.DisplayName(book.Language),
            book.Genres,
            libraryName,
            CatalogSort.SizeOf(book),
            book.AddedAt,
            book.MayHaveCover ? BookEndpoints.CoverHref(book) : null,
            book.Title.Length > 0 ? book.Title[..1].ToUpperInvariant() : "?",
            book.PublishedYear,
            book.Pages);
    }
}
