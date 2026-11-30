using System.Text;

namespace Fetchshelf.Web.Login;

/// <summary>
/// <c>dotnet Fetchshelf.Web.dll --hash-password</c>: asks for a password twice, without showing it, and prints a
/// complete `password_hash` line for config.toml, with a comment above it saying what to do with it. From a pipe it reads
/// one line instead, so it can be scripted (<c>... --hash-password &gt;&gt; config.toml</c>). It touches no file.
/// </summary>
public static class PasswordHashCommand
{
    public const string Argument = "--hash-password";

    /// <summary>The shortest password accepted.</summary>
    public const int MinLength = 8;

    public static int Run(TextReader input, TextWriter output, TextWriter prompts, bool interactive)
    {
        string? password;
        if (interactive)
        {
            password = Ask("Password: ", prompts);
            if (password is not null && Ask("Same password again: ", prompts) != password)
            {
                prompts.WriteLine("The two passwords differ; nothing was printed.");
                return 1;
            }
        }
        else
        {
            password = input.ReadLine();
        }

        if (string.IsNullOrEmpty(password) || password.Length < MinLength)
        {
            prompts.WriteLine($"The password needs at least {MinLength} characters; nothing was printed.");
            return 1;
        }

        output.Write(ConfigLines(LoginPassword.Hash(password)));
        return 0;
    }

    /// <summary>What is printed: the comment, then the setting, ready to paste into config.toml at the top level.</summary>
    public static string ConfigLines(string hash) =>
        "# The password for Fetchshelf's web pages. Put this line at the top level of config.toml (above the first [section])\n"
        + "# and restart Fetchshelf. To stop asking for a password, remove it.\n"
        + $"password_hash = \"{hash}\"\n";

    /// <summary>Reads a line from the terminal without echoing it; null when the input ends first.</summary>
    private static string? Ask(string prompt, TextWriter prompts)
    {
        prompts.Write(prompt);
        var typed = new StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            switch (key.Key)
            {
                case ConsoleKey.Enter:
                    prompts.WriteLine();
                    return typed.ToString();
                case ConsoleKey.Backspace:
                    if (typed.Length > 0)
                    {
                        typed.Length--;
                    }

                    break;
                default:
                    if (!char.IsControl(key.KeyChar))
                    {
                        typed.Append(key.KeyChar);
                    }

                    break;
            }
        }
    }
}
