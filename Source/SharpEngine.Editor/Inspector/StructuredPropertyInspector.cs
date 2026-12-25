using System.Text;

namespace SharpEngine.Editor;

/// <summary>
/// Unified recursive property presentation coordinator with revision-keyed caching,
/// <see cref="IPropertyDrawer"/> customization, and <see cref="IComponentInspectorExtension"/> support.
/// </summary>
public sealed class StructuredPropertyInspector
{
    private sealed class DrawerRegistration
    {
        public DrawerRegistration(IPropertyDrawer Drawer, ulong RegistrationOrder)
        {
            this.Drawer = Drawer;
            this.RegistrationOrder = RegistrationOrder;
        }

        public IPropertyDrawer Drawer
        {
            get;
        }

        public ulong RegistrationOrder
        {
            get;
        }
    }

    private sealed class ComponentExtensionRegistration
    {
        public ComponentExtensionRegistration(IComponentInspectorExtension Extension)
        {
            this.Extension = Extension;
        }

        public IComponentInspectorExtension Extension
        {
            get;
        }
    }

    private sealed class CachedPresentation
    {
        public ulong Revision;
        public bool IsReadOnly;
        public WeakReference<object>? SchemaStamp;
        public WeakReference<object>? AssetStamp;
        public string ViewStamp = string.Empty;
        public ulong Generation;
        public string Markup = string.Empty;
    }

    private readonly List<DrawerRegistration> Drawers = new();
    private readonly List<ComponentExtensionRegistration> ComponentExtensions = new();
    private readonly Dictionary<string, CachedPresentation> Cache = new(StringComparer.Ordinal);
    private readonly Action Changed;
    private ulong NextRegistrationOrder = 1;
    private ulong Generation = 1;

    internal StructuredPropertyInspector(Action Changed)
    {
        this.Changed = Changed;
    }

    internal bool HasCustomizations
    {
        get
        {
            return Drawers.Count > 0 || ComponentExtensions.Count > 0;
        }
    }

    internal int CountMatchingExtensions(IPropertyTreeDataSource Source, string ComponentTypeId)
    {
        var Count = 0;
        if (ComponentExtensions.Count > 0)
        {
            for (var Index = 0; Index < ComponentExtensions.Count; Index++)
            {
                if (string.Equals(
                    ComponentExtensions[Index].Extension.TargetComponentTypeId,
                    ComponentTypeId,
                    StringComparison.Ordinal))
                {
                    Count++;
                }
            }
        }
        if (Drawers.Count > 0)
        {
            var Properties = Source.GetRootProperties();
            for (var Index = 0; Index < Properties.Count; Index++)
            {
                if (FindDrawer(Properties[Index]) is not null)
                {
                    Count++;
                }
            }
        }
        return Count;
    }

    public IDisposable RegisterPropertyDrawer(IPropertyDrawer Drawer)
    {
        ArgumentNullException.ThrowIfNull(Drawer);
        var Entry = new DrawerRegistration(Drawer, NextRegistrationOrder++);
        Drawers.Add(Entry);
        Drawers.Sort((Left, Right) =>
        {
            var OrderComparison = Right.Drawer.Order.CompareTo(Left.Drawer.Order);
            if (OrderComparison != 0)
            {
                return OrderComparison;
            }
            return Left.RegistrationOrder.CompareTo(Right.RegistrationOrder);
        });
        BumpGeneration();
        return new EditorRegistration(() =>
        {
            if (Drawers.Remove(Entry))
            {
                BumpGeneration();
            }
        });
    }

    public IDisposable RegisterComponentExtension(IComponentInspectorExtension Extension)
    {
        ArgumentNullException.ThrowIfNull(Extension);
        var Entry = new ComponentExtensionRegistration(Extension);
        ComponentExtensions.Add(Entry);
        BumpGeneration();
        return new EditorRegistration(() =>
        {
            if (ComponentExtensions.Remove(Entry))
            {
                BumpGeneration();
            }
        });
    }

    public void InvalidateSource(string SourceId)
    {
        if (string.IsNullOrEmpty(SourceId))
        {
            return;
        }
        Cache.Remove(SourceId);
    }

    public void InvalidateAll()
    {
        BumpGeneration();
    }

    internal void Clear()
    {
        Drawers.Clear();
        ComponentExtensions.Clear();
        Generation++;
        Cache.Clear();
        Changed();
    }

    public string RenderProperties(IPropertyTreeDataSource Source)
    {
        ArgumentNullException.ThrowIfNull(Source);
        var SourceId = Source.SourceId;
        var Revision = Source.Revision;
        var IsReadOnly = Source.IsReadOnly;
        var SchemaStamp = Source.SchemaStamp;
        var AssetStamp = Source.AssetStamp;
        var ViewStamp = Source.ViewStamp;
        CachedPresentation? Cached = null;
        var HasCached = Cache.TryGetValue(SourceId, out Cached);
        if (HasCached &&
            Cached is not null &&
            Cached.Revision == Revision &&
            Cached.IsReadOnly == IsReadOnly &&
            Cached.Generation == Generation &&
            StampEquals(Cached.SchemaStamp, SchemaStamp) &&
            StampEquals(Cached.AssetStamp, AssetStamp) &&
            string.Equals(Cached.ViewStamp, ViewStamp, StringComparison.Ordinal))
        {
            return Cached.Markup;
        }

        return RebuildAndCache(Source, Cached, SourceId, Revision, IsReadOnly, SchemaStamp, AssetStamp, ViewStamp);
    }

