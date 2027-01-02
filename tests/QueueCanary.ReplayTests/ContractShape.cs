using System.Reflection;
using AdamE.Oahu;
using QueueCanary.App;
using QueueCanary.Core;

/// The contract shape limits of docs/end-state.md, section 0 rule 5, read back from the eight contracts by reflection.
/// OAHU's analyzer judges what OAHU allows. These are the narrower limits QueueCanary sets so every emitter accepts the contracts.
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

    private sealed record Shape(List<string> Faults, int Streams, int Methods);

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
        return new(faults, streams, methods);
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
            "Row.ID is a field named Id; rows use Key",
            "Row.Note is nullable",
            "Row.Ratio has the type Double, which no contract carries",
            "Row.Big is a long, which only a mount ID may be",
            "Row.Many has the type Int32[], which no contract carries",
            "Label.None is a member name an emitter refuses",
            "Label has the name Two_Words twice, ignoring case and underscores",
            "ISettings.Delete is a method name an emitter refuses",
            "ISettings.GetRows is Get or Set plus a stream's name",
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
        Check(broken.Faults.Order(StringComparer.Ordinal).SequenceEqual(expected.Order(StringComparer.Ordinal)),
            "A sample that breaks every rule is refused for each, and for nothing else:\n" + string.Join("\n", broken.Faults.Except(expected).Select(fault => "+ " + fault)
                .Concat(expected.Except(broken.Faults).Select(fault => "- " + fault))));
        Console.WriteLine("PASS contract shape");
    }

    private enum Label { None, Two_Words, TwoWords }
    private record Loose(string Text);
    private sealed record Settings(string Text);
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
        void Delete();
        void GetRows();
        int Count();
        void Two(string first, string second);
        void Hint(string? text);
        void Take(Settings value);
        void Choose(Label label);
    }
}
