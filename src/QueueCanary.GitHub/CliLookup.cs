namespace QueueCanary.GitHub;

/// Finds the GitHub CLI: first where a shell would, on PATH, then where its installers put it.
/// It asks only the `exists` it is given and joins paths itself, so one machine can be asked about Unix and Windows.
public static class CliLookup
{
    private static readonly string[] UnixPlaces =
        ["/opt/homebrew/bin/gh", "/usr/local/bin/gh", "/usr/bin/gh", "/home/linuxbrew/.linuxbrew/bin/gh"];

    /// The first file that exists, or null. `path` is the PATH variable as the process has it.
    public static string? Find(Func<string, bool> exists, string? path, bool windows) =>
        Find(exists, path, windows, windows ? Environment.GetEnvironmentVariable("ProgramFiles") : null);

    /// The same, with %ProgramFiles% given, so a fixture does not depend on the machine it runs on.
    internal static string? Find(Func<string, bool> exists, string? path, bool windows, string? programFiles) =>
        Candidates(path, windows, programFiles).FirstOrDefault(exists);

    /// Every place that is asked about, in order.
    internal static IEnumerable<string> Candidates(string? path, bool windows, string? programFiles)
    {
        return All().Distinct(StringComparer.Ordinal);

        IEnumerable<string> All()
        {
            // Windows tries its extensions in each folder before the next folder. gh.cmd is what a wrapper installs.
            string[] names = windows ? ["gh.exe", "gh.cmd"] : ["gh"];
            foreach (string entry in (path ?? "").Split(windows ? ';' : ':'))
            {
                // Windows allows quotes around an entry. On Unix every character is part of the name.
                string folder = windows ? entry.Trim().Trim('"') : entry;
                // An empty or relative entry means the working directory. Whatever lies there is not the user's CLI.
                if (!Rooted(folder, windows)) continue;
                foreach (string name in names) yield return Join(folder, name, windows);
            }
            // The fixed places of the other system are not asked about: on Windows "/usr/bin/gh" is a path on the current drive.
            if (!windows) foreach (string place in UnixPlaces) yield return place;
            else if (Rooted(programFiles ?? "", true)) yield return Join(Join(programFiles!, "GitHub CLI", true), "gh.exe", true);
        }
    }

    /// A full path: `/…` on Unix; `C:\…`, `C:/…` or `\\server\…` on Windows. `\Tools` and `C:Tools` depend on where the process stands.
    private static bool Rooted(string folder, bool windows) => !windows ? folder.StartsWith('/')
        : folder.Length >= 3 && (char.IsAsciiLetter(folder[0]) && folder[1] == ':' && folder[2] is '\\' or '/'
            || folder.StartsWith(@"\\", StringComparison.Ordinal) && folder[2] is not ('\\' or '/'));

    private static string Join(string folder, string name, bool windows) =>
        windows ? $@"{folder.TrimEnd('\\', '/')}\{name}" : $"{folder.TrimEnd('/')}/{name}";

    /// A .cmd or .bat file is run by cmd.exe, which reads the command line by its own rules.
    internal static bool Shim(string binary) =>
        binary.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) || binary.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);

    /// The command line for a shim: every argument in double quotes, which make & | < > ^ and spaces plain.
    /// Null when an argument holds what quotes do not make plain, or what would end the quotes.
    internal static string? ShimArguments(IReadOnlyCollection<string> arguments) =>
        arguments.Any(a => a.IndexOfAny(['"', '%', '!', '\r', '\n']) >= 0 || a.EndsWith('\\')) ? null
            : string.Join(' ', arguments.Select(a => $"\"{a}\""));
}
