using Fetchshelf.Core.Metadata;

namespace Fetchshelf.Web.Pages;

/// <summary>A language stored by its name (<c>BrazilianPortuguese</c>) as the pages show it ("Brazilian Portuguese").</summary>
public static class LanguageLabels
{
    /// <summary>The label of a language stored by its name; a name that isn't one is shown as it is.</summary>
    public static string OfName(string name) =>
        Enum.TryParse<Language>(name, out var known) && Enum.IsDefined(known) ? LanguageNameResolver.DisplayName(known) : name;
}
