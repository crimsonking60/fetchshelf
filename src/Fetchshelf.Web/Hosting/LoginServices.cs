using System.Security.Claims;
using Fetchshelf.Data.Configuration;
using Fetchshelf.Web.Login;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;

namespace Fetchshelf.Web.Hosting;

/// <summary>
/// The login for the web pages, when `password_hash` is set: one password, a cookie that keeps the browser logged in,
/// and every page behind it except the login page, the files it needs, `/health`, `/opds` (which has its own login) and
/// `/metrics`. Without `password_hash` the pages ask for nothing, as before.
/// </summary>
public static class LoginServices
{
    public const string LoginPath = "/login";

    /// <summary>The claim holding <see cref="LoginPassword.Stamp"/> of the password the browser logged in with.</summary>
    public const string StampClaim = "fetchshelf:password";

    /// <summary>How long "Keep me logged in" lasts, from the last visit.</summary>
    public static readonly TimeSpan KeepLoggedIn = TimeSpan.FromDays(30);

    public static IServiceCollection AddFetchshelfLogin(this IServiceCollection services, FetchshelfSettings settings, FetchshelfPaths paths)
    {
        services.AddSingleton<LoginThrottle>();
        // Named after the installation, like the form cookies, so two Fetchshelf instances on one host don't log each other out.
        var instanceId = InstanceId.LoadOrCreate(paths.DataFolder);
        services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie(options =>
            {
                options.Cookie.Name = $".Fetchshelf.Login.{instanceId}";
                options.Cookie.HttpOnly = true;
                options.Cookie.SameSite = SameSiteMode.Lax;
                // Secure over HTTPS; a home network reached over plain HTTP must still be able to log in.
                options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
                options.LoginPath = LoginPath;
                options.LogoutPath = LoginPath;
                options.ReturnUrlParameter = "returnUrl";
                options.ExpireTimeSpan = KeepLoggedIn;
                options.SlidingExpiration = true;
                options.Events.OnRedirectToLogin = RedirectToLogin;
                options.Events.OnValidatePrincipal = context => CheckPassword(context, settings);
            });

        services.AddAuthorization(options =>
        {
            if (settings.LoginRequired)
            {
                // Every page and endpoint asks for the login unless it says otherwise, so a new page can't be left open by mistake.
                options.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();
            }
        });
        return services;
    }

    /// <summary>
    /// The login cookie of an earlier password no longer counts: changing `password_hash` logs every browser out.
    /// </summary>
    private static async Task CheckPassword(CookieValidatePrincipalContext context, FetchshelfSettings settings)
    {
        var stamp = context.Principal?.FindFirstValue(StampClaim);
        if (settings.PasswordHash is not { } hash || stamp != LoginPassword.Stamp(hash))
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        }
    }

    /// <summary>
    /// htmx swaps an answer into part of the page, where the login page doesn't belong: it gets 401 and <c>HX-Redirect</c>,
    /// which sends the whole page to the login, and back to the page shown afterwards.
    /// </summary>
    private static Task RedirectToLogin(RedirectContext<CookieAuthenticationOptions> context)
    {
        var request = context.Request;
        if (!request.Headers.ContainsKey("HX-Request"))
        {
            context.Response.Redirect(context.RedirectUri);
            return Task.CompletedTask;
        }

        var returnUrl = Uri.TryCreate(request.Headers["HX-Current-URL"].ToString(), UriKind.Absolute, out var shown)
            && string.Equals(shown.Authority, request.Host.Value, StringComparison.OrdinalIgnoreCase)
                ? shown.PathAndQuery
                : "/";
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        context.Response.Headers["HX-Redirect"] = $"{LoginPath}?returnUrl={Uri.EscapeDataString(returnUrl)}";
        return Task.CompletedTask;
    }
}
