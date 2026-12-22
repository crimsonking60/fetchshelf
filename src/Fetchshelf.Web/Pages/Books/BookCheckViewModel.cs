using Fetchshelf.Core.Metadata;

namespace Fetchshelf.Web.Pages.Books;

/// <summary>A book file's check as the readers show it above the book (<c>_BookCheckPartial</c>).</summary>
/// <param name="Facts">Shown after the count of findings in the heading, such as "12 chapters, 3 images".</param>
/// <param name="Summary">Details shown as they are, such as the publisher.</param>
/// <param name="Areas">The sections shown, in order, each with its findings or "Nothing found".</param>
/// <param name="Footnote">A line under the findings, such as what the reader never does.</param>
public sealed record BookCheckViewModel(
    IReadOnlyList<BookCheckFinding> Findings,
    IReadOnlyList<(string Label, string Value)> Summary,
    string? Facts,
    IReadOnlyList<BookCheckArea> Areas,
    string? Footnote)
{
    /// <summary>Whether the check opens by itself: when it found more than notes.</summary>
    public bool Open => Findings.Any(f => f.Severity is BookCheckSeverity.Error or BookCheckSeverity.Warning);

    public string Headline => BookCheckRules.Summary(Findings) + (Facts is null ? "" : $"; {Facts}");
}
