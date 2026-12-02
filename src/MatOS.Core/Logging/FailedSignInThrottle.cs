namespace MatOS.Core.Logging;

/// <summary>
/// How many failed sign-ins reach the audit log (docs/ARCHITECTURE.md "Logging"). Anyone can send them, so a flood must neither fill the log nor push out who
/// did what: per name and address at most <see cref="PerKey"/> entries a minute, and at most <see cref="PerMinute"/> in all. The ones left out are counted, and
/// the next entry of that name and address says how many there were. A singleton; <see cref="LogStore.Clean"/> also keeps at most
/// <see cref="LogStore.MaxFailedSignIns"/> of them.
/// </summary>
public sealed class FailedSignInThrottle
{
    public const int PerKey = 3;
    public const int PerMinute = 20;

    /// <summary>The most names and addresses remembered; beyond that the oldest are forgotten.</summary>
    public const int MaxKeys = 2_000;

    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    private readonly object _lock = new();
    private readonly Dictionary<string, Counter> _keys = new(StringComparer.Ordinal);
    private DateTime _windowStart = DateTime.MinValue;
    private int _inWindow;

    /// <summary>Whether this failed sign-in gets an entry, and how many of the same name and address were left out before it.</summary>
    public (bool Record, int LeftOut) Next(string? name, string? ip, DateTime now)
    {
        var key = (name ?? string.Empty).Trim().ToLowerInvariant() + "\n" + (ip ?? string.Empty);
        lock (_lock)
        {
            if (now - _windowStart >= Window)
            {
                _windowStart = now;
                _inWindow = 0;
            }

            if (!_keys.TryGetValue(key, out var counter))
            {
                if (_keys.Count >= MaxKeys)
                {
                    foreach (var old in _keys.Where(k => now - k.Value.Start >= Window).Select(k => k.Key).ToList())
                    {
                        _keys.Remove(old);
                    }

                    if (_keys.Count >= MaxKeys)
                    {
                        _keys.Remove(_keys.MinBy(k => k.Value.Start).Key);
                    }
                }

                counter = new Counter { Start = now };
                _keys[key] = counter;
            }

            if (now - counter.Start >= Window)
            {
                counter.Start = now;
                counter.Recorded = 0;
            }

            if (counter.Recorded >= PerKey || _inWindow >= PerMinute)
            {
                counter.LeftOut++;
                return (false, 0);
            }

            counter.Recorded++;
            _inWindow++;
            var leftOut = counter.LeftOut;
            counter.LeftOut = 0;
            return (true, leftOut);
        }
    }

    private sealed class Counter
    {
        public DateTime Start { get; set; }

        public int Recorded { get; set; }

        public int LeftOut { get; set; }
    }
}
