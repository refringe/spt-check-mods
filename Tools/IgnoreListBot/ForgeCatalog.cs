using System.Net;
using System.Text.Json.Nodes;

namespace IgnoreListBot;

/// <summary>Reads mods and their published versions from the Forge API.</summary>
public sealed class ForgeCatalog(HttpClient httpClient, string baseUrl) : IModCatalog
{
    private const int MaxVersionPages = 20;

    public async Task<CatalogMod?> GetModAsync(int modId, CancellationToken cancellationToken = default)
    {
        var mod = await GetJsonAsync($"{baseUrl}mod/{modId}?fields=guid,name", cancellationToken);
        if (mod?["data"] is not JsonObject data)
        {
            return null;
        }

        var versions = new List<string>();
        var url = $"{baseUrl}mod/{modId}/versions?fields=version&per_page=50";
        for (var page = 0; page < MaxVersionPages && url is not null; page++)
        {
            var response = await GetJsonAsync(url, cancellationToken);
            foreach (var version in response?["data"]?.AsArray() ?? [])
            {
                if (version?["version"]?.GetValue<string>() is { } value)
                {
                    versions.Add(value);
                }
            }

            url = response?["links"]?["next"]?.GetValue<string>();
        }

        return new CatalogMod(
            modId,
            data["name"]?.GetValue<string>() ?? $"Mod {modId}",
            data["guid"]?.GetValue<string>(),
            versions
        );
    }

    public async Task<CatalogMod?> FindByGuidAsync(string guid, CancellationToken cancellationToken = default)
    {
        var url = $"{baseUrl}mods?filter[guid]={Uri.EscapeDataString(guid)}&fields=guid,name";
        var response = await GetJsonAsync(url, cancellationToken);
        foreach (var mod in response?["data"]?.AsArray() ?? [])
        {
            var isMatch = string.Equals(mod?["guid"]?.GetValue<string>(), guid, StringComparison.OrdinalIgnoreCase);
            if (isMatch && mod?["id"]?.GetValue<int>() is { } id)
            {
                return await GetModAsync(id, cancellationToken);
            }
        }

        return null;
    }

    private async Task<JsonNode?> GetJsonAsync(string url, CancellationToken cancellationToken)
    {
        using var response = await httpClient.GetAsync(url, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        return JsonNode.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
    }
}
