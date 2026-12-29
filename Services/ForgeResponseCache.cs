using System.Text.Json;
using System.Text.Json.Serialization;
using CheckMods.Services.Interfaces;
using Microsoft.Extensions.Logging;

namespace CheckMods.Services;

/// <summary>
/// Keeps individual Forge answers in memory for the run and in a JSON file between runs.
/// </summary>
/// <param name="filePath">File the answers are kept in between runs, or null to keep them in memory only.</param>
/// <param name="lifetime">How long an answer is kept after it is saved.</param>
/// <param name="timeProvider">Source of the current time.</param>
/// <param name="logger">Logger for cache file problems.</param>
public sealed class ForgeResponseCache(
    string? filePath,
    TimeSpan lifetime,
    TimeProvider timeProvider,
    ILogger<ForgeResponseCache> logger
) : IForgeResponseCache
{
    private const int FileFormatVersion = 1;

    private readonly Lock _lock = new();
    private Dictionary<string, Entry>? _entries;

    /// <inheritdoc />
    public bool UseSaved { get; set; } = true;

    /// <inheritdoc />
    public ForgeCacheSummary? GetSavedSummary()
    {
        lock (_lock)
        {
            var now = timeProvider.GetUtcNow();
            var saved = Entries().Values.Where(entry => !entry.StoredThisRun && IsWithinLifetime(entry, now)).ToList();

            return saved.Count == 0
                ? null
                : new ForgeCacheSummary(saved.Count, saved.Min(entry => entry.SavedAt), lifetime);
        }
    }

    /// <inheritdoc />
    public bool TryGet<T>(string key, out T? value)
    {
        value = default;

        lock (_lock)
        {
            if (!Entries().TryGetValue(key, out var entry))
            {
                return false;
            }

            if (!entry.StoredThisRun && !(UseSaved && IsWithinLifetime(entry, timeProvider.GetUtcNow())))
            {
                return false;
            }

            try
            {
                value = entry.Value.Deserialize<T>();
                return true;
            }
            catch (JsonException ex)
            {
                logger.LogDebug(ex, "Could not read the saved Forge answer for {Key}", key);
                return false;
            }
        }
    }

    /// <inheritdoc />
    public void Set<T>(string key, T value)
    {
        lock (_lock)
        {
            Entries()[key] = new Entry
            {
                SavedAt = timeProvider.GetUtcNow(),
                Value = JsonSerializer.SerializeToElement(value),
                StoredThisRun = true,
            };
        }
    }

    /// <inheritdoc />
    public void Save()
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return;
        }

        lock (_lock)
        {
            var now = timeProvider.GetUtcNow();
            var unexpired = Entries()
                .Where(pair => IsWithinLifetime(pair.Value, now))
                .ToDictionary(pair => pair.Key, pair => pair.Value);

            try
            {
                var directory = Path.GetDirectoryName(filePath);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                var temporaryPath = filePath + ".tmp";
                File.WriteAllText(
                    temporaryPath,
                    JsonSerializer.Serialize(new CacheFile { Version = FileFormatVersion, Entries = unexpired })
                );
                File.Move(temporaryPath, filePath, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogDebug(ex, "Could not write the saved Forge answers");
            }
        }
    }

    private bool IsWithinLifetime(Entry entry, DateTimeOffset now)
    {
        return entry.SavedAt <= now && entry.SavedAt + lifetime > now;
    }

    /// <summary>
    /// Returns the entries, reading them from the cache file on first use.
    /// </summary>
    private Dictionary<string, Entry> Entries()
    {
        if (_entries is not null)
        {
            return _entries;
        }

        _entries = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return _entries;
        }

        try
        {
            var file = JsonSerializer.Deserialize<CacheFile>(File.ReadAllText(filePath));
            if (file is { Version: FileFormatVersion, Entries: not null })
            {
                foreach (var (key, entry) in file.Entries)
                {
                    _entries[key] = entry;
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            logger.LogDebug(ex, "Could not read the saved Forge answers");
        }

        return _entries;
    }

    private sealed class CacheFile
    {
        public int Version { get; set; }

        public Dictionary<string, Entry>? Entries { get; set; }
    }

    private sealed class Entry
    {
        public DateTimeOffset SavedAt { get; set; }

        public JsonElement Value { get; set; }

        [JsonIgnore]
        public bool StoredThisRun { get; set; }
    }
}