    private static bool StampEquals(WeakReference<object>? CachedRef, object? Current)
    {
        if (CachedRef is null)
        {
            return Current is null;
        }
        if (Current is null)
        {
            return false;
        }
        object? CachedTarget;
        return CachedRef.TryGetTarget(out CachedTarget) && ReferenceEquals(CachedTarget, Current);
    }

    private static WeakReference<object>? CreateWeakStamp(object? Value)
    {
        return Value is null ? null : new WeakReference<object>(Value);
    }

    private string RebuildAndCache(
        IPropertyTreeDataSource Source,
        CachedPresentation? Cached,
        string SourceId,
        ulong Revision,
        bool IsReadOnly,
        object? SchemaStamp,
        object? AssetStamp,
        string ViewStamp)
    {
        Source.OnRebuildStarting();
        var Markup = new StringBuilder();
        var Prefix = Source.ContainerPrefix;
        if (Prefix.Length > 0)
        {
            Markup.Append(Prefix);
        }

        var Properties = Source.GetRootProperties();
        for (var Index = 0; Index < Properties.Count; Index++)
        {
            var Node = Properties[Index];
            var Drawer = FindDrawer(Node);
            if (Drawer is not null)
            {
                Markup.Append(Drawer.BuildMarkup(new PropertyDrawerContext(Node, Source, () => Source.RenderDefaultNode(Node))));
            }
            else
            {
                Markup.Append(Source.RenderDefaultNode(Node));
            }
        }

        var Suffix = Source.ContainerSuffix;
        if (Suffix.Length > 0)
        {
            Markup.Append(Suffix);
        }

        var Result = Markup.ToString();
        if (Cached is null)
        {
            Cached = new CachedPresentation();
            Cache[SourceId] = Cached;
        }
        Cached.Revision = Revision;
        Cached.IsReadOnly = IsReadOnly;
        Cached.SchemaStamp = CreateWeakStamp(SchemaStamp);
        Cached.AssetStamp = CreateWeakStamp(AssetStamp);
        Cached.ViewStamp = ViewStamp;
        Cached.Generation = Generation;
        Cached.Markup = Result;
        return Result;
    }

    public bool TryHandleAction(IPropertyTreeDataSource Source, string Action)
    {
        ArgumentNullException.ThrowIfNull(Source);
        if (string.IsNullOrEmpty(Action))
        {
            return false;
        }
        if (Drawers.Count > 0)
        {
            var Properties = Source.GetRootProperties();
            for (var Index = 0; Index < Properties.Count; Index++)
            {
                var Node = Properties[Index];
                var Drawer = FindDrawer(Node);
                if (Drawer is not null && Drawer.TryHandleAction(Node, Action))
                {
                    InvalidateSource(Source.SourceId);
                    return true;
                }
            }
        }
        return Source.TryHandleDefaultAction(Action);
    }

    public string BuildComponentExtensionsMarkup(ComponentInspectorContext Context)
    {
        ArgumentNullException.ThrowIfNull(Context);
        if (ComponentExtensions.Count == 0)
        {
            return string.Empty;
        }
        var Markup = new StringBuilder();
        for (var Index = 0; Index < ComponentExtensions.Count; Index++)
        {
            var Extension = ComponentExtensions[Index].Extension;
            if (string.Equals(Extension.TargetComponentTypeId, Context.ComponentTypeId, StringComparison.Ordinal))
            {
                Markup.Append(Extension.BuildInspectorMarkup(Context));
            }
        }
        return Markup.ToString();
    }

    public bool TryHandleComponentExtensionAction(ComponentInspectorContext Context, string Action)
    {
        ArgumentNullException.ThrowIfNull(Context);
        if (string.IsNullOrEmpty(Action) || ComponentExtensions.Count == 0)
        {
            return false;
        }
        for (var Index = 0; Index < ComponentExtensions.Count; Index++)
        {
            var Extension = ComponentExtensions[Index].Extension;
            if (string.Equals(Extension.TargetComponentTypeId, Context.ComponentTypeId, StringComparison.Ordinal) &&
                Extension.TryHandleAction(Context, Action))
            {
                return true;
            }
        }
        return false;
    }

    private IPropertyDrawer? FindDrawer(PropertyNodeDescriptor Node)
    {
        for (var Index = 0; Index < Drawers.Count; Index++)
        {
            var Candidate = Drawers[Index].Drawer;
            if (Candidate.CanHandle(Node))
            {
                return Candidate;
            }
        }
        return null;
    }

    private void BumpGeneration()
    {
        Generation++;
        Cache.Clear();
        Changed();
    }
}
