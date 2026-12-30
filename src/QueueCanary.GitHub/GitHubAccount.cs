namespace QueueCanary.GitHub;

public sealed class AccountChangedException() : Exception("GitHub account changed · refresh to reconnect");

// An identity read can fail independently of repository access. Only known
// temporary failures permit keeping a previously verified snapshot on screen.
public sealed class AccountReadException(Exception error)
    : Exception(error is FeedException ? error.Message : "Invalid GitHub account", error)
{
    public bool Temporary => Message is "GitHub timed out" or "GitHub unavailable" or "Rate limited";
}

public sealed record GitHubAccount(long Id, string Login)
{
    public static async Task<GitHubAccount> ReadAsync(IGitHubApi api, CancellationToken token)
    {
        try
        {
            var user = await api.GetAsync("user", token);
            var login = user.GetProperty("login").GetString();
            if (!user.TryGetProperty("id", out var value) || !value.TryGetInt64(out long id) ||
                id <= 0 || string.IsNullOrWhiteSpace(login))
                throw new FeedException("Invalid GitHub account");
            return new(id, login);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            throw new AccountReadException(error);
        }
    }
}
