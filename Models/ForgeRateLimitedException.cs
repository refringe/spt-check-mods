namespace CheckMods.Models;

/// <summary>
/// Thrown when the Forge rate limits requests for longer than the run is willing to wait.
/// </summary>
/// <param name="retryAt">The time from which the Forge accepts requests again.</param>
public sealed class ForgeRateLimitedException(DateTimeOffset retryAt)
    : Exception($"The Forge is rate limiting requests until {retryAt:u}.")
{
    /// <summary>
    /// The time from which the Forge accepts requests again.
    /// </summary>
    public DateTimeOffset RetryAt { get; } = retryAt;
}
