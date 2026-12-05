using System.Reflection;
using System.Runtime.CompilerServices;

namespace SharpEngine.UI;

public sealed record UiCustomWidgetMetadata(
    string TypeId,
    string DisplayName,
    string Category,
    Type WidgetType);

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
                MetadataById[TypeId] = new UiCustomWidgetMetadata(
                    TypeId,
                    string.IsNullOrWhiteSpace(Attr.DisplayName) ? Candidate.Name : Attr.DisplayName.Trim(),
                    string.IsNullOrWhiteSpace(Attr.Category) ? "Custom" : Attr.Category.Trim(),
                    Candidate);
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
}
