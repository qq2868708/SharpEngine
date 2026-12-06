using System.Reflection;
using System.Runtime.CompilerServices;
using SharpEngine.Assets;

namespace SharpEngine.UI;

public abstract class UiControllerBase : INotifyUiChanged
{
    public event Action<string>? PropertyChanged;

    public UiWidget? Root
    {
        get;
        internal set;
    }

    public object? ViewModel
    {
        get;
        internal set;
    }

    internal UiAnimationPlayer? AnimationPlayer
    {
        get;
        set;
    }

    public bool IsMounted
    {
        get;
        private set;
    }

    public bool PlayAnimation(string ClipName, bool Restart = true, bool Reverse = false)
    {
        return AnimationPlayer is not null && AnimationPlayer.Play(ClipName, Restart, Reverse);
    }

    public bool StopAnimation(string ClipName, bool ResetToStart = false)
    {
        return AnimationPlayer is not null && AnimationPlayer.Stop(ClipName, ResetToStart);
    }

    public bool IsAnimationPlaying(string ClipName)
    {
        return AnimationPlayer is not null && AnimationPlayer.IsPlaying(ClipName);
    }

    protected TViewModel? GetViewModel<TViewModel>() where TViewModel : class
    {
        return ViewModel as TViewModel;
    }

    protected bool SetProperty<T>(ref T Storage, T Value, [CallerMemberName] string PropertyName = "")
    {
        if (EqualityComparer<T>.Default.Equals(Storage, Value))
        {
            return false;
        }
        Storage = Value;
        NotifyPropertyChanged(PropertyName);
        return true;
    }

    protected void NotifyPropertyChanged([CallerMemberName] string PropertyName = "")
    {
        if (!string.IsNullOrEmpty(PropertyName))
        {
            PropertyChanged?.Invoke(PropertyName);
        }
    }

    protected virtual void OnMount()
    {
    }

    protected virtual void OnUnmount()
    {
    }

    protected virtual void OnTick(float DeltaSeconds)
    {
    }

    internal void MountInternal()
    {
        if (IsMounted)
        {
            return;
        }
        IsMounted = true;
        OnMount();
    }

    internal void UnmountInternal()
    {
        if (!IsMounted)
        {
            return;
        }
        try
        {
            OnUnmount();
        }
        finally
        {
            IsMounted = false;
        }
    }

    internal void TickInternal(float DeltaSeconds)
    {
        if (!IsMounted)
        {
            return;
        }
        OnTick(DeltaSeconds);
    }
}

public interface IUiGeneratedController
{
    bool TryAssignWidgetSlot(string MemberName, UiWidget? Widget);

    bool TryAssignControllerSlot(string MemberName, UiControllerBase? Controller);

    bool TryAssignAnimationSlot(string MemberName, UiAnimationHandle? Animation);

    bool TryGetUiProperty(string PropertyName, out object? Value);

    bool TrySetUiProperty(string PropertyName, object? Value);
}

public sealed class UiBoundAnimationSlot
{
    private readonly FieldInfo? Field;
    private readonly PropertyInfo? Property;

    internal UiBoundAnimationSlot(
        string MemberName,
        string ClipName,
        bool Optional,
        FieldInfo? Field,
        PropertyInfo? Property)
    {
        this.MemberName = MemberName;
        this.ClipName = ClipName;
        this.Optional = Optional;
        this.Field = Field;
        this.Property = Property;
    }

    public string MemberName
    {
        get;
    }

    public string ClipName
    {
        get;
    }

    public bool Optional
    {
        get;
    }

    internal void Assign(UiControllerBase Target, UiAnimationHandle? Value)
    {
        var Generated = Target as IUiGeneratedController;
        if (Generated is not null && Generated.TryAssignAnimationSlot(MemberName, Value))
        {
            return;
        }
        if (Field is not null)
        {
            Field.SetValue(Target, Value);
        }
        else if (Property is not null)
        {
            Property.SetValue(Target, Value);
        }
    }
}

