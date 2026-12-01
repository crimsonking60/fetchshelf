using Fetchshelf.Core.Catalog;

namespace Fetchshelf.Data.Catalog;

/// <summary>Where a job reads the <see cref="BookCatalog"/> from: the Books page's cached one, with the lists' books.</summary>
public interface IBookCatalogSource
{
    Task<BookCatalog> GetAsync(CancellationToken cancellationToken = default);
}
