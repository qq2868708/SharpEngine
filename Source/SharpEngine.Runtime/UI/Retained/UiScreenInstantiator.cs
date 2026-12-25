using System.Collections;
using System.Globalization;
using System.Text.Json.Nodes;
using SharpEngine.Assets;

namespace SharpEngine.UI;

public sealed record UiInstantiationDiagnostic(
    string Code,
    string Severity,
    string NodeId,
    string Message);

public sealed class UiScreenInstance : IDisposable
{
    private readonly IReadOnlyList<UiControllerBase> MountedControllers;
    private readonly IReadOnlyList<UiAnimationPlayer> AnimationPlayers;
    private readonly UiAnimationPlayer? RootAnimationPlayer;

    internal UiScreenInstance(
        UiWidget Root,
        UiThemeTokens Theme,
        UiBindingSession Session,
        IReadOnlyList<UiInstantiationDiagnostic> Diagnostics,
        IReadOnlyList<UiControllerBase>? MountedControllers = null,
        UiControllerBase? RootController = null,
        IReadOnlyList<UiAnimationPlayer>? AnimationPlayers = null,
        UiAnimationPlayer? RootAnimationPlayer = null)
    {
        this.Root = Root;
        this.Theme = Theme;
        this.Session = Session;
        this.Diagnostics = Diagnostics;
        this.MountedControllers = MountedControllers ?? Array.Empty<UiControllerBase>();
        this.RootController = RootController;
        this.AnimationPlayers = AnimationPlayers ?? Array.Empty<UiAnimationPlayer>();
        this.RootAnimationPlayer = RootAnimationPlayer;
    }

    public UiWidget Root
    {
        get;
    }
    public UiThemeTokens Theme
    {
        get;
    }
    public UiBindingSession Session
    {
        get;
    }
    public IReadOnlyList<UiInstantiationDiagnostic> Diagnostics
    {
        get;
    }
    public UiControllerBase? RootController
    {
        get;
    }

    public TController? GetController<TController>() where TController : UiControllerBase
    {
        return RootController as TController;
    }

    internal bool HasPlayingAnimations
    {
        get
        {
            for (var Index = 0; Index < AnimationPlayers.Count; Index++)
            {
                if (AnimationPlayers[Index].HasActivePlayback)
                {
                    return true;
                }
            }
            return false;
        }
    }

    internal bool PlayDocumentAnimation(string ClipName, bool Restart = true, bool Reverse = false)
    {
        return RootAnimationPlayer is not null && RootAnimationPlayer.Play(ClipName, Restart, Reverse);
    }

    internal void StopAllDocumentAnimations(bool ResetTargets = true)
    {
        RootAnimationPlayer?.StopAll(ResetTargets);
    }

    internal void TickAnimationsOnly(float DeltaSeconds)
    {
        for (var Index = 0; Index < AnimationPlayers.Count; Index++)
        {
            AnimationPlayers[Index].Tick(DeltaSeconds);
        }
    }

    public void Tick(float DeltaSeconds)
    {
        TickAnimationsOnly(DeltaSeconds);
        for (var Index = 0; Index < MountedControllers.Count; Index++)
        {
            MountedControllers[Index].TickInternal(DeltaSeconds);
        }
        Session.FlushDirty();
    }

    public void Dispose()
    {
        for (var Index = MountedControllers.Count - 1; Index >= 0; Index--)
        {
            MountedControllers[Index].UnmountInternal();
        }
        Session.Dispose();
    }
}

public sealed class UiScreenInstantiator
{
    private sealed class StyleCatalog
    {
        public Dictionary<string, UiInteractiveStyle> Resolved
        {
            get;
        } = new(StringComparer.Ordinal);

        public Dictionary<string, UiStylePresetData> Presets
        {
            get;
        } = new(StringComparer.Ordinal);

        public StyleCatalog Clone()
        {
            var Copy = new StyleCatalog();
            foreach (var Pair in Resolved)
            {
                Copy.Resolved[Pair.Key] = Pair.Value;
            }
            foreach (var Pair in Presets)
            {
                Copy.Presets[Pair.Key] = Pair.Value;
            }
            return Copy;
        }

        public StyleCatalog ResolveForTheme(UiThemeTokens Theme)
        {
            var Rebound = new StyleCatalog();
            foreach (var Pair in Presets)
            {
                Rebound.Presets[Pair.Key] = Pair.Value;
                Rebound.Resolved[Pair.Key] = UiStyleAsset.ToInteractiveStyle(Pair.Key, Pair.Value, Theme);
            }
            foreach (var Pair in Resolved)
            {
                if (!Rebound.Resolved.ContainsKey(Pair.Key))
                {
                    Rebound.Resolved[Pair.Key] = Pair.Value;
                }
            }
            return Rebound;
        }
    }

    private sealed class DocumentBuildScope
    {
        public Dictionary<string, UiWidget> LocalWidgetsById
        {
            get;
        } = new(StringComparer.Ordinal);

        public Dictionary<string, UiControllerBase> DirectChildControllersByNodeId
        {
            get;
        } = new(StringComparer.Ordinal);
    }

    private readonly AssetRegistry Assets;
    private readonly Func<string, UiThemeAsset?>? ThemeOverride;
    private readonly Func<string, UiStyleAsset?>? StyleOverride;
    private readonly Func<string, UiDocumentAsset?>? DocumentOverride;

    public UiScreenInstantiator(
        AssetRegistry Assets,
        Func<string, UiThemeAsset?>? ThemeOverride = null,
        Func<string, UiStyleAsset?>? StyleOverride = null,
        Func<string, UiDocumentAsset?>? DocumentOverride = null)
    {
        this.Assets = Assets;
        this.ThemeOverride = ThemeOverride;
        this.StyleOverride = StyleOverride;
        this.DocumentOverride = DocumentOverride;
    }

    public UiScreenInstance Instantiate(
        UiDocumentAsset Document,
        object? ViewModel = null,
        JsonObject? SampleValues = null,
        IReadOnlyDictionary<string, IUiLayoutPart>? LegacyParts = null,
        IReadOnlyDictionary<string, UiWidget>? WidgetSlots = null,
        string? DocumentAssetId = null)
    {
        ArgumentNullException.ThrowIfNull(Document);
        var Diagnostics = new List<UiInstantiationDiagnostic>();
        var Theme = LoadTheme(Document.Theme, Diagnostics);
        var StyleMap = LoadStyles(Document.Styles, Theme, Diagnostics);

        var RootControllers = new List<UiControllerBase>();
        UiControllerBase? RootController = null;
        UiControllerMetadata? RootControllerMeta = null;
        if (!string.IsNullOrWhiteSpace(Document.Controller))
        {
            if (!UiControllerRegistry.TryCreate(Document.Controller, out RootController, out RootControllerMeta) ||
                RootController is null || RootControllerMeta is null)
            {
                Diagnostics.Add(new UiInstantiationDiagnostic(
                    "SEUI_CONTROLLER_MISSING",
                    "warning",
                    Document.Root.Id,
                    $"UiController '{Document.Controller}' is not registered"));
            }
            else
            {
                RootController.ViewModel = ViewModel;
            }
        }

        var RootTarget = ViewModel ?? (object?)SampleValues ?? new JsonObject();
        var ParameterDefaults = BuildParameterDefaults(Document);
        var DataSource = new UiBindingDataSource(RootTarget, ParameterDefaults, RootController);
        var Session = new UiBindingSession(ViewModel ?? (object?)RootController, DataSource);

        var ActiveAssetIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(DocumentAssetId))
        {
            ActiveAssetIds.Add(DocumentAssetId);
        }

        var AllAnimationPlayers = new List<UiAnimationPlayer>();
        var RootScope = new DocumentBuildScope();
        var RootWidget = BuildNode(
            Document.Root,
            Theme,
            StyleMap,
            DataSource,
            Session,
            WidgetSlots,
            LegacyParts,
            ActiveAssetIds,
            Diagnostics,
            RootScope,
            true,
            RootControllers,
            AllAnimationPlayers);

