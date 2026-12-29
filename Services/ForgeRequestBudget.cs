using System.Globalization;
using CheckMods.Models;
using Microsoft.Extensions.Logging;

namespace CheckMods.Services;

/// <summary>
/// Tracks Forge requests across runs and keeps them beneath a per-minute and a per-day allowance.
/// </summary>
/// <param name="maxRequestsPerMinute">Requests allowed in any 60 second span.</param>
/// <param name="maxRequestsPerDay">Requests allowed in any 24 hour span.</param>
/// <param name="historyFilePath">File the request times are kept in between runs, or null to keep them in memory.</param>
/// <param name="timeProvider">Source of the current time.</param>
/// <param name="logger">Logger for history file problems.</param>
internal sealed class ForgeRequestBudget(
    int maxRequestsPerMinute,
    int maxRequestsPerDay,
    string? historyFilePath,
    TimeProvider timeProvider,
    ILogger logger
)
{
    private static readonly TimeSpan _minuteWindow = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan _dayWindow = TimeSpan.FromHours(24);

    private readonly Lock _lock = new();
    private readonly int _maxRequestsPerMinute = Math.Max(1, maxRequestsPerMinute);
    private readonly int _maxRequestsPerDay = Math.Max(1, maxRequestsPerDay);
    private List<DateTimeOffset>? _requestTimes;

    /// <summary>
    /// Records a request made now and returns zero, or returns how long to wait before a request may be made.
    /// </summary>
    /// <exception cref="ForgeRateLimitedException">Thrown when the daily allowance is used up.</exception>
    public TimeSpan Reserve()
    {
        lock (_lock)
        {
            var now = timeProvider.GetUtcNow();
            var requestTimes = _requestTimes ??= LoadHistory(now);
            requestTimes.RemoveAll(time => time <= now - _dayWindow);

            if (requestTimes.Count >= _maxRequestsPerDay)
            {
                throw new ForgeRateLimitedException(requestTimes[^_maxRequestsPerDay] + _dayWindow);
            }

            var requestsThisMinute = requestTimes.Count(time => time > now - _minuteWindow);
            if (requestsThisMinute >= _maxRequestsPerMinute)
            {
                return requestTimes[^_maxRequestsPerMinute] + _minuteWindow - now;
            }

            requestTimes.Add(now);
            AppendToHistory(now);
            return TimeSpan.Zero;
        }
    }

    /// <summary>
    /// Reads the request times of the last 24 hours from the history file and rewrites it without older entries.
    /// </summary>
    private List<DateTimeOffset> LoadHistory(DateTimeOffset now)
    {
        List<DateTimeOffset> requestTimes = [];
        if (string.IsNullOrWhiteSpace(historyFilePath))
        {
            return requestTimes;
        }

        try
        {
            if (!File.Exists(historyFilePath))
            {
                return requestTimes;
            }

            requestTimes = File.ReadAllLines(historyFilePath)
                .Select(line =>
                    long.TryParse(line, NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
                    && ticks <= DateTimeOffset.MaxValue.UtcTicks
                        ? new DateTimeOffset(ticks, TimeSpan.Zero)
                        : (DateTimeOffset?)null
                )
                .OfType<DateTimeOffset>()
                .Where(time => time > now - _dayWindow && time <= now)
                .Order()
                .ToList();

            File.WriteAllLines(historyFilePath, requestTimes.Select(FormatHistoryLine));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogDebug(ex, "Could not read the Forge request history");
        }

        return requestTimes;
    }

    private void AppendToHistory(DateTimeOffset requestTime)
    {
        if (string.IsNullOrWhiteSpace(historyFilePath))
        {
            return;
        }

        try
        {
            var directory = Path.GetDirectoryName(historyFilePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.AppendAllLines(historyFilePath, [FormatHistoryLine(requestTime)]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogDebug(ex, "Could not write the Forge request history");
        }
    }

    private static string FormatHistoryLine(DateTimeOffset requestTime)
    {
        return requestTime.UtcTicks.ToString(CultureInfo.InvariantCulture);
    }
}
