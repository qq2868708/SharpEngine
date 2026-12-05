using System.Collections;
using System.Reflection;
using SharpEngine.UI;

namespace SharpEngine.ProjectCook;

internal sealed record CookUiPropertyResolution(
    Type PropertyType,
    bool CanRead,
    bool CanWrite);

internal sealed record CookUiViewModelEntry(
    string Id,
    int Version,
    Type ClrType,
    string Key,
    HashSet<string> Commands);

internal sealed class CookUiContractCatalog
{
    private readonly Dictionary<string, CookUiViewModelEntry> ByKey;
    private readonly Dictionary<string, CookUiViewModelEntry> LatestById;
    private readonly Dictionary<string, UiViewModelContract> RuntimeContractsByKey;
    private readonly Dictionary<string, UiViewModelContract> RuntimeLatestById;
    private readonly Dictionary<string, UiControllerMetadata> ControllersById;
    private readonly Dictionary<string, UiBehaviorMetadata> BehaviorsById;

    private CookUiContractCatalog(
        Dictionary<string, CookUiViewModelEntry> ByKey,
        Dictionary<string, CookUiViewModelEntry> LatestById,
        Dictionary<string, UiViewModelContract> RuntimeContractsByKey,
        Dictionary<string, UiViewModelContract> RuntimeLatestById,
        Dictionary<string, UiControllerMetadata> ControllersById,
        Dictionary<string, UiBehaviorMetadata> BehaviorsById)
    {
        this.ByKey = ByKey;
        this.LatestById = LatestById;
        this.RuntimeContractsByKey = RuntimeContractsByKey;
        this.RuntimeLatestById = RuntimeLatestById;
        this.ControllersById = ControllersById;
        this.BehaviorsById = BehaviorsById;
    }

    internal static CookUiContractCatalog Discover(IEnumerable<Assembly> Assemblies)
    {
        var ByKey = new Dictionary<string, CookUiViewModelEntry>(StringComparer.Ordinal);
        var LatestById = new Dictionary<string, CookUiViewModelEntry>(StringComparer.Ordinal);
        var RuntimeByKey = new Dictionary<string, UiViewModelContract>(StringComparer.Ordinal);
        var RuntimeLatestById = new Dictionary<string, UiViewModelContract>(StringComparer.Ordinal);
        var ControllersById = new Dictionary<string, UiControllerMetadata>(StringComparer.Ordinal);
        var BehaviorsById = new Dictionary<string, UiBehaviorMetadata>(StringComparer.Ordinal);

        var AllAssemblies = Assemblies
            .Append(typeof(UiViewModelAttribute).Assembly)
            .Distinct()
            .ToArray();

        foreach (var Asm in AllAssemblies)
        {
            Type[] Types;
            try
            {
                Types = Asm.GetTypes();
            }
            catch (ReflectionTypeLoadException Ex)
            {
                Types = Ex.Types.Where(T => T is not null).ToArray()!;
            }

            foreach (var Candidate in Types)
            {
                if (Candidate.IsAbstract)
                {
                    continue;
                }
                var CtrlMeta = UiControllerRegistry.InspectControllerType(Candidate);
                if (CtrlMeta is not null)
                {
                    ControllersById[CtrlMeta.TypeId] = CtrlMeta;
                }
                var BehMeta = UiBehaviorRegistry.InspectBehaviorType(Candidate);
                if (BehMeta is not null)
                {
                    BehaviorsById[BehMeta.TypeId] = BehMeta;
                }

                var Attr = Candidate.GetCustomAttributes(inherit: false)
                    .OfType<UiViewModelAttribute>()
                    .FirstOrDefault();
                if (Attr is null)
                {
                    continue;
                }

                var Commands = ExtractCommands(Candidate);

                var Entry = new CookUiViewModelEntry(
                    Attr.Id,
                    Attr.Version,
                    Candidate,
                    $"{Attr.Id}@{Attr.Version}",
                    Commands);
                ByKey[Entry.Key] = Entry;

                CookUiViewModelEntry? ExistingLatest;
                if (!LatestById.TryGetValue(Entry.Id, out ExistingLatest) || Entry.Version > ExistingLatest.Version)
                {
                    LatestById[Entry.Id] = Entry;
                }
            }
        }

        foreach (var Registered in UiViewModelRegistry.AllContracts())
        {
            RuntimeByKey[Registered.Key] = Registered;
            UiViewModelContract? ExistingRuntime;
            if (!RuntimeLatestById.TryGetValue(Registered.Id, out ExistingRuntime) || Registered.Version > ExistingRuntime.Version)
            {
                RuntimeLatestById[Registered.Id] = Registered;
            }
        }

        foreach (var RegisteredCtrl in UiControllerRegistry.AllMetadata())
        {
            ControllersById.TryAdd(RegisteredCtrl.TypeId, RegisteredCtrl);
        }
        foreach (var RegisteredBeh in UiBehaviorRegistry.AllMetadata())
        {
            BehaviorsById.TryAdd(RegisteredBeh.TypeId, RegisteredBeh);
        }

        return new CookUiContractCatalog(ByKey, LatestById, RuntimeByKey, RuntimeLatestById, ControllersById, BehaviorsById);
    }

    internal bool TryFindController(string TypeId, out UiControllerMetadata? Metadata)
    {
        Metadata = null;
        if (string.IsNullOrWhiteSpace(TypeId))
        {
            return false;
        }
        return ControllersById.TryGetValue(TypeId.Trim(), out Metadata);
    }

