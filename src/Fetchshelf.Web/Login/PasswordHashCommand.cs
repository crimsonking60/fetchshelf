using System.Text;

namespace Fetchshelf.Web.Login;

/// <summary>
/// <c>dotnet Fetchshelf.Web.dll --hash-password</c>: asks for a password twice, without showing it, and prints the hash
/// to put in `password_hash`. From a pipe it reads one line instead, so it can be scripted. It touches no file.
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

        output.WriteLine(LoginPassword.Hash(password));
        prompts.WriteLine("Put that in config.toml as password_hash = \"...\" and restart Fetchshelf.");
        return 0;
    }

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
