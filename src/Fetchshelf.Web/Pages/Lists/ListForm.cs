using System.Globalization;
using Fetchshelf.Core.Metadata;
using Fetchshelf.Data.Configuration;

namespace Fetchshelf.Web.Pages.Lists;

/// <summary>
/// A list block as the list editor's form holds it, with its grab blocks: a <c>[[hardcover_list]]</c>,
/// <c>[[file_list]]</c> or <c>[[bookmarks_list]]</c> (<see cref="Kind"/>), each with its own source settings and the
/// settings they share. Turned into the block's table for <c>TomlBlockWriter</c> with <see cref="ToTable"/>, and read back
/// from one with <see cref="FromTable"/>; what isn't set is left out, so the block reads as one written by hand would.
/// </summary>
public sealed class ListForm
{
    /// <summary>The block's section (<see cref="PageListBlock.Kinds"/>).</summary>
    public string Kind { get; set; } = PageListBlock.HardcoverList;

    public bool IsHardcover => Kind == PageListBlock.HardcoverList;

    public bool IsFile => Kind == PageListBlock.FileList;

    public bool IsBookmarks => Kind == PageListBlock.BookmarksList;

    /// <summary>What the kind is called on the page: "Hardcover list", "list file" or "bookmarks list".</summary>
    public static string KindLabel(string kind) => kind switch
    {
        PageListBlock.FileList => "List file",
        PageListBlock.BookmarksList => "Bookmarks list",
        _ => "Hardcover list",
    };

    /// <summary>A file list's file; a relative path is under config.toml's folder.</summary>
    public string? Path { get; set; }

    /// <summary>A file list's shelf, for a file with a shelf column.</summary>
    public string? Shelf { get; set; }

    public const string FromStatus = "status";
    public const string FromList = "list";

    /// <summary>The Hardcover reading statuses, by their setting value and as Hardcover names them.</summary>
    public static readonly IReadOnlyList<(string Value, string Label)> Statuses =
    [
        ("want_to_read", "Want to read"),
        ("currently_reading", "Currently reading"),
        ("read", "Read"),
        ("paused", "Paused"),
        ("did_not_finish", "Did not finish"),
    ];

    public string? Name { get; set; }

    /// <summary><see cref="FromStatus"/> or <see cref="FromList"/>.</summary>
    public string Source { get; set; } = FromStatus;

    public string Status { get; set; } = "want_to_read";

    public string? List { get; set; }

    /// <summary>`auto` or `follow`.</summary>
    public string Mode { get; set; } = "auto";

    /// <summary>Empty, `audio` or `ebook`.</summary>
    public string? PreferFormat { get; set; }

    public string? Category { get; set; }

    public string? Client { get; set; }

    public string? SavePath { get; set; }

    public int? SearchInterval { get; set; }

    public int? UnsatBuffer { get; set; }

    public int? WedgeBuffer { get; set; }

    public int? MaxActiveDownloads { get; set; }

    public bool DryRun { get; set; }

    public List<GrabForm> Grabs { get; set; } = [new()];

    public IReadOnlyDictionary<string, object?> ToTable()
    {
        var table = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["name"] = Text(Name),
        };
        if (IsFile)
        {
            table["path"] = Text(Path) ?? string.Empty;
            table["shelf"] = Text(Shelf);
        }
        else if (IsBookmarks)
        {
            // A bookmark is a torrent: there is nothing to say where the books come from.
        }
        else if (Source == FromList)
        {
            table["list"] = Text(List) ?? string.Empty;
        }
        else
        {
            table["status"] = Status;
        }

        table["mode"] = Mode == "follow" ? "follow" : null;
        table["prefer_format"] = IsBookmarks ? null : Text(PreferFormat);
        table["category"] = Text(Category);
        table["client"] = Text(Client);
        table["save_path"] = Text(SavePath);
        table["search_interval"] = (long?)SearchInterval;
        table["unsat_buffer"] = (long?)UnsatBuffer;
        table["wedge_buffer"] = (long?)WedgeBuffer;
        table["max_active_downloads"] = (long?)MaxActiveDownloads;
        table["dry_run"] = DryRun ? true : null;
        table["grab"] = Grabs.Select(grab => (object?)grab.ToTable()).ToList();
        return table;
    }

    public static ListForm FromTable(string kind, IReadOnlyDictionary<string, object?> table) => new()
    {
        Kind = kind,
        Path = table.GetValueOrDefault("path") as string,
        Shelf = table.GetValueOrDefault("shelf") as string,
        Name = table.GetValueOrDefault("name") as string,
        Source = table.GetValueOrDefault("list") is string ? FromList : FromStatus,
        Status = table.GetValueOrDefault("status") as string ?? "want_to_read",
        List = table.GetValueOrDefault("list") as string,
        Mode = table.GetValueOrDefault("mode") as string == "follow" ? "follow" : "auto",
        PreferFormat = (table.GetValueOrDefault("prefer_format") as string)?.ToLowerInvariant(),
        Category = table.GetValueOrDefault("category") as string,
        Client = table.GetValueOrDefault("client") as string,
        SavePath = table.GetValueOrDefault("save_path") as string,
        SearchInterval = Int(table.GetValueOrDefault("search_interval")),
        UnsatBuffer = Int(table.GetValueOrDefault("unsat_buffer")),
        WedgeBuffer = Int(table.GetValueOrDefault("wedge_buffer")),
        MaxActiveDownloads = Int(table.GetValueOrDefault("max_active_downloads")),
        DryRun = table.GetValueOrDefault("dry_run") is true,
        Grabs = table.GetValueOrDefault("grab") is IEnumerable<object?> grabs
            ? grabs.OfType<IReadOnlyDictionary<string, object?>>().Select(GrabForm.FromTable).ToList()
            : [],
    };

    internal static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    internal static int? Int(object? value) => value is long number && number is >= int.MinValue and <= int.MaxValue ? (int)number : null;

    internal static long? Long(object? value) => value as long?;
}

