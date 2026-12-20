namespace IgnoreListBot;

/// <summary>Adds an approved issue's validated entries to the published ignore list and closes the issue.</summary>
public sealed class PublishCommand(
    GitHubClient gitHub,
    SuggestionValidator validator,
    DiscordNotifier discord,
    BotOptions options
)
{
    private const int MaxCommitAttempts = 4;

    public async Task<int> RunAsync(int issueNumber, CancellationToken cancellationToken)
    {
        var issue = await gitHub.GetIssueAsync(issueNumber, cancellationToken);
        if (issue is null || !issue.Labels.Contains(Labels.Approved))
        {
            Console.WriteLine($"Issue #{issueNumber} is not an approved issue. Nothing to do.");
            return 0;
        }

        var comments = await gitHub.ListCommentsAsync(issueNumber, cancellationToken);
        var review = comments.LastOrDefault(c =>
            c.AuthorLogin == GitHubClient.BotLogin && c.Body.Contains(ReviewComment.Marker)
        );
        var approved = review is null ? [] : ReviewComment.ReadPayload(review.Body);

        for (var attempt = 1; attempt <= MaxCommitAttempts; attempt++)
        {
            var file = await gitHub.GetFileAsync(options.ListPath, options.ListBranch, cancellationToken);
            var existing = IgnoreListDocument.Parse(file.Content);
            var results = await validator.ValidateAsync(approved, existing, cancellationToken);
            var additions = results.Where(r => r.Verdict == Verdict.Valid).Select(r => r.Entry).ToList();
            var merged = IgnoreListDocument.Merge(existing, additions, out var added);

            if (added == 0)
            {
                return await RejectAsync(issueNumber, cancellationToken);
            }

            var message = $"chore(ignore-list): add {Count(added)} from #{issueNumber}";
            var commitUrl = await gitHub.PutFileAsync(
                options.ListPath,
                options.ListBranch,
                IgnoreListDocument.Serialize(merged),
                file.Sha,
                message,
                cancellationToken
            );
            if (commitUrl is null)
            {
                Console.WriteLine($"The list changed during attempt {attempt}, retrying.");
                continue;
            }

            var summary = $"Published {Count(added)} to the community ignore list in {commitUrl}.";
            await gitHub.UpsertCommentAsync(issueNumber, null, summary, cancellationToken);
            await gitHub.CloseIssueAsync(issueNumber, "completed", cancellationToken);
            await discord.NotifyAsync(
                $"Ignore list updated from #{issueNumber}: {Count(added)} added.",
                cancellationToken
            );
            Console.WriteLine(summary);
            return 0;
        }

        Console.Error.WriteLine("Could not commit the ignore list after several attempts.");
        return 1;
    }

    private async Task<int> RejectAsync(int issueNumber, CancellationToken cancellationToken)
    {
        const string Reason =
            "Nothing was published. This issue has no reviewed entries that are still valid and not already on the "
            + "list. Edit the issue to run the review again, then re-apply the `ignore-approved` label.";
        await gitHub.UpsertCommentAsync(issueNumber, null, Reason, cancellationToken);
        await gitHub.RemoveLabelAsync(issueNumber, Labels.Approved, cancellationToken);
        Console.WriteLine("Nothing to publish.");
        return 0;
    }

    private static string Count(int entries)
    {
        return entries == 1 ? "1 entry" : $"{entries} entries";
    }
}
