using System.Net.Http.Headers;
using Anthropic;

namespace IgnoreListBot;

public sealed record BotOptions(string ListPath, string ListBranch, string ModBaseUrl)
{
    public const string DefaultListPath = "ignored-updates.json";
    public const string DefaultListBranch = "ignore-list";
}

public static class Labels
{
    public const string Suggestion = "ignore-suggestion";
    public const string Approved = "ignore-approved";

    public static readonly IReadOnlyList<string> States =
    [
        "ignore-valid",
        "ignore-invalid",
        "ignore-duplicate",
        "ignore-needs-info",
    ];

    public static string ForOutcome(TriageOutcome outcome)
    {
        return outcome switch
        {
            TriageOutcome.Valid => "ignore-valid",
            TriageOutcome.Duplicate => "ignore-duplicate",
            TriageOutcome.Invalid => "ignore-invalid",
            _ => "ignore-needs-info",
        };
    }
}

internal static class Program
{
    private const string UserAgent = "SPT-Check-Mods-IgnoreListBot";

    public static async Task<int> Main(string[] args)
    {
        var command = args.FirstOrDefault();
        if (command is not ("triage" or "publish"))
        {
            Console.Error.WriteLine("Usage: IgnoreListBot <triage|publish>");
            return 2;
        }

        var token = Required("GITHUB_TOKEN");
        var repository = Required("GITHUB_REPOSITORY");
        if (!int.TryParse(Required("ISSUE_NUMBER"), out var issueNumber))
        {
            Console.Error.WriteLine("ISSUE_NUMBER must be a number.");
            return 2;
        }

        var options = new BotOptions(
            Optional("IGNORE_LIST_PATH") ?? BotOptions.DefaultListPath,
            Optional("IGNORE_LIST_BRANCH") ?? BotOptions.DefaultListBranch,
            Optional("FORGE_MOD_URL") ?? "https://sp-mod.com/mod/"
        );

        using var gitHubHttp = CreateHttpClient();
        using var forgeHttp = CreateHttpClient();
        using var discordHttp = CreateHttpClient();

        var gitHub = new GitHubClient(gitHubHttp, repository, token);
        var catalog = new ForgeCatalog(forgeHttp, Optional("FORGE_API_URL") ?? "https://sp-mod.com/api/v0/");
        var validator = new SuggestionValidator(catalog);
        var discord = new DiscordNotifier(discordHttp, Optional("DISCORD_WEBHOOK_URL"));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(5));

        if (command == "publish")
        {
            return await new PublishCommand(gitHub, validator, discord, options).RunAsync(
                issueNumber,
                cancellation.Token
            );
        }

        var classifier = Optional("ANTHROPIC_API_KEY") is null
            ? null
            : new IssueClassifier(
                new AnthropicClient(),
                Optional("IGNORE_TRIAGE_MODEL") ?? IssueClassifier.DefaultModel
            );
        return await new TriageCommand(gitHub, validator, classifier, discord, options).RunAsync(
            issueNumber,
            cancellation.Token
        );
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue(UserAgent, "1.0"));
        return client;
    }

    private static string Required(string name)
    {
        return Optional(name) ?? throw new InvalidOperationException($"Environment variable {name} is required.");
    }

    private static string? Optional(string name)
    {
        var value = Environment.GetEnvironmentVariable(name);
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}
