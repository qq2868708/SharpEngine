using System.Runtime.CompilerServices;

namespace SharpEngine.UI;

[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class UiViewModelAttribute : Attribute
{
    public UiViewModelAttribute(string Id, int Version = 1)
    {
        this.Id = Id;
        this.Version = Version;
    }

    public string Id
    {
        get;
    }
    public int Version
    {
        get;
    }
}

[AttributeUsage(AttributeTargets.Property)]
public sealed class UiPropertyAttribute : Attribute
{
    public string? Name
    {
        get;
        set;
    }
}

[AttributeUsage(AttributeTargets.Property)]
public sealed class UiIgnoreAttribute : Attribute
{
}

[AttributeUsage(AttributeTargets.Method)]
public sealed class UiCommandAttribute : Attribute
{
    public UiCommandAttribute(string? Name = null)
    {
        this.Name = Name;
    }

    public string? Name
    {
        get;
    }
    public string? CanExecute
    {
        get;
        set;
    }
}

[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class UiWidgetAttribute : Attribute
{
    public UiWidgetAttribute(string TypeId, string DisplayName, string Category = "Custom")
    {
        this.TypeId = TypeId;
        this.DisplayName = DisplayName;
        this.Category = Category;
    }

    public new string TypeId
    {
        get;
    }
    public string DisplayName
    {
        get;
    }
    public string Category
    {
        get;
    }
}

[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class UiControllerAttribute : Attribute
{
    public UiControllerAttribute(string TypeId, string? DisplayName = null)
    {
        this.TypeId = TypeId;
        this.DisplayName = string.IsNullOrWhiteSpace(DisplayName) ? TypeId : DisplayName;
    }

    public new string TypeId
    {
        get;
    }
    public string DisplayName
    {
        get;
    }
}

[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, Inherited = false)]
public sealed class UiBindWidgetAttribute : Attribute
{
    public UiBindWidgetAttribute(string? WidgetId = null)
    {
        this.WidgetId = WidgetId;
    }

    public string? WidgetId
    {
        get;
    }
    public bool Optional
    {
        get;
        set;
    }
}

[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, Inherited = false)]
public sealed class UiBindControllerAttribute : Attribute
{
    public UiBindControllerAttribute(string? NodeId = null)
    {
        this.NodeId = NodeId;
    }

    public string? NodeId
    {
        get;
    }
    public bool Optional
    {
        get;
        set;
    }
}

[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, Inherited = false)]
public sealed class UiBindAnimationAttribute : Attribute
{
    public UiBindAnimationAttribute(string? ClipName = null)
    {
        this.ClipName = ClipName;
    }

    public string? ClipName
    {
        get;
    }
    public bool Optional
    {
        get;
        set;
    }
}

