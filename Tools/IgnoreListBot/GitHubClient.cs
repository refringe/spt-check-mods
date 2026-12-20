using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;

namespace IgnoreListBot;

public sealed record Issue(
    int Number,
    string Title,
    string Body,
    string State,
    string Url,
    IReadOnlyList<string> Labels
);

public sealed record IssueComment(long Id, string Body, string AuthorLogin);

public sealed record RepoFile(string Content, string? Sha);

/// <summary>The GitHub REST calls the bot needs, scoped to one repository.</summary>
public sealed class GitHubClient
{
    public const string BotLogin = "github-actions[bot]";

    private readonly HttpClient _http;
    private readonly string _repo;

    public GitHubClient(HttpClient http, string repository, string token)
    {
        _http = http;
        _repo = $"https://api.github.com/repos/{repository}";
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        _http.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
    }

    public async Task<Issue?> GetIssueAsync(int number, CancellationToken cancellationToken)
    {
        var node = await SendAsync(HttpMethod.Get, $"{_repo}/issues/{number}", null, cancellationToken);
        if (node is null || node["pull_request"] is not null)
        {
            return null;
        }

        return new Issue(
            number,
            node["title"]?.GetValue<string>() ?? "",
            node["body"]?.GetValue<string>() ?? "",
            node["state"]?.GetValue<string>() ?? "open",
            node["html_url"]?.GetValue<string>() ?? "",
            node["labels"]?.AsArray().Select(l => l?["name"]?.GetValue<string>() ?? "").ToList() ?? []
        );
    }

    public async Task<List<IssueComment>> ListCommentsAsync(int number, CancellationToken cancellationToken)
    {
        var comments = new List<IssueComment>();
        for (var page = 1; page <= 10; page++)
        {
            var url = $"{_repo}/issues/{number}/comments?per_page=100&page={page}";
            var batch = (await SendAsync(HttpMethod.Get, url, null, cancellationToken))?.AsArray() ?? [];
            comments.AddRange(
                batch.Select(c => new IssueComment(
                    c?["id"]?.GetValue<long>() ?? 0,
                    c?["body"]?.GetValue<string>() ?? "",
                    c?["user"]?["login"]?.GetValue<string>() ?? ""
                ))
            );
            if (batch.Count < 100)
            {
                break;
            }
        }

        return comments;
    }

    /// <summary>Creates the comment, or replaces the body of an existing one when an id is given.</summary>
    public async Task UpsertCommentAsync(int number, long? commentId, string body, CancellationToken cancellationToken)
    {
        var payload = new JsonObject { ["body"] = body };
        if (commentId is null)
        {
            await SendAsync(HttpMethod.Post, $"{_repo}/issues/{number}/comments", payload, cancellationToken);
        }
        else
        {
            await SendAsync(HttpMethod.Patch, $"{_repo}/issues/comments/{commentId}", payload, cancellationToken);
        }
    }

    public async Task AddLabelsAsync(int number, IEnumerable<string> labels, CancellationToken cancellationToken)
    {
        var payload = new JsonObject { ["labels"] = new JsonArray(labels.Select(l => (JsonNode)l).ToArray()) };
        await SendAsync(HttpMethod.Post, $"{_repo}/issues/{number}/labels", payload, cancellationToken);
    }

    public async Task RemoveLabelAsync(int number, string label, CancellationToken cancellationToken)
    {
        var url = $"{_repo}/issues/{number}/labels/{Uri.EscapeDataString(label)}";
        await SendAsync(HttpMethod.Delete, url, null, cancellationToken);
    }

    public async Task CloseIssueAsync(int number, string reason, CancellationToken cancellationToken)
    {
        var payload = new JsonObject { ["state"] = "closed", ["state_reason"] = reason };
        await SendAsync(HttpMethod.Patch, $"{_repo}/issues/{number}", payload, cancellationToken);
    }

    public async Task<RepoFile> GetFileAsync(string path, string branch, CancellationToken cancellationToken)
    {
        var url = $"{_repo}/contents/{path}?ref={Uri.EscapeDataString(branch)}";
        var node = await SendAsync(HttpMethod.Get, url, null, cancellationToken);
        if (node is null)
        {
            return new RepoFile("", null);
        }

        var encoded = node["content"]?.GetValue<string>() ?? "";
        return new RepoFile(
            Encoding.UTF8.GetString(Convert.FromBase64String(encoded)),
            node["sha"]?.GetValue<string>()
        );
    }

    /// <summary>Commits the file to the branch, returning null when the file changed underneath.</summary>
    public async Task<string?> PutFileAsync(
        string path,
        string branch,
        string content,
        string? sha,
        string message,
        CancellationToken cancellationToken
    )
    {
        var payload = new JsonObject
        {
            ["message"] = message,
            ["branch"] = branch,
            ["content"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(content)),
        };
        if (sha is not null)
        {
            payload["sha"] = sha;
        }

        using var request = new HttpRequestMessage(HttpMethod.Put, $"{_repo}/contents/{path}")
        {
            Content = JsonContent.Create(payload),
        };
        using var response = await _http.SendAsync(request, cancellationToken);
        if (response.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        var node = JsonNode.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return node?["commit"]?["html_url"]?.GetValue<string>() ?? "";
    }

    private async Task<JsonNode?> SendAsync(
        HttpMethod method,
        string url,
        JsonNode? payload,
        CancellationToken cancellationToken
    )
    {
        using var request = new HttpRequestMessage(method, url);
        if (payload is not null)
        {
            request.Content = JsonContent.Create(payload);
        }

        using var response = await _http.SendAsync(request, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        return string.IsNullOrWhiteSpace(body) ? null : JsonNode.Parse(body);
    }
}
