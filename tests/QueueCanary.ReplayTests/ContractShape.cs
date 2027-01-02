using System.Reflection;
using System.Text.RegularExpressions;
using AdamE.Oahu;
using QueueCanary.App;
using QueueCanary.Core;

/// The contract shape limits of docs/end-state.md, section 0 rule 5, read back from the eight contracts by reflection.
/// OAHU's analyzer judges what OAHU allows. These are the narrower limits QueueCanary sets so every emitter accepts the contracts.
/// Section 1 of that file shows the contracts as C#. The check also fails when that text and the code stop saying the same.
[ReplayFixture]
internal static class ContractShape
{
    private static readonly Type[] Eight = [typeof(IShell), typeof(IGlance), typeof(IChanges), typeof(IJobs), typeof(IUsage),
        typeof(IPreferences), typeof(ISetup), typeof(IDiagnostics)];

    // The only methods that take a record, and the only ones that take an enum. Every other method takes a string, a number, a boolean or nothing.
    private static readonly string[] Records = ["IShell.Go", "IUsage.Correct", "IPreferences.Watch", "IPreferences.Check", "IPreferences.Save",
        "IPreferences.ChooseAlerts", "ISetup.ChoosePlan", "ISetup.ChooseAlerts"];
    private static readonly string[] Enums = ["IShell.Show", "IShell.Play", "IGlance.Show", "IGlance.Play", "IPreferences.Sample"];

    // A keyed row that is drawn in groups carries Header. A new keyed row must be added to one of these two lists.
    private static readonly Type[] Grouped = [typeof(GlanceItem), typeof(ChangeItem), typeof(PoolItem), typeof(RepositoryItem), typeof(RepositoryPick)];
    private static readonly Type[] Flat = [typeof(JobLine), typeof(Lane), typeof(Facet)];

    private static readonly string[] EnumWords = ["None", "Name", "Entries", "Ordinal"];
    private static readonly string[] MemberWords = ["Class", "Notify", "Wait", "Equals", "Clone", "Get", "Set", "Parent", "Children", "Event",
        "Property", "Self", "Guard", "Default", "Open", "Delete", "New"];
    private static readonly string[] TypeWords = ["Section", "Label", "Link", "State", "Text", "Color", "List", "Table", "Menu", "Button", "Group",
        "Action", "Settings", "Banner", "Bar", "Timeline", "Frame", "Metric", "TrendChart"];

    private static void Check(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException(description);
    }

    /// Names that differ only in case or underscores are one name to some emitter.
    private static string Fold(string name) => name.Replace("_", "").ToLowerInvariant();

    private static bool Banned(string[] words, string name) => words.Any(word => Fold(word) == Fold(name));

    private static bool Nullable(NullabilityInfo info) =>
        info.ReadState == NullabilityState.Nullable || info.GenericTypeArguments.Any(Nullable) || info.ElementType is { } element && Nullable(element);

    private static void Twice(IEnumerable<string> names, string where, List<string> faults) =>
        faults.AddRange(names.GroupBy(Fold).Where(group => group.Count() > 1).Select(group => $"{where} has the name {group.First()} twice, ignoring case and underscores"));

    private sealed record Shape(List<string> Faults, int Streams, int Methods, HashSet<Type> Types);