    internal bool TryFindBehavior(string TypeId, out UiBehaviorMetadata? Metadata)
    {
        Metadata = null;
        if (string.IsNullOrWhiteSpace(TypeId))
        {
            return false;
        }
        return BehaviorsById.TryGetValue(TypeId.Trim(), out Metadata);
    }

    internal static HashSet<string> ExtractCommands(Type TargetType)
    {
        var Commands = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var Method in TargetType.GetMethods(BindingFlags.Public | BindingFlags.Instance))
        {
            var CmdAttr = Method.GetCustomAttributes(inherit: false)
                .OfType<UiCommandAttribute>()
                .FirstOrDefault();
            if (CmdAttr is null)
            {
                continue;
            }
            var CmdName = string.IsNullOrWhiteSpace(CmdAttr.Name)
                ? ToCamelCase(Method.Name)
                : CmdAttr.Name.Trim();
            Commands.Add(CmdName);
        }
        return Commands;
    }

    internal bool TryFindContract(string KeyOrId, out CookUiViewModelEntry? CompiledEntry, out UiViewModelContract? RuntimeEntry)
    {
        CompiledEntry = null;
        RuntimeEntry = null;
        if (string.IsNullOrWhiteSpace(KeyOrId))
        {
            return false;
        }
        var Trimmed = KeyOrId.Trim();
        if (ByKey.TryGetValue(Trimmed, out CompiledEntry))
        {
            return true;
        }
        if (LatestById.TryGetValue(Trimmed, out CompiledEntry))
        {
            return true;
        }
        if (RuntimeContractsByKey.TryGetValue(Trimmed, out RuntimeEntry))
        {
            return true;
        }
        if (RuntimeLatestById.TryGetValue(Trimmed, out RuntimeEntry))
        {
            return true;
        }
        return false;
    }

    internal static bool TryResolvePropertyPath(
        Type? ScopeType,
        string Path,
        out CookUiPropertyResolution? Resolution)
    {
        Resolution = null;
        if (ScopeType is null || string.IsNullOrWhiteSpace(Path))
        {
            return false;
        }

        var Segments = Path.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (Segments.Length == 0)
        {
            return false;
        }

        var Cursor = UnwrapNullable(ScopeType);
        PropertyInfo? MatchedProp = null;
        for (var Index = 0; Index < Segments.Length; Index++)
        {
            var Segment = Segments[Index];
            MatchedProp = FindUiProperty(Cursor, Segment);
            if (MatchedProp is null)
            {
                return false;
            }
            Cursor = UnwrapNullable(MatchedProp.PropertyType);
        }

        if (MatchedProp is null)
        {
            return false;
        }
        var CanRead = MatchedProp.GetMethod is not null && MatchedProp.GetMethod.IsPublic;
        var CanWrite = MatchedProp.SetMethod is not null && MatchedProp.SetMethod.IsPublic;
        Resolution = new CookUiPropertyResolution(MatchedProp.PropertyType, CanRead, CanWrite);
        return true;
    }

    internal static bool TryResolveEnumerableElementType(
        Type? ScopeType,
        string ItemsPath,
        out Type? ElementType)
    {
        ElementType = null;
        CookUiPropertyResolution? Resolution;
        if (!TryResolvePropertyPath(ScopeType, ItemsPath, out Resolution) || Resolution is null || !Resolution.CanRead)
        {
            return false;
        }

        var PropType = UnwrapNullable(Resolution.PropertyType);
        if (PropType == typeof(string))
        {
            return false;
        }
        if (PropType.IsArray)
        {
            ElementType = PropType.GetElementType();
            return ElementType is not null;
        }
        if (PropType.IsGenericType)
        {
            var Def = PropType.GetGenericTypeDefinition();
            if (Def == typeof(IEnumerable<>) ||
                Def == typeof(IReadOnlyList<>) ||
                Def == typeof(IList<>) ||
                Def == typeof(List<>))
            {
                ElementType = PropType.GetGenericArguments()[0];
                return true;
            }
        }
        foreach (var Interface in PropType.GetInterfaces())
        {
            if (Interface.IsGenericType && Interface.GetGenericTypeDefinition() == typeof(IEnumerable<>))
            {
                ElementType = Interface.GetGenericArguments()[0];
                return true;
            }
        }
        return false;
    }

    private static PropertyInfo? FindUiProperty(Type DeclaringType, string Segment)
    {
        var Props = DeclaringType.GetProperties(BindingFlags.Public | BindingFlags.Instance);
        for (var Index = 0; Index < Props.Length; Index++)
        {
            var Prop = Props[Index];
            if (Prop.GetIndexParameters().Length > 0)
            {
                continue;
            }
            if (Prop.GetCustomAttributes(inherit: false).OfType<UiIgnoreAttribute>().Any())
            {
                continue;
            }
            var PropAttr = Prop.GetCustomAttributes(inherit: false).OfType<UiPropertyAttribute>().FirstOrDefault();
            var BindingName = PropAttr is not null && !string.IsNullOrWhiteSpace(PropAttr.Name)
                ? PropAttr.Name.Trim()
                : ToCamelCase(Prop.Name);
            if (string.Equals(BindingName, Segment, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(Prop.Name, Segment, StringComparison.OrdinalIgnoreCase))
            {
                return Prop;
            }
        }
        return null;
    }

    private static Type UnwrapNullable(Type Source)
    {
        return Nullable.GetUnderlyingType(Source) ?? Source;
    }

    private static string ToCamelCase(string Name)
    {
        if (string.IsNullOrEmpty(Name) || char.IsLower(Name[0]))
        {
            return Name;
        }
        return char.ToLowerInvariant(Name[0]) + Name[1..];
    }
}
