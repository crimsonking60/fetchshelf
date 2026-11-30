using System.Collections.Concurrent;

namespace Fetchshelf.Web.Login;

/// <summary>
/// Slows down guessing the password: after <see cref="MaxFailures"/> wrong passwords from one address within
/// <see cref="Window"/>, the login page turns that address away until the oldest of them is that long ago. Only failures
/// count, so logging in now and then is never held up. Kept in memory: a restart starts afresh.
/// </summary>
public sealed class LoginThrottle(TimeProvider time)
{
    public const int MaxFailures = 5;

    public static readonly TimeSpan Window = TimeSpan.FromMinutes(15);

    /// <summary>The most addresses remembered; past it the oldest failures are forgotten first.</summary>
    private const int MaxAddresses = 1000;

    private readonly ConcurrentDictionary<string, Queue<DateTimeOffset>> _failures = new(StringComparer.Ordinal);

    /// <summary>How long <paramref name="address"/> must wait before trying again; null when it may try now.</summary>
    public TimeSpan? WaitFor(string address)
    {
        if (!_failures.TryGetValue(address, out var failures))
        {
            return null;
        }

        lock (failures)
        {
            var now = time.GetUtcNow();
            Forget(failures, now);
            return failures.Count >= MaxFailures ? failures.Peek() + Window - now : null;
        }
    }

    /// <summary>Counts a wrong password from <paramref name="address"/>.</summary>
    public void Failed(string address)
    {
        if (_failures.Count >= MaxAddresses)
        {
            Prune();
        }

        var failures = _failures.GetOrAdd(address, _ => new Queue<DateTimeOffset>());
        lock (failures)
        {
            var now = time.GetUtcNow();
            Forget(failures, now);
            failures.Enqueue(now);
        }
    }

    /// <summary>Forgets the failures of <paramref name="address"/>, once it has logged in.</summary>
    public void Succeeded(string address) => _failures.TryRemove(address, out _);

    private static void Forget(Queue<DateTimeOffset> failures, DateTimeOffset now)
    {
        while (failures.Count > 0 && failures.Peek() + Window <= now)
        {
            failures.Dequeue();
        }
    }

    private void Prune()
    {
        var now = time.GetUtcNow();
        foreach (var (address, failures) in _failures)
        {
            bool empty;
            lock (failures)
            {
                Forget(failures, now);
                empty = failures.Count == 0;
            }

            if (empty)
            {
                _failures.TryRemove(address, out _);
            }
        }

        // Still full: every remembered address failed recently. Make room by dropping the ones whose last try is oldest.
        if (_failures.Count >= MaxAddresses)
        {
            foreach (var address in _failures.OrderBy(pair => LastFailure(pair.Value)).Take(_failures.Count - (MaxAddresses / 2)).Select(pair => pair.Key))
            {
                _failures.TryRemove(address, out _);
            }
        }
    }

    private static DateTimeOffset LastFailure(Queue<DateTimeOffset> failures)
    {
        lock (failures)
        {
            return failures.Count == 0 ? DateTimeOffset.MinValue : failures.Last();
        }
    }
}
