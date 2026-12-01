using System.Text.Json.Serialization;

namespace Fetchshelf.Clients.Abs;

/// <summary>A collection of one Audiobookshelf library: its name and its books' item ids, in its order.</summary>
public sealed record AbsCollectionInfo(string Id, string LibraryId, string Name, IReadOnlyList<string> BookIds);

/// <summary>A collection as Audiobookshelf's API answers with it.</summary>
public sealed record AbsCollectionResponse
{
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    [JsonPropertyName("libraryId")]
    public string LibraryId { get; init; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    /// <summary>The books, as library items; only their ids are read.</summary>
    [JsonPropertyName("books")]
    public IReadOnlyList<AbsCollectionBook> Books { get; init; } = [];
}

public sealed record AbsCollectionBook
{
    [JsonPropertyName("id")]
    public required string Id { get; init; }
}