    /// Every broken rule, as one sentence each, and the number of streams and methods read.
    private static Shape Read(Type[] contracts, string[] records, string[] enums, Type[] grouped, Type[] flat)
    {
        var faults = new List<string>();
        var types = new HashSet<Type>();   // every record and enum a contract reaches
        var rows = new HashSet<Type>();
        List<string> takeRecord = [], takeEnum = [];
        int streams = 0, methods = 0;
        var nullability = new NullabilityInfoContext();

        void Value(Type type, string where, Type? owner)
        {
            type = System.Nullable.GetUnderlyingType(type) ?? type;   // the caller has already said that it is nullable
            if (type == typeof(string) || type == typeof(int) || type == typeof(bool)) return;
            if (type == typeof(long))
            {
                if (owner != typeof(Mounts)) faults.Add($"{where} is a long, which only a mount ID may be");
            }
            else if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(OahuList<>)) Value(type.GetGenericArguments()[0], where, owner);
            else if (type.IsEnum)
            {
                if (!types.Add(type)) return;
                string[] members = Enum.GetNames(type);
                faults.AddRange(members.Where(member => Banned(EnumWords, member)).Select(member => $"{type.Name}.{member} is a member name an emitter refuses"));
                Twice(members, type.Name, faults);
            }
            else if (type.IsClass && type.GetMethod("<Clone>$") is not null)
            {
                if (!types.Add(type)) return;
                if (!type.IsSealed) faults.Add($"{type.Name} is a record that is not sealed");
                var fields = type.GetProperties(BindingFlags.Public | BindingFlags.Instance);
                Twice(fields.Select(field => field.Name), type.Name, faults);
                foreach (var field in fields)
                {
                    string at = $"{type.Name}.{field.Name}";
                    if (Fold(field.Name) == "id") faults.Add($"{at} is a field named Id; rows use Key");
                    if (Nullable(nullability.Create(field))) faults.Add($"{at} is nullable");
                    Value(field.PropertyType, at, type);
                }
            }
            else faults.Add($"{where} has the type {type.Name}, which no contract carries");
        }

        foreach (var contract in contracts)
        {
            if (contract.GetInterfaces().Length > 0) faults.Add($"{contract.Name} inherits members, which this check does not read");
            var properties = contract.GetProperties();
            var calls = contract.GetMethods().Where(method => !method.IsSpecialName).ToArray();
            Twice(properties.Select(property => property.Name).Concat(calls.Select(method => method.Name)), contract.Name, faults);
            foreach (var property in properties)
            {
                streams++;
                string where = $"{contract.Name}.{property.Name}";
                if (Banned(MemberWords, property.Name)) faults.Add($"{where} is a stream name an emitter refuses");
                if (property.SetMethod is not null) faults.Add($"{where} can be set");
                if (Nullable(nullability.Create(property))) faults.Add($"{where} is nullable");
                var kind = property.PropertyType.IsGenericType ? property.PropertyType.GetGenericTypeDefinition() : null;
                var item = kind is null ? typeof(void) : property.PropertyType.GetGenericArguments()[0];
                if (kind == typeof(IOahuKeyedList<>)) rows.Add(item);
                if (kind == typeof(IOahuState<>) || kind == typeof(IOahuKeyedList<>) || kind == typeof(IOahuEvents<>) && item != typeof(OahuUnit))
                    Value(item, where, null);
                else if (kind != typeof(IOahuEvents<>)) faults.Add($"{where} is not a state, a keyed list or events");
            }
            foreach (var method in calls)
            {
                methods++;
                string where = $"{contract.Name}.{method.Name}";
                if (Banned(MemberWords, method.Name)) faults.Add($"{where} is a method name an emitter refuses");
                if (properties.Any(property => Fold(method.Name) == "get" + Fold(property.Name) || Fold(method.Name) == "set" + Fold(property.Name)))
                    faults.Add($"{where} is Get or Set plus a stream's name");
                if (method.ReturnType != typeof(void)) faults.Add($"{where} returns a value");
                var parameters = method.GetParameters();
                if (parameters.Length > 1) faults.Add($"{where} takes more than one value");
                foreach (var parameter in parameters)
                {
                    var type = parameter.ParameterType;
                    if (Nullable(nullability.Create(parameter))) faults.Add($"{where} takes a nullable value");
                    if (type.IsEnum) takeEnum.Add(where);
                    else if (type != typeof(string) && type != typeof(int) && type != typeof(bool)) takeRecord.Add(where);
                    Value(type, where, null);
                }
            }
        }

        void Same(List<string> found, string[] listed, string what)
        {
            if (!found.Order(StringComparer.Ordinal).SequenceEqual(listed.Order(StringComparer.Ordinal)))
                faults.Add($"The methods that take {what} are [{string.Join(", ", found)}], not the listed [{string.Join(", ", listed)}]");
        }
        Same(takeRecord, records, "a record");
        Same(takeEnum, enums, "an enum");