/// <summary>One grab block of the list editor: its cost and the shared torrent filter.</summary>
public sealed class GrabForm
{
    /// <summary>The costs a grab block takes, by their setting value, with what each means.</summary>
    public static readonly IReadOnlyList<(string Value, string Label)> Costs =
    [
        ("free", "Free only"),
        ("wedge", "Spend a wedge"),
        ("try_wedge", "A wedge if one is spare, else ratio"),
        ("ratio", "Pay with ratio"),
    ];

    /// <summary>The flags, by their setting name and label.</summary>
    public static readonly IReadOnlyList<(string Key, string Label)> FlagNames =
    [
        ("crude_language", "Crude language"),
        ("violence", "Violence"),
        ("some_explicit", "Some explicit"),
        ("explicit", "Explicit"),
        ("abridged", "Abridged"),
        ("lgbt", "LGBT"),
    ];

    public const string Required = "required";
    public const string Forbidden = "forbidden";

    /// <summary>Languages from the top-level setting, any language, or those picked.</summary>
    public const string LanguagesInherited = "inherit";
    public const string LanguagesAny = "any";
    public const string LanguagesPicked = "some";

    public string Cost { get; set; } = "free";

    public List<string> MediaTypes { get; set; } = [];

    public CategoryChoice Audio { get; set; } = new() { Mode = CategoryChoice.All };

    public CategoryChoice Ebook { get; set; } = new() { Mode = CategoryChoice.All };

    public CategoryChoice Musicology { get; set; } = new() { Mode = CategoryChoice.None };

    public CategoryChoice Radio { get; set; } = new() { Mode = CategoryChoice.None };

    public string LanguagesMode { get; set; } = LanguagesInherited;

    public List<string> Languages { get; set; } = [];

    /// <summary>Flag key to <see cref="Required"/> or <see cref="Forbidden"/>; a flag not in it isn't looked at.</summary>
    public Dictionary<string, string> Flags { get; set; } = [];

    public string? MinSize { get; set; }

    public string? MaxSize { get; set; }

    /// <summary>Uploader names, separated by commas.</summary>
    public string? ExcludeUploader { get; set; }

    public string? UploadedAfter { get; set; }

    public string? UploadedBefore { get; set; }

    public long? MinSeeders { get; set; }

    public long? MaxSeeders { get; set; }

    public long? MinLeechers { get; set; }

    public long? MaxLeechers { get; set; }

    public long? MinSnatched { get; set; }

    public long? MaxSnatched { get; set; }

    public int? MaxAuthors { get; set; }

    public CategoryChoice Categories(FilterMainType mainType) => mainType switch
    {
        FilterMainType.Audio => Audio,
        FilterMainType.Ebook => Ebook,
        FilterMainType.Musicology => Musicology,
        _ => Radio,
    };

    public IReadOnlyDictionary<string, object?> ToTable()
    {
        var categories = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (key, mainType, all) in CategoryKeys)
        {
            var value = Categories(mainType).ToValue();
            if (!Equals(value, all))
            {
                categories[key] = value;
            }
        }

