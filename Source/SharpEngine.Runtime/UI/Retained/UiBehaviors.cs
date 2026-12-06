using System.Reflection;
using System.Runtime.CompilerServices;

namespace SharpEngine.UI;

public abstract class UiBehaviorBase
{
    private readonly struct DragCapabilityFlags
    {
        public DragCapabilityFlags(bool DragSource, bool DropTarget)
        {
            this.DragSource = DragSource;
            this.DropTarget = DropTarget;
        }

        public bool DragSource
        {
            get;
        }

        public bool DropTarget
        {
            get;
        }
    }

    private static readonly ConditionalWeakTable<Type, object> CapabilityBoxCache = new();

    internal bool IsDragSource
    {
        get
        {
            return this is IUiDragSource || ResolveCapabilities(GetType()).DragSource;
        }
    }

    internal bool IsDropTarget
    {
        get
        {
            return this is IUiDropTarget || ResolveCapabilities(GetType()).DropTarget;
        }
    }

    private static DragCapabilityFlags ResolveCapabilities(Type BehaviorType)
    {
        object? Boxed;
        if (CapabilityBoxCache.TryGetValue(BehaviorType, out Boxed) && Boxed is DragCapabilityFlags Cached)
        {
            return Cached;
        }
        const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        var TryBegin = BehaviorType.GetMethod(nameof(TryBeginDrag), Flags);
        var CanAccept = BehaviorType.GetMethod(nameof(CanAcceptDrop), Flags);
        var OnDropMethod = BehaviorType.GetMethod(nameof(OnDrop), Flags);
        var HasDrag = TryBegin is not null && TryBegin.DeclaringType != typeof(UiBehaviorBase);
        var HasDrop = (CanAccept is not null && CanAccept.DeclaringType != typeof(UiBehaviorBase)) ||
            (OnDropMethod is not null && OnDropMethod.DeclaringType != typeof(UiBehaviorBase));
        var FlagsValue = new DragCapabilityFlags(HasDrag, HasDrop);
        CapabilityBoxCache.AddOrUpdate(BehaviorType, FlagsValue);
        return FlagsValue;
    }

    public UiWidget? Owner
    {
        get;
        private set;
    }

    public bool IsAttached
    {
        get;
        private set;
    }

    protected virtual void OnAttach()
    {
    }

    protected virtual void OnDetach()
    {
    }

    protected virtual void OnTick(float DeltaSeconds, ref bool KeepAnimating)
    {
    }

    protected virtual void OnHoverChanged(bool IsHovered)
    {
    }

    protected virtual void OnPointerDown(float X, float Y, uint Button)
    {
    }

    protected virtual void OnPointerUp(float X, float Y, uint Button)
    {
    }

    protected virtual UiDragPayload? TryBeginDrag(float X, float Y)
    {
        return null;
    }

    protected virtual void OnDragCompleted(UiDragPayload Payload, bool Accepted)
    {
    }

    protected virtual bool CanAcceptDrop(UiDragPayload Payload)
    {
        return false;
    }

    protected virtual bool OnDrop(UiDragPayload Payload, float X, float Y)
    {
        return false;
    }

    protected virtual void OnDragHoverChanged(UiDragPayload? Payload, bool IsHovered)
    {
    }

    internal void AttachInternal(UiWidget Target)
    {
        if (IsAttached && ReferenceEquals(Owner, Target))
        {
            return;
        }
        if (IsAttached)
        {
            DetachInternal();
        }
        Owner = Target;
        IsAttached = true;
        OnAttach();
    }

    internal void DetachInternal()
    {
        if (!IsAttached)
        {
            return;
        }
        try
        {
            OnDetach();
        }
        finally
        {
            IsAttached = false;
            Owner = null;
        }
    }

    internal void TickInternal(float DeltaSeconds, ref bool KeepAnimating)
    {
        if (!IsAttached)
        {
            return;
        }
        OnTick(DeltaSeconds, ref KeepAnimating);
    }

    internal void HoverChangedInternal(bool IsHovered)
    {
        if (!IsAttached)
        {
            return;
        }
        OnHoverChanged(IsHovered);
    }

    internal void PointerDownInternal(float X, float Y, uint Button)
    {
        if (!IsAttached)
        {
            return;
        }
        OnPointerDown(X, Y, Button);
    }

