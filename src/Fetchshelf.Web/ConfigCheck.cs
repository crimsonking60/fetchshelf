using Fetchshelf.Core.Lists;
using Fetchshelf.Data.AutoDownloader;
using Fetchshelf.Data.Configuration;

namespace Fetchshelf.Web;

/// <summary>
/// <c>dotnet Fetchshelf.Web.dll --check-config</c>: loads the configuration exactly as startup would, environment
/// overrides included, and prints what it understood (0) or why it would not start (1). It contacts no service,
/// leaves the database alone, and doesn't create a missing file, so it is safe to run next to the running instance.
/// </summary>
public static class ConfigCheck
{
    public const string Argument = "--check-config";

    /// <param name="configFilePath">The configuration file.</param>
    /// <param name="output">Where to print.</param>
    /// <param name="dataFilePath">
    /// The database, read (only) for the lists set on the Lists page, which are checked against the file as startup would;
    /// none when it isn't given or isn't there yet.
    /// </param>
    public static int Run(string configFilePath, TextWriter output, string? dataFilePath = null)
    {
        if (!File.Exists(configFilePath))
        {
            output.WriteLine($"No configuration file at {configFilePath}. On its first start, Fetchshelf creates one with an empty mam_id.");
            return 1;
        }

        try
        {
            var settings = ConfigLoader.Load(configFilePath);
            // Checked against the data file startup would use, as a relative backup folder is under its folder.
            settings.Backup?.ResolveFolder(Environment.GetEnvironmentVariable("FETCHSHELF_DATA_FILE") ?? "data.db");
            var mamIdFromEnvironment = Environment.GetEnvironmentVariable("FETCHSHELF_CONF_mam_id") is not null;
            output.Write(ConfigSummary.Build(settings, configFilePath, mamIdFromEnvironment));
            WriteListFiles(settings, output);
            WritePageLists(settings, dataFilePath, output);
            return 0;
        }
        catch (ConfigurationException ex)
        {
            output.WriteLine($"Fetchshelf would not start with {configFilePath}: {ex.Message}");
            return 1;
        }
    }

    /// <summary>
    /// The lists set on the Lists page, which aren't in the file: each that is run, and each that isn't with why, such as a
    /// `client` the file no longer has. Such a list doesn't stop Fetchshelf starting; it isn't run until it is fixed.
    /// </summary>
    private static void WritePageLists(FetchshelfSettings settings, string? dataFilePath, TextWriter output)
    {
        var pageLists = PageListsIn(dataFilePath);
        if (pageLists.Count == 0)
        {
            return;
        }

        var catalog = ListCatalog.Of(settings, pageLists);
        output.WriteLine("Lists set on the Lists page:");
        foreach (var list in catalog.Lists.Where(list => list.FromPage))
        {
            output.WriteLine($"  {list.JobName}: {list.ListType}");
        }

        foreach (var problem in catalog.Problems)
        {
            output.WriteLine($"  {problem.ListId}: not run: {problem.Problem}");
        }

        if (!settings.ListsInUi)
        {
            output.WriteLine("  They are run, but changing or removing them on the Lists page needs lists_in_ui = true (experimental).");
        }
    }

    /// <summary>The lists set on the Lists page, read from the database without changing it; none if it has none or isn't there.</summary>
    private static IReadOnlyList<Data.Entities.PageListEntity> PageListsIn(string? dataFilePath)
    {
        if (dataFilePath is null || !File.Exists(dataFilePath))
        {
            return [];
        }

        var connectionString = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
        {
            DataSource = dataFilePath,
            Mode = Microsoft.Data.Sqlite.SqliteOpenMode.ReadOnly,
        }.ToString();
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection(connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name = 'PageLists'";
        if (command.ExecuteScalar() is null)
        {
            // A database from before lists could be set on the page.
            return [];
        }

        command.CommandText = "SELECT ListId, Kind, Toml, CreatedAt, UpdatedAt FROM PageLists";
        using var reader = command.ExecuteReader();
        var lists = new List<Data.Entities.PageListEntity>();
        while (reader.Read())
        {
            lists.Add(new Data.Entities.PageListEntity
            {
                ListId = reader.GetString(0),
                Kind = reader.GetString(1),
                Toml = reader.GetString(2),
                CreatedAt = DateTimeOffset.Parse(reader.GetString(3), System.Globalization.CultureInfo.InvariantCulture),
                UpdatedAt = DateTimeOffset.Parse(reader.GetString(4), System.Globalization.CultureInfo.InvariantCulture),
            });
        }

        return lists;
    }

    /// <summary>
    /// What each `[[file_list]]` file holds. A missing file doesn't stop Fetchshelf starting, as it may be put there
    /// later; until it is, the list's job fails.
    /// </summary>
    private static void WriteListFiles(FetchshelfSettings settings, TextWriter output)
    {
        if (settings.FileList.Count == 0)
        {
            return;
        }

        output.WriteLine("List files:");
        for (var i = 0; i < settings.FileList.Count; i++)
        {
            var entry = settings.FileList[i];
            string text;
            try
            {
                text = FileListSource.ReadTextAsync(entry).GetAwaiter().GetResult();
            }
            catch (ListFileException ex)
            {
                output.WriteLine($"  {AutoDownloaderJobNames.FileList(entry, i)}: {ex.Message} ({entry.FullPath}); the job fails until it can be read");
                continue;
            }

            var contents = ListFileReader.Read(text, entry.Shelf);
            var books = contents.Books.Count == 1 ? "1 book" : $"{contents.Books.Count} books";
            var format = contents.Format == ListFileFormat.Csv ? "CSV" : "text";
            var problems = contents.Problems.Count == 0 ? ""
                : $"; lines not read: {string.Join(", ", contents.Problems.Select(p => $"{p.Line} ({p.Reason})"))}";
            var shelf = entry.Shelf is not null && !contents.HasShelfColumn ? "; no shelf column, so 'shelf' is ignored" : "";
            output.WriteLine($"  {AutoDownloaderJobNames.FileList(entry, i)}: {entry.Path}: {books} ({format}){problems}{shelf}");
        }
    }
}
