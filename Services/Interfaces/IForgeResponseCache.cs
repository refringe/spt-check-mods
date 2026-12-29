namespace CheckMods.Services.Interfaces;

/// <summary>
/// Describes the Forge answers saved by earlier runs that are still within their lifetime.
/// </summary>
/// <param name="Count">Number of saved answers.</param>
/// <param name="OldestSavedAt">When the oldest of them was saved.</param>
/// <param name="Lifetime">How long an answer is kept after it is saved.</param>
public readonly record struct ForgeCacheSummary(int Count, DateTimeOffset OldestSavedAt, TimeSpan Lifetime);

/// <summary>
/// Keeps individual Forge answers for the length of a run and, on disk, between runs.
/// </summary>
public interface IForgeResponseCache
{
    /// <summary>
    /// Whether answers saved by earlier runs may be read. Answers stored during this run can always be read.
    /// </summary>
    bool UseSaved { get; set; }

    /// <summary>
    /// Describes the answers saved by earlier runs, or returns null when there are none.
    /// </summary>
    ForgeCacheSummary? GetSavedSummary();

    /// <summary>
    /// Reads the answer stored under a key.
    /// </summary>
    /// <param name="key">The key the answer was stored under.</param>
    /// <param name="value">The stored answer, which may itself be null.</param>
    /// <returns>True when a readable answer is stored under the key.</returns>
    bool TryGet<T>(string key, out T? value);

    /// <summary>
    /// Stores an answer under a key, replacing any earlier one.
    /// </summary>
    void Set<T>(string key, T value);

    /// <summary>
    /// Writes the unexpired answers to disk.
    /// </summary>
    void Save();
}
