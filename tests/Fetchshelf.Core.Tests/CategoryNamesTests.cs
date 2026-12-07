using Fetchshelf.Core.Metadata;

namespace Fetchshelf.Core.Tests;

/// <summary>The category names a form offers: every one is read back, and together they are every category of the type.</summary>
public class CategoryNamesTests
{
    public static TheoryData<FilterMainType, IReadOnlySet<LegacyCategory>> Groups => new()
    {
        { FilterMainType.Audio, LegacyCategoryGroups.Audiobook },
        { FilterMainType.Ebook, LegacyCategoryGroups.Ebook },
        { FilterMainType.Musicology, LegacyCategoryGroups.Musicology },
        { FilterMainType.Radio, LegacyCategoryGroups.Radio },
    };

    [Theory]
    [MemberData(nameof(Groups))]
    public void Names_AreEveryCategoryOfTheType_EachOnce(FilterMainType mainType, IReadOnlySet<LegacyCategory> group)
    {
        var resolved = CategoryNameResolver.Names(mainType)
            .Select(name => CategoryNameResolver.TryResolve(mainType, name, out var category) ? category : (LegacyCategory?)null)
            .ToList();

        Assert.DoesNotContain(null, resolved);
        Assert.Equal(resolved.Count, resolved.Distinct().Count());
        Assert.Equal(group.Order(), resolved.OfType<LegacyCategory>().Order());
    }

    [Fact]
    public void CanonicalName_OfAnAcceptedSpelling_IsTheListedName()
    {
        Assert.Equal("Computer/Internet", CategoryNameResolver.CanonicalName(FilterMainType.Audio, "internet"));
        Assert.Equal("General Non-fic", CategoryNameResolver.CanonicalName(FilterMainType.Ebook, "General Nonfiction"));
        Assert.Null(CategoryNameResolver.CanonicalName(FilterMainType.Radio, "Fantasy"));
    }
}
