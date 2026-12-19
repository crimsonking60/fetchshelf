using Fetchshelf.Core.Metadata;

namespace Fetchshelf.Core.Tests;

public class MetadataDiffTests
{
    private static readonly TorrentMetadata Original = new()
    {
        MamId = 1,
        VipStatus = VipStatus.NotVip,
        MediaType = MediaType.Audiobook,
        LegacyCategory = LegacyCategory.AudiobookGeneralFiction,
        Language = Language.English,
        Title = "Dune",
        Authors = ["Frank Herbert"],
        Narrators = ["Scott Brick"],
        MetadataSource = MetadataSource.Mam,
        UploadTime = DateTimeOffset.UtcNow,
    };

    [Fact]
    public void Fields_AreEveryFieldByHandRecords_InItsOrder_ThenFirstPublished() =>
        Assert.Equal(
            MetadataDiff.Fields.Except([MetadataDiff.FirstPublished]),
            MetadataDiff.ByHand(Original, Original with
            {
                Title = "Dune Messiah",
                Authors = ["Brian Herbert"],
                Narrators = ["Euan Morton"],
                Series = [new Series { Name = "Dune", Entries = [SeriesEntry.ForNumber(2m, "2")] }],
                Language = Language.German,
                LegacyCategory = LegacyCategory.AudiobookScienceFiction,
                FictionCategory = FictionCategory.Fiction,
                GenreCategories = new HashSet<GenreCategory> { GenreCategory.ScienceFiction },
                Flags = BookFlags.Violence,
                Description = "Spice",
                Isbn = "9780441013593",
            }).Select(change => change.Field));

    [Fact]
    public void Between_MainCategoryAndGenres_ByMamsNames() =>
        Assert.Equal(
            [new FieldChange("MainCategory", "", "Nonfiction"), new FieldChange("Genres", "", "Historical, Military/War")],
            MetadataDiff.Between(Original, Original with
            {
                FictionCategory = FictionCategory.Nonfiction,
                GenreCategories = new HashSet<GenreCategory> { GenreCategory.Military, GenreCategory.Historical },
            }));

    [Fact]
    public void Between_SeriesAndFlags_AreWrittenAsTheEditPageShowsThem() =>
        Assert.Equal(
            [new FieldChange("Series", "", "Dune #1,2; Duniverse"), new FieldChange("Flags", "None", "Violence, Explicit")],
            MetadataDiff.Between(Original, Original with
            {
                Series =
                [
                    new Series { Name = "Dune", Entries = [SeriesEntry.ForNumber(1m, "1"), SeriesEntry.ForNumber(2m, "2")] },
                    new Series { Name = "Duniverse", Entries = [] },
                ],
                Flags = BookFlags.Violence | BookFlags.Explicit,
            }));

    [Fact]
    public void Between_SameMetadata_IsEmpty() =>
        Assert.Empty(MetadataDiff.Between(Original, Original with { }));

    [Fact]
    public void Between_TitleAndAuthorsChanged_ListsBothInFieldOrder() =>
        Assert.Equal(
            [new FieldChange("Title", "Dune", "Dune Messiah"), new FieldChange("Authors", "Frank Herbert", "Frank Herbert, Brian Herbert")],
            MetadataDiff.Between(Original, Original with { Title = "Dune Messiah", Authors = ["Frank Herbert", "Brian Herbert"] }));

    [Fact]
    public void Between_OnlyAnUnrecordedFieldChanged_IsEmpty() =>
        Assert.Empty(MetadataDiff.Between(Original, Original with { VipStatus = VipStatus.Permanent }));

    [Fact]
    public void Between_DescriptionAndIsbn_AreNotRecorded() =>
        Assert.Empty(MetadataDiff.Between(Original, Original with { Description = "<p>New</p>", Isbn = "9780441013593" }));

    [Fact]
    public void ByHand_DescriptionAndIsbn_AreRecordedAfterTheOtherFields() =>
        Assert.Equal(
            [
                new FieldChange("Title", "Dune", "Dune Messiah"),
                new FieldChange("Description", "", "A long story about sand, spice and the people who fight over…"),
                new FieldChange("Isbn", "", "9780441013593"),
            ],
            MetadataDiff.ByHand(Original, Original with
            {
                Title = "Dune Messiah",
                Description = "A long story about sand,<br />spice and the people who fight over it for a very long time.",
                Isbn = "9780441013593",
            }));

    [Fact]
    public void ByHand_TheSameDescriptionInOtherMarkup_IsNoChange() =>
        Assert.Empty(MetadataDiff.ByHand(Original with { Description = "<p>Sand &amp; spice</p>" }, Original with { Description = "Sand &amp; spice" }));
}