    internal void PointerUpInternal(float X, float Y, uint Button)
    {
        if (!IsAttached)
        {
            return;
        }
        OnPointerUp(X, Y, Button);
    }

    internal UiDragPayload? TryBeginDragInternal(float X, float Y)
    {
        if (!IsAttached)
        {
            return null;
        }
        return TryBeginDrag(X, Y);
    }

    internal void DragCompletedInternal(UiDragPayload Payload, bool Accepted)
    {
        if (!IsAttached)
        {
            return;
        }
        OnDragCompleted(Payload, Accepted);
    }

    internal bool CanAcceptDropInternal(UiDragPayload Payload)
    {
        if (!IsAttached)
        {
            return false;
        }
        return CanAcceptDrop(Payload);
    }

    internal bool DropInternal(UiDragPayload Payload, float X, float Y)
    {
        if (!IsAttached)
        {
            return false;
        }
        return OnDrop(Payload, X, Y);
    }

    internal void DragHoverChangedInternal(UiDragPayload? Payload, bool IsHovered)
    {
        if (!IsAttached)
        {
            return;
        }
        OnDragHoverChanged(Payload, IsHovered);
    }
}

public interface IUiGeneratedBehavior
{
    bool TryGetUiProperty(string PropertyName, out object? Value);

    bool TrySetUiProperty(string PropertyName, object? Value);
}

public sealed record UiBehaviorMetadata(
    string TypeId,
    string DisplayName,
    string Category,
    Type BehaviorType,
    Assembly SourceAssembly,
    IReadOnlyList<UiCustomWidgetProperty> Properties);

public static class UiBehaviorRegistry
{
    private static readonly object Sync = new();
    private static readonly Dictionary<string, UiBehaviorMetadata> MetadataById = new(StringComparer.Ordinal);
    private static readonly ConditionalWeakTable<Assembly, List<string>> ScannedAssemblies = new();
    private static readonly ConditionalWeakTable<Type, Func<UiBehaviorBase>> GeneratedFactories = new();

    public static void RegisterGeneratedFactory(Type BehaviorType, Func<UiBehaviorBase> Factory)
    {
        ArgumentNullException.ThrowIfNull(BehaviorType);
        ArgumentNullException.ThrowIfNull(Factory);
        lock (Sync)
        {
            GeneratedFactories.AddOrUpdate(BehaviorType, Factory);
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
                var Meta = InspectBehaviorType(Candidate);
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

    public static UiBehaviorMetadata? InspectBehaviorType(Type Candidate)
    {
        if (Candidate.IsAbstract || Candidate.IsGenericType || !typeof(UiBehaviorBase).IsAssignableFrom(Candidate))
        {
            return null;
        }
        var Attr = Candidate.GetCustomAttribute<UiBehaviorAttribute>(false);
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
        var Category = string.IsNullOrWhiteSpace(Attr.Category) ? "Interaction" : Attr.Category.Trim();
        var Properties = UiCustomWidgetRegistry.DiscoverProperties(Candidate);
        return new UiBehaviorMetadata(
            TypeId,
            DisplayName,
            Category,
            Candidate,
            Candidate.Assembly,
            Properties);
    }

    public static bool TryGetMetadata(string TypeId, out UiBehaviorMetadata? Metadata)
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
        out UiBehaviorBase? Behavior,
        out UiBehaviorMetadata? Metadata)
    {
        Behavior = null;
        Metadata = null;
        if (string.IsNullOrWhiteSpace(TypeId))
        {
            return false;
        }
        UiBehaviorMetadata? Found;
        lock (Sync)
        {
            MetadataById.TryGetValue(TypeId.Trim(), out Found);
        }
        if (Found is null)
        {
            return false;
        }
        Metadata = Found;
        Func<UiBehaviorBase>? FastFactory;
        bool HasFactory;
        lock (Sync)
        {
            HasFactory = GeneratedFactories.TryGetValue(Found.BehaviorType, out FastFactory);
        }
        if (HasFactory && FastFactory is not null)
        {
            Behavior = FastFactory();
            return Behavior is not null;
        }
        Behavior = Activator.CreateInstance(Found.BehaviorType) as UiBehaviorBase;
        return Behavior is not null;
    }

    public static IReadOnlyList<UiBehaviorMetadata> AllMetadata()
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
