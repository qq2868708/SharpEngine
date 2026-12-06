using System.Reflection;
using System.Runtime.CompilerServices;

namespace SharpEngine.UI;

public sealed record UiCustomWidgetProperty(
    string Name,
    PropertyInfo Property,
    bool CanWrite);

public sealed record UiCustomWidgetMetadata(
    string TypeId,
    string DisplayName,
    string Category,
    Type WidgetType,
    IReadOnlyList<UiCustomWidgetProperty> Properties,
    bool SupportsCommand);

public static class UiCustomWidgetRegistry
{
    private static readonly object Sync = new();
    private static readonly Dictionary<string, UiCustomWidgetMetadata> MetadataById = new(StringComparer.Ordinal);
    private static readonly ConditionalWeakTable<Assembly, List<string>> ScannedAssemblies = new();

    public static void RegisterAssembly(Assembly TargetAssembly)
    {
        ArgumentNullException.ThrowIfNull(TargetAssembly);
        lock (Sync)
        {
            List<string>? Existing;
            if (ScannedAssemblies.TryGetValue(TargetAssembly, out Existing))
            {
                return;
            }
            var RegisteredIds = new List<string>();
            Type[] Exported;
            try
            {
                Exported = TargetAssembly.GetTypes();
            }
            catch (ReflectionTypeLoadException Ex)
            {
                Exported = Ex.Types.OfType<Type>().ToArray();
            }

            foreach (var Candidate in Exported)
            {
                if (Candidate.IsAbstract || Candidate.IsGenericType || !typeof(UiWidget).IsAssignableFrom(Candidate))
                {
                    continue;
                }
                var Attr = Candidate.GetCustomAttribute<UiWidgetAttribute>(false);
                if (Attr is null || string.IsNullOrWhiteSpace(Attr.TypeId))
                {
                    continue;
                }
                var Ctor = Candidate.GetConstructor(Type.EmptyTypes);
                if (Ctor is null)
                {
                    continue;
                }
                var TypeId = Attr.TypeId.Trim();
                var DiscoveredProps = DiscoverProperties(Candidate);
                var SupportsCommand = typeof(IUiCommandWidget).IsAssignableFrom(Candidate);
                MetadataById[TypeId] = new UiCustomWidgetMetadata(
                    TypeId,
                    string.IsNullOrWhiteSpace(Attr.DisplayName) ? Candidate.Name : Attr.DisplayName.Trim(),
                    string.IsNullOrWhiteSpace(Attr.Category) ? "Custom" : Attr.Category.Trim(),
                    Candidate,
                    DiscoveredProps,
                    SupportsCommand);
                RegisteredIds.Add(TypeId);
            }
            ScannedAssemblies.Add(TargetAssembly, RegisteredIds);
        }
    }

    public static void UnregisterAssembly(Assembly TargetAssembly)
    {
        ArgumentNullException.ThrowIfNull(TargetAssembly);
        lock (Sync)
        {
            var KeysToRemove = MetadataById
                .Where(Pair => ReferenceEquals(Pair.Value.WidgetType.Assembly, TargetAssembly))
                .Select(Pair => Pair.Key)
                .ToArray();
            for (var Index = 0; Index < KeysToRemove.Length; Index++)
            {
                MetadataById.Remove(KeysToRemove[Index]);
            }
            ScannedAssemblies.Remove(TargetAssembly);
        }
    }

    public static bool TryGetMetadata(string TypeId, out UiCustomWidgetMetadata? Metadata)
    {
        Metadata = null;
        if (string.IsNullOrWhiteSpace(TypeId))
        {
            return false;
        }
        lock (Sync)
        {
            return MetadataById.TryGetValue(TypeId.Trim(), out Metadata);
        }
    }

    public static bool TryCreate(string TypeId, out UiWidget? Widget)
    {
        Widget = null;
        if (string.IsNullOrWhiteSpace(TypeId))
        {
            return false;
        }
        UiCustomWidgetMetadata? Found;
        lock (Sync)
        {
            MetadataById.TryGetValue(TypeId.Trim(), out Found);
        }
        if (Found is null)
        {
            return false;
        }
        Widget = Activator.CreateInstance(Found.WidgetType) as UiWidget;
        return Widget is not null;
    }

    public static IReadOnlyList<UiCustomWidgetMetadata> AllMetadata()
    {
        lock (Sync)
        {
            return MetadataById.Values
                .OrderBy(Item => Item.Category, StringComparer.Ordinal)
                .ThenBy(Item => Item.DisplayName, StringComparer.Ordinal)
                .ToArray();
        }
    }

    internal static IReadOnlyList<UiCustomWidgetProperty> DiscoverProperties(Type TargetType)
    {
        var Result = new List<UiCustomWidgetProperty>();
        var Seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var Props = TargetType.GetProperties(BindingFlags.Public | BindingFlags.Instance);
        for (var Index = 0; Index < Props.Length; Index++)
        {
            var Prop = Props[Index];
            if (Prop.GetIndexParameters().Length > 0 ||
                Prop.GetCustomAttribute<UiIgnoreAttribute>(false) is not null)
            {
                continue;
            }
            var PropAttr = Prop.GetCustomAttribute<UiPropertyAttribute>(false);
            if (PropAttr is null)
            {
                continue;
            }
            var Name = !string.IsNullOrWhiteSpace(PropAttr.Name)
                ? PropAttr.Name.Trim()
                : char.ToLowerInvariant(Prop.Name[0]) + Prop.Name[1..];
            if (!Seen.Add(Name))
            {
                continue;
            }
            var CanWrite = Prop.SetMethod is not null && Prop.SetMethod.IsPublic;
            Result.Add(new UiCustomWidgetProperty(Name, Prop, CanWrite));
        }
        return Result;
    }

    internal static void ApplyPropertyOverrides(
        object Target,
        IReadOnlyList<UiCustomWidgetProperty> Properties,
        IReadOnlyDictionary<string, string>? Overrides)
    {
        if (Overrides is null || Overrides.Count == 0 || Properties.Count == 0)
        {
            return;
        }
        foreach (var Pair in Overrides)
        {
            UiCustomWidgetProperty? Match = null;
            for (var Index = 0; Index < Properties.Count; Index++)
            {
                var Candidate = Properties[Index];
                if (Candidate.CanWrite && string.Equals(Candidate.Name, Pair.Key, StringComparison.OrdinalIgnoreCase))
                {
                    Match = Candidate;
                    break;
                }
            }
            if (Match is null)
            {
                continue;
            }
            var GenController = Target as IUiGeneratedController;
            var GenBehavior = Target as IUiGeneratedBehavior;
            if (GenController is not null && GenController.TrySetUiProperty(Match.Name, Pair.Value))
            {
                continue;
            }
            if (GenBehavior is not null && GenBehavior.TrySetUiProperty(Match.Name, Pair.Value))
            {
                continue;
            }
            object? Converted;
            if (UiValueConverter.TryConvertObject(Pair.Value, Match.Property.PropertyType, out Converted))
            {
                Match.Property.SetValue(Target, Converted);
            }
        }
    }
}
