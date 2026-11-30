using System.Security.Claims;
using Fetchshelf.Data.Configuration;
using Fetchshelf.Web.Hosting;
using Fetchshelf.Web.Login;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Fetchshelf.Web.Pages.Login;

/// <summary>
/// The login page, when `password_hash` is set: the password, and whether to stay logged in. Wrong passwords are logged
/// (never what was typed) and slowed down by <see cref="LoginThrottle"/>. Without `password_hash` there is nothing to
/// log in to, and it sends the browser on.
/// </summary>
[AllowAnonymous]
[ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
public class IndexModel(FetchshelfSettings settings, LoginThrottle throttle, ILogger<IndexModel> logger) : PageModel
{
    [BindProperty]
    public string? Password { get; set; }

    [BindProperty]
    public bool KeepLoggedIn { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? ReturnUrl { get; set; }

    /// <summary>Why the last try didn't log in, shown above the form.</summary>
    public string? Problem { get; private set; }

    public IActionResult OnGet()
    {
        if (!settings.LoginRequired || User.Identity?.IsAuthenticated == true)
        {
            return LocalRedirect(Destination());
        }

        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (settings.PasswordHash is not { } hash)
        {
            return LocalRedirect(Destination());
        }

        var address = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        if (throttle.WaitFor(address) is { } wait)
        {
            logger.LogWarning("Login refused for {Address}: too many wrong passwords", address);
            Response.StatusCode = StatusCodes.Status429TooManyRequests;
            Problem = $"Too many wrong passwords. Try again in {Minutes(wait)}.";
            return Page();
        }

        if (string.IsNullOrEmpty(Password) || !LoginPassword.Verify(hash, Password))
        {
            throttle.Failed(address);
            logger.LogWarning("Wrong password given at the login page from {Address}", address);
            Response.StatusCode = StatusCodes.Status401Unauthorized;
            Problem = "That isn't the password.";
            Password = null;
            return Page();
        }

        throttle.Succeeded(address);
        var identity = new ClaimsIdentity(
            [new Claim(ClaimTypes.Name, "admin"), new Claim(LoginServices.StampClaim, LoginPassword.Stamp(hash))],
            CookieAuthenticationDefaults.AuthenticationScheme);
        // Without "Keep me logged in" the cookie lasts until the browser closes.
        var properties = new AuthenticationProperties { IsPersistent = KeepLoggedIn };
        await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity), properties);
        logger.LogInformation("Logged in from {Address}", address);
        return LocalRedirect(Destination());
    }

    public async Task<IActionResult> OnPostLogoutAsync()
    {
        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return settings.LoginRequired ? RedirectToPage() : LocalRedirect("/");
    }

    /// <summary>The page the browser was on its way to, if it is one of Fetchshelf's own; else the home page.</summary>
    private string Destination() => ReturnUrl is { } url && Url.IsLocalUrl(url) && !url.StartsWith(LoginServices.LoginPath, StringComparison.OrdinalIgnoreCase)
        ? url
        : "/";

    private static string Minutes(TimeSpan wait)
    {
        var minutes = Math.Max(1, (int)Math.Ceiling(wait.TotalMinutes));
        return minutes == 1 ? "a minute" : $"{minutes} minutes";
    }
}
