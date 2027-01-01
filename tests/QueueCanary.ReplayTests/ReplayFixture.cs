using System.Reflection;
using System.Runtime.CompilerServices;

/// Marks a static class whose `public static void Run()` the replay runs after Program.cs's own checks.
/// Run throws InvalidOperationException with the failed check's description, and prints one PASS line at its end.
/// A new fixture is a new file; nothing else is edited.
/// Run is not async. A fixture that awaits writes `public static void Run() => UiThread.Run(Body);`.
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
internal sealed class ReplayFixtureAttribute : Attribute;

internal static class ReplayFixtures
{
    /// Runs every marked class in this assembly and returns how many ran.
    public static int RunAll() => Run<ReplayFixtureAttribute>(typeof(ReplayFixtures).Assembly.GetTypes());

    /// Runs the marked classes among these in order and returns how many ran. The first failure ends the run:
    /// it is not caught here, so the replay stops with it.
    public static int Run<TMark>(IEnumerable<Type> types) where TMark : Attribute
    {
        var found = Find<TMark>(types);
        foreach (var run in found) run();
        return found.Length;
    }

    /// The Run methods of the classes that carry the mark, in ordinal order of class name.
    /// The order must not depend on the machine's language. The mark is a parameter so the rules can be tested
    /// on samples that a real run leaves alone.
    public static Action[] Find<TMark>(IEnumerable<Type> types) where TMark : Attribute =>
        [.. types.Where(t => t.IsDefined(typeof(TMark), false))
            .OrderBy(t => t.FullName, StringComparer.Ordinal)
            .Select(Entry)];

    /// A marked class that cannot be run is an error. Skipping it would pass a test that never ran,
    /// and calling a Run that returns a Task or is `async void` would drop what it throws after its first await.
    private static Action Entry(Type type)
    {
        var run = type.GetMethod("Run", BindingFlags.Public | BindingFlags.Static, Type.EmptyTypes);
        if (!(type.IsAbstract && type.IsSealed) || type.ContainsGenericParameters || run is null || run.ReturnType != typeof(void)
            || run.IsDefined(typeof(AsyncStateMachineAttribute), false))
            throw new InvalidOperationException($"{type.FullName} is marked as a replay fixture but is not a static class with public static void Run() that is not async");
        // A delegate, not Invoke, so a failed check arrives as the fixture threw it.
        return run.CreateDelegate<Action>();
    }
}

/// The sample fixture. Only discovery calls it, so its PASS line shows that a marked class was found and run.
[ReplayFixture]
internal static class FixtureDiscovery
{
    private static readonly List<string> Ran = [];

    /// How many times Run reached its end. Program.cs reads it, because a runner that swallowed failures
    /// would also swallow this fixture's own.
    public static int Passed { get; private set; }

    private static void Check(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException(description);
    }

    public static void Run()
    {
        var all = typeof(FixtureDiscovery).Assembly.GetTypes();
        Check(ReplayFixtures.Find<ReplayFixtureAttribute>(all).Any(run => run.Method.DeclaringType == typeof(FixtureDiscovery)),
            "The assembly scan finds this fixture");

        // Ordinal order is AZ, A_, Aa. Sorted as words, A_ and Aa would come before AZ.
        Ran.Clear();
        Check(ReplayFixtures.Run<SampleAttribute>([typeof(Aa), typeof(Unmarked), typeof(A_), typeof(AZ)]) == 3, "The run returns how many marked classes ran");
        Check(Ran.SequenceEqual(["AZ", "A_", "Aa"]), $"Marked classes run once each in ordinal name order, unmarked ones never: {string.Join(" ", Ran)}");
        Check(ReplayFixtures.Find<SampleAttribute>(all.Where(t => t == typeof(Unmarked) || t.DeclaringType != typeof(FixtureDiscovery))).Length == 0,
            "A class without the mark is not a fixture");

        foreach (var wrong in new[] { typeof(Awaited), typeof(Fired), typeof(Hidden), typeof(Argued), typeof(Instance), typeof(Empty), typeof(Open<>) })
        {
            string refusal = "";
            try { ReplayFixtures.Find<SampleAttribute>([wrong]); }
            catch (InvalidOperationException e) { refusal = e.Message; }
            Check(refusal.Contains(wrong.FullName!), $"{wrong.Name} is refused by name, not skipped");
        }

        // AZ, Failing, Later is the order. The failure must leave the run, and Later must not run after it.
        Ran.Clear();
        string failure = "";
        try { ReplayFixtures.Run<SampleAttribute>([typeof(Later), typeof(Failing), typeof(AZ)]); }
        catch (InvalidOperationException e) { failure = e.Message; }
        Check(failure == "Sample check", "A failed check reaches the caller as the fixture threw it");
        Check(Ran.SequenceEqual(["AZ"]), $"A failed fixture ends the run: {string.Join(" ", Ran)}");
        Passed++;
        Console.WriteLine("PASS fixture discovery");
    }

    [AttributeUsage(AttributeTargets.Class, Inherited = false)]
    private sealed class SampleAttribute : Attribute;

    [Sample] private static class AZ { public static void Run() => Ran.Add(nameof(AZ)); }
    [Sample] private static class A_ { public static void Run() => Ran.Add(nameof(A_)); }
    [Sample] private static class Aa { public static void Run() => Ran.Add(nameof(Aa)); }
    private static class Unmarked { public static void Run() => Ran.Add(nameof(Unmarked)); }
    [Sample] private static class Failing { public static void Run() => Check(false, "Sample check"); }
    [Sample] private static class Later { public static void Run() => Ran.Add(nameof(Later)); }

    [Sample] private static class Awaited { public static Task Run() => Task.CompletedTask; }
    [Sample] private static class Fired { public static async void Run() => await Task.Yield(); }
    [Sample] private static class Hidden { internal static void Run() { } }
    [Sample] private static class Argued { public static void Run(int times) { } }
    [Sample] private sealed class Instance { public static void Run() { } }
    [Sample] private static class Empty;
    [Sample] private static class Open<T> { public static void Run() { } }
}

/// A second marked class. With it, Program.cs can tell a scan of the whole assembly from a call to the sample alone.
/// It checks nothing, so it prints no PASS line.
[ReplayFixture]
internal static class FixtureScan
{
    public static int Runs { get; private set; }

    public static void Run() => Runs++;
}