[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class UiBehaviorAttribute : Attribute
{
    public UiBehaviorAttribute(string TypeId, string DisplayName, string Category = "Interaction")
    {
        this.TypeId = TypeId;
        this.DisplayName = DisplayName;
        this.Category = Category;
    }

    public new string TypeId
    {
        get;
    }
    public string DisplayName
    {
        get;
    }
    public string Category
    {
        get;
    }
}

public interface INotifyUiChanged
{
    event Action<string>? PropertyChanged;
}

public interface IUiCommandWidget
{
    event Action<object?>? CommandTriggered;
}

public abstract class UiViewModelBase : INotifyUiChanged
{
    public event Action<string>? PropertyChanged;

    protected bool SetField<T>(ref T Storage, T Value, [CallerMemberName] string PropertyName = "")
    {
        if (EqualityComparer<T>.Default.Equals(Storage, Value))
        {
            return false;
        }
        Storage = Value;
        NotifyChanged(PropertyName);
        return true;
    }

    protected void NotifyChanged(string PropertyName)
    {
        if (!string.IsNullOrEmpty(PropertyName))
        {
            PropertyChanged?.Invoke(PropertyName);
        }
    }

    public void NotifyGeneratedChange(string PropertyName)
    {
        NotifyChanged(PropertyName);
    }
}

public static class UiValueConverter
{
    public static bool TryConvert<T>(object? RawValue, out T Result)
    {
        object? Boxed;
        if (TryConvertObject(RawValue, typeof(T), out Boxed))
        {
            if (Boxed is null)
            {
                Result = default!;
                return !typeof(T).IsValueType || Nullable.GetUnderlyingType(typeof(T)) is not null;
            }
            Result = (T)Boxed;
            return true;
        }
        Result = default!;
        return false;
    }

    public static bool TryConvertObject(object? RawValue, Type TargetType, out object? Converted)
    {
        var Underlying = Nullable.GetUnderlyingType(TargetType) ?? TargetType;
        if (RawValue is null)
        {
            Converted = null;
            return !TargetType.IsValueType || Nullable.GetUnderlyingType(TargetType) is not null;
        }
        var JsonVal = RawValue as System.Text.Json.Nodes.JsonValue;
        if (JsonVal is not null)
        {
            RawValue = ExtractJsonValue(JsonVal);
            if (RawValue is null)
            {
                Converted = null;
                return !TargetType.IsValueType || Nullable.GetUnderlyingType(TargetType) is not null;
            }
        }
        if (RawValue is System.Text.Json.JsonElement)
        {
            RawValue = ExtractJsonElement((System.Text.Json.JsonElement)RawValue);
            if (RawValue is null)
            {
                Converted = null;
                return !TargetType.IsValueType || Nullable.GetUnderlyingType(TargetType) is not null;
            }
        }

        if (Underlying.IsInstanceOfType(RawValue))
        {
            Converted = RawValue;
            return true;
        }
        if (Underlying == typeof(string))
        {
            Converted = Convert.ToString(RawValue, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
            return true;
        }
        if (Underlying == typeof(bool))
        {
            var BoolStr = RawValue as string;
            if (BoolStr is not null)
            {
                bool ParsedBool;
                if (bool.TryParse(BoolStr, out ParsedBool))
                {
                    Converted = ParsedBool;
                    return true;
                }
            }
            try
            {
                Converted = Convert.ToBoolean(RawValue, System.Globalization.CultureInfo.InvariantCulture);
                return true;
            }
            catch
            {
                Converted = null;
                return false;
            }
        }
        if (Underlying.IsEnum)
        {
            var EnumText = Convert.ToString(RawValue, System.Globalization.CultureInfo.InvariantCulture);
            if (!string.IsNullOrWhiteSpace(EnumText))
            {
                object? ParsedEnum;
                if (Enum.TryParse(Underlying, EnumText, true, out ParsedEnum))
                {
                    Converted = ParsedEnum;
                    return true;
                }
            }
            Converted = null;
            return false;
        }
        if (Underlying == typeof(UiColor))
        {
            var Hex = RawValue as string;
            if (Hex is not null)
            {
                Converted = UiColor.Parse(Hex, UiColor.White);
                return true;
            }
            Converted = null;
            return false;
        }
        try
        {
            if (Underlying == typeof(int))
            {
                Converted = Convert.ToInt32(RawValue, System.Globalization.CultureInfo.InvariantCulture);
                return true;
            }
            if (Underlying == typeof(long))
            {
                Converted = Convert.ToInt64(RawValue, System.Globalization.CultureInfo.InvariantCulture);
                return true;
            }
            if (Underlying == typeof(float))
            {
                Converted = Convert.ToSingle(RawValue, System.Globalization.CultureInfo.InvariantCulture);
                return true;
            }
            if (Underlying == typeof(double))
            {
                Converted = Convert.ToDouble(RawValue, System.Globalization.CultureInfo.InvariantCulture);
                return true;
            }
            Converted = Convert.ChangeType(RawValue, Underlying, System.Globalization.CultureInfo.InvariantCulture);
            return true;
        }
        catch
        {
            Converted = null;
            return false;
        }
    }

    private static object? ExtractJsonValue(System.Text.Json.Nodes.JsonValue Val)
    {
        string? Str;
        if (Val.TryGetValue<string>(out Str))
        {
            return Str;
        }
        bool B;
        if (Val.TryGetValue<bool>(out B))
        {
            return B;
        }
        long L;
        if (Val.TryGetValue<long>(out L))
        {
            return L;
        }
        double D;
        if (Val.TryGetValue<double>(out D))
        {
            return D;
        }
        return Val.ToJsonString();
    }

    private static object? ExtractJsonElement(System.Text.Json.JsonElement Elem)
    {
        return Elem.ValueKind switch
        {
            System.Text.Json.JsonValueKind.String => Elem.GetString(),
            System.Text.Json.JsonValueKind.True => true,
            System.Text.Json.JsonValueKind.False => false,
            System.Text.Json.JsonValueKind.Number => Elem.TryGetInt64(out var L) ? L : Elem.GetDouble(),
            System.Text.Json.JsonValueKind.Null or System.Text.Json.JsonValueKind.Undefined => null,
            _ => Elem.GetRawText(),
        };
    }
}

public interface IUiGeneratedViewModel
{
    string ContractId
    {
        get;
    }
    int ContractVersion
    {
        get;
    }
    string JsonSchema
    {
        get;
    }
    bool TryGetValue(string Path, out object? Value);
    bool TrySetValue(string Path, object? Value);
    bool CanInvokeCommand(string CommandName);
    bool TryInvokeCommand(string CommandName, object? Parameter = null);
}

public static class UiViewModelRegistry
{
    private static readonly object Sync = new();
    private static readonly Dictionary<string, UiViewModelContract> ContractsByKey = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, Func<object>> FactoriesByKey = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, WeakReference<System.Reflection.Assembly>> OwnersByKey = new(StringComparer.Ordinal);

    public static void RegisterContract(
        UiViewModelContract Contract,
        Func<object>? Factory = null,
        System.Reflection.Assembly? OwnerAssembly = null)
    {
        ArgumentNullException.ThrowIfNull(Contract);
        var ResolvedOwner = OwnerAssembly ??
            Factory?.Target?.GetType().Assembly ??
            Factory?.Method.DeclaringType?.Assembly;
        lock (Sync)
        {
            ContractsByKey[Contract.Key] = Contract;
            if (Factory is not null)
            {
                FactoriesByKey[Contract.Key] = Factory;
            }
            else
            {
                FactoriesByKey.Remove(Contract.Key);
            }
            if (ResolvedOwner is not null)
            {
                OwnersByKey[Contract.Key] = new WeakReference<System.Reflection.Assembly>(ResolvedOwner);
            }
            else
            {
                OwnersByKey.Remove(Contract.Key);
            }
        }
    }

    public static void UnregisterAssembly(System.Reflection.Assembly TargetAssembly)
    {
        ArgumentNullException.ThrowIfNull(TargetAssembly);
        lock (Sync)
        {
            var RemovedKeys = new List<string>();
            foreach (var Pair in OwnersByKey)
            {
                System.Reflection.Assembly? Owner;
                if (Pair.Value.TryGetTarget(out Owner) && ReferenceEquals(Owner, TargetAssembly))
                {
                    RemovedKeys.Add(Pair.Key);
                }
            }
            for (var Index = 0; Index < RemovedKeys.Count; Index++)
            {
                var Key = RemovedKeys[Index];
                OwnersByKey.Remove(Key);
                ContractsByKey.Remove(Key);
                FactoriesByKey.Remove(Key);
            }
        }
    }

    public static bool TryGetContract(string KeyOrId, out UiViewModelContract? Contract)
    {
        Contract = null;
        if (string.IsNullOrWhiteSpace(KeyOrId))
        {
            return false;
        }
        lock (Sync)
        {
            if (ContractsByKey.TryGetValue(KeyOrId, out Contract))
            {
                return true;
            }
            var Prefix = KeyOrId + "@";
            Contract = ContractsByKey.Values
                .Where(Item => Item.Key.StartsWith(Prefix, StringComparison.Ordinal))
                .OrderByDescending(Item => Item.Version)
                .FirstOrDefault();
            return Contract is not null;
        }
    }

    public static IReadOnlyList<UiViewModelContract> AllContracts()
    {
        lock (Sync)
        {
            return ContractsByKey.Values
                .OrderBy(Value => Value.Key, StringComparer.Ordinal)
                .ToArray();
        }
    }

    public static object? TryCreateDefault(string ContractKey)
    {
        lock (Sync)
        {
            Func<object>? Factory;
            if (FactoriesByKey.TryGetValue(ContractKey, out Factory))
            {
                return Factory();
            }
            return null;
        }
    }
}