public sealed class UiBoundWidgetSlot
{
    private readonly FieldInfo? Field;
    private readonly PropertyInfo? Property;

    internal UiBoundWidgetSlot(
        string MemberName,
        string WidgetId,
        Type ExpectedWidgetType,
        bool Optional,
        FieldInfo? Field,
        PropertyInfo? Property)
    {
        this.MemberName = MemberName;
        this.WidgetId = WidgetId;
        this.ExpectedWidgetType = ExpectedWidgetType;
        this.Optional = Optional;
        this.Field = Field;
        this.Property = Property;
    }

    public string MemberName
    {
        get;
    }

    public string WidgetId
    {
        get;
    }

    public Type ExpectedWidgetType
    {
        get;
    }

    public bool Optional
    {
        get;
    }

    internal void Assign(UiControllerBase Target, UiWidget? Value)
    {
        var Generated = Target as IUiGeneratedController;
        if (Generated is not null && Generated.TryAssignWidgetSlot(MemberName, Value))
        {
            return;
        }
        if (Field is not null)
        {
            Field.SetValue(Target, Value);
        }
        else if (Property is not null)
        {
            Property.SetValue(Target, Value);
        }
    }
}

public sealed class UiBoundControllerSlot
{
    private readonly FieldInfo? Field;
    private readonly PropertyInfo? Property;

    internal UiBoundControllerSlot(
        string MemberName,
        string NodeId,
        Type ExpectedControllerType,
        bool Optional,
        FieldInfo? Field,
        PropertyInfo? Property)
    {
        this.MemberName = MemberName;
        this.NodeId = NodeId;
        this.ExpectedControllerType = ExpectedControllerType;
        this.Optional = Optional;
        this.Field = Field;
        this.Property = Property;
    }

    public string MemberName
    {
        get;
    }

    public string NodeId
    {
        get;
    }

    public Type ExpectedControllerType
    {
        get;
    }

    public bool Optional
    {
        get;
    }

    internal void Assign(UiControllerBase Target, UiControllerBase? Value)
    {
        var Generated = Target as IUiGeneratedController;
        if (Generated is not null && Generated.TryAssignControllerSlot(MemberName, Value))
        {
            return;
        }
        if (Field is not null)
        {
            Field.SetValue(Target, Value);
        }
        else if (Property is not null)
        {
            Property.SetValue(Target, Value);
        }
    }
}

public sealed record UiControllerMetadata(
    string TypeId,
    string DisplayName,
    Type ControllerType,
    Assembly SourceAssembly,
    IReadOnlyList<UiBoundWidgetSlot> WidgetSlots,
    IReadOnlyList<UiBoundControllerSlot> ControllerSlots,
    IReadOnlyList<UiCustomWidgetProperty> Properties,
    IReadOnlyList<UiBoundAnimationSlot>? AnimationSlots = null)
{
    public IReadOnlyList<UiBoundAnimationSlot> AnimationSlots
    {
        get;
        init;
    } = AnimationSlots ?? Array.Empty<UiBoundAnimationSlot>();
}

public static class UiControllerRegistry
{
    private static readonly object Sync = new();
    private static readonly Dictionary<string, UiControllerMetadata> MetadataById = new(StringComparer.Ordinal);
    private static readonly ConditionalWeakTable<Assembly, List<string>> ScannedAssemblies = new();
    private static readonly ConditionalWeakTable<Type, Func<UiControllerBase>> GeneratedFactories = new();