        foreach (var row in rows.Union(grouped).Union(flat).OrderBy(row => row.Name, StringComparer.Ordinal))
        {
            bool header = row.GetProperty("Header")?.PropertyType == typeof(string);
            if (!rows.Contains(row)) faults.Add($"{row.Name} is listed as a keyed row but no keyed list carries it");
            else if (grouped.Contains(row) == flat.Contains(row)) faults.Add($"{row.Name} is a keyed row that must be listed once, as grouped or as flat");
            else if (grouped.Contains(row) != header) faults.Add($"{row.Name} is {(header ? "flat but has" : "grouped but has no")} Header");
        }

        var names = contracts.Select(contract => contract.Name[1..]).Concat(types.Select(type => type.Name)).ToArray();
        faults.AddRange(names.Where(name => Banned(TypeWords, name)).Distinct().Select(name => $"{name} is the name of a type some toolkit's screen file has in scope"));
        Twice(names, "The set of contracts and their types", faults);
        return new(faults, streams, methods, types);
    }

    private static void Refused(Shape shape, string[] expected, string description) =>
        Check(shape.Faults.Order(StringComparer.Ordinal).SequenceEqual(expected.Order(StringComparer.Ordinal)),
            description + ":\n" + string.Join("\n", shape.Faults.Except(expected).Select(fault => "+ " + fault).Concat(expected.Except(shape.Faults).Select(fault => "- " + fault))));

    /// A type's name as the contracts write it.
    private static string Name(Type type) =>
        type == typeof(void) ? "void" : type == typeof(string) ? "string" : type == typeof(int) ? "int" : type == typeof(bool) ? "bool" : type == typeof(long) ? "long"
        : type.IsGenericType ? $"{type.Name[..type.Name.IndexOf('`')]}<{string.Join(", ", type.GetGenericArguments().Select(Name))}>" : type.Name;

    private static string Values(MethodBase method) => string.Join(", ", method.GetParameters().Select(value =>
        $"{Name(value.ParameterType)} {value.Name}{(value.HasDefaultValue ? $" = {value.DefaultValue}".ToLowerInvariant() : "")}"));

    /// A contract, a record or an enum as section 1 must show it, members in the order declared, with one space for any white space.
    private static string Declared(Type type)
    {
        if (type.IsEnum) return $"{type.Name} {{ {string.Join(", ", Enum.GetNames(type))} }}";
        if (!type.IsInterface)
            return $"public sealed record {type.Name}({Values(type.GetConstructors().Single())}){(typeof(IOahuKeyed).IsAssignableFrom(type) ? " : IOahuKeyed" : "")};";
        var streams = type.GetProperties().Select(stream => (stream.GetMethod!.MetadataToken, Text: $"{Name(stream.PropertyType)} {stream.Name} {{ get; }}"));
        var calls = type.GetMethods().Where(method => !method.IsSpecialName)
            .Select(method => (method.MetadataToken, Text: $"{Name(method.ReturnType)} {method.Name}({Values(method)});"));
        return $"[OahuContract] public interface {type.Name} {{ {string.Join(" ", streams.Concat(calls).OrderBy(member => member.MetadataToken).Select(member => member.Text))} }}";
    }

    /// The declarations that a text does not show as the code has them.
    private static string[] Unshown(string text, IEnumerable<Type> types) =>
        [.. types.Select(Declared).Where(declared => !text.Contains(declared, StringComparison.Ordinal)).Order(StringComparer.Ordinal)];

    /// Section 1 of docs/end-state.md, found above the folder the test runs from.
    private static string SectionOne()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "docs", "end-state.md"))) folder = folder.Parent;
        Check(folder is not null, "docs/end-state.md is in a folder above the replay's own");
        string text = File.ReadAllText(Path.Combine(folder!.FullName, "docs", "end-state.md"));
        int from = text.IndexOf("\n## 1. Contracts", StringComparison.Ordinal), to = text.IndexOf("\n## 2. ", StringComparison.Ordinal);
        Check(from >= 0 && to > from, "docs/end-state.md has a section 1 and then a section 2");
        return Regex.Replace(text[from..to], @"\s+", " ");
    }

    public static void Run()
    {
        // IMonitor stays beside the eight until retire-monitor deletes it.
        var marked = typeof(IShell).Assembly.GetTypes().Where(type => type.IsDefined(typeof(OahuContractAttribute), false) && type.Name != "IMonitor");
        Check(marked.OrderBy(type => type.Name, StringComparer.Ordinal).SequenceEqual(Eight.OrderBy(type => type.Name, StringComparer.Ordinal)),
            $"The contracts are the eight of section 1: {string.Join(" ", marked.Select(type => type.Name))}");
        var shape = Read(Eight, Records, Enums, Grouped, Flat);
        Check(shape.Faults.Count == 0, "The eight contracts keep every shape limit:\n" + string.Join("\n", shape.Faults));
        Check((Eight.Length, shape.Streams, shape.Methods) == (8, 42, 60),
            $"8 contracts, 42 streams, 60 methods: {Eight.Length}, {shape.Streams}, {shape.Methods}");

        // The rules must be able to fail. One sample breaks each of them once, and each must be named, with nothing else.
        var broken = Read([typeof(ISettings)], ["ISettings.Gone"], [], [typeof(Bare), typeof(Absent)], [typeof(Headed)]);
        string[] expected =
        [
            "ISettings inherits members, which this check does not read",
            "ISettings has the name Rows twice, ignoring case and underscores",
            "ISettings.Class is a stream name an emitter refuses",
            "Loose is a record that is not sealed",
            "ISettings.Draft is not a state, a keyed list or events",
            "ISettings.Maybe is nullable",
            "ISettings.Changed can be set",
            "Pair has the name Note twice, ignoring case and underscores",
            "Row.ID is a field named Id; rows use Key",
            "Row.Note is nullable",
            "Row.Ratio has the type Double, which no contract carries",
            "Row.Big is a long, which only a mount ID may be",
            "Row.Many has the type Int32[], which no contract carries",
            "Label.None is a member name an emitter refuses",
            "Label has the name Two_Words twice, ignoring case and underscores",
            "ISettings.Delete is a method name an emitter refuses",
            "ISettings.GetRows is Get or Set plus a stream's name",
            "ISettings.SetPlain is Get or Set plus a stream's name",
            "ISettings.Count returns a value",
            "ISettings.Two takes more than one value",
            "ISettings.Hint takes a nullable value",
            "The methods that take a record are [ISettings.Take], not the listed [ISettings.Gone]",
            "The methods that take an enum are [ISettings.Choose], not the listed []",
            "Absent is listed as a keyed row but no keyed list carries it",
            "Bare is grouped but has no Header",
            "Headed is flat but has Header",
            "Row is a keyed row that must be listed once, as grouped or as flat",
            "Settings is the name of a type some toolkit's screen file has in scope",
            "Label is the name of a type some toolkit's screen file has in scope",
            "The set of contracts and their types has the name Settings twice, ignoring case and underscores",
        ];
        Refused(broken, expected, "A sample that breaks every rule is refused for each, and for nothing else");

        // Every word of the three lists must be refused by name: as an enum member, as a stream, as a method and as a type.
        string[] members = Enum.GetNames<Words.Kinds>();
        string[] streams = [.. typeof(Words.IStreams).GetProperties().Select(stream => stream.Name)];
        string[] calls = [.. typeof(Words.IMethods).GetMethods().Select(method => method.Name)];
        string[] types = [.. typeof(Words.Every).GetProperties().Select(field => field.PropertyType.Name)];
        Check((members.Length, streams.Length, calls.Length, types.Length) == (4, 17, 17, 19)
            && (EnumWords.Length, MemberWords.Length, TypeWords.Length) == (4, 17, 19),
            $"Rule 5 bans 4 member names, 17 stream and method names and 19 type names, and the sample declares each: {EnumWords.Length} {MemberWords.Length} {TypeWords.Length}, "
            + $"{members.Length} {streams.Length} {calls.Length} {types.Length}");
        Refused(Read([typeof(Words.IStreams), typeof(Words.IMethods)], [], [], [], []),
        [
            .. members.Select(word => $"Kinds.{word} is a member name an emitter refuses"),
            .. streams.Select(word => $"IStreams.{word} is a stream name an emitter refuses"),
            .. calls.Select(word => $"IMethods.{word} is a method name an emitter refuses"),
            .. types.Select(word => $"{word} is the name of a type some toolkit's screen file has in scope"),
        ], "A sample that uses every banned word is refused for each, and for nothing else");

        // The contracts were copied from section 1 of the specification. The two must keep saying the same.
        string[] unshown = Unshown(SectionOne(), Eight.Concat(shape.Types));
        Check(unshown.Length == 0, "Section 1 of docs/end-state.md shows every contract, record and enum as the code declares it. It does not show:\n" + string.Join("\n", unshown));
        Check(Unshown("public sealed record Bare(string Key) : IOahuKeyed; public sealed record Headed(string Key) : IOahuKeyed;", [typeof(Bare), typeof(Headed)])
            .SequenceEqual(["public sealed record Headed(string Key, string Header) : IOahuKeyed;"]), "A record that a text shows with other fields is named");
        Console.WriteLine("PASS contract shape");
    }

    private enum Label { None, Two_Words, TwoWords }
    private record Loose(string Text);
    private sealed record Settings(string Text);
    private sealed record Pair(string Note, string note_);
    private sealed record Row(string Key, string ID, string? Note, double Ratio, long Big, int[] Many, Label Kind) : IOahuKeyed;
    private sealed record Bare(string Key) : IOahuKeyed;
    private sealed record Headed(string Key, string Header) : IOahuKeyed;
    private sealed record Absent(string Key, string Header) : IOahuKeyed;

    private interface ISettings : IDisposable
    {
        IOahuState<Loose> Class { get; }
        IOahuEditable<string> Draft { get; }
        IOahuState<int?> Maybe { get; }
        IOahuState<Settings> Changed { get; set; }
        IOahuKeyedList<Row> Rows { get; }
        IOahuKeyedList<Bare> Plain { get; }
        IOahuKeyedList<Headed> Titled { get; }
        IOahuState<bool> rows_ { get; }
        IOahuState<Pair> Both { get; }
        void Delete();
        void GetRows();
        void SetPlain();
        int Count();
        void Two(string first, string second);
        void Hint(string? text);
        void Take(Settings value);
        void Choose(Label label);
    }
    /// The three word lists again, as declarations: an enum member, a stream, a method and a type for every word.
    /// A word that leaves a list is then missed by name, and a word that joins one must be declared here too.
    private static class Words
    {
        public enum Kinds { None, Name, Entries, Ordinal }

        public sealed record Section; public sealed record Label; public sealed record Link; public sealed record State; public sealed record Text;
        public sealed record Color; public sealed record List; public sealed record Table; public sealed record Menu; public sealed record Button;
        public sealed record Group; public sealed record Action; public sealed record Settings; public sealed record Banner; public sealed record Bar;
        public sealed record Timeline; public sealed record Frame; public sealed record Metric; public sealed record TrendChart;
        public sealed record Every(Section Section, Label Label, Link Link, State State, Text Text, Color Color, List List, Table Table, Menu Menu,
            Button Button, Group Group, Action Action, Settings Settings, Banner Banner, Bar Bar, Timeline Timeline, Frame Frame, Metric Metric,
            TrendChart TrendChart);

        // The first two streams also carry the types and the enum, so that the check reads them.
        public interface IStreams
        {
            IOahuState<Every> Class { get; }
            IOahuState<Kinds> Notify { get; }
            IOahuState<int> Wait { get; }
            IOahuState<int> Equals { get; }
            IOahuState<int> Clone { get; }
            IOahuState<int> Get { get; }
            IOahuState<int> Set { get; }
            IOahuState<int> Parent { get; }
            IOahuState<int> Children { get; }
            IOahuState<int> Event { get; }
            IOahuState<int> Property { get; }
            IOahuState<int> Self { get; }
            IOahuState<int> Guard { get; }
            IOahuState<int> Default { get; }
            IOahuState<int> Open { get; }
            IOahuState<int> Delete { get; }
            IOahuState<int> New { get; }
        }

        public interface IMethods
        {
            void Class(); void Notify(); void Wait(); void Equals(); void Clone(); void Get(); void Set(); void Parent(); void Children();
            void Event(); void Property(); void Self(); void Guard(); void Default(); void Open(); void Delete(); void New();
        }
    }
}
