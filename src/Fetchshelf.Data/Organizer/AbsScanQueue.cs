namespace Fetchshelf.Data.Organizer;

/// <summary>Takes the library folders whose files changed, for an Audiobookshelf library scan.</summary>
public interface IAbsScanQueue
{
    /// <summary>Notes a folder whose files were added, moved or removed. Never blocks and never throws.</summary>
    void Add(string fetchshelfPath);
}

/// <summary>
/// The folders changed since the last scan was asked for (`[audiobookshelf] scan_library`), with when the last one came,
/// so the scans can wait for a quiet moment and cover every change of a run at once.
/// </summary>
public sealed class AbsScanQueue(TimeProvider timeProvider) : IAbsScanQueue
{
    private readonly object _lock = new();
    private readonly HashSet<string> _paths = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _added = new(0);

    /// <summary>When the latest folder was added; null when none is waiting.</summary>
    public DateTimeOffset? LastAddedAt { get; private set; }

    public void Add(string fetchshelfPath)
    {
        lock (_lock)
        {
            _paths.Add(fetchshelfPath);
            LastAddedAt = timeProvider.GetUtcNow();
        }

        if (_added.CurrentCount == 0)
        {
            _added.Release();
        }
    }

    /// <summary>Waits until a folder has been added since the last <see cref="Take"/>.</summary>
    public async Task WaitAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            lock (_lock)
            {
                if (_paths.Count > 0)
                {
                    return;
                }
            }

            await _added.WaitAsync(cancellationToken);
        }
    }

    /// <summary>The folders waiting, which are then no longer waiting; a folder added after this waits for the next round.</summary>
    public IReadOnlyList<string> Take()
    {
        lock (_lock)
        {
            var paths = _paths.ToList();
            _paths.Clear();
            LastAddedAt = null;
            return paths;
        }
    }
}
