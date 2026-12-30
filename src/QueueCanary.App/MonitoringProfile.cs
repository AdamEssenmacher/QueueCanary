using System.Text.Json;
using System.Text.Json.Serialization;
using QueueCanary.Core;
using QueueCanary.GitHub;

namespace QueueCanary.App;

public sealed record MonitoringProfile(GitHubAccount Account, Repository[] Projects, string[] Watched,
    ReferenceLimits Limits)
{
    // Keep the existing SQLite partition. Never grant it to a recycled login.
    internal const long OriginalId = 8496021;
    public string HistoryKey => Account.Id == OriginalId ? "AdamEssenmacher" : $"github.com/{Account.Id}";
    public string Contributor => Projects.FirstOrDefault(p => p.Owner != Account.Login)?.Owner ?? "";
}

internal sealed record ProfileSettings(string[] Names, string[] Watched, ReferenceLimits Limits);

[JsonSerializable(typeof(ProfileSettings))]
internal partial class ProfileJson : JsonSerializerContext;

/// The host supplies user defaults. Tests and manual smoke sessions use memory only.
public sealed class ProfileStore(Func<string, string?> read, Action<string, string> write)
{
    public static ProfileStore InMemory()
    {
        Dictionary<string, string> preferences = [];
        return new(key => preferences.GetValueOrDefault(key), (key, value) => preferences[key] = value);
    }

    private static string Key(GitHubAccount account) => $"QueueCanary.Profile.github.com.{account.Id}.v2";

    public void Save(MonitoringProfile profile)
    {
        var settings = new ProfileSettings(profile.Projects.Select(p => p.Id).ToArray(), profile.Watched, profile.Limits);
        write(Key(profile.Account), JsonSerializer.Serialize(settings, ProfileJson.Default.ProfileSettings));
    }

    // A missing profile needs a first inventory read. Never seed from an incomplete list.
    public MonitoringProfile? Load(GitHubAccount account)
    {
        ProfileSettings? saved = null;
        if (read(Key(account)) is string json)
        {
            try { saved = JsonSerializer.Deserialize(json, ProfileJson.Default.ProfileSettings); }
            catch (JsonException) { throw new FeedException("Cannot read the saved monitoring profile"); }
            if (saved is not { Names.Length: > 0, Watched.Length: > 0, Limits.Valid: true } ||
                saved.Names.Any(n => string.IsNullOrWhiteSpace(n) || n is "." or ".." ||
                    n.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '.' or '_'))) ||
                saved.Names.Distinct(StringComparer.OrdinalIgnoreCase).Count() != saved.Names.Length)
                throw new FeedException("Invalid saved monitoring profile");
        }

        if (account.Id != MonitoringProfile.OriginalId)
            return saved == null ? null : Create(account, saved.Names.Select(name =>
                new Repository(name, account.Login, name)).ToArray(), saved.Watched, saved.Limits);

        Repository[] original = [
            new("oahu", account.Login, "OAHU"),
            new("AdamE.Firestore.Peerless", account.Login, "Peerless"),
            new("GoogleApisForiOSComponents", account.Login, "GoogleApisForiOSComponents"),
            new("Plugin.Firebase", "TobiasBuchholz", "Plugin.Firebase")
        ];
        return Create(account, original, saved?.Watched ?? read("QueueCanary.Watched.v1")?.Split(','),
            saved?.Limits ?? LegacyLimits());
    }

    public static MonitoringProfile Seed(GitHubAccount account, Repository[] inventory)
    {
        var initial = inventory.Where(p => p.Owner == account.Login)
            .OrderBy(p => p.Id, StringComparer.OrdinalIgnoreCase).Take(4)
            .Select(p => p with { Watched = true }).ToArray();
        if (initial.Length == 0) throw new FeedException("No owned repositories found · retry or use the offline demo");
        return Create(account, initial, null, new());
    }

    private static MonitoringProfile Create(GitHubAccount account, Repository[] projects, string[]? selection,
        ReferenceLimits limits)
    {
        var ids = projects.Select(p => p.Id).ToArray();
        var watched = ids.Intersect(selection ?? ids).ToArray();
        return new(account, projects, watched.Length == 0 ? ids : watched, limits);
    }

    private ReferenceLimits LegacyLimits()
    {
        if (read("QueueCanary.Limits.AdamEssenmacher.v1")?.Split(',') is [var m, var h, var cm, var ch, var scope] &&
            int.TryParse(m, out int macs) && int.TryParse(h, out int hosted) &&
            int.TryParse(cm, out int otherMacs) && int.TryParse(ch, out int otherHosted) &&
            new ReferenceLimits(macs, hosted, otherMacs, otherHosted, scope == "1") is { Valid: true } limits)
            return limits;
        return new();
    }
}
