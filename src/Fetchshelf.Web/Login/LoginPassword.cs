using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;

namespace Fetchshelf.Web.Login;

/// <summary>
/// The web pages' password, kept as ASP.NET Core's password hash (PBKDF2 with a random salt): `--hash-password` makes one
/// for `password_hash`, and the login page checks a password against it.
/// </summary>
public static class LoginPassword
{
    // The hasher's user parameter is for hashers that salt per user; the default one ignores it.
    private static readonly PasswordHasher<object> Hasher = new();
    private static readonly object User = new();

    /// <summary>The hash of <paramref name="password"/>, a different one each time, as its salt is random.</summary>
    public static string Hash(string password) => Hasher.HashPassword(User, password);

    /// <summary>Whether <paramref name="password"/> is the one <paramref name="hash"/> was made from.</summary>
    public static bool Verify(string hash, string password) =>
        Hasher.VerifyHashedPassword(User, hash, password) != PasswordVerificationResult.Failed;

    /// <summary>
    /// A short value that changes with <paramref name="hash"/>, kept in the login cookie: a new password then ends every
    /// login made with the old one. It says nothing about the password.
    /// </summary>
    public static string Stamp(string hash) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(hash)), 0, 8);
}
