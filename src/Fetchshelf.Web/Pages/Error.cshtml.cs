using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Fetchshelf.Web.Pages;

[ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
[IgnoreAntiforgeryToken]
// Shown without the login too, as it may be the login page that failed; the layout then leaves out the menus.
[AllowAnonymous]
public class ErrorModel : PageModel
{
    public void OnGet()
    {
    }
}
