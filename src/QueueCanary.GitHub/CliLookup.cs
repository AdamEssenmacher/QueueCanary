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
    /// Quotes do not make % plain. It passes only as the escape a query is written with ("%3E"), and only when
    /// cmd.exe would leave it: cmd.exe reads from one % to the next as a variable's name and keeps a name it does not know.
    internal static string? ShimArguments(IReadOnlyCollection<string> arguments, Func<string, bool>? defined = null)
    {
        if (arguments.Any(a => a.IndexOfAny(['"', '!', '\r', '\n']) >= 0 || a.EndsWith('\\') || !Escapes(a))) return null;
        string line = string.Join(' ', arguments.Select(a => $"\"{a}\""));
        return Replaced(line, defined ?? (name => Environment.GetEnvironmentVariable(name) is not null)) ? null : line;
    }

    /// Every % starts an escape: two hexadecimal digits follow it.
    private static bool Escapes(string argument)
    {
        for (int at = argument.IndexOf('%'); at >= 0; at = argument.IndexOf('%', at + 1))
            if (at + 2 >= argument.Length || !char.IsAsciiHexDigit(argument[at + 1]) || !char.IsAsciiHexDigit(argument[at + 2])) return false;
        return true;
    }

    /// Names cmd.exe gives a value although the environment does not hold them. "%CD%" is also how two escapes can meet.
    private static readonly string[] Computed =
        ["CD", "DATE", "TIME", "RANDOM", "ERRORLEVEL", "CMDEXTVERSION", "CMDCMDLINE", "HIGHESTNUMANODENUMBER"];

    /// Whether cmd.exe would put a variable's value into the line: the text between a % and the next one,
    /// whole or up to a colon (%NAME:~0,1%), is a name it knows. It reads the whole line, across arguments.
    private static bool Replaced(string line, Func<string, bool> defined)
    {
        bool Known(string name) => Computed.Contains(name, StringComparer.OrdinalIgnoreCase) || defined(name);
        for (int open = line.IndexOf('%'), close; open >= 0 && (close = line.IndexOf('%', open + 1)) >= 0; open = close)
        {
            string name = line[(open + 1)..close];
            if (Known(name) || name.IndexOf(':') is > 0 and int colon && Known(name[..colon])) return true;
        }
        return false;
    }
}
