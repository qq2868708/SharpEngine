using SharpEngine.Assets;
using SharpEngine.Logging;

namespace SharpEngine.UI;

/// <summary>Manages mounted <see cref="UiScreenInstance"/> layers for a <see cref="UiHost"/>
/// without resetting lower layers when menus, modals, or overlays are pushed or popped.</summary>
public sealed class UiScreenStackPresenter : IDisposable
{
    private sealed class MountedScreenEntry : IDisposable
    {
        public MountedScreenEntry(
            string ScreenKey,
            UiDocumentAsset Document,
            UiScreenRequest Request,
            int Order,
            UiScreenInstance Instance)
        {
            this.ScreenKey = ScreenKey;
            this.Document = Document;
            this.Request = Request;
            this.Order = Order;
            this.Instance = Instance;
        }

        public string ScreenKey
        {
            get;
        }

        public UiDocumentAsset Document
        {
            get;
        }

        public UiScreenRequest Request
        {
            get;
            set;
        }

        public int Order
        {
            get;
            set;
        }

        public UiScreenInstance Instance
        {
            get;
        }

        public void Dispose()
        {
            Instance.Dispose();
        }
    }

    private sealed class ModalBackdropWidget : UiWidget
    {
        public ModalBackdropWidget(UiColor Color) : base("Panel", "dialog-backdrop")
        {
            Id = "__modal-backdrop";
            Interactive = true;
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
                HorizontalAlignment = UiAlignment.Stretch,
                VerticalAlignment = UiAlignment.Stretch,
            };
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = Color,
            };
        }

        protected override void Paint(UiCanvasDrawList DrawList)
        {
            var Appearance = ResolveAppearance();
            PaintStyledBox(DrawList, ArrangedBounds, Appearance, Host?.TextureResolver);
        }

        protected internal override bool OnPointerDown(float X, float Y, uint Button, uint Modifiers)
        {
            return true;
        }

        protected internal override bool OnPointerMove(float X, float Y, uint Buttons, uint Modifiers)
        {
            return true;
        }

        protected internal override bool OnPointerUp(float X, float Y, uint Button, uint Modifiers)
        {
            return true;
        }

        protected internal override bool OnWheel(float X, float Y, float WheelX, float WheelY, uint Modifiers)
        {
            return true;
        }
    }

    private sealed class StackLayerSlotWidget : UiWidget
    {
        private readonly UiWidget ScreenRoot;

        public StackLayerSlotWidget(UiWidget ScreenRoot)
            : base("Overlay", "screen-layer")
        {
            this.ScreenRoot = ScreenRoot;
            Interactive = false;
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
                HorizontalAlignment = UiAlignment.Stretch,
                VerticalAlignment = UiAlignment.Stretch,
            };
            AddChild(ScreenRoot);
        }

        public override UiWidget? HitTest(float X, float Y)
        {
            if (!Visible || !ClipBounds.Contains(X, Y))
            {
                return null;
            }
            var Hit = ScreenRoot.HitTest(X, Y);
            if (Hit is null)
            {
                return null;
            }
            if (IsPassThroughTarget(Hit))
            {
                return null;
            }
            return Hit;
        }

        private bool IsPassThroughTarget(UiWidget Target)
        {
            for (var Cursor = (UiWidget?)Target; Cursor is not null && !ReferenceEquals(Cursor, this); Cursor = Cursor.Parent)
            {
                if (Cursor.Interactive ||
                    Cursor.Behaviors.Count > 0 ||
                    Cursor is IUiDragSource ||
                    Cursor.ResolveAppearance().Background.Kind != UiBrushKind.None)
                {
                    return false;
                }
                if (ReferenceEquals(Cursor, ScreenRoot))
                {
                    break;
                }
            }
            return true;
        }
    }

    private readonly UiHost Host;
    private readonly Dictionary<string, MountedScreenEntry> MountedEntries = new(StringComparer.Ordinal);
    private readonly OverlayWidget StackRoot = new()
    {
        Id = "__screen-stack-root",
        Interactive = false,
        Slot = new UiLayoutSlot
        {
            Width = UiAxisSize.Fill(),
            Height = UiAxisSize.Fill(),
            HorizontalAlignment = UiAlignment.Stretch,
            VerticalAlignment = UiAlignment.Stretch,
        },
    };
    private readonly List<StackLayerSlotWidget> StackLayerWrappers = new();
    private UiThemeTokens? LastAppliedDocumentTheme;
    private bool ModalBlockingActive;

    public UiScreenStackPresenter(UiHost Host)
    {
        ArgumentNullException.ThrowIfNull(Host);
        this.Host = Host;
    }

    public bool HasModalBlockingLayer
    {
        get
        {
            return ModalBlockingActive;
        }
    }

    public bool SyncStack(
        IReadOnlyList<UiResolvedScreenEntry> Entries,
        AssetRegistry Assets,
        out string Message)
    {
        Message = string.Empty;
        ArgumentNullException.ThrowIfNull(Entries);
        ArgumentNullException.ThrowIfNull(Assets);

        if (Entries.Count == 0)
        {
            Clear();
            return true;
        }

        var Ordered = Entries
            .OrderBy(Entry => (int)Entry.Request.Layer)
            .ThenBy(Entry => Entry.Order)
            .ToList();

        var ActiveKeys = new HashSet<string>(StringComparer.Ordinal);
        for (var Index = 0; Index < Ordered.Count; Index++)
        {
            ActiveKeys.Add(Ordered[Index].ScreenKey);
        }

        DetachCompositionContainers();

        var RemovedKeys = MountedEntries.Keys.Where(Key => !ActiveKeys.Contains(Key)).ToArray();
        for (var Index = 0; Index < RemovedKeys.Length; Index++)
        {
            var RemovedKey = RemovedKeys[Index];
            MountedScreenEntry? RemovedEntry;
            if (MountedEntries.TryGetValue(RemovedKey, out RemovedEntry))
            {
                MountedEntries.Remove(RemovedKey);
                RemovedEntry.Dispose();
            }
        }

        var Instantiator = new UiScreenInstantiator(Assets);
        var OrderedMounted = new List<MountedScreenEntry>(Ordered.Count);
        for (var Index = 0; Index < Ordered.Count; Index++)
        {
            var Entry = Ordered[Index];
            MountedScreenEntry? Existing;
            var HasExisting = MountedEntries.TryGetValue(Entry.ScreenKey, out Existing);
            var Reuse = HasExisting && Existing is not null &&
                ReferenceEquals(Existing.Document, Entry.Document) &&
                ReferenceEquals(Existing.Request.ViewModel, Entry.Request.ViewModel) &&
                ReferenceEquals(Existing.Request.Values, Entry.Request.Values) &&
                ReferenceEquals(Existing.Request.Parts, Entry.Request.Parts) &&
                ReferenceEquals(Existing.Request.WidgetSlots, Entry.Request.WidgetSlots);

            if (Reuse && Existing is not null)
            {
                Existing.Order = Entry.Order;
                Existing.Request = Entry.Request;
                OrderedMounted.Add(Existing);
                continue;
            }

            Existing?.Dispose();
            var TargetViewModel = Entry.Request.ViewModel;
            if (TargetViewModel is null && !string.IsNullOrWhiteSpace(Entry.Document.ViewModelContract))
            {
                TargetViewModel = UiViewModelRegistry.TryCreateDefault(Entry.Document.ViewModelContract);
            }

            var Instance = Instantiator.Instantiate(
                Entry.Document,
                TargetViewModel,
                Entry.Request.Values,
                Entry.Request.Parts,
                Entry.Request.WidgetSlots,
                Entry.Request.AssetId);

            for (var DiagIndex = 0; DiagIndex < Instance.Diagnostics.Count; DiagIndex++)
            {
                var Diagnostic = Instance.Diagnostics[DiagIndex];
                if (string.Equals(Diagnostic.Severity, "error", StringComparison.OrdinalIgnoreCase))
                {
                    SharpLog.Warning("UiRuntime", $"{Diagnostic.Code} ({Diagnostic.NodeId}): {Diagnostic.Message}");
                }
            }

            Instance.Session.RefreshAll();
            var Created = new MountedScreenEntry(
                Entry.ScreenKey,
                Entry.Document,
                Entry.Request,
                Entry.Order,
                Instance);
            MountedEntries[Entry.ScreenKey] = Created;
            OrderedMounted.Add(Created);
        }

        ComposeHostTree(OrderedMounted);
        return true;
    }

    public void Tick(float DeltaSeconds, float Width, float Height)
    {
        if (MountedEntries.Count > 0)
        {
            foreach (var Entry in MountedEntries.Values)
            {
                Entry.Instance.Tick(DeltaSeconds);
            }
        }
        Host.Update(DeltaSeconds, Width, Height);
    }

    public void FlushDirtySessions()
    {
        if (MountedEntries.Count == 0)
        {
            return;
        }
        foreach (var Entry in MountedEntries.Values)
        {
            Entry.Instance.Session.FlushDirty();
        }
    }

    public void Clear()
    {
        ModalBlockingActive = false;
        LastAppliedDocumentTheme = null;
        DetachCompositionContainers();
        Host.ReferenceSize = null;
        Host.Root = null;
        foreach (var Entry in MountedEntries.Values)
        {
            Entry.Dispose();
        }
        MountedEntries.Clear();
    }

    public void Dispose()
    {
        Clear();
    }

    private void ComposeHostTree(List<MountedScreenEntry> OrderedMounted)
    {
        var Primary = OrderedMounted[0];
        if (LastAppliedDocumentTheme is null || ReferenceEquals(Host.Theme, LastAppliedDocumentTheme))
        {
            if (!ReferenceEquals(Host.Theme, Primary.Instance.Theme))
            {
                Host.SetTheme(Primary.Instance.Theme);
            }
            LastAppliedDocumentTheme = Primary.Instance.Theme;
        }
        Host.ReferenceSize = Primary.Document.ReferenceSize;

        ModalBlockingActive = false;
        for (var Index = 0; Index < OrderedMounted.Count; Index++)
        {
            if (IsModalBlocking(OrderedMounted[Index].Request))
            {
                ModalBlockingActive = true;
                break;
            }
        }

        if (OrderedMounted.Count == 1 && !IsModalBlocking(Primary.Request))
        {
            if (ReferenceEquals(Host.Root, StackRoot))
            {
                Host.Root = null;
            }
            Host.Root = Primary.Instance.Root;
            return;
        }

        if (!ReferenceEquals(Host.Root, StackRoot))
        {
            Host.Root = StackRoot;
        }

        for (var Index = 0; Index < OrderedMounted.Count; Index++)
        {
            var Item = OrderedMounted[Index];
            var BlockBelow = IsModalBlocking(Item.Request);
            if (BlockBelow)
            {
                var BackdropColor = ParseBackdropColor(Item.Request.ModalBackdropColor);
                StackRoot.AddChild(new ModalBackdropWidget(BackdropColor));
            }
            var Wrapper = new StackLayerSlotWidget(Item.Instance.Root);
            StackLayerWrappers.Add(Wrapper);
            StackRoot.AddChild(Wrapper);
        }
        StackRoot.InvalidateLayout();
    }

    private void DetachCompositionContainers()
    {
        for (var Index = 0; Index < StackLayerWrappers.Count; Index++)
        {
            StackLayerWrappers[Index].ClearChildren();
        }
        StackLayerWrappers.Clear();
        StackRoot.ClearChildren();
    }

    private static bool IsModalBlocking(UiScreenRequest Request)
    {
        return Request.Layer == UiScreenLayer.Modal || Request.ModalBlockInput;
    }

    private static UiColor ParseBackdropColor(string? Spec)
    {
        if (string.IsNullOrWhiteSpace(Spec))
        {
            return new UiColor(8, 11, 16, 178);
        }
        return UiColor.Parse(Spec.Trim(), new UiColor(8, 11, 16, 178));
    }
}