    public static void RegisterGeneratedFactory(Type ControllerType, Func<UiControllerBase> Factory)
    {
        ArgumentNullException.ThrowIfNull(ControllerType);
        ArgumentNullException.ThrowIfNull(Factory);
        lock (Sync)
        {
            GeneratedFactories.AddOrUpdate(ControllerType, Factory);
        }
    }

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
                var Meta = InspectControllerType(Candidate);
                if (Meta is null)
                {
                    continue;
                }
                MetadataById[Meta.TypeId] = Meta;
                RegisteredIds.Add(Meta.TypeId);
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
                .Where(Pair => ReferenceEquals(Pair.Value.SourceAssembly, TargetAssembly))
                .Select(Pair => Pair.Key)
                .ToArray();
            for (var Index = 0; Index < KeysToRemove.Length; Index++)
            {
                MetadataById.Remove(KeysToRemove[Index]);
            }
            ScannedAssemblies.Remove(TargetAssembly);
        }
    }

    public static UiControllerMetadata? InspectControllerType(Type Candidate)
    {
        if (Candidate.IsAbstract || Candidate.IsGenericType || !typeof(UiControllerBase).IsAssignableFrom(Candidate))
        {
            return null;
        }
        var Attr = Candidate.GetCustomAttribute<UiControllerAttribute>(false);
        if (Attr is null || string.IsNullOrWhiteSpace(Attr.TypeId))
        {
            return null;
        }
        var Ctor = Candidate.GetConstructor(Type.EmptyTypes);
        if (Ctor is null)
        {
            return null;
        }

        var TypeId = Attr.TypeId.Trim();
        var DisplayName = string.IsNullOrWhiteSpace(Attr.DisplayName) ? Candidate.Name : Attr.DisplayName.Trim();
        var WidgetSlots = new List<UiBoundWidgetSlot>();
        var ControllerSlots = new List<UiBoundControllerSlot>();
        var AnimationSlots = new List<UiBoundAnimationSlot>();
        var SeenMembers = new HashSet<string>(StringComparer.Ordinal);
        const BindingFlags MemberFlags = BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

        for (var Cursor = Candidate;
             Cursor is not null && Cursor != typeof(UiControllerBase) && Cursor != typeof(object);
             Cursor = Cursor.BaseType)
        {
            var Fields = Cursor.GetFields(MemberFlags);
            for (var Index = 0; Index < Fields.Length; Index++)
            {
                var Field = Fields[Index];
                if (!SeenMembers.Add("F:" + Field.Name))
                {
                    continue;
                }
                var BindWidget = Field.GetCustomAttribute<UiBindWidgetAttribute>(false);
                if (BindWidget is not null)
                {
                    if (!typeof(UiWidget).IsAssignableFrom(Field.FieldType))
                    {
                        throw new InvalidOperationException(
                            $"UiController '{TypeId}' field '{Field.Name}' marked with [UiBindWidget] must derive from UiWidget.");
                    }
                    var TargetId = string.IsNullOrWhiteSpace(BindWidget.WidgetId)
                        ? Field.Name
                        : BindWidget.WidgetId.Trim();
                    WidgetSlots.Add(new UiBoundWidgetSlot(
                        Field.Name,
                        TargetId,
                        Field.FieldType,
                        BindWidget.Optional,
                        Field,
                        null));
                }

                var BindController = Field.GetCustomAttribute<UiBindControllerAttribute>(false);
                if (BindController is not null)
                {
                    if (!typeof(UiControllerBase).IsAssignableFrom(Field.FieldType))
                    {
                        throw new InvalidOperationException(
                            $"UiController '{TypeId}' field '{Field.Name}' marked with [UiBindController] must derive from UiControllerBase.");
                    }
                    var TargetId = string.IsNullOrWhiteSpace(BindController.NodeId)
                        ? Field.Name
                        : BindController.NodeId.Trim();
                    ControllerSlots.Add(new UiBoundControllerSlot(
                        Field.Name,
                        TargetId,
                        Field.FieldType,
                        BindController.Optional,
                        Field,
                        null));
                }

                var BindAnimation = Field.GetCustomAttribute<UiBindAnimationAttribute>(false);
                if (BindAnimation is not null)
                {
                    if (Field.FieldType != typeof(UiAnimationHandle))
                    {
                        throw new InvalidOperationException(
                            $"UiController '{TypeId}' field '{Field.Name}' marked with [UiBindAnimation] must be UiAnimationHandle.");
                    }
                    var TargetClip = string.IsNullOrWhiteSpace(BindAnimation.ClipName)
                        ? Field.Name
                        : BindAnimation.ClipName.Trim();
                    AnimationSlots.Add(new UiBoundAnimationSlot(
                        Field.Name,
                        TargetClip,
                        BindAnimation.Optional,
                        Field,
                        null));
                }
            }

            var Props = Cursor.GetProperties(MemberFlags);
            for (var Index = 0; Index < Props.Length; Index++)
            {
                var Prop = Props[Index];
                if (Prop.GetIndexParameters().Length > 0 || !SeenMembers.Add("P:" + Prop.Name))
                {
                    continue;
                }
                var BindWidget = Prop.GetCustomAttribute<UiBindWidgetAttribute>(false);
                if (BindWidget is not null)
                {
                    if (!Prop.CanWrite || !typeof(UiWidget).IsAssignableFrom(Prop.PropertyType))
                    {
                        throw new InvalidOperationException(
                            $"UiController '{TypeId}' property '{Prop.Name}' marked with [UiBindWidget] must be writable and derive from UiWidget.");
                    }
                    var TargetId = string.IsNullOrWhiteSpace(BindWidget.WidgetId)
                        ? Prop.Name
                        : BindWidget.WidgetId.Trim();
                    WidgetSlots.Add(new UiBoundWidgetSlot(
                        Prop.Name,
                        TargetId,
                        Prop.PropertyType,
                        BindWidget.Optional,
                        null,
                        Prop));
                }

                var BindController = Prop.GetCustomAttribute<UiBindControllerAttribute>(false);
                if (BindController is not null)
                {
                    if (!Prop.CanWrite || !typeof(UiControllerBase).IsAssignableFrom(Prop.PropertyType))
                    {
                        throw new InvalidOperationException(
                            $"UiController '{TypeId}' property '{Prop.Name}' marked with [UiBindController] must be writable and derive from UiControllerBase.");
                    }
                    var TargetId = string.IsNullOrWhiteSpace(BindController.NodeId)
                        ? Prop.Name
                        : BindController.NodeId.Trim();
                    ControllerSlots.Add(new UiBoundControllerSlot(
                        Prop.Name,
                        TargetId,
                        Prop.PropertyType,
                        BindController.Optional,
                        null,
                        Prop));
                }

                var BindAnimation = Prop.GetCustomAttribute<UiBindAnimationAttribute>(false);
                if (BindAnimation is not null)
                {
                    if (!Prop.CanWrite || Prop.PropertyType != typeof(UiAnimationHandle))
                    {
                        throw new InvalidOperationException(
                            $"UiController '{TypeId}' property '{Prop.Name}' marked with [UiBindAnimation] must be writable UiAnimationHandle.");
                    }
                    var TargetClip = string.IsNullOrWhiteSpace(BindAnimation.ClipName)
                        ? Prop.Name
                        : BindAnimation.ClipName.Trim();
                    AnimationSlots.Add(new UiBoundAnimationSlot(
                        Prop.Name,
                        TargetClip,
                        BindAnimation.Optional,
                        null,
                        Prop));
                }
            }
        }

        var Properties = UiCustomWidgetRegistry.DiscoverProperties(Candidate);
        return new UiControllerMetadata(
            TypeId,
            DisplayName,
            Candidate,
            Candidate.Assembly,
            WidgetSlots,
            ControllerSlots,
            Properties,
            AnimationSlots);
    }

    public static bool TryGetMetadata(string TypeId, out UiControllerMetadata? Metadata)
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

    public static bool TryCreate(
        string TypeId,
        out UiControllerBase? Controller,
        out UiControllerMetadata? Metadata)
    {
        Controller = null;
        Metadata = null;
        if (string.IsNullOrWhiteSpace(TypeId))
        {
            return false;
        }
        UiControllerMetadata? Found;
        lock (Sync)
        {
            MetadataById.TryGetValue(TypeId.Trim(), out Found);
        }
        if (Found is null)
        {
            return false;
        }
        Metadata = Found;
        Func<UiControllerBase>? FastFactory;
        bool HasFactory;
        lock (Sync)
        {
            HasFactory = GeneratedFactories.TryGetValue(Found.ControllerType, out FastFactory);
        }
        if (HasFactory && FastFactory is not null)
        {
            Controller = FastFactory();
            return Controller is not null;
        }
        Controller = Activator.CreateInstance(Found.ControllerType) as UiControllerBase;
        return Controller is not null;
    }

    public static IReadOnlyList<UiControllerMetadata> AllMetadata()
    {
        lock (Sync)
        {
            return MetadataById.Values
                .OrderBy(Item => Item.DisplayName, StringComparer.Ordinal)
                .ThenBy(Item => Item.TypeId, StringComparer.Ordinal)
                .ToArray();
        }
    }

    public static void ResolveDefaultNodeSpec(
        Type ExpectedWidgetType,
        out string NodeType,
        out string? CustomWidgetType)
    {
        CustomWidgetType = null;
        var CustomAttr = ExpectedWidgetType.GetCustomAttribute<UiWidgetAttribute>(false);
        if (CustomAttr is not null && !string.IsNullOrWhiteSpace(CustomAttr.TypeId))
        {
            NodeType = "CustomWidget";
            CustomWidgetType = CustomAttr.TypeId.Trim();
            return;
        }
        if (ExpectedWidgetType == typeof(CanvasWidget))
        {
            NodeType = "Canvas";
        }
        else if (ExpectedWidgetType == typeof(HorizontalStackWidget))
        {
            NodeType = "HorizontalStack";
        }
        else if (ExpectedWidgetType == typeof(VerticalStackWidget))
        {
            NodeType = "VerticalStack";
        }
        else if (ExpectedWidgetType == typeof(WrapStackWidget))
        {
            NodeType = "WrapStack";
        }
        else if (ExpectedWidgetType == typeof(UniformGridWidget))
        {
            NodeType = "UniformGrid";
        }
        else if (ExpectedWidgetType == typeof(SplitPanelWidget))
        {
            NodeType = "SplitPanel";
        }
        else if (ExpectedWidgetType == typeof(ListViewWidget))
        {
            NodeType = "ListView";
        }
        else if (ExpectedWidgetType == typeof(OverlayWidget))
        {
            NodeType = "Overlay";
        }
        else if (ExpectedWidgetType == typeof(ScrollViewWidget))
        {
            NodeType = "ScrollView";
        }
        else if (ExpectedWidgetType == typeof(TextWidget))
        {
            NodeType = "Text";
        }
        else if (ExpectedWidgetType == typeof(ImageWidget))
        {
            NodeType = "Image";
        }
        else if (ExpectedWidgetType == typeof(ButtonWidget))
        {
            NodeType = "Button";
        }
        else if (ExpectedWidgetType == typeof(TextInputWidget))
        {
            NodeType = "TextInput";
        }
        else if (ExpectedWidgetType == typeof(NumberInputWidget))
        {
            NodeType = "NumberInput";
        }
        else if (ExpectedWidgetType == typeof(CheckBoxWidget))
        {
            NodeType = "CheckBox";
        }
        else if (ExpectedWidgetType == typeof(SelectWidget))
        {
            NodeType = "Select";
        }
        else if (ExpectedWidgetType == typeof(SliderWidget))
        {
            NodeType = "Slider";
        }
        else if (ExpectedWidgetType == typeof(ProgressBarWidget))
        {
            NodeType = "ProgressBar";
        }
        else if (ExpectedWidgetType == typeof(ColorPickerWidget))
        {
            NodeType = "ColorPicker";
        }
        else if (ExpectedWidgetType == typeof(TreeViewWidget))
        {
            NodeType = "TreeView";
        }
        else if (ExpectedWidgetType == typeof(SlotWidget))
        {
            NodeType = "Slot";
        }
        else
        {
            NodeType = "Panel";
        }
    }

    public static bool IsNodeCompatibleWithSlot(UiWidgetNode Node, UiBoundWidgetSlot Slot)
    {
        var Expected = Slot.ExpectedWidgetType;
        if (Expected == typeof(UiWidget))
        {
            return true;
        }
        var CustomAttr = Expected.GetCustomAttribute<UiWidgetAttribute>(false);
        if (CustomAttr is not null && !string.IsNullOrWhiteSpace(CustomAttr.TypeId))
        {
            return string.Equals(Node.Type, "CustomWidget", StringComparison.Ordinal) &&
                string.Equals(Node.Props.CustomWidgetType, CustomAttr.TypeId.Trim(), StringComparison.Ordinal);
        }
        if (Expected == typeof(CanvasWidget))
        {
            return string.Equals(Node.Type, "Canvas", StringComparison.Ordinal);
        }
        if (Expected == typeof(HorizontalStackWidget))
        {
            return string.Equals(Node.Type, "HorizontalStack", StringComparison.Ordinal);
        }
        if (Expected == typeof(VerticalStackWidget))
        {
            return string.Equals(Node.Type, "VerticalStack", StringComparison.Ordinal) ||
                string.Equals(Node.Type, "Repeat", StringComparison.Ordinal);
        }
        if (Expected == typeof(WrapStackWidget))
        {
            return string.Equals(Node.Type, "WrapStack", StringComparison.Ordinal);
        }
        if (Expected == typeof(UniformGridWidget))
        {
            return string.Equals(Node.Type, "UniformGrid", StringComparison.Ordinal);
        }
        if (Expected == typeof(SplitPanelWidget))
        {
            return string.Equals(Node.Type, "SplitPanel", StringComparison.Ordinal);
        }
        if (Expected == typeof(ListViewWidget))
        {
            return string.Equals(Node.Type, "ListView", StringComparison.Ordinal);
        }
        if (Expected == typeof(OverlayWidget))
        {
            return string.Equals(Node.Type, "Overlay", StringComparison.Ordinal) ||
                string.Equals(Node.Type, "If", StringComparison.Ordinal);
        }
        if (Expected == typeof(ScrollViewWidget))
        {
            return string.Equals(Node.Type, "ScrollView", StringComparison.Ordinal);
        }
        if (Expected == typeof(PanelWidget))
        {
            return string.Equals(Node.Type, "Panel", StringComparison.Ordinal);
        }
        if (Expected == typeof(TextWidget))
        {
            return string.Equals(Node.Type, "Text", StringComparison.Ordinal);
        }
        if (Expected == typeof(ImageWidget))
        {
            return string.Equals(Node.Type, "Image", StringComparison.Ordinal);
        }
        if (Expected == typeof(ButtonWidget))
        {
            return string.Equals(Node.Type, "Button", StringComparison.Ordinal);
        }
        if (Expected == typeof(TextInputWidget))
        {
            return string.Equals(Node.Type, "TextInput", StringComparison.Ordinal);
        }
        if (Expected == typeof(NumberInputWidget))
        {
            return string.Equals(Node.Type, "NumberInput", StringComparison.Ordinal);
        }
        if (Expected == typeof(CheckBoxWidget))
        {
            return string.Equals(Node.Type, "CheckBox", StringComparison.Ordinal);
        }
        if (Expected == typeof(SelectWidget))
        {
            return string.Equals(Node.Type, "Select", StringComparison.Ordinal);
        }
        if (Expected == typeof(SliderWidget))
        {
            return string.Equals(Node.Type, "Slider", StringComparison.Ordinal);
        }
        if (Expected == typeof(ProgressBarWidget))
        {
            return string.Equals(Node.Type, "ProgressBar", StringComparison.Ordinal);
        }
        if (Expected == typeof(ColorPickerWidget))
        {
            return string.Equals(Node.Type, "ColorPicker", StringComparison.Ordinal);
        }
        if (Expected == typeof(TreeViewWidget))
        {
            return string.Equals(Node.Type, "TreeView", StringComparison.Ordinal);
        }
        if (Expected == typeof(SlotWidget))
        {
            return string.Equals(Node.Type, "Slot", StringComparison.Ordinal);
        }
        if (Expected == typeof(UiCompositeWidget))
        {
            return string.Equals(Node.Type, "WidgetUse", StringComparison.Ordinal);
        }
        return false;
    }
}
