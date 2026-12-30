using System.Text.Json;
using QueueCanary.Core;

namespace QueueCanary.GitHub;

public sealed record ApiBudget(int Remaining, int Limit, int Reset)
{
    // Keep a reserve for interactive work, including the high-priority watchlist.
    public bool Low => Remaining < Math.Max(100, Limit / 5);
}

public sealed class OwnerDiscovery(IGitHubApi api, TimeProvider clock)
{
    public async Task<ApiBudget> BudgetAsync(CancellationToken token)
    {
        var data = await api.GetAsync("rate_limit", token);
        var core = data.GetProperty("resources").GetProperty("core");
        return new(core.GetProperty("remaining").GetInt32(), core.GetProperty("limit").GetInt32(),
            core.GetProperty("reset").GetInt32());
    }

    public async Task<Repository[]> ListAsync(string login, string owner, IEnumerable<Repository> watched,
        CancellationToken token)
    {
        var user = await GitHubAccount.ReadAsync(api, token);
        if (!string.Equals(user.Login, login, StringComparison.OrdinalIgnoreCase))
            throw new AccountChangedException();

        bool personal = owner == login;
        string prefix = personal ? "user/repos?affiliation=owner&visibility=all"
            : $"users/{Uri.EscapeDataString(owner)}/repos?type=owner";
        var skip = watched.Where(p => p.Owner == owner).Select(p => p.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var result = new Dictionary<string, Repository>(StringComparer.OrdinalIgnoreCase);
        for (int page = 1; page <= 100; page++)
        {
            var items = await api.GetAsync($"{prefix}&sort=full_name&direction=asc&per_page=100&page={page}", token);
            foreach (var item in items.EnumerateArray())
            {
                var actual = item.GetProperty("owner").GetProperty("login").GetString();
                if (!string.Equals(actual, owner, StringComparison.OrdinalIgnoreCase)) continue;
                if (!personal && item.GetProperty("private").GetBoolean()) continue;
                var name = item.GetProperty("name").GetString();
                if (string.IsNullOrWhiteSpace(name)) throw new FeedException("Invalid repository");
                if (skip.Contains(name)) continue;
                if (!result.TryAdd(name, new Repository(name, owner, name, false)))
                    throw new FeedException("Repository list changed");
            }
            if (items.GetArrayLength() < 100) return result.Values.ToArray();
        }
        throw new FeedException("Incomplete repository list");
    }

    public async Task<ProjectSample[]> ReadBatchAsync(ProjectSample[] batch, CancellationToken token)
    {
        var feed = new ActionsFeed(api, clock);
        var result = new ProjectSample[batch.Length];
        await Parallel.ForEachAsync(Enumerable.Range(0, batch.Length),
            new ParallelOptions { MaxDegreeOfParallelism = 2, CancellationToken = token }, async (i, ct) =>
            {
                try { result[i] = await feed.Fetch(batch[i], ct); }
                catch (Exception e) when (e is not (OperationCanceledException or FeedException { SignInRequired: true }))
                {
                    result[i] = batch[i] with { Error = e is FeedException ? e.Message : "Invalid GitHub response" };
                }
            });
        return result;
    }
}
