using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text.Json.Nodes;

namespace SharpEngine.UI;

internal interface IUiBindingDataSource
{
    bool TryGetValue(string Path, out object? Value);
    bool TrySetValue(string Path, object? Value);
    bool CanInvokeCommand(string CommandName);
    bool TryInvokeCommand(string CommandName, object? Parameter);
}

internal sealed class UiBindingDataSource : IUiBindingDataSource
{
    private readonly object? Target;
    private readonly object? SecondaryTarget;
    private readonly IUiGeneratedViewModel? Generated;
    private readonly IUiGeneratedController? GeneratedController;
    private readonly JsonObject? JsonData;
    private readonly IReadOnlyDictionary<string, string>? ParameterOverrides;

    internal UiBindingDataSource(
        object? Target,
        IReadOnlyDictionary<string, string>? ParameterOverrides = null,
        object? SecondaryTarget = null)
    {
        this.Target = Target;
        this.ParameterOverrides = ParameterOverrides;
        this.SecondaryTarget = SecondaryTarget;
        Generated = Target as IUiGeneratedViewModel;
        GeneratedController = SecondaryTarget as IUiGeneratedController;
        JsonData = Target as JsonObject;
    }

    public bool TryGetValue(string Path, out object? Value)
    {
        Value = null;
        if (string.IsNullOrWhiteSpace(Path))
        {
            return false;
        }
        if (ParameterOverrides is not null)
        {
            string? ParamText;
            if (ParameterOverrides.TryGetValue(Path, out ParamText))
            {
                Value = ParamText;
                return true;
            }
        }
        if (Generated is not null)
        {
            if (Generated.TryGetValue(Path, out Value))
            {
                return true;
            }
        }
        if (JsonData is not null)
        {
            if (TryResolveJsonPath(JsonData, Path, out Value))
            {
                return true;
            }
        }
        else if (Target is not null)
        {
            if (TryResolveReflectionPath(Target, Path, out Value))
            {
                return true;
            }
        }
        if (GeneratedController is not null && GeneratedController.TryGetUiProperty(Path, out Value))
        {
            return true;
        }
        if (SecondaryTarget is not null)
        {
            return TryResolveReflectionPath(SecondaryTarget, Path, out Value);
        }
        return false;
    }

    public bool TrySetValue(string Path, object? Value)
    {
        if (string.IsNullOrWhiteSpace(Path))
        {
            return false;
        }
        if (Generated is not null)
        {
            if (Generated.TrySetValue(Path, Value))
            {
                return true;
            }
        }
        if (JsonData is not null)
        {
            if (TrySetJsonPath(JsonData, Path, Value))
            {
                return true;
            }
        }
        else if (Target is not null)
        {
            if (TrySetReflectionPath(Target, Path, Value))
            {
                return true;
            }
        }
        if (GeneratedController is not null && GeneratedController.TrySetUiProperty(Path, Value))
        {
            return true;
        }
        if (SecondaryTarget is not null)
        {
            return TrySetReflectionPath(SecondaryTarget, Path, Value);
        }
        return false;
    }

    public bool CanInvokeCommand(string CommandName)
    {
        if (string.IsNullOrWhiteSpace(CommandName))
        {
            return false;
        }
        if (Generated is not null && Generated.CanInvokeCommand(CommandName))
        {
            return true;
        }
        if (Target is not null && FindCommandMethod(Target.GetType(), CommandName) is not null)
        {
            return true;
        }
        return SecondaryTarget is not null && FindCommandMethod(SecondaryTarget.GetType(), CommandName) is not null;
    }

    public bool TryInvokeCommand(string CommandName, object? Parameter)
    {
        if (string.IsNullOrWhiteSpace(CommandName))
        {
            return false;
        }
        if (Generated is not null && Generated.TryInvokeCommand(CommandName, Parameter))
        {
            return true;
        }
        if (Target is not null && TryInvokeReflectionCommand(Target, CommandName, Parameter))
        {
            return true;
        }
        if (SecondaryTarget is not null && TryInvokeReflectionCommand(SecondaryTarget, CommandName, Parameter))
        {
            return true;
        }
        return false;
    }

