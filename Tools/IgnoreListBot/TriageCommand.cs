namespace IgnoreListBot;

/// <summary>Reviews one issue: detects an ignore suggestion, validates it, then comments and labels.</summary>
public sealed class TriageCommand(
    GitHubClient gitHub,
    SuggestionValidator validator,
    IssueClassifier? classifier,
    DiscordNotifier discord,
    BotOptions options
)
{
    public async Task<int> RunAsync(int issueNumber, CancellationToken cancellationToken)
    {
        var issue = await gitHub.GetIssueAsync(issueNumber, cancellationToken);
        if (issue is null || issue.State != "open" || issue.Labels.Contains(Labels.Approved))
        {
            Console.WriteLine($"Issue #{issueNumber} is not an open, unapproved issue. Nothing to do.");
            return 0;
        }

        var templated = issue.Labels.Contains(Labels.Suggestion);
        var parsed = IssueParser.Parse(issue.Body);
        var classification = await ClassifyAsync(issue, templated || parsed.Count > 0, cancellationToken);

        var isSuggestion = templated || parsed.Count > 0 || classification?.IsIgnoreSuggestion == true;
        var entries =
            parsed.Count > 0 ? parsed
            : classification is not null ? IssueClassifier.ToEntries(classification)
            : [];

        var listFile = await gitHub.GetFileAsync(options.ListPath, options.ListBranch, cancellationToken);
        var existing = IgnoreListDocument.Parse(listFile.Content);
        var results = isSuggestion ? await validator.ValidateAsync(entries, existing, cancellationToken) : [];
        var outcome = ReviewComment.Decide(isSuggestion, results);
        Console.WriteLine($"Issue #{issueNumber}: {outcome} ({results.Count} entries).");

        if (outcome == TriageOutcome.NotASuggestion)
        {
            return 0;
        }

        var body = ReviewComment.Build(outcome, results, classification?.ReviewerNote, options.ModBaseUrl);
        var comments = await gitHub.ListCommentsAsync(issueNumber, cancellationToken);
        var previous = comments.LastOrDefault(c =>
            c.AuthorLogin == GitHubClient.BotLogin && c.Body.Contains(ReviewComment.Marker)
        );
        await gitHub.UpsertCommentAsync(issueNumber, previous?.Id, body, cancellationToken);

        await ApplyLabelsAsync(issue, outcome, cancellationToken);

        if (outcome == TriageOutcome.Duplicate)
        {
            await gitHub.CloseIssueAsync(issueNumber, "not_planned", cancellationToken);
        }

        if (outcome == TriageOutcome.Valid)
        {
            await discord.NotifyAsync(ReviewMessage(issue, results), cancellationToken);
        }

        return 0;
    }

    private async Task<Classification?> ClassifyAsync(Issue issue, bool optional, CancellationToken cancellationToken)
    {
        if (classifier is null)
        {
            Console.WriteLine("No Anthropic API key configured, skipping the AI review.");
            return null;
        }

        try
        {
            return await classifier.ClassifyAsync(issue, cancellationToken);
        }
        catch (Exception exception) when (optional && exception is not OperationCanceledException)
        {
            Console.WriteLine($"AI review failed, continuing without it: {exception.Message}");
            return null;
        }
    }

    private async Task ApplyLabelsAsync(Issue issue, TriageOutcome outcome, CancellationToken cancellationToken)
    {
        var state = Labels.ForOutcome(outcome);
        foreach (var stale in Labels.States.Where(l => l != state && issue.Labels.Contains(l)))
        {
            await gitHub.RemoveLabelAsync(issue.Number, stale, cancellationToken);
        }

        await gitHub.AddLabelsAsync(issue.Number, [Labels.Suggestion, state], cancellationToken);
    }

    private static string ReviewMessage(Issue issue, IReadOnlyCollection<EntryResult> results)
    {
        var lines = results
            .Where(r => r.Verdict == Verdict.Valid)
            .Select(r =>
                $"- {ReviewComment.Sanitize(r.Entry.Name, 80)}: {r.Entry.LocalVersion} to {r.Entry.IgnoredLatestVersion}"
            );
        return $"Ignore list suggestion ready for review: #{issue.Number}\n{string.Join('\n', lines)}\n<{issue.Url}>";
    }
}
