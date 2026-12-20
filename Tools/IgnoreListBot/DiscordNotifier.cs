using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace IgnoreListBot;

/// <summary>Posts plain messages to a Discord webhook with mentions disabled.</summary>
public sealed class DiscordNotifier(HttpClient httpClient, string? webhookUrl)
{
    private const int MaxContentLength = 1900;

    public async Task NotifyAsync(string message, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(webhookUrl))
        {
            Console.WriteLine("No Discord webhook configured, skipping notification.");
            return;
        }

        var content = message.Length > MaxContentLength ? message[..MaxContentLength] + "..." : message;
        var payload = new JsonObject
        {
            ["content"] = content,
            ["allowed_mentions"] = new JsonObject { ["parse"] = new JsonArray() },
        };

        using var response = await httpClient.PostAsJsonAsync(webhookUrl, payload, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            Console.WriteLine($"Discord webhook returned {(int)response.StatusCode}.");
        }
    }
}
