using Fetchshelf.Core.AutoDownloader;
using Fetchshelf.Data.Entities;
using Fetchshelf.Data.Organizer;
using Fetchshelf.Web.Pages.Torrents;

namespace Fetchshelf.Web.Tests;

public class TorrentListFiltersTests
{
    private static readonly FormatPreferenceLists Formats = new()
    {
        AudioTypes = ["m4b", "mp3"],
        EbookTypes = ["epub", "pdf"],
        MusicTypes = ["mp3"],
        RadioTypes = ["mp3"],
        Libraries = new Dictionary<string, LibraryFormatLists> { ["Mp3 First"] = new(["mp3", "m4b"], null) },
    };

    private static readonly IReadOnlySet<string> NoCollections = new HashSet<string>();

    private static TorrentEntity Torrent(string id = "hash1") => new()
    {
        Id = id,
        MamId = 1,
        NormalizedTitleKey = "book",
        Title = "Book",
        MetadataJson = "{}",
        CreatedAt = DateTimeOffset.UtcNow,
    };

    [Fact]
    public void StatusOf_TellsTheCasesApart()
    {
        var linked = Torrent();
        linked.LibraryPath = "/library/Author/Book";
        var unlinked = Torrent();
        unlinked.UnlinkedAt = DateTimeOffset.UtcNow;
        var replaced = Torrent();
        replaced.ReplacedWithTorrentId = "hash2";

        Assert.Equal(TorrentLinkStatus.Linked, TorrentListFilters.StatusOf(linked, NoCollections));
        Assert.Equal(TorrentLinkStatus.Unlinked, TorrentListFilters.StatusOf(unlinked, NoCollections));
        Assert.Equal(TorrentLinkStatus.Replaced, TorrentListFilters.StatusOf(replaced, NoCollections));
        Assert.Equal(TorrentLinkStatus.Waiting, TorrentListFilters.StatusOf(Torrent(), NoCollections));
        Assert.Equal(TorrentLinkStatus.MetadataOnly, TorrentListFilters.StatusOf(Torrent("mam:123"), NoCollections));
    }

    [Fact]
    public void StatusOf_ATorrentWithALibraryFolder_IsLinked_WhateverItsMarkersSay()
    {
        var torrent = Torrent();
        torrent.LibraryPath = "/library/Author/Book";
        torrent.ReplacedWithTorrentId = "hash2";

        Assert.Equal(TorrentLinkStatus.Linked, TorrentListFilters.StatusOf(torrent, NoCollections));
    }

    [Theory]
    [InlineData("linked", true)]
    [InlineData("not-linked", false)]
    [InlineData("waiting", false)]
    [InlineData("unlinked", false)]
    public void MatchesStatus_ACollectionLinkedAsItsBooks_IsLinkedWhileABookIs(string status, bool expected)
    {
        var collection = Torrent();
        collection.CollectionBookCount = 3;

        Assert.Equal(expected, TorrentListFilters.MatchesStatus(collection, status, new HashSet<string> { "hash1" }));
    }

    [Theory]
    [InlineData("unlinked", true)]
    [InlineData("not-linked", true)]
    [InlineData("waiting", false)]
    [InlineData("linked", false)]
    public void MatchesStatus_ACollectionLinkedAsItsBooks_IsUnlinkedOnceNoneIs(string status, bool expected)
    {
        var collection = Torrent();
        collection.CollectionBookCount = 3;

        Assert.Equal(expected, TorrentListFilters.MatchesStatus(collection, status, new HashSet<string> { "hash2" }));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("unknown", true)]
    [InlineData("not-linked", true)]
    [InlineData("replaced", true)]
    [InlineData("linked", false)]
    [InlineData("waiting", false)]
    public void MatchesStatus_ForAReplacedTorrent(string? status, bool expected)
    {
        var torrent = Torrent();
        torrent.ReplacedWithTorrentId = "hash2";

        Assert.Equal(expected, TorrentListFilters.MatchesStatus(torrent, status, NoCollections));
    }

    [Fact]
    public void MatchesProblem_FindsMismatchesAndTorrentsMissingFromQBittorrent()
    {
        var mismatched = Torrent();
        mismatched.LibraryMismatchState = "NewPath";
        var missing = Torrent();
        missing.ClientStatus = ClientStatuses.NotInClient;
        var fine = Torrent();
        fine.ClientStatus = "uploading";

        Assert.True(TorrentListFilters.MatchesProblem(mismatched, "mismatch", Formats));
        Assert.False(TorrentListFilters.MatchesProblem(mismatched, "not-in-client", Formats));
        Assert.True(TorrentListFilters.MatchesProblem(missing, "not-in-client", Formats));
        Assert.True(TorrentListFilters.MatchesProblem(missing, "any", Formats));
        Assert.True(TorrentListFilters.MatchesProblem(mismatched, "any", Formats));
        Assert.False(TorrentListFilters.MatchesProblem(fine, "any", Formats));
        Assert.True(TorrentListFilters.MatchesProblem(fine, null, Formats));
    }

    [Fact]
    public void MatchesProblem_FindsTorrentsRemovedFromMam()
    {
        var removed = Torrent();
        removed.ClientStatus = "uploading";
        removed.RemovedFromMamAt = DateTimeOffset.UtcNow;
        var fine = Torrent();
        fine.ClientStatus = "uploading";

        Assert.True(TorrentListFilters.MatchesProblem(removed, "removed-from-mam", Formats));
        Assert.True(TorrentListFilters.MatchesProblem(removed, "any", Formats));
        Assert.False(TorrentListFilters.MatchesProblem(removed, "not-in-client", Formats));
        Assert.False(TorrentListFilters.MatchesProblem(fine, "removed-from-mam", Formats));
    }

    [Fact]
    public void MatchesProblem_Upgradable_ByTheFormatListTheCopysLibraryUses_AndNotAProblemForAny()
    {
        static TorrentEntity Linked(string format, string? library = null)
        {
            var torrent = Torrent();
            (torrent.LibraryPath, torrent.ChosenAudioExtension, torrent.MediaType, torrent.LinkerName) = ("/library/Book", format, "Audiobook", library);
            return torrent;
        }

        Assert.True(TorrentListFilters.MatchesProblem(Linked("mp3"), TorrentListFilters.Upgradable, Formats));
        Assert.False(TorrentListFilters.MatchesProblem(Linked("m4b"), TorrentListFilters.Upgradable, Formats));
        Assert.False(TorrentListFilters.MatchesProblem(Linked("mp3", "Mp3 First"), TorrentListFilters.Upgradable, Formats));
        Assert.True(TorrentListFilters.MatchesProblem(Linked("m4b", "Mp3 First"), TorrentListFilters.Upgradable, Formats));
        Assert.False(TorrentListFilters.MatchesProblem(Linked("mp3"), "any", Formats));
    }
}