    private static bool TryInvokeReflectionCommand(object Instance, string CommandName, object? Parameter)
    {
        var Method = FindCommandMethod(Instance.GetType(), CommandName);
        if (Method is null)
        {
            return false;
        }
        var Parameters = Method.GetParameters();
        if (Parameters.Length == 0)
        {
            Method.Invoke(Instance, null);
            return true;
        }
        if (Parameters.Length == 1)
        {
            object? Typed;
            var Converted = UiValueConverter.TryConvertObject(Parameter, Parameters[0].ParameterType, out Typed);
            if (Converted)
            {
                var Args = new object?[]
                {
                    Typed,
                };
                Method.Invoke(Instance, Args);
                return true;
            }
        }
        return false;
    }

    internal static bool TryResolveJsonPath(JsonNode Root, string Path, out object? Value)
    {
        Value = null;
        var Segments = Path.Split('.', StringSplitOptions.RemoveEmptyEntries);
        JsonNode? Cursor = Root;
        for (var I = 0; I < Segments.Length; I++)
        {
            var Obj = Cursor as JsonObject;
            if (Obj is not null)
            {
                JsonNode? Next;
                if (!TryGetJsonCaseInsensitive(Obj, Segments[I], out Next))
                {
                    return false;
                }
                Cursor = Next;
            }
            else
            {
                return false;
            }
        }
        Value = UnwrapJsonNode(Cursor);
        return true;
    }

    private static bool TrySetJsonPath(JsonObject Root, string Path, object? Value)
    {
        var Segments = Path.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (Segments.Length == 0)
        {
            return false;
        }
        var Cursor = Root;
        for (var I = 0; I < Segments.Length - 1; I++)
        {
            JsonNode? Child;
            if (TryGetJsonCaseInsensitive(Cursor, Segments[I], out Child))
            {
                var ChildObj = Child as JsonObject;
                if (ChildObj is not null)
                {
                    Cursor = ChildObj;
                    continue;
                }
            }
            return false;
        }
        var LeafKey = Segments[Segments.Length - 1];
        if (Value is null)
        {
            Cursor[LeafKey] = null;
        }
        else if (Value is bool)
        {
            Cursor[LeafKey] = (bool)Value;
        }
        else if (Value is int)
        {
            Cursor[LeafKey] = (int)Value;
        }
        else if (Value is long)
        {
            Cursor[LeafKey] = (long)Value;
        }
        else if (Value is float)
        {
            Cursor[LeafKey] = (float)Value;
        }
        else if (Value is double)
        {
            Cursor[LeafKey] = (double)Value;
        }
        else if (Value is UiColor)
        {
            Cursor[LeafKey] = UiColorUtilities.ToHex((UiColor)Value);
        }
        else
        {
            Cursor[LeafKey] = Convert.ToString(Value, CultureInfo.InvariantCulture);
        }
        return true;
    }

    private static bool TryGetJsonCaseInsensitive(JsonObject Obj, string Segment, out JsonNode? Found)
    {
        if (Obj.TryGetPropertyValue(Segment, out Found))
        {
            return true;
        }
        foreach (var Pair in Obj)
        {
            if (string.Equals(Pair.Key, Segment, StringComparison.OrdinalIgnoreCase))
            {
                Found = Pair.Value;
                return true;
            }
        }
        Found = null;
        return false;
    }

    private static object? UnwrapJsonNode(JsonNode? Node)
    {
        if (Node is null)
        {
            return null;
        }
        var Val = Node as JsonValue;
        if (Val is not null)
        {
            bool BoolVal;
            if (Val.TryGetValue<bool>(out BoolVal))
            {
                return BoolVal;
            }
            long LongVal;
            if (Val.TryGetValue<long>(out LongVal))
            {
                return LongVal;
            }
            double DoubleVal;
            if (Val.TryGetValue<double>(out DoubleVal))
            {
                return DoubleVal;
            }
            string? StrVal;
            if (Val.TryGetValue<string>(out StrVal))
            {
                return StrVal;
            }
            return Val.ToJsonString();
        }
        return Node;
    }