        var flags = FlagNames
            .Where(flag => Flags.GetValueOrDefault(flag.Key) is Required or Forbidden)
            .ToDictionary(flag => flag.Key, flag => (object?)(Flags[flag.Key] == Required), StringComparer.Ordinal);
        var uploaders = (ExcludeUploader ?? string.Empty).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["cost"] = Cost,
            ["media_type"] = MediaTypes.Count == 0 ? null : MediaTypes.Select(type => (object?)type).ToList(),
            ["categories"] = categories.Count == 0 ? null : categories,
            ["languages"] = LanguagesMode switch
            {
                LanguagesAny => new List<object?>(),
                LanguagesPicked => Languages.Select(language => (object?)language).ToList(),
                _ => null,
            },
            ["flags"] = flags.Count == 0 ? null : flags,
            ["min_size"] = ListForm.Text(MinSize),
            ["max_size"] = ListForm.Text(MaxSize),
            ["exclude_uploader"] = uploaders.Length == 0 ? null : uploaders.Select(name => (object?)name).ToList(),
            ["uploaded_after"] = ListForm.Text(UploadedAfter),
            ["uploaded_before"] = ListForm.Text(UploadedBefore),
            ["min_seeders"] = MinSeeders,
            ["max_seeders"] = MaxSeeders,
            ["min_leechers"] = MinLeechers,
            ["max_leechers"] = MaxLeechers,
            ["min_snatched"] = MinSnatched,
            ["max_snatched"] = MaxSnatched,
            ["max_authors"] = (long?)MaxAuthors,
        };
    }

    /// <summary>Each main type's key in `categories`, and its value when left out.</summary>
    private static readonly (string Key, FilterMainType MainType, bool Default)[] CategoryKeys =
    [
        ("audio", FilterMainType.Audio, true),
        ("ebook", FilterMainType.Ebook, true),
        ("musicology", FilterMainType.Musicology, false),
        ("radio", FilterMainType.Radio, false),
    ];

    public static GrabForm FromTable(IReadOnlyDictionary<string, object?> table)
    {
        var form = new GrabForm
        {
            Cost = (table.GetValueOrDefault("cost") as string)?.ToLowerInvariant() switch
            {
                null => "free",
                "all" => "ratio",
                var cost => cost,
            },
            MediaTypes = Strings(table.GetValueOrDefault("media_type"))
                .Select(type => Enum.TryParse<MediaType>(type, ignoreCase: true, out var mediaType) ? mediaType.ToString() : type)
                .ToList(),
            MinSize = table.GetValueOrDefault("min_size") as string,
            MaxSize = table.GetValueOrDefault("max_size") as string,
            ExcludeUploader = string.Join(", ", Strings(table.GetValueOrDefault("exclude_uploader"))),
            UploadedAfter = table.GetValueOrDefault("uploaded_after") as string,
            UploadedBefore = table.GetValueOrDefault("uploaded_before") as string,
            MinSeeders = ListForm.Long(table.GetValueOrDefault("min_seeders")),
            MaxSeeders = ListForm.Long(table.GetValueOrDefault("max_seeders")),
            MinLeechers = ListForm.Long(table.GetValueOrDefault("min_leechers")),
            MaxLeechers = ListForm.Long(table.GetValueOrDefault("max_leechers")),
            MinSnatched = ListForm.Long(table.GetValueOrDefault("min_snatched")),
            MaxSnatched = ListForm.Long(table.GetValueOrDefault("max_snatched")),
            MaxAuthors = ListForm.Int(table.GetValueOrDefault("max_authors")),
        };

        var categories = table.GetValueOrDefault("categories") as IReadOnlyDictionary<string, object?>;
        foreach (var (key, mainType, all) in CategoryKeys)
        {
            var choice = CategoryChoice.FromValue(mainType, categories?.GetValueOrDefault(key) ?? all);
            switch (mainType)
            {
                case FilterMainType.Audio: form.Audio = choice; break;
                case FilterMainType.Ebook: form.Ebook = choice; break;
                case FilterMainType.Musicology: form.Musicology = choice; break;
                default: form.Radio = choice; break;
            }
        }

        if (table.GetValueOrDefault("languages") is IEnumerable<object?> languages)
        {
            var names = languages.OfType<string>()
                .Select(name => LanguageNameResolver.TryResolve(name, out var language) ? LanguageNameResolver.DisplayName(language) : name)
                .ToList();
            (form.LanguagesMode, form.Languages) = names.Count == 0 ? (LanguagesAny, []) : (LanguagesPicked, names);
        }

        if (table.GetValueOrDefault("flags") is IReadOnlyDictionary<string, object?> flags)
        {
            foreach (var (name, value) in flags)
            {
                if (FlagNameResolver.TryResolve(name, out var flag) && FlagKey(flag) is { } key && value is bool required)
                {
                    form.Flags[key] = required ? Required : Forbidden;
                }
            }
        }

        return form;
    }

    private static string? FlagKey(BookFlags flag) =>
        FlagNames.Select(f => f.Key).FirstOrDefault(key => FlagNameResolver.TryResolve(key, out var known) && known == flag);

    private static IEnumerable<string> Strings(object? value) => value switch
    {
        string text => [text],
        IEnumerable<object?> items => items.Select(item => Convert.ToString(item, CultureInfo.InvariantCulture)).OfType<string>(),
        _ => [],
    };
}

/// <summary>One main type's `categories`: all of them, none, or those picked.</summary>
public sealed class CategoryChoice
{
    public const string All = "all";
    public const string None = "none";
    public const string Picked = "some";

    public string Mode { get; set; } = All;

    public List<string> Names { get; set; } = [];

    /// <summary>The setting's value: true, false, or the names.</summary>
    public object ToValue() => Mode switch
    {
        None => false,
        Picked => Names.Select(name => (object?)name).ToList(),
        _ => true,
    };

    public static CategoryChoice FromValue(FilterMainType mainType, object? value) => value switch
    {
        false => new CategoryChoice { Mode = None },
        IEnumerable<object?> names => new CategoryChoice
        {
            Mode = Picked,
            Names = names.OfType<string>().Select(name => CategoryNameResolver.CanonicalName(mainType, name) ?? name).ToList(),
        },
        _ => new CategoryChoice { Mode = All },
    };
}
