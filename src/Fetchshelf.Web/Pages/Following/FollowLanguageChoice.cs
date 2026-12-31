namespace Fetchshelf.Web.Pages.Following;

/// <summary>What the Languages choice on a follow's own page is set to.</summary>
public enum FollowLanguageChoice
{
    /// <summary>The languages of the `[[follow.grab]]` blocks.</summary>
    Default,

    /// <summary>Any language, whatever the blocks say.</summary>
    Any,

    /// <summary>The languages ticked, in place of the blocks'.</summary>
    Chosen,
}
