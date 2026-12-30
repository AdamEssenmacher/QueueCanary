namespace QueueCanary.GitHub;

public sealed class AccountChangedException() : Exception("GitHub account changed · refresh to reconnect");

public sealed record GitHubAccount(long Id, string Login)
{
    public static async Task<GitHubAccount> ReadAsync(IGitHubApi api, CancellationToken token)
    {
        var user = await api.GetAsync("user", token);
        var login = user.GetProperty("login").GetString();
        if (!user.TryGetProperty("id", out var value) || !value.TryGetInt64(out long id) ||
            id <= 0 || string.IsNullOrWhiteSpace(login))
            throw new FeedException("Invalid GitHub account");
        return new(id, login);
    }
}