        UiAnimationPlayer? RootAnimPlayer = null;
        if (Document.Animations.Count > 0 || (RootControllerMeta is not null && RootControllerMeta.AnimationSlots.Count > 0))
        {
            RootAnimPlayer = new UiAnimationPlayer(Document.Animations, RootScope.LocalWidgetsById, Diagnostics);
            AllAnimationPlayers.Add(RootAnimPlayer);
            if (RootController is not null)
            {
                RootController.AnimationPlayer = RootAnimPlayer;
            }
        }

        if (RootController is not null && RootControllerMeta is not null)
        {
            BindDocumentController(
                Document,
                RootController,
                RootControllerMeta,
                RootWidget,
                RootScope,
                RootAnimPlayer,
                Diagnostics,
                RootControllers);
        }

        Session.RefreshAll();
        RootAnimPlayer?.StartAutoPlay();
        for (var Index = 0; Index < RootControllers.Count; Index++)
        {
            RootControllers[Index].MountInternal();
        }
        if (RootControllers.Count > 0)
        {
            Session.FlushDirty();
        }
        return new UiScreenInstance(
            RootWidget,
            Theme,
            Session,
            Diagnostics,
            RootControllers,
            RootController,
            AllAnimationPlayers,
            RootAnimPlayer);
    }

    private UiWidget BuildNode(
        UiWidgetNode Node,
        UiThemeTokens Theme,
        StyleCatalog Styles,
        IUiBindingDataSource DataSource,
        UiBindingSession Session,
        IReadOnlyDictionary<string, UiWidget>? WidgetSlots,
        IReadOnlyDictionary<string, IUiLayoutPart>? LegacyParts,
        HashSet<string> CycleGuard,
        List<UiInstantiationDiagnostic> Diagnostics,
        DocumentBuildScope Scope,
        bool RecordScopeIds,
        List<UiControllerBase> AllControllers,
        List<UiAnimationPlayer> AllAnimationPlayers)
    {
        if (Node.Type == "WidgetUse")
        {
            return InstantiateWidgetUse(
                Node,
                Theme,
                Styles,
                DataSource,
                Session,
                WidgetSlots,
                LegacyParts,
                CycleGuard,
                Diagnostics,
                Scope,
                RecordScopeIds,
                AllControllers,
                AllAnimationPlayers);
        }

        if (Node.Type == "If")
        {
            return InstantiateIf(
                Node,
                Theme,
                Styles,
                DataSource,
                Session,
                WidgetSlots,
                LegacyParts,
                CycleGuard,
                Diagnostics,
                Scope,
                RecordScopeIds,
                AllControllers,
                AllAnimationPlayers);
        }

        if (Node.Type == "Repeat")
        {
            return InstantiateRepeat(
                Node,
                Theme,
                Styles,
                DataSource,
                Session,
                WidgetSlots,
                LegacyParts,
                CycleGuard,
                Diagnostics,
                Scope,
                RecordScopeIds,
                AllControllers,
                AllAnimationPlayers);
        }

        if (Node.Type == "ListView")
        {
            return InstantiateListView(
                Node,
                Theme,
                Styles,
                DataSource,
                Session,
                WidgetSlots,
                LegacyParts,
                CycleGuard,
                Diagnostics,
                Scope,
                RecordScopeIds,
                AllControllers,
                AllAnimationPlayers);
        }

        var Widget = CreateConcreteWidget(Node, Diagnostics);
        ConfigureBaseProperties(Widget, Node, Theme, Styles, Diagnostics);
        BindWidgetProperties(Widget, Node, DataSource, Session);
        AttachBehaviors(Widget, Node, Diagnostics);
        if (RecordScopeIds && !string.IsNullOrWhiteSpace(Node.Id))
        {
            Scope.LocalWidgetsById[Node.Id] = Widget;
        }

        var SlotTarget = Widget as SlotWidget;
        if (SlotTarget is not null)
        {
            var Key = !string.IsNullOrWhiteSpace(Node.Props.SlotName) ? Node.Props.SlotName : Node.Id;
            if (!string.IsNullOrEmpty(Key) && WidgetSlots is not null)
            {
                UiWidget? Provided;
                if (WidgetSlots.TryGetValue(Key, out Provided))
                {
                    SlotTarget.AddChild(Provided);
                    return Widget;
                }
            }
            if (!string.IsNullOrEmpty(Key) && LegacyParts is not null)
            {
                IUiLayoutPart? Part;
                if (LegacyParts.TryGetValue(Key, out Part))
                {
                    SlotTarget.MountedPart = Part;
                }
            }
        }

        for (var I = 0; I < Node.Children.Count; I++)
        {
            var Child = BuildNode(
                Node.Children[I],
                Theme,
                Styles,
                DataSource,
                Session,
                WidgetSlots,
                LegacyParts,
                CycleGuard,
                Diagnostics,
                Scope,
                RecordScopeIds,
                AllControllers,
                AllAnimationPlayers);
            Widget.AddChild(Child);
        }
        return Widget;
    }

    private UiWidget InstantiateWidgetUse(
        UiWidgetNode Node,
        UiThemeTokens ParentTheme,
        StyleCatalog ParentStyles,
        IUiBindingDataSource ParentSource,
        UiBindingSession Session,
        IReadOnlyDictionary<string, UiWidget>? WidgetSlots,
        IReadOnlyDictionary<string, IUiLayoutPart>? LegacyParts,
        HashSet<string> CycleGuard,
        List<UiInstantiationDiagnostic> Diagnostics,
        DocumentBuildScope ParentScope,
        bool RecordScopeIds,
        List<UiControllerBase> AllControllers,
        List<UiAnimationPlayer> AllAnimationPlayers)
    {
        var ComponentUri = Node.Props.ComponentAsset ?? string.Empty;
        var Container = new UiCompositeWidget
        {
            ComponentAsset = ComponentUri,
            Id = Node.Id,
            SemanticId = !string.IsNullOrEmpty(Node.Name) ? Node.Name : Node.Id,
            Slot = Node.Slot.ToRuntimeSlot(),
            Visible = Node.Visible,
            Enabled = Node.Enabled,
        };
        AttachBehaviors(Container, Node, Diagnostics);
        if (RecordScopeIds && !string.IsNullOrWhiteSpace(Node.Id))
        {
            ParentScope.LocalWidgetsById[Node.Id] = Container;
        }
        if (string.IsNullOrWhiteSpace(ComponentUri))
        {
            Diagnostics.Add(new UiInstantiationDiagnostic(
                "SEUI_WIDGET_USE_EMPTY", "error", Node.Id, "WidgetUse requires props.componentAsset"));
            return Container;
        }
        if (!CycleGuard.Add(ComponentUri))
        {
            Diagnostics.Add(new UiInstantiationDiagnostic(
                "SEUI_WIDGET_CYCLE", "error", Node.Id, $"Circular WidgetUse reference '{ComponentUri}'"));
            return Container;
        }

        try
        {
            var ChildDoc = LoadDocument(ComponentUri);
            if (ChildDoc is null)
            {
                Diagnostics.Add(new UiInstantiationDiagnostic(
                    "SEUI_COMPONENT_MISSING", "error", Node.Id, $"Component asset '{ComponentUri}' could not be loaded"));
                return Container;
            }

            var Theme = string.IsNullOrWhiteSpace(ChildDoc.Theme)
                ? ParentTheme
                : LoadTheme(ChildDoc.Theme, Diagnostics);
            var MergedStyles = ReferenceEquals(Theme, ParentTheme)
                ? ParentStyles.Clone()
                : ParentStyles.ResolveForTheme(Theme);
            var ChildStyles = LoadStyles(ChildDoc.Styles, Theme, Diagnostics);
            foreach (var Pair in ChildStyles.Resolved)
            {
                MergedStyles.Resolved[Pair.Key] = Pair.Value;
            }
            foreach (var Pair in ChildStyles.Presets)
            {
                MergedStyles.Presets[Pair.Key] = Pair.Value;
            }

            var MergedParams = new Dictionary<string, string>(
                BuildParameterDefaults(ChildDoc),
                StringComparer.OrdinalIgnoreCase);
            if (Node.Props.ParameterOverrides is not null)
            {
                foreach (var Pair in Node.Props.ParameterOverrides)
                {
                    MergedParams[Pair.Key] = Pair.Value;
                }
            }

            UiControllerBase? ChildController = null;
            UiControllerMetadata? ChildControllerMeta = null;
            if (!string.IsNullOrWhiteSpace(ChildDoc.Controller))
            {
                if (!UiControllerRegistry.TryCreate(ChildDoc.Controller, out ChildController, out ChildControllerMeta) ||
                    ChildController is null || ChildControllerMeta is null)
                {
                    Diagnostics.Add(new UiInstantiationDiagnostic(
                        "SEUI_CONTROLLER_MISSING",
                        "warning",
                        Node.Id,
                        $"UiController '{ChildDoc.Controller}' is not registered"));
                }
                else
                {
                    UiCustomWidgetRegistry.ApplyPropertyOverrides(
                        ChildController,
                        ChildControllerMeta.Properties,
                        MergedParams);
                }
            }

            var DeclaredParams = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var ParamIndex = 0; ParamIndex < ChildDoc.Parameters.Count; ParamIndex++)
            {
                DeclaredParams.Add(ChildDoc.Parameters[ParamIndex].Name);
            }
            if (ChildControllerMeta is not null)
            {
                for (var PropIndex = 0; PropIndex < ChildControllerMeta.Properties.Count; PropIndex++)
                {
                    DeclaredParams.Add(ChildControllerMeta.Properties[PropIndex].Name);
                }
            }

            if (Node.Bindings is not null)
            {
                foreach (var Pair in Node.Bindings)
                {
                    var IsStandardNodeState =
                        !DeclaredParams.Contains(Pair.Key) &&
                        (string.Equals(Pair.Key, "visible", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(Pair.Key, "enabled", StringComparison.OrdinalIgnoreCase));
                    if (!IsStandardNodeState)
                    {
                        object? InitRaw;
                        if (ParentSource.TryGetValue(Pair.Value.Path, out InitRaw))
                        {
                            MergedParams[Pair.Key] = Convert.ToString(InitRaw, CultureInfo.InvariantCulture) ?? string.Empty;
                            if (ChildController is not null && ChildControllerMeta is not null)
                            {
                                ApplyControllerPropertyValue(ChildController, ChildControllerMeta, Pair.Key, InitRaw);
                            }
                        }
                    }
                }
            }

            var NestedSlots = new Dictionary<string, UiWidget>(StringComparer.Ordinal);
            if (WidgetSlots is not null)
            {
                foreach (var Pair in WidgetSlots)
                {
                    NestedSlots[Pair.Key] = Pair.Value;
                }
            }
            for (var I = 0; I < Node.Children.Count; I++)
            {
                var ExplicitChild = Node.Children[I];
                var TargetSlot = !string.IsNullOrWhiteSpace(ExplicitChild.Props.SlotName)
                    ? ExplicitChild.Props.SlotName
                    : ExplicitChild.Id;
                if (!string.IsNullOrEmpty(TargetSlot))
                {
                    NestedSlots[TargetSlot] = BuildNode(
                        ExplicitChild,
                        Theme,
                        MergedStyles,
                        ParentSource,
                        Session,
                        WidgetSlots,
                        LegacyParts,
                        CycleGuard,
                        Diagnostics,
                        ParentScope,
                        RecordScopeIds,
                        AllControllers,
                        AllAnimationPlayers);
                }
            }

            var WrappedSource = new UiBindingDataSource(Session.RootSource, MergedParams, ChildController);
            var ChildScope = new DocumentBuildScope();
            var InnerStart = Session.UpdaterCount;
            var InnerRoot = BuildNode(
                ChildDoc.Root,
                Theme,
                MergedStyles,
                WrappedSource,
                Session,
                NestedSlots,
                LegacyParts,
                CycleGuard,
                Diagnostics,
                ChildScope,
                true,
                AllControllers,
                AllAnimationPlayers);
            var InnerCount = Session.UpdaterCount - InnerStart;

            UiAnimationPlayer? ChildAnimPlayer = null;
            if (ChildDoc.Animations.Count > 0 || (ChildControllerMeta is not null && ChildControllerMeta.AnimationSlots.Count > 0))
            {
                ChildAnimPlayer = new UiAnimationPlayer(ChildDoc.Animations, ChildScope.LocalWidgetsById, Diagnostics);
                AllAnimationPlayers.Add(ChildAnimPlayer);
                if (ChildController is not null)
                {
                    ChildController.AnimationPlayer = ChildAnimPlayer;
                }
            }

            if (ChildController is not null && ChildControllerMeta is not null)
            {
                BindDocumentController(
                    ChildDoc,
                    ChildController,
                    ChildControllerMeta,
                    InnerRoot,
                    ChildScope,
                    ChildAnimPlayer,
                    Diagnostics,
                    AllControllers);
                if (RecordScopeIds && !string.IsNullOrWhiteSpace(Node.Id))
                {
                    ParentScope.DirectChildControllersByNodeId[Node.Id] = ChildController;
                }
            }
            ChildAnimPlayer?.StartAutoPlay();

            if (Node.Bindings is not null)
            {
                foreach (var Pair in Node.Bindings)
                {
                    var PropName = Pair.Key;
                    var Binding = Pair.Value;
                    if (!DeclaredParams.Contains(PropName) &&
                        string.Equals(PropName, "visible", StringComparison.OrdinalIgnoreCase))
                    {
                        Session.RegisterBinding(Binding.Path, () =>
                        {
                            object? Raw;
                            bool Vis = true;
                            if (ParentSource.TryGetValue(Binding.Path, out Raw) &&
                                UiValueConverter.TryConvert<bool>(Raw, out Vis))
                            {
                                Container.Visible = Vis;
                            }
                        });
                    }
                    else if (!DeclaredParams.Contains(PropName) &&
                        string.Equals(PropName, "enabled", StringComparison.OrdinalIgnoreCase))
                    {
                        Session.RegisterBinding(Binding.Path, () =>
                        {
                            object? Raw;
                            bool EnabledVal = true;
                            if (ParentSource.TryGetValue(Binding.Path, out Raw) &&
                                UiValueConverter.TryConvert<bool>(Raw, out EnabledVal))
                            {
                                Container.Enabled = EnabledVal;
                            }
                        });
                    }
                    else
                    {
                        Session.RegisterBinding(Binding.Path, () =>
                        {
                            object? Raw;
                            if (ParentSource.TryGetValue(Binding.Path, out Raw))
                            {
                                MergedParams[PropName] = Convert.ToString(Raw, CultureInfo.InvariantCulture) ?? string.Empty;
                                if (ChildController is not null && ChildControllerMeta is not null)
                                {
                                    ApplyControllerPropertyValue(ChildController, ChildControllerMeta, PropName, Raw);
                                }
                                Session.RunUpdaterRange(InnerStart, InnerCount);
                            }
                        });

                        if (Binding.Mode == UiBindingMode.TwoWay &&
                            ChildController is not null && ChildControllerMeta is not null)
                        {
                            UiCustomWidgetProperty? BoundProp = FindMatchingProperty(ChildControllerMeta.Properties, PropName);
                            if (BoundProp is not null)
                            {
                                Session.SubscribeChanged(ChildController, ChangedName =>
                                {
                                    if (string.Equals(ChangedName, BoundProp.Property.Name, StringComparison.OrdinalIgnoreCase) ||
                                        string.Equals(ChangedName, BoundProp.Name, StringComparison.OrdinalIgnoreCase))
                                    {
                                        ParentSource.TrySetValue(Binding.Path, BoundProp.Property.GetValue(ChildController));
                                    }
                                });
                            }
                        }
                    }
                }
            }

            Container.AddChild(InnerRoot);
            return Container;
        }
        finally
        {
            CycleGuard.Remove(ComponentUri);
        }
    }

    private UiWidget InstantiateIf(
        UiWidgetNode Node,
        UiThemeTokens Theme,
        StyleCatalog Styles,
        IUiBindingDataSource DataSource,
        UiBindingSession Session,
        IReadOnlyDictionary<string, UiWidget>? WidgetSlots,
        IReadOnlyDictionary<string, IUiLayoutPart>? LegacyParts,
        HashSet<string> CycleGuard,
        List<UiInstantiationDiagnostic> Diagnostics,
        DocumentBuildScope Scope,
        bool RecordScopeIds,
        List<UiControllerBase> AllControllers,
        List<UiAnimationPlayer> AllAnimationPlayers)
    {
        var Wrapper = new OverlayWidget
        {
            Id = Node.Id,
            Slot = Node.Slot.ToRuntimeSlot(),
            Visible = Node.Visible,
            Enabled = Node.Enabled,
        };
        AttachBehaviors(Wrapper, Node, Diagnostics);
        if (RecordScopeIds && !string.IsNullOrWhiteSpace(Node.Id))
        {
            Scope.LocalWidgetsById[Node.Id] = Wrapper;
        }
        for (var I = 0; I < Node.Children.Count; I++)
        {
            Wrapper.AddChild(BuildNode(
                Node.Children[I],
                Theme,
                Styles,
                DataSource,
                Session,
                WidgetSlots,
                LegacyParts,
                CycleGuard,
                Diagnostics,
                Scope,
                RecordScopeIds,
                AllControllers,
                AllAnimationPlayers));
        }

        var CondPath = Node.Props.ConditionPath;
        if (!string.IsNullOrWhiteSpace(CondPath))
        {
            void UpdateVisibility()
            {
                object? Raw;
                var Found = DataSource.TryGetValue(CondPath, out Raw);
                Wrapper.Visible = Found && EvaluateTruthy(Raw);
            }
            Session.RegisterBinding(CondPath, UpdateVisibility);
            UpdateVisibility();
        }
        return Wrapper;
    }

    private UiWidget InstantiateRepeat(
        UiWidgetNode Node,
        UiThemeTokens Theme,
        StyleCatalog Styles,
        IUiBindingDataSource DataSource,
        UiBindingSession Session,
        IReadOnlyDictionary<string, UiWidget>? WidgetSlots,
        IReadOnlyDictionary<string, IUiLayoutPart>? LegacyParts,
        HashSet<string> CycleGuard,
        List<UiInstantiationDiagnostic> Diagnostics,
        DocumentBuildScope Scope,
        bool RecordScopeIds,
        List<UiControllerBase> AllControllers,
        List<UiAnimationPlayer> AllAnimationPlayers)
    {
        var HostStack = new VerticalStackWidget
        {
            Id = Node.Id,
            Slot = Node.Slot.ToRuntimeSlot(),
            Gap = Node.Props.Gap ?? 4.0f,
            Padding = Node.Props.Padding ?? UiThickness.Zero,
            Visible = Node.Visible,
            Enabled = Node.Enabled,
        };
        AttachBehaviors(HostStack, Node, Diagnostics);
        if (RecordScopeIds && !string.IsNullOrWhiteSpace(Node.Id))
        {
            Scope.LocalWidgetsById[Node.Id] = HostStack;
        }

        var ItemsPath = Node.Props.ItemsPath;
        if (string.IsNullOrWhiteSpace(ItemsPath) || Node.Children.Count == 0)
        {
            return HostStack;
        }

        void RebuildItems()
        {
            HostStack.ClearChildren();
            object? RawItems;
            if (!DataSource.TryGetValue(ItemsPath, out RawItems) || RawItems is null)
            {
                return;
            }
            IEnumerable? Sequence = RawItems as JsonArray;
            if (Sequence is null && RawItems is IEnumerable && RawItems is not string)
            {
                Sequence = (IEnumerable)RawItems;
            }
            if (Sequence is null)
            {
                return;
            }
            var ActiveTheme = HostStack.Host?.Theme ?? Theme;
            var ActiveStyles = ReferenceEquals(ActiveTheme, Theme)
                ? Styles
                : Styles.ResolveForTheme(ActiveTheme);
            var Index = 0;
            foreach (var Item in Sequence)
            {
                var ItemSource = new UiItemDataSource(DataSource, Item, Index);
                for (var C = 0; C < Node.Children.Count; C++)
                {
                    var Child = BuildNode(
                        Node.Children[C],
                        ActiveTheme,
                        ActiveStyles,
                        ItemSource,
                        Session,
                        WidgetSlots,
                        LegacyParts,
                        CycleGuard,
                        Diagnostics,
                        Scope,
                        false,
                        AllControllers,
                        AllAnimationPlayers);
                    if (!string.IsNullOrEmpty(Child.Id))
                    {
                        Child.Id = Child.Id + "-" + Index;
                    }
                    HostStack.AddChild(Child);
                }
                Index++;
            }
        }

        Session.RegisterBinding(ItemsPath, RebuildItems);
        RebuildItems();
        return HostStack;
    }

    private UiWidget InstantiateListView(
        UiWidgetNode Node,
        UiThemeTokens Theme,
        StyleCatalog Styles,
        IUiBindingDataSource DataSource,
        UiBindingSession Session,
        IReadOnlyDictionary<string, UiWidget>? WidgetSlots,
        IReadOnlyDictionary<string, IUiLayoutPart>? LegacyParts,
        HashSet<string> CycleGuard,
        List<UiInstantiationDiagnostic> Diagnostics,
        DocumentBuildScope Scope,
        bool RecordScopeIds,
        List<UiControllerBase> AllControllers,
        List<UiAnimationPlayer> AllAnimationPlayers)
    {
        var ListWidget = new ListViewWidget
        {
            ItemHeight = Node.Props.ItemHeight ?? 32.0f,
            Gap = Node.Props.Gap ?? 2.0f,
            Padding = Node.Props.Padding ?? UiThickness.All(4.0f),
        };
        ConfigureBaseProperties(ListWidget, Node, Theme, Styles, Diagnostics);
        BindWidgetProperties(ListWidget, Node, DataSource, Session);
        AttachBehaviors(ListWidget, Node, Diagnostics);
        if (RecordScopeIds && !string.IsNullOrWhiteSpace(Node.Id))
        {
            Scope.LocalWidgetsById[Node.Id] = ListWidget;
        }

        if (Node.Children.Count > 0)
        {
            var TemplateNode = Node.Children[0];
            ListWidget.ItemFactory = (Index, Item) =>
            {
                var ActiveTheme = ListWidget.Host?.Theme ?? Theme;
                var ActiveStyles = ReferenceEquals(ActiveTheme, Theme)
                    ? Styles
                    : Styles.ResolveForTheme(ActiveTheme);
                var ItemSource = new UiItemDataSource(DataSource, Item, Index);
                using var RowSession = new UiBindingSession(null, ItemSource);
                var RowWidget = BuildNode(
                    TemplateNode,
                    ActiveTheme,
                    ActiveStyles,
                    ItemSource,
                    RowSession,
                    WidgetSlots,
                    LegacyParts,
                    CycleGuard,
                    Diagnostics,
                    Scope,
                    false,
                    AllControllers,
                    AllAnimationPlayers);
                RowSession.RefreshAll();
                if (!string.IsNullOrEmpty(RowWidget.Id))
                {
                    RowWidget.Id = RowWidget.Id + "-" + Index;
                }
                return RowWidget;
            };
        }

        var ItemsPath = Node.Props.ItemsPath;
        if (string.IsNullOrWhiteSpace(ItemsPath) &&
            Node.Bindings is not null &&
            Node.Bindings.TryGetValue("items", out var ItemsBinding))
        {
            ItemsPath = ItemsBinding.Path;
        }
        if (!string.IsNullOrWhiteSpace(ItemsPath))
        {
            void UpdateListItems()
            {
                object? RawItems;
                if (!DataSource.TryGetValue(ItemsPath, out RawItems) || RawItems is null)
                {
                    ListWidget.Items = Array.Empty<object?>();
                    return;
                }
                var Arr = RawItems as JsonArray;
                if (Arr is not null)
                {
                    var ItemsCopy = new object?[Arr.Count];
                    for (var Index = 0; Index < Arr.Count; Index++)
                    {
                        ItemsCopy[Index] = Arr[Index];
                    }
                    ListWidget.Items = ItemsCopy;
                    return;
                }
                var TypedList = RawItems as IReadOnlyList<object?>;
                if (TypedList is not null)
                {
                    ListWidget.Items = TypedList;
                    return;
                }
                var EnumItems = RawItems as IEnumerable;
                if (EnumItems is not null && RawItems is not string)
                {
                    var Buffer = new List<object?>();
                    foreach (var Entry in EnumItems)
                    {
                        Buffer.Add(Entry);
                    }
                    ListWidget.Items = Buffer;
                    return;
                }
                ListWidget.Items = Array.Empty<object?>();
            }

            Session.RegisterBinding(ItemsPath, UpdateListItems);
            UpdateListItems();
        }
        return ListWidget;
    }

    private static UiWidget CreateConcreteWidget(UiWidgetNode Node, List<UiInstantiationDiagnostic> Diagnostics)
    {
        switch (Node.Type)
        {
            case "Canvas":
            {
                var Widget = new CanvasWidget();
                if (Node.Props.Padding.HasValue)
                {
                    Widget.Padding = Node.Props.Padding.Value;
                }
                return Widget;
            }
            case "HorizontalStack":
            {
                return new HorizontalStackWidget
                {
                    Gap = Node.Props.Gap ?? 0.0f,
                    Padding = Node.Props.Padding ?? UiThickness.Zero,
                };
            }
            case "VerticalStack":
            {
                return new VerticalStackWidget
                {
                    Gap = Node.Props.Gap ?? 0.0f,
                    Padding = Node.Props.Padding ?? UiThickness.Zero,
                };
            }
            case "WrapStack":
            {
                return new WrapStackWidget
                {
                    Gap = Node.Props.Gap ?? 4.0f,
                    RowGap = Node.Props.Gap ?? 4.0f,
                    Padding = Node.Props.Padding ?? UiThickness.Zero,
                };
            }
            case "UniformGrid":
            {
                return new UniformGridWidget
                {
                    Columns = Math.Max(1, Node.Props.Columns ?? 4),
                    Gap = Node.Props.Gap ?? 4.0f,
                    Padding = Node.Props.Padding ?? UiThickness.Zero,
                };
            }
            case "Overlay":
            {
                return new OverlayWidget
                {
                    Padding = Node.Props.Padding ?? UiThickness.Zero,
                };
            }
            case "ScrollView":
            {
                return new ScrollViewWidget
                {
                    AllowVertical = Node.Props.AllowVertical ?? true,
                    AllowHorizontal = Node.Props.AllowHorizontal ?? false,
                };
            }
            case "SplitPanel":
            {
                return new SplitPanelWidget
                {
                    Vertical = string.Equals(Node.Props.Orientation, "vertical", StringComparison.OrdinalIgnoreCase),
                    SplitRatio = Node.Props.SplitRatio ?? 0.5f,
                    MinFirstSize = Node.Props.MinFirstSize ?? 80.0f,
                    MinSecondSize = Node.Props.MinSecondSize ?? 80.0f,
                    Padding = Node.Props.Padding ?? UiThickness.Zero,
                };
            }
            case "Panel":
            {
                return new PanelWidget();
            }
            case "Text":
            {
                return new TextWidget
                {
                    Text = Node.Props.Text ?? string.Empty,
                };
            }
            case "Image":
            {
                return new ImageWidget
                {
                    ImageAsset = Node.Props.ImageAsset ?? string.Empty,
                    NineSliceMargins = Node.Props.NineSliceMargins,
                    PreserveAspect = Node.Props.PreserveAspect ?? true,
                };
            }
            case "Button":
            {
                return new ButtonWidget
                {
                    Text = Node.Props.Text ?? string.Empty,
                    ImageAsset = Node.Props.ImageAsset ?? string.Empty,
                };
            }
            case "TextInput":
            {
                return new TextInputWidget
                {
                    Value = Node.Props.Text ?? string.Empty,
                    Placeholder = Node.Props.Placeholder ?? string.Empty,
                };
            }
            case "NumberInput":
            {
                var Widget = new NumberInputWidget();
                if (Node.Props.Min.HasValue)
                {
                    Widget.Min = Node.Props.Min.Value;
                }
                if (Node.Props.Max.HasValue)
                {
                    Widget.Max = Node.Props.Max.Value;
                }
                if (Node.Props.Step.HasValue)
                {
                    Widget.Step = Node.Props.Step.Value;
                }
                if (Node.Props.Value.HasValue)
                {
                    Widget.NumberValue = Node.Props.Value.Value;
                }
                return Widget;
            }
            case "CheckBox":
            {
                return new CheckBoxWidget
                {
                    Label = Node.Props.Text ?? string.Empty,
                    Checked = Node.Props.Checked ?? false,
                };
            }
            case "Select":
            {
                var Widget = new SelectWidget
                {
                    Placeholder = Node.Props.Placeholder ?? "Select...",
                    SelectedValue = Node.Props.Text ?? string.Empty,
                };
                if (Node.Props.Options is not null)
                {
                    Widget.SetOptions(Node.Props.Options);
                }
                return Widget;
            }
            case "Slider":
            {
                var Widget = new SliderWidget
                {
                    Min = Node.Props.Min ?? 0.0,
                    Max = Node.Props.Max ?? 1.0,
                    Step = Node.Props.Step ?? 0.01,
                    ShowValueText = Node.Props.ShowValueText ?? true,
                };
                if (Node.Props.Value.HasValue)
                {
                    Widget.Value = Node.Props.Value.Value;
                }
                return Widget;
            }
            case "ProgressBar":
            {
                return new ProgressBarWidget
                {
                    Min = Node.Props.Min ?? 0.0,
                    Max = Node.Props.Max ?? 1.0,
                    Value = Node.Props.Value ?? 0.0,
                    ShowPercentage = Node.Props.ShowPercentage ?? false,
                };
            }
            case "ColorPicker":
            {
                var Widget = new ColorPickerWidget
                {
                    AllowAlpha = Node.Props.AllowAlpha ?? true,
                };
                if (!string.IsNullOrWhiteSpace(Node.Props.Text))
                {
                    Widget.Color = UiColor.Parse(Node.Props.Text, Widget.Color);
                }
                return Widget;
            }
            case "TreeView":
            {
                return new TreeViewWidget();
            }
            case "Slot":
            {
                return new SlotWidget
                {
                    SlotName = Node.Props.SlotName ?? Node.Id,
                };
            }
            case "CustomWidget":
            {
                var TypeId = Node.Props.CustomWidgetType ?? string.Empty;
                UiWidget? Custom;
                var Created = UiCustomWidgetRegistry.TryCreate(TypeId, out Custom);
                if (Created && Custom is not null)
                {
                    ApplyCustomWidgetOverrides(Custom, TypeId, Node.Props.ParameterOverrides);
                    return Custom;
                }
                Diagnostics.Add(new UiInstantiationDiagnostic(
                    "SEUI_CUSTOM_WIDGET_MISSING",
                    "warning",
                    Node.Id,
                    $"CustomWidget type '{TypeId}' is not registered"));
                return new PanelWidget();
            }
            default:
            {
                return new PanelWidget();
            }
        }
    }

    private static void ConfigureBaseProperties(
        UiWidget Widget,
        UiWidgetNode Node,
        UiThemeTokens Theme,
        StyleCatalog Styles,
        List<UiInstantiationDiagnostic> Diagnostics)
    {
        Widget.Id = Node.Id;
        Widget.SemanticId = !string.IsNullOrWhiteSpace(Node.Name) ? Node.Name : Node.Id;
        Widget.Visible = Node.Visible;
        Widget.Enabled = Node.Enabled;
        Widget.Tooltip = Node.Tooltip ?? string.Empty;
        Widget.Slot = Node.Slot.ToRuntimeSlot();
        if (Widget is ScrollViewWidget or ListViewWidget)
        {
            Widget.Slot = Widget.Slot with
            {
                ClipContent = true,
            };
        }

        if (!string.IsNullOrWhiteSpace(Node.StyleId))
        {
            UiInteractiveStyle? ResolvedStyle;
            if (Styles.Resolved.TryGetValue(Node.StyleId, out ResolvedStyle))
            {
                UiStylePresetData? RawPreset;
                if (Styles.Presets.TryGetValue(Node.StyleId, out RawPreset) && RawPreset is not null)
                {
                    Widget.SetBoundStyle(Node.StyleId, RawPreset, ResolvedStyle, Theme);
                }
                else
                {
                    Widget.Style = ResolvedStyle;
                }
            }
            else
            {
                Diagnostics.Add(new UiInstantiationDiagnostic(
                    "SEUI_STYLE_MISSING",
                    "warning",
                    Node.Id,
                    $"StyleId '{Node.StyleId}' was not found in referenced .suistyle assets"));
            }
        }
        if (Node.LocalStyle is not null)
        {
            Widget.SetBoundLocalStyle(Node.LocalStyle, Node.LocalStyle.ToOverrides(Theme), Theme);
        }
    }

    private static void BindWidgetProperties(
        UiWidget Widget,
        UiWidgetNode Node,
        IUiBindingDataSource DataSource,
        UiBindingSession Session)
    {
        if (Node.Bindings is not null && Node.Bindings.Count > 0)
        {
            foreach (var Pair in Node.Bindings)
            {
                var PropName = Pair.Key;
                var Binding = Pair.Value;

                if (string.Equals(PropName, "visible", StringComparison.OrdinalIgnoreCase))
                {
                    Session.RegisterBinding(Binding.Path, () =>
                    {
                        object? Raw;
                        if (DataSource.TryGetValue(Binding.Path, out Raw))
                        {
                            Widget.Visible = EvaluateTruthy(Raw);
                        }
                    });
                    continue;
                }
                if (string.Equals(PropName, "enabled", StringComparison.OrdinalIgnoreCase))
                {
                    Session.RegisterBinding(Binding.Path, () =>
                    {
                        object? Raw;
                        if (DataSource.TryGetValue(Binding.Path, out Raw))
                        {
                            Widget.Enabled = EvaluateTruthy(Raw);
                        }
                    });
                    continue;
                }
                if (string.Equals(Node.Type, "CustomWidget", StringComparison.Ordinal) &&
                    TryBindCustomWidgetProperty(Widget, Node, PropName, Binding, DataSource, Session))
                {
                    continue;
                }

                if (string.Equals(PropName, "text", StringComparison.OrdinalIgnoreCase))
                {
                    Session.RegisterBinding(Binding.Path, () =>
                    {
                        object? Raw;
                        if (!DataSource.TryGetValue(Binding.Path, out Raw))
                        {
                            return;
                        }
                        var Str = Convert.ToString(Raw, CultureInfo.InvariantCulture) ?? string.Empty;
                        var TextW = Widget as TextWidget;
                        if (TextW is not null)
                        {
                            TextW.Text = Str;
                            return;
                        }
                        var BtnW = Widget as ButtonWidget;
                        if (BtnW is not null)
                        {
                            BtnW.Text = Str;
                            return;
                        }
                        var CheckW = Widget as CheckBoxWidget;
                        if (CheckW is not null)
                        {
                            CheckW.Label = Str;
                            return;
                        }
                        var InputW = Widget as TextInputWidget;
                        if (InputW is not null)
                        {
                            InputW.Value = Str;
                        }
                    });
                    var TwoWayInput = Widget as TextInputWidget;
                    if (Binding.Mode == UiBindingMode.TwoWay && TwoWayInput is not null)
                    {
                        TwoWayInput.TextCommitted += NextText => DataSource.TrySetValue(Binding.Path, NextText);
                    }
                }
                else if (string.Equals(PropName, "value", StringComparison.OrdinalIgnoreCase))
                {
                    Session.RegisterBinding(Binding.Path, () =>
                    {
                        object? Raw;
                        if (!DataSource.TryGetValue(Binding.Path, out Raw))
                        {
                            return;
                        }
                        var NumW = Widget as NumberInputWidget;
                        if (NumW is not null)
                        {
                            double NumVal;
                            if (UiValueConverter.TryConvert<double>(Raw, out NumVal))
                            {
                                NumW.NumberValue = NumVal;
                            }
                            return;
                        }
                        var SliderW = Widget as SliderWidget;
                        if (SliderW is not null)
                        {
                            double SliderVal;
                            if (UiValueConverter.TryConvert<double>(Raw, out SliderVal))
                            {
                                SliderW.Value = SliderVal;
                            }
                            return;
                        }
                        var ProgW = Widget as ProgressBarWidget;
                        if (ProgW is not null)
                        {
                            double ProgVal;
                            if (UiValueConverter.TryConvert<double>(Raw, out ProgVal))
                            {
                                ProgW.Value = ProgVal;
                            }
                            return;
                        }
                        var InputW = Widget as TextInputWidget;
                        if (InputW is not null)
                        {
                            InputW.Value = Convert.ToString(Raw, CultureInfo.InvariantCulture) ?? string.Empty;
                            return;
                        }
                        var TextW = Widget as TextWidget;
                        if (TextW is not null)
                        {
                            TextW.Text = Convert.ToString(Raw, CultureInfo.InvariantCulture) ?? string.Empty;
                            return;
                        }
                        var SelectW = Widget as SelectWidget;
                        if (SelectW is not null)
                        {
                            SelectW.SelectedValue = Convert.ToString(Raw, CultureInfo.InvariantCulture) ?? string.Empty;
                            return;
                        }
                        var ColorW = Widget as ColorPickerWidget;
                        if (ColorW is not null)
                        {
                            UiColor ColorVal;
                            if (UiValueConverter.TryConvert<UiColor>(Raw, out ColorVal))
                            {
                                ColorW.Color = ColorVal;
                            }
                        }
                    });

                    if (Binding.Mode == UiBindingMode.TwoWay)
                    {
                        var TwoWayNum = Widget as NumberInputWidget;
                        var TwoWayInput = Widget as TextInputWidget;
                        var TwoWaySlider = Widget as SliderWidget;
                        var TwoWaySelect = Widget as SelectWidget;
                        var TwoWayColor = Widget as ColorPickerWidget;
                        if (TwoWayNum is not null)
                        {
                            TwoWayNum.NumberCommitted += Val => DataSource.TrySetValue(Binding.Path, Val);
                        }
                        else if (TwoWayInput is not null)
                        {
                            TwoWayInput.TextCommitted += Val => DataSource.TrySetValue(Binding.Path, Val);
                        }
                        else if (TwoWaySlider is not null)
                        {
                            TwoWaySlider.ValueChanged += Val => DataSource.TrySetValue(Binding.Path, Val);
                        }
                        else if (TwoWaySelect is not null)
                        {
                            TwoWaySelect.SelectionChanged += Val => DataSource.TrySetValue(Binding.Path, Val);
                        }
                        else if (TwoWayColor is not null)
                        {
                            TwoWayColor.ColorCommitted += Val => DataSource.TrySetValue(Binding.Path, Val);
                        }
                    }
                }
                else if (string.Equals(PropName, "checked", StringComparison.OrdinalIgnoreCase) &&
                    Widget is CheckBoxWidget)
                {
                    var CheckW = (CheckBoxWidget)Widget;
                    Session.RegisterBinding(Binding.Path, () =>
                    {
                        object? Raw;
                        bool CheckedVal = false;
                        if (DataSource.TryGetValue(Binding.Path, out Raw) &&
                            UiValueConverter.TryConvert<bool>(Raw, out CheckedVal))
                        {
                            CheckW.Checked = CheckedVal;
                        }
                    });
                    if (Binding.Mode == UiBindingMode.TwoWay)
                    {
                        CheckW.CheckedChanged += Val => DataSource.TrySetValue(Binding.Path, Val);
                    }
                }
            }
        }

        if (Node.Command is not null && !string.IsNullOrWhiteSpace(Node.Command.Name))
        {
            var Cmd = Node.Command;
            Widget.ActionName = Cmd.Name;
            Session.RegisterUpdater(() =>
            {
                if (Node.Enabled && !Widget.BindingsHave("enabled", Node))
                {
                    var HasTarget = DataSource.CanInvokeCommand(Cmd.Name);
                    if (!HasTarget)
                    {
                        var RootDs = Session.RootSource as UiBindingDataSource;
                        if (RootDs is not null)
                        {
                            HasTarget = RootDs.CanInvokeCommand(Cmd.Name);
                        }
                    }
                    if (HasTarget)
                    {
                        Widget.Enabled = true;
                    }
                }
            });

            void DispatchCommand(object? Param)
            {
                var InvokedLocal = DataSource.TryInvokeCommand(Cmd.Name, Param);
                if (!InvokedLocal)
                {
                    var ParamStr = Param is null ? Cmd.Parameter : Convert.ToString(Param, CultureInfo.InvariantCulture);
                    Session.RaiseCommand(Cmd.Name, ParamStr);
                }
                else
                {
                    Session.FlushDirty();
                }
            }

            var Btn = Widget as ButtonWidget;
            var Cb = Widget as CheckBoxWidget;
            var CmdWidget = Widget as IUiCommandWidget;
            if (Btn is not null)
            {
                Btn.Clicked += () => DispatchCommand(Cmd.Parameter);
            }
            else if (Cb is not null)
            {
                Cb.CheckedChanged += _ => DispatchCommand(Cmd.Parameter);
            }
            else if (CmdWidget is not null)
            {
                CmdWidget.CommandTriggered += Param => DispatchCommand(Param);
            }
        }
    }

    private static void BindDocumentController(
        UiDocumentAsset Doc,
        UiControllerBase Controller,
        UiControllerMetadata Meta,
        UiWidget DocRootWidget,
        DocumentBuildScope Scope,
        UiAnimationPlayer? AnimationPlayer,
        List<UiInstantiationDiagnostic> Diagnostics,
        List<UiControllerBase> AllControllers)
    {
        Controller.Root = DocRootWidget;

        for (var Index = 0; Index < Meta.WidgetSlots.Count; Index++)
        {
            var Slot = Meta.WidgetSlots[Index];
            UiWidget? BoundWidget = null;
            if (!Scope.LocalWidgetsById.TryGetValue(Slot.WidgetId, out BoundWidget) || BoundWidget is null)
            {
                if (!Slot.Optional)
                {
                    Diagnostics.Add(new UiInstantiationDiagnostic(
                        "SEUI_BIND_WIDGET_MISSING",
                        "error",
                        Doc.Root.Id,
                        $"UiController '{Meta.TypeId}' slot '{Slot.MemberName}' requires widget '#{Slot.WidgetId}' in the local .sui document."));
                }
                continue;
            }
            if (!Slot.ExpectedWidgetType.IsInstanceOfType(BoundWidget))
            {
                Diagnostics.Add(new UiInstantiationDiagnostic(
                    "SEUI_BIND_WIDGET_TYPE",
                    "error",
                    BoundWidget.Id,
                    $"UiController '{Meta.TypeId}' slot '{Slot.MemberName}' expects {Slot.ExpectedWidgetType.Name}, but '#{Slot.WidgetId}' is {BoundWidget.GetType().Name}."));
                continue;
            }
            Slot.Assign(Controller, BoundWidget);
        }

        for (var Index = 0; Index < Meta.ControllerSlots.Count; Index++)
        {
            var CtrlSlot = Meta.ControllerSlots[Index];
            UiControllerBase? BoundChild = null;
            if (!Scope.DirectChildControllersByNodeId.TryGetValue(CtrlSlot.NodeId, out BoundChild) || BoundChild is null)
            {
                if (!CtrlSlot.Optional)
                {
                    Diagnostics.Add(new UiInstantiationDiagnostic(
                        "SEUI_BIND_CONTROLLER_MISSING",
                        "error",
                        Doc.Root.Id,
                        $"UiController '{Meta.TypeId}' slot '{CtrlSlot.MemberName}' requires child WidgetUse '#{CtrlSlot.NodeId}' with a registered controller."));
                }
                continue;
            }
            if (!CtrlSlot.ExpectedControllerType.IsInstanceOfType(BoundChild))
            {
                Diagnostics.Add(new UiInstantiationDiagnostic(
                    "SEUI_BIND_CONTROLLER_TYPE",
                    "error",
                    CtrlSlot.NodeId,
                    $"UiController '{Meta.TypeId}' slot '{CtrlSlot.MemberName}' expects {CtrlSlot.ExpectedControllerType.Name}, but child '#{CtrlSlot.NodeId}' has {BoundChild.GetType().Name}."));
                continue;
            }
            CtrlSlot.Assign(Controller, BoundChild);
        }

        for (var Index = 0; Index < Meta.AnimationSlots.Count; Index++)
        {
            var AnimSlot = Meta.AnimationSlots[Index];
            UiAnimationHandle? Handle = null;
            if (AnimationPlayer is null || !AnimationPlayer.TryGetHandle(AnimSlot.ClipName, out Handle) || Handle is null)
            {
                if (!AnimSlot.Optional)
                {
                    Diagnostics.Add(new UiInstantiationDiagnostic(
                        "SEUI_BIND_ANIMATION_MISSING",
                        "error",
                        Doc.Root.Id,
                        $"UiController '{Meta.TypeId}' slot '{AnimSlot.MemberName}' requires animation clip '{AnimSlot.ClipName}' in the .sui document."));
                }
                continue;
            }
            AnimSlot.Assign(Controller, Handle);
        }

        AllControllers.Add(Controller);
    }

    private static void AttachBehaviors(
        UiWidget Widget,
        UiWidgetNode Node,
        List<UiInstantiationDiagnostic> Diagnostics)
    {
        if (Node.Behaviors.Count == 0)
        {
            return;
        }
        for (var Index = 0; Index < Node.Behaviors.Count; Index++)
        {
            var Attachment = Node.Behaviors[Index];
            UiBehaviorBase? Behavior = null;
            UiBehaviorMetadata? Meta = null;
            if (!UiBehaviorRegistry.TryCreate(Attachment.TypeId, out Behavior, out Meta) ||
                Behavior is null || Meta is null)
            {
                Diagnostics.Add(new UiInstantiationDiagnostic(
                    "SEUI_BEHAVIOR_MISSING",
                    "warning",
                    Node.Id,
                    $"UiBehavior '{Attachment.TypeId}' on widget '#{Node.Id}' is not registered."));
                continue;
            }
            UiCustomWidgetRegistry.ApplyPropertyOverrides(Behavior, Meta.Properties, Attachment.Properties);
            Widget.AddBehavior(Behavior);
        }
    }

    private static UiCustomWidgetProperty? FindMatchingProperty(
        IReadOnlyList<UiCustomWidgetProperty> Properties,
        string PropertyName)
    {
        for (var Index = 0; Index < Properties.Count; Index++)
        {
            if (string.Equals(Properties[Index].Name, PropertyName, StringComparison.OrdinalIgnoreCase))
            {
                return Properties[Index];
            }
        }
        return null;
    }

    private static void ApplyControllerPropertyValue(
        UiControllerBase Controller,
        UiControllerMetadata Meta,
        string PropertyName,
        object? Value)
    {
        var Generated = Controller as IUiGeneratedController;
        if (Generated is not null && Generated.TrySetUiProperty(PropertyName, Value))
        {
            return;
        }
        var Match = FindMatchingProperty(Meta.Properties, PropertyName);
        if (Match is null || !Match.CanWrite)
        {
            return;
        }
        object? Converted = null;
        if (UiValueConverter.TryConvertObject(Value, Match.Property.PropertyType, out Converted))
        {
            Match.Property.SetValue(Controller, Converted);
        }
    }

    private static void ApplyCustomWidgetOverrides(
        UiWidget Custom,
        string TypeId,
        IReadOnlyDictionary<string, string>? Overrides)
    {
        if (Overrides is null || Overrides.Count == 0)
        {
            return;
        }
        UiCustomWidgetMetadata? Meta;
        if (!UiCustomWidgetRegistry.TryGetMetadata(TypeId, out Meta) || Meta is null)
        {
            return;
        }
        UiCustomWidgetRegistry.ApplyPropertyOverrides(Custom, Meta.Properties, Overrides);
    }

    private static bool TryBindCustomWidgetProperty(
        UiWidget Widget,
        UiWidgetNode Node,
        string PropName,
        UiPropertyBindingData Binding,
        IUiBindingDataSource DataSource,
        UiBindingSession Session)
    {
        var TypeId = Node.Props.CustomWidgetType ?? string.Empty;
        UiCustomWidgetMetadata? Meta;
        if (!UiCustomWidgetRegistry.TryGetMetadata(TypeId, out Meta) || Meta is null)
        {
            return false;
        }
        UiCustomWidgetProperty? Match = null;
        for (var Index = 0; Index < Meta.Properties.Count; Index++)
        {
            var Candidate = Meta.Properties[Index];
            if (Candidate.CanWrite && string.Equals(Candidate.Name, PropName, StringComparison.OrdinalIgnoreCase))
            {
                Match = Candidate;
                break;
            }
        }
        if (Match is null)
        {
            return false;
        }

        Session.RegisterBinding(Binding.Path, () =>
        {
            object? Raw;
            if (!DataSource.TryGetValue(Binding.Path, out Raw))
            {
                return;
            }
            object? Typed;
            if (UiValueConverter.TryConvertObject(Raw, Match.Property.PropertyType, out Typed))
            {
                Match.Property.SetValue(Widget, Typed);
                Widget.InvalidateLayout();
                Widget.InvalidatePaint();
            }
        });

        if (Binding.Mode == UiBindingMode.TwoWay)
        {
            var NotifyCustom = Widget as INotifyUiChanged;
            if (NotifyCustom is not null)
            {
                NotifyCustom.PropertyChanged += ChangedName =>
                {
                    if (string.Equals(ChangedName, Match.Property.Name, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(ChangedName, Match.Name, StringComparison.OrdinalIgnoreCase))
                    {
                        DataSource.TrySetValue(Binding.Path, Match.Property.GetValue(Widget));
                    }
                };
            }
        }
        return true;
    }

    private UiThemeTokens LoadTheme(string? ThemeId, List<UiInstantiationDiagnostic> Diagnostics)
    {
        if (string.IsNullOrWhiteSpace(ThemeId))
        {
            return UiThemeTokens.DefaultDark;
        }
        var Overridden = ThemeOverride?.Invoke(ThemeId);
        if (Overridden is not null)
        {
            return Overridden.ToThemeTokens();
        }
        var Descriptor = Assets.Find(ThemeId);
        var PathValue = Descriptor is null ? null : Assets.ResolvePath(Descriptor);
        if (Descriptor is null || PathValue is null || !File.Exists(PathValue))
        {
            Diagnostics.Add(new UiInstantiationDiagnostic(
                "SEUI_THEME_MISSING", "warning", "root", $"Theme asset '{ThemeId}' was not found; using DefaultDark"));
            return UiThemeTokens.DefaultDark;
        }
        try
        {
            return UiThemeAsset.Load(PathValue).ToThemeTokens();
        }
        catch (Exception Error)
        {
            Diagnostics.Add(new UiInstantiationDiagnostic(
                "SEUI_THEME_INVALID", "error", "root", Error.Message));
            return UiThemeTokens.DefaultDark;
        }
    }

    private StyleCatalog LoadStyles(
        IReadOnlyList<string> StyleIds,
        UiThemeTokens Theme,
        List<UiInstantiationDiagnostic> Diagnostics)
    {
        var Merged = new StyleCatalog();
        for (var I = 0; I < StyleIds.Count; I++)
        {
            var StyleUri = StyleIds[I];
            UiStyleAsset? Asset = StyleOverride?.Invoke(StyleUri);
            if (Asset is null)
            {
                var Descriptor = Assets.Find(StyleUri);
                var PathValue = Descriptor is null ? null : Assets.ResolvePath(Descriptor);
                if (Descriptor is null || PathValue is null || !File.Exists(PathValue))
                {
                    Diagnostics.Add(new UiInstantiationDiagnostic(
                        "SEUI_STYLE_ASSET_MISSING", "warning", "root", $"Style asset '{StyleUri}' was not found"));
                    continue;
                }
                try
                {
                    Asset = UiStyleAsset.Load(PathValue);
                }
                catch (Exception Error)
                {
                    Diagnostics.Add(new UiInstantiationDiagnostic(
                        "SEUI_STYLE_ASSET_INVALID", "error", "root", Error.Message));
                    continue;
                }
            }
            foreach (var Pair in Asset.Styles)
            {
                Merged.Presets[Pair.Key] = Pair.Value;
                Merged.Resolved[Pair.Key] = UiStyleAsset.ToInteractiveStyle(Pair.Key, Pair.Value, Theme);
            }
        }
        return Merged;
    }

    private UiDocumentAsset? LoadDocument(string AssetId)
    {
        var Overridden = DocumentOverride?.Invoke(AssetId);
        if (Overridden is not null)
        {
            return Overridden;
        }
        var Descriptor = Assets.Find(AssetId);
        var PathValue = Descriptor is null ? null : Assets.ResolvePath(Descriptor);
        if (Descriptor is null || PathValue is null || !File.Exists(PathValue))
        {
            return null;
        }
        return UiDocumentAsset.Load(PathValue);
    }

    private static Dictionary<string, string> BuildParameterDefaults(UiDocumentAsset Doc)
    {
        var Map = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var I = 0; I < Doc.Parameters.Count; I++)
        {
            var P = Doc.Parameters[I];
            if (P.DefaultValue is not null)
            {
                var DefaultVal = P.DefaultValue as JsonValue;
                string? StrVal = null;
                if (DefaultVal is not null && DefaultVal.TryGetValue<string>(out StrVal) && StrVal is not null)
                {
                    Map[P.Name] = StrVal;
                }
                else
                {
                    Map[P.Name] = P.DefaultValue.ToJsonString().Trim('"');
                }
            }
        }
        return Map;
    }

    private static bool EvaluateTruthy(object? Value)
    {
        if (Value is null)
        {
            return false;
        }
        if (Value is bool)
        {
            return (bool)Value;
        }
        if (Value is int)
        {
            return (int)Value != 0;
        }
        if (Value is long)
        {
            return (long)Value != 0;
        }
        if (Value is double)
        {
            return Math.Abs((double)Value) > 1e-6;
        }
        var Str = Value as string;
        if (Str is not null)
        {
            return !string.IsNullOrEmpty(Str) && !string.Equals(Str, "false", StringComparison.OrdinalIgnoreCase);
        }
        return true;
    }
}

internal static class UiBindingNodeExtensions
{
    internal static bool BindingsHave(this UiWidget _, string Key, UiWidgetNode Node)
    {
        return Node.Bindings is not null && Node.Bindings.ContainsKey(Key);
    }
}