    internal static bool TryResolveReflectionPath(object Root, string Path, out object? Value)
    {
        Value = null;
        var Segments = Path.Split('.', StringSplitOptions.RemoveEmptyEntries);
        object? Cursor = Root;
        for (var I = 0; I < Segments.Length; I++)
        {
            if (Cursor is null)
            {
                return false;
            }
            var JsonCursor = Cursor as JsonObject;
            if (JsonCursor is not null)
            {
                return TryResolveJsonPath(JsonCursor, string.Join('.', Segments[I..]), out Value);
            }
            var Prop = Cursor.GetType().GetProperty(
                Segments[I],
                BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
            if (Prop is null || !Prop.CanRead)
            {
                return false;
            }
            Cursor = Prop.GetValue(Cursor);
        }
        Value = Cursor;
        return true;
    }

    private static bool TrySetReflectionPath(object Root, string Path, object? Value)
    {
        var Segments = Path.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (Segments.Length == 0)
        {
            return false;
        }
        object? Cursor = Root;
        for (var I = 0; I < Segments.Length - 1; I++)
        {
            if (Cursor is null)
            {
                return false;
            }
            var Prop = Cursor.GetType().GetProperty(
                Segments[I],
                BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
            if (Prop is null || !Prop.CanRead)
            {
                return false;
            }
            Cursor = Prop.GetValue(Cursor);
        }
        if (Cursor is null)
        {
            return false;
        }
        var Leaf = Cursor.GetType().GetProperty(
            Segments[Segments.Length - 1],
            BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
        if (Leaf is null || !Leaf.CanWrite)
        {
            return false;
        }
        var ConvertedOk = UiValueConverter.TryConvertObject(Value, Leaf.PropertyType, out var Typed);
        if (!ConvertedOk)
        {
            return false;
        }
        Leaf.SetValue(Cursor, Typed);
        return true;
    }

    private static MethodInfo? FindCommandMethod(Type TargetType, string CommandName)
    {
        var Methods = TargetType.GetMethods(BindingFlags.Public | BindingFlags.Instance);
        for (var I = 0; I < Methods.Length; I++)
        {
            var Attr = Methods[I].GetCustomAttribute<UiCommandAttribute>(false);
            if (Attr is not null)
            {
                var Declared = string.IsNullOrWhiteSpace(Attr.Name) ? Methods[I].Name : Attr.Name.Trim();
                if (string.Equals(Declared, CommandName, StringComparison.OrdinalIgnoreCase))
                {
                    return Methods[I];
                }
            }
            if (string.Equals(Methods[I].Name, CommandName, StringComparison.OrdinalIgnoreCase))
            {
                return Methods[I];
            }
        }
        return null;
    }
}

internal sealed class UiItemDataSource : IUiBindingDataSource
{
    private readonly IUiBindingDataSource Parent;
    private readonly object? Item;
    private readonly int Index;

    internal UiItemDataSource(IUiBindingDataSource Parent, object? Item, int Index)
    {
        this.Parent = Parent;
        this.Item = Item;
        this.Index = Index;
    }

    public bool TryGetValue(string Path, out object? Value)
    {
        Value = null;
        if (string.Equals(Path, "$index", StringComparison.Ordinal))
        {
            Value = Index;
            return true;
        }
        if (string.Equals(Path, ".", StringComparison.Ordinal) || string.Equals(Path, "$item", StringComparison.Ordinal))
        {
            Value = Item;
            return true;
        }
        var JsonItem = Item as JsonObject;
        if (JsonItem is not null)
        {
            if (UiBindingDataSource.TryResolveJsonPath(JsonItem, Path, out Value))
            {
                return true;
            }
        }
        else if (Item is not null)
        {
            if (UiBindingDataSource.TryResolveReflectionPath(Item, Path, out Value))
            {
                return true;
            }
        }
        return Parent.TryGetValue(Path, out Value);
    }

    public bool TrySetValue(string Path, object? Value)
    {
        return Parent.TrySetValue(Path, Value);
    }

    public bool CanInvokeCommand(string CommandName)
    {
        return Parent.CanInvokeCommand(CommandName);
    }

    public bool TryInvokeCommand(string CommandName, object? Parameter)
    {
        return Parent.TryInvokeCommand(CommandName, Parameter);
    }
}

public sealed class UiBindingSession : IDisposable
{
    private readonly Dictionary<string, List<Action>> PathSubscribers = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Action> AllUpdaters = new();
    private readonly HashSet<string> DirtyPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(INotifyUiChanged Source, Action<string> Handler)> ExtraSubscriptions = new();
    private readonly INotifyUiChanged? NotifySource;
    private readonly bool SupportsDifferential;
    private bool FullRefreshPending = true;

    internal UiBindingSession(object? ViewModel, IUiBindingDataSource RootSource)
    {
        this.RootSource = RootSource;
        NotifySource = ViewModel as INotifyUiChanged;
        SupportsDifferential = NotifySource is not null;
        if (NotifySource is not null)
        {
            NotifySource.PropertyChanged += OnSourcePropertyChanged;
        }
    }

    internal IUiBindingDataSource RootSource
    {
        get;
    }

    public event Action<string, string?>? CommandInvoked;

    internal void RegisterBinding(string Path, Action Updater)
    {
        var Key = (Path ?? string.Empty).Trim();
        AllUpdaters.Add(Updater);
        if (string.IsNullOrEmpty(Key))
        {
            return;
        }
        List<Action>? List;
        if (!PathSubscribers.TryGetValue(Key, out List))
        {
            List = new List<Action>();
            PathSubscribers[Key] = List;
        }
        List.Add(Updater);
    }

    internal void RegisterUpdater(Action Updater)
    {
        AllUpdaters.Add(Updater);
    }

    internal void SubscribeChanged(INotifyUiChanged Source, Action<string> Handler)
    {
        Source.PropertyChanged += Handler;
        ExtraSubscriptions.Add((Source, Handler));
    }

    internal int UpdaterCount
    {
        get
        {
            return AllUpdaters.Count;
        }
    }

    internal void RunUpdaterRange(int StartIndex, int Count)
    {
        if (Count <= 0)
        {
            return;
        }
        var Start = Math.Max(0, StartIndex);
        var End = Math.Min(AllUpdaters.Count, Start + Count);
        for (var Index = Start; Index < End; Index++)
        {
            AllUpdaters[Index]();
        }
    }

    internal void RaiseCommand(string Name, string? Parameter)
    {
        var Invoked = RootSource.TryInvokeCommand(Name, Parameter);
        if (Invoked && !SupportsDifferential)
        {
            FullRefreshPending = true;
        }
        CommandInvoked?.Invoke(Name, Parameter);
    }

    public void RefreshAll()
    {
        FullRefreshPending = false;
        DirtyPaths.Clear();
        for (var I = 0; I < AllUpdaters.Count; I++)
        {
            AllUpdaters[I]();
        }
    }

    public void FlushDirty()
    {
        if (FullRefreshPending || !SupportsDifferential)
        {
            RefreshAll();
            return;
        }
        if (DirtyPaths.Count == 0)
        {
            return;
        }
        var Copy = DirtyPaths.ToArray();
        DirtyPaths.Clear();
        foreach (var Changed in Copy)
        {
            foreach (var Pair in PathSubscribers)
            {
                var Match = string.Equals(Pair.Key, Changed, StringComparison.OrdinalIgnoreCase) ||
                    Pair.Key.StartsWith(Changed + ".", StringComparison.OrdinalIgnoreCase) ||
                    Changed.StartsWith(Pair.Key + ".", StringComparison.OrdinalIgnoreCase);
                if (Match)
                {
                    for (var I = 0; I < Pair.Value.Count; I++)
                    {
                        Pair.Value[I]();
                    }
                }
            }
        }
    }

    public void Dispose()
    {
        if (NotifySource is not null)
        {
            NotifySource.PropertyChanged -= OnSourcePropertyChanged;
        }
        for (var Index = 0; Index < ExtraSubscriptions.Count; Index++)
        {
            var Pair = ExtraSubscriptions[Index];
            Pair.Source.PropertyChanged -= Pair.Handler;
        }
        ExtraSubscriptions.Clear();
        PathSubscribers.Clear();
        AllUpdaters.Clear();
        DirtyPaths.Clear();
    }

    private void OnSourcePropertyChanged(string PropertyPath)
    {
        if (string.IsNullOrWhiteSpace(PropertyPath))
        {
            FullRefreshPending = true;
            return;
        }
        DirtyPaths.Add(PropertyPath.Trim());
    }
}
