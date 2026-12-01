namespace Fetchshelf.Web.Pages;

/// <summary>
/// Remembers the Books page's layout, the gallery or the list, in a cookie, so the page opens in the layout last chosen
/// there. The address's <c>Layout</c> isn't added to the page's other links: the cookie carries it from then on, and an
/// address shared from the list opens in the receiver's own layout.
/// </summary>
public static class BooksLayoutCookie
{
    public const string Name = "fs-books-layout";

    public const string Gallery = "gallery";

    public const string List = "list";

    /// <summary>
    /// The layout to use. A <paramref name="layout"/> from the address wins and is remembered when it is one of the
    /// two; without one, the remembered choice applies, else the gallery. An unknown value changes nothing.
    /// </summary>
    public static string Apply(HttpContext context, string? layout)
    {
        if (layout is Gallery or List)
        {
            context.Response.Cookies.Append(Name, layout, new CookieOptions
            {
                Path = "/",
                MaxAge = TimeSpan.FromDays(365),
                SameSite = SameSiteMode.Lax,
                IsEssential = true,
            });
            return layout;
        }

        return context.Request.Cookies[Name] is List ? List : Gallery;
    }
}
